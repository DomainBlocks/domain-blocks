namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Represents the consumer side of a <see cref="PositionGateSource"/>: a log position that only rises, which consumers
/// wait on to reach a position.
/// </summary>
internal sealed class PositionGate(PositionGateSource source)
{
    /// <summary>
    /// Gets the highest position the gate has reached.
    /// </summary>
    public long Current => source.Current;

    /// <summary>
    /// Waits until the gate reaches at least <paramref name="position"/>, and returns its position at that point, which
    /// may be higher. Advances in between coalesce into the latest.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The source is disposed, or is disposed while waiting.</exception>
    public Task<long> WaitForAsync(long position, CancellationToken cancellationToken) =>
        source.WaitForAsync(position, cancellationToken);
}