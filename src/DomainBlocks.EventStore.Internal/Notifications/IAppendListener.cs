namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Represents the subscriber side of a store's append notifications. Each carries the head after an append, and may be
/// lost, repeated, reordered or spurious.
/// </summary>
internal interface IAppendListener
{
    /// <summary>
    /// Listens until canceled. Once every later notification can be received, it reads the head and yields it first,
    /// so nothing appended before then is missed. Then it yields the head from each notification. A head is
    /// <see langword="null"/> only while the log is empty.
    /// </summary>
    /// <remarks>Throws when the transport fails. It is restarted by its caller, never by itself.</remarks>
    IAsyncEnumerable<long?> ListenAsync(CancellationToken cancellationToken);
}
