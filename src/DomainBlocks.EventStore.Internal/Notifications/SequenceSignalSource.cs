using System.Numerics;

namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Represents the producer side of a <see cref="SequenceSignal{T}"/>. It advances the sequence and wakes the consumers
/// waiting on it.
/// </summary>
/// <remarks><typeparamref name="T"/> must be a primitive type, as the sequence is updated atomically.</remarks>
internal sealed class SequenceSignalSource<T> : IDisposable where T : struct, IComparisonOperators<T, T, bool>
{
    private T _current;
    private TaskCompletionSource? _advancement;
    private int _isDisposed;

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

    private bool IsDisposed => Volatile.Read(ref _isDisposed) != 0;

    /// <summary>
    /// Raises the sequence to <paramref name="value"/> and wakes the waiters. A value no higher than the current one is
    /// ignored, so advances may arrive repeated or out of order.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The source is disposed.</exception>
    public void Advance(T value)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        var current = Current;

        while (value > current)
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
    /// Fails current and later waiters with <see cref="ObjectDisposedException"/>, as the sequence won't advance again.
    /// Disposing more than once does nothing.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) == 0)
            WakeWaiters();
    }

    /// <inheritdoc cref="SequenceSignal{T}.WaitForAsync"/>
    public async Task<T> WaitForAsync(T value, CancellationToken cancellationToken)
    {
        while (true)
        {
            // Taken before the sequence is read. An advance raises the sequence before it wakes the waiters, so either
            // the read below sees the new value, or this is the task that the advance completes.
            var advancement = Volatile.Read(ref _advancement) ?? InitializeAdvancement();

            ObjectDisposedException.ThrowIf(IsDisposed, this);

            var current = Current;

            if (current >= value)
                return current;

            await advancement.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private TaskCompletionSource InitializeAdvancement()
    {
        var advancement = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return Interlocked.CompareExchange(ref _advancement, advancement, null) ?? advancement;
    }

    private void WakeWaiters() => Interlocked.Exchange(ref _advancement, null)?.SetResult();
}
