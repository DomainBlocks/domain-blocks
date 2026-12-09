namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Represents the producer side of a <see cref="PositionGate"/>. It advances the position and wakes the consumers
/// waiting on it.
/// </summary>
internal sealed class PositionGateSource : IDisposable
{
    private long _current;
    private TaskCompletionSource? _advancement;
    private int _isDisposed;

    public PositionGateSource(long initial)
    {
        _current = initial;
        Gate = new PositionGate(this);
    }

    public PositionGate Gate { get; }

    /// <inheritdoc cref="PositionGate.Current"/>
    public long Current => Volatile.Read(ref _current);

    private bool IsDisposed => Volatile.Read(ref _isDisposed) != 0;

    /// <summary>
    /// Raises the position to <paramref name="position"/> and wakes the waiters. A position no higher than the current
    /// one is ignored, so advances may arrive repeated or out of order.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The source is disposed.</exception>
    public void Advance(long position)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        var current = Current;

        while (position > current)
        {
            var previous = Interlocked.CompareExchange(ref _current, position, current);

            if (previous == current)
            {
                WakeWaiters();
                return;
            }

            current = previous;
        }
    }

    /// <summary>
    /// Fails current and later waiters with <see cref="ObjectDisposedException"/>, as the position won't advance again.
    /// Disposing more than once does nothing.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) == 0)
            WakeWaiters();
    }

    /// <inheritdoc cref="PositionGate.WaitForAsync"/>
    public async Task<long> WaitForAsync(long position, CancellationToken cancellationToken)
    {
        while (true)
        {
            // Taken before the position is read. An advance raises the position before it wakes the waiters, so either
            // the read below sees the new position, or this is the task that the advance completes.
            var advancement = Volatile.Read(ref _advancement) ?? InitializeAdvancement();

            ObjectDisposedException.ThrowIf(IsDisposed, this);

            var current = Current;

            if (current >= position)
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