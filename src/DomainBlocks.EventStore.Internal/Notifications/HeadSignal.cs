namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Wakes a store's subscriptions when its head may have moved. Notifications coalesce: a waiter sees only the latest
/// state, however many changes happened since the version it last saw.
/// </summary>
internal sealed class HeadSignal
{
    private readonly Lock _lock = new();
    private HeadSignalState _state;
    private TaskCompletionSource _changed = NewChangedSource();
    private bool _isClosed;

    public HeadSignalState Current
    {
        get
        {
            lock (_lock)
                return _state;
        }
    }

    /// <summary>
    /// Records a head and wakes the waiters, unless the head is no higher than one already seen.
    /// </summary>
    public void Advance(long head)
    {
        lock (_lock)
        {
            if (_isClosed || head <= _state.Head)
                return;

            _state = new HeadSignalState(head, _state.Version + 1);
            SignalChanged();
        }
    }

    /// <summary>
    /// Wakes the waiters without a head, for a notifier that can only say that the head may have moved.
    /// </summary>
    public void Wake()
    {
        lock (_lock)
        {
            if (_isClosed)
                return;

            _state = _state with { Version = _state.Version + 1 };
            SignalChanged();
        }
    }

    /// <summary>
    /// Waits until the version is past <paramref name="seenVersion"/>, and returns the state at that point.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The signal is closed, or closes while waiting.</exception>
    public async Task<HeadSignalState> WaitAsync(long seenVersion, CancellationToken cancellationToken)
    {
        while (true)
        {
            Task changed;

            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_isClosed, this);

                if (_state.Version > seenVersion)
                    return _state;

                changed = _changed.Task;
            }

            await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Fails current and later waiters with <see cref="ObjectDisposedException"/>. Later changes are ignored.
    /// </summary>
    public void Close()
    {
        lock (_lock)
        {
            if (_isClosed)
                return;

            _isClosed = true;
            SignalChanged();
        }
    }

    private void SignalChanged()
    {
        var changed = _changed;
        _changed = NewChangedSource();
        changed.SetResult();
    }

    // Waiters continue asynchronously, so none of them runs while the lock is held.
    private static TaskCompletionSource NewChangedSource() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
