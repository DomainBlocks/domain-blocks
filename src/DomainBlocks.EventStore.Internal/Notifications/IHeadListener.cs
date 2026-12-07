namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Receives a store's head notifications, which may be lost, repeated, reordered or spurious.
/// </summary>
internal interface IHeadListener
{
    /// <summary>
    /// Listens until canceled. The first item is yielded once every later notification can be received. Each item is
    /// a head, or <see langword="null"/> when the head may have moved but is unknown.
    /// </summary>
    /// <remarks>Throws when the transport fails. It is restarted by its caller, never by itself.</remarks>
    IAsyncEnumerable<long?> ListenAsync(CancellationToken cancellationToken);
}
