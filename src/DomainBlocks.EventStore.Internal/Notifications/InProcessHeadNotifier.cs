using System.Collections.Immutable;

namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Notifies the listeners in this process. While the notifier is alive, it delivers every notification to every
/// listener, so it suits tests and subscribers that run alongside the only writer.
/// </summary>
internal sealed class InProcessHeadNotifier : IHeadNotifier
{
    private readonly Lock _lock = new();
    private ImmutableArray<HeadListener> _listeners = [];
    private bool _isDisposed;

    public ValueTask NotifyAsync(LogPosition head, CancellationToken cancellationToken = default)
    {
        ImmutableArray<HeadListener> listeners;

        lock (_lock)
        {
            if (_isDisposed)
                return ValueTask.FromException(new ObjectDisposedException(GetType().FullName));

            listeners = _listeners;
        }

        foreach (var listener in listeners)
            listener.Deliver(head);

        return ValueTask.CompletedTask;
    }

    public ValueTask<IHeadListener> ListenAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            if (_isDisposed)
                return ValueTask.FromException<IHeadListener>(new ObjectDisposedException(GetType().FullName));

            var listener = new HeadListener(Remove);
            _listeners = _listeners.Add(listener);

            return ValueTask.FromResult<IHeadListener>(listener);
        }
    }

    public ValueTask DisposeAsync()
    {
        ImmutableArray<HeadListener> listeners;

        lock (_lock)
        {
            if (_isDisposed)
                return ValueTask.CompletedTask;

            _isDisposed = true;
            listeners = _listeners;
            _listeners = [];
        }

        foreach (var listener in listeners)
            listener.Close();

        return ValueTask.CompletedTask;
    }

    private void Remove(HeadListener listener)
    {
        lock (_lock)
            _listeners = _listeners.Remove(listener);
    }
}
