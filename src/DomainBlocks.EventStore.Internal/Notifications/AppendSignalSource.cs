namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Represents the producer side of a store's <see cref="AppendSignal"/>. It raises the head as appends are notified,
/// and closes the signal when the store is disposed.
/// </summary>
internal sealed class AppendSignalSource
{
    private const long NoHead = long.MinValue;

    private long _head = NoHead;
    private TaskCompletionSource? _advanced;
    private volatile bool _isClosed;

    public AppendSignalSource() => Signal = new AppendSignal(this);

    public AppendSignal Signal { get; }

    /// <inheritdoc cref="AppendSignal.Head"/>
    public long? Head => Volatile.Read(ref _head) is var head and not NoHead ? head : null;

    /// <summary>
    /// Raises the head to <paramref name="head"/> and wakes the waiters. A head no higher than the current one is
    /// ignored, so notifications may arrive repeated or out of order.
    /// </summary>
    public void Advance(long head)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(head);

        var current = Volatile.Read(ref _head);

        while (!_isClosed && head > current)
        {
            var previous = Interlocked.CompareExchange(ref _head, head, current);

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

    /// <inheritdoc cref="AppendSignal.WaitAboveAsync"/>
    public async Task<long> WaitAboveAsync(long? position, CancellationToken cancellationToken)
    {
        var above = position ?? NoHead;

        while (true)
        {
            // Taken before the head is read. An advance raises the head before it wakes the waiters, so either the
            // read below sees the new head, or this is the task that the advance completes.
            var advanced = Volatile.Read(ref _advanced) ?? InstallAdvanced();

            ObjectDisposedException.ThrowIf(_isClosed, typeof(AppendSignal));

            var head = Volatile.Read(ref _head);

            if (head > above)
                return head;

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
