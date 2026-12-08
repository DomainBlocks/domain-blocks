using System.Numerics;

namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Represents the consumer side of a <see cref="SequenceSignalSource{T}"/>: a sequence that only rises, which
/// consumers wait on to reach a value.
/// </summary>
internal sealed class SequenceSignal<T>(SequenceSignalSource<T> source)
    where T : struct, IComparisonOperators<T, T, bool>
{
    /// <summary>
    /// Gets the highest value the sequence has reached.
    /// </summary>
    public T Current => source.Current;

    /// <summary>
    /// Waits until the sequence reaches at least <paramref name="value"/>, and returns its value at that point, which
    /// may be higher. Advances in between coalesce into the latest.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The source is disposed, or is disposed while waiting.</exception>
    public Task<T> WaitForAsync(T value, CancellationToken cancellationToken) =>
        source.WaitForAsync(value, cancellationToken);
}
