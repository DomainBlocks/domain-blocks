namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Represents the consumer side of a store's <see cref="AppendSignalSource"/>. Subscriptions wait on it for appends to
/// move the log's head, its highest committed position, past what they last read.
/// </summary>
internal sealed class AppendSignal(AppendSignalSource source)
{
    /// <summary>
    /// The highest head notified, or <see langword="null"/> if none has been.
    /// </summary>
    public long? Head => source.Head;

    /// <summary>
    /// Waits until the head is above <paramref name="position"/>, or until there is a head if it is
    /// <see langword="null"/>, and returns the head at that point. Heads notified in between coalesce into the latest.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The signal is closed, or closes while waiting.</exception>
    public Task<long> WaitAboveAsync(long? position, CancellationToken cancellationToken) =>
        source.WaitAboveAsync(position, cancellationToken);
}
