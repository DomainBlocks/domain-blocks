using System.Runtime.CompilerServices;
using DomainBlocks.EventStore.Internal.Notifications;
using DomainBlocks.EventStore.Internal.Subscriptions;
using Microsoft.Extensions.Logging;

namespace DomainBlocks.EventStore.Internal.LevelTriggered;

/// <summary>
/// Implements a level-triggered subscription to the global event log or one event stream. It pulls by position: each
/// pull reads the end of the followed sequence and replays up to it, and a head notification prompts the next pull.
/// Catching up and following live events are the same loop.
/// </summary>
/// <remarks>
/// Pulling is correct because positions become visible in order, so a pull never skips an event that a later pull
/// would find. Notifications only decide when to pull, so a lost one delays events and never loses them.
/// </remarks>
/// <param name="notifier">The store's head notifier.</param>
/// <param name="catchUpReader">The reader of the followed sequence.</param>
/// <param name="readMark">
/// The mark to give the reader, which waits for nothing. The reader's mark belongs to the replication feeds, and goes
/// with them.
/// </param>
/// <param name="origin">Where the subscription starts, or <see langword="null"/> for the end.</param>
/// <param name="correlationId">The subscription's reserved ID, which it releases when it stops.</param>
/// <param name="logger">The logger for the subscription's lifecycle.</param>
internal sealed class LevelTriggeredSubscription<TEvent, TMark, TPos>(
    IHeadNotifier notifier,
    CatchUpReader<TEvent, TPos, TMark> catchUpReader,
    TMark readMark,
    SubscriptionOrigin<TPos>? origin,
    string correlationId,
    ILogger? logger) :
    IAsyncEnumerable<SubscriptionMessage<TEvent, string, StreamPosition, LogPosition>>
    where TEvent : notnull
    where TPos : struct, IPosition<TPos>
{
    public async IAsyncEnumerator<SubscriptionMessage<TEvent, string, StreamPosition, LogPosition>> GetAsyncEnumerator(
        CancellationToken cancellationToken = default)
    {
        IHeadListener? listener = null;

        try
        {
            logger?.SubscriptionStarted(correlationId);

            // Listening starts before the first pull, so an append that the pull misses still prompts another.
            listener = await LoggedAsync(notifier.ListenAsync(cancellationToken), cancellationToken)
                .ConfigureAwait(false);

            // How far the subscription has got, which only moves forward. An origin can be past the end of the
            // sequence, and the events up to it aren't delivered when they arrive.
            TPos? position = origin is SubscriptionOrigin<TPos>.After after ? after.Position : null;

            var nextOrigin = origin ?? SubscriptionOrigin.End;
            var isCaughtUp = false;

            while (true)
            {
                var catchUp = await LoggedAsync(
                        catchUpReader.ReadAsync(nextOrigin, readMark, cancellationToken),
                        cancellationToken)
                    .ConfigureAwait(false);

                // For a subscription from the end, the first pull pins the end, so the next pull starts from it.
                position = Max(position, catchUp.EndPosition);

                logger?.CatchUpBoundary(correlationId, position?.Value);

                await using (catchUp.ConfigureAwait(false))
                {
                    var events = catchUp.ReadAll();

                    await foreach (var e in WithLoggedExceptionsAsync(events, cancellationToken).ConfigureAwait(false))
                        yield return SubscriptionMessage.Event(e);
                }

                if (!isCaughtUp)
                {
                    logger?.SubscriptionCaughtUp(correlationId);
                    yield return SubscriptionMessage<TEvent, string, StreamPosition, LogPosition>.CaughtUp;
                    isCaughtUp = true;
                }

                // The sequence had no events at any pull, so the next pull reads it from the start.
                nextOrigin = position is { } p ? SubscriptionOrigin.After(p) : SubscriptionOrigin.Start;

                await LoggedAsync(listener.WaitAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            if (listener is not null)
                await listener.DisposeAsync().ConfigureAwait(false);

            logger?.SubscriptionStopped(correlationId);
            CorrelationId.Release(correlationId);
        }
    }

    private static TPos? Max(TPos? first, TPos? second)
    {
        return second is null || first?.Value > second.Value.Value ? first : second;
    }

    private async IAsyncEnumerable<ReadEvent<TEvent, string, StreamPosition, LogPosition>> WithLoggedExceptionsAsync(
        IAsyncEnumerable<ReadEvent<TEvent, string, StreamPosition, LogPosition>> events,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var enumerator = events.GetAsyncEnumerator(cancellationToken);

        await using (enumerator.ConfigureAwait(false))
        {
            while (await LoggedAsync(enumerator.MoveNextAsync(), cancellationToken).ConfigureAwait(false))
                yield return enumerator.Current;
        }
    }

    private async ValueTask<T> LoggedAsync<T>(ValueTask<T> operation, CancellationToken cancellationToken)
    {
        try
        {
            return await operation.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger?.SubscriptionCanceled(correlationId);
            throw;
        }
        catch (Exception ex)
        {
            logger?.SubscriptionFailed(ex, correlationId);
            throw;
        }
    }
}
