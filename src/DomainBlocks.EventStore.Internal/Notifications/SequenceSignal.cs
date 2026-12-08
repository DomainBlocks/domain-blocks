using System.Numerics;

namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Represents the consumer side of a <see cref="SequenceSignalSource{T}"/>: a sequence that only rises, which
/// consumers wait on to rise above what they last saw.
/// </summary>
internal sealed class SequenceSignal<T>(SequenceSignalSource<T> source)
    where T : struct, IComparisonOperators<T, T, bool>
{
    /// <summary>
    /// The highest value the sequence has reached.
    /// </summary>
    public T Current => source.Current;

    /// <summary>
    /// Waits until the sequence is above <paramref name="value"/>, and returns its value at that point. Advances in
    /// between coalesce into the latest.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The signal is closed, or closes while waiting.</exception>
    public Task<T> WaitAboveAsync(T value, CancellationToken cancellationToken) =>
        source.WaitAboveAsync(value, cancellationToken);
}
