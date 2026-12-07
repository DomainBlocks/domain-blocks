namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Receives one subscriber's head notifications. The notifications that arrive between waits coalesce into the
/// greatest head.
/// </summary>
internal interface IHeadListener : IAsyncDisposable
{
    /// <summary>
    /// Waits for a notification. Only one wait may be outstanding at a time.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The greatest head notified since the previous wait returned.</returns>
    /// <exception cref="InvalidOperationException">Another wait is outstanding.</exception>
    /// <exception cref="ObjectDisposedException">The listener or its notifier is disposed.</exception>
    ValueTask<LogPosition> WaitAsync(CancellationToken cancellationToken = default);
}
