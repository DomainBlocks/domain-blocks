namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Holds the greatest head delivered since the last wait returned, and completes a pending wait on delivery.
/// </summary>
/// <param name="onDisposed">
/// Called once when the listener is disposed, so the notifier can stop delivering to it.
/// </param>
internal sealed class HeadListener(Action<HeadListener> onDisposed) : IHeadListener
{
    private readonly Lock _lock = new();
    private LogPosition? _pending;
    private TaskCompletionSource<LogPosition>? _waiter;
    private bool _isClosed;

    /// <summary>
    /// Delivers a head, which completes a pending wait or coalesces into the next one. It never blocks on the listener.
    /// </summary>
    public void Deliver(LogPosition head)
    {
        lock (_lock)
        {
            if (_isClosed)
                return;

            if (_waiter is null)
            {
                _pending = Max(_pending, head);
                return;
            }

            // Completed under the lock so a canceled wait can tell whether it was given a head. Continuations run
            // asynchronously, so none runs under the lock.
            _waiter.SetResult(head);
            _waiter = null;
        }
    }

    public async ValueTask<LogPosition> WaitAsync(CancellationToken cancellationToken = default)
    {
        TaskCompletionSource<LogPosition> waiter;

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_isClosed, this);

            if (_waiter is not null)
                throw new InvalidOperationException("Another wait is outstanding.");

            if (_pending is { } pending)
            {
                _pending = null;
                return pending;
            }

            waiter = new TaskCompletionSource<LogPosition>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiter = waiter;
        }

        try
        {
            return await waiter.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            lock (_lock)
            {
                if (_waiter == waiter)
                    _waiter = null;

                // A head delivered as the wait was canceled is kept for the next wait.
                else if (waiter.Task.IsCompletedSuccessfully)
                    _pending = Max(_pending, waiter.Task.Result);
            }

            throw;
        }
    }

    /// <summary>
    /// Stops delivery and fails a pending wait with an <see cref="ObjectDisposedException"/>, without notifying the
    /// notifier. The notifier calls this when it is disposed.
    /// </summary>
    public void Close()
    {
        lock (_lock)
        {
            if (_isClosed)
                return;

            _isClosed = true;
            _pending = null;
            _waiter?.SetException(new ObjectDisposedException(nameof(HeadListener)));
            _waiter = null;
        }
    }

    public ValueTask DisposeAsync()
    {
        bool wasClosed;

        lock (_lock)
            wasClosed = _isClosed;

        Close();

        if (!wasClosed)
            onDisposed(this);

        return ValueTask.CompletedTask;
    }

    private static LogPosition Max(LogPosition? first, LogPosition second)
    {
        return first is { } f && f.Value > second.Value ? f : second;
    }
}
