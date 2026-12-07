namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Broadcasts that the event log's head has advanced, so that subscribers pull the events up to it. Delivery is best
/// effort: a notification may be lost, repeated, reordered, coalesced or spurious.
/// </summary>
/// <remarks>
/// A notification prompts a pull and is never a source of events. A woken subscriber pulls until it has read up to at
/// least the notified head, which covers a read replica that lags the writer.
/// </remarks>
internal interface IHeadNotifier : IAsyncDisposable
{
    /// <summary>
    /// Notifies listeners that the head has advanced to at least the given position. It completes once the notifier
    /// has taken the notification, without waiting for listeners to pull.
    /// </summary>
    /// <param name="head">The position of the last event appended.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <exception cref="ObjectDisposedException">The notifier is disposed.</exception>
    ValueTask NotifyAsync(LogPosition head, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts listening for notifications. The listener can receive any notification made after this completes, so a
    /// subscriber starts listening before it reads.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The listener, which stops listening when disposed.</returns>
    /// <exception cref="ObjectDisposedException">The notifier is disposed.</exception>
    ValueTask<IHeadListener> ListenAsync(CancellationToken cancellationToken = default);
}
