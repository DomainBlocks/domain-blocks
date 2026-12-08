using System.Numerics;

namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Represents the producer side of a <see cref="SequenceSignal{T}"/>. It advances the sequence and wakes the consumers
/// waiting on it, and closes the signal when the producer is done.
/// </summary>
/// <remarks><typeparamref name="T"/> must be a primitive type, as the sequence is updated atomically.</remarks>
internal sealed class SequenceSignalSource<T> where T : struct, IComparisonOperators<T, T, bool>
{
    private T _current;
    private TaskCompletionSource? _advanced;
    private volatile bool _isClosed;

    /// <exception cref="NotSupportedException"><typeparamref name="T"/> is not a primitive type.</exception>
    public SequenceSignalSource(T initial)
    {
        if (!typeof(T).IsPrimitive)
            throw new NotSupportedException($"A sequence signal needs a primitive type, not {typeof(T).Name}.");

        _current = initial;
        Signal = new SequenceSignal<T>(this);
    }

    public SequenceSignal<T> Signal { get; }

    /// <inheritdoc cref="SequenceSignal{T}.Current"/>
    // Volatile.Read only takes reference types, so a compare-exchange that never changes the value reads it instead.
    public T Current => Interlocked.CompareExchange(ref _current, default, default);

    /// <summary>
    /// Raises the sequence to <paramref name="value"/> and wakes the waiters. A value no higher than the current one is
    /// ignored, so advances may arrive repeated or out of order.
    /// </summary>
    public void Advance(T value)
    {
        var current = Current;

        while (!_isClosed && value > current)
        {
            var previous = Interlocked.CompareExchange(ref _current, value, current);

            if (previous == current)
            {
                WakeWaiters();
                return;
            }

            current = previous;
        }
    }

    /// <summary>
    /// Fails current and later waiters with <see cref="ObjectDisposedException"/>. Later advances are ignored.
    /// </summary>
    public void Close()
    {
        _isClosed = true;
        WakeWaiters();
    }

    /// <inheritdoc cref="SequenceSignal{T}.WaitAboveAsync"/>
    public async Task<T> WaitAboveAsync(T value, CancellationToken cancellationToken)
    {
        while (true)
        {
            // Taken before the sequence is read. An advance raises the sequence before it wakes the waiters, so either
            // the read below sees the new value, or this is the task that the advance completes.
            var advanced = Volatile.Read(ref _advanced) ?? InstallAdvanced();

            ObjectDisposedException.ThrowIf(_isClosed, typeof(SequenceSignal<T>));

            var current = Current;

            if (current > value)
                return current;

            await advanced.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    // Created only once a waiter finds nothing new, and shared by every waiter, so an advance that nobody waits for
    // allocates nothing.
    private TaskCompletionSource InstallAdvanced()
    {
        var created = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return Interlocked.CompareExchange(ref _advanced, created, null) ?? created;
    }

    private void WakeWaiters() => Interlocked.Exchange(ref _advanced, null)?.SetResult();
}
