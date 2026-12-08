using System.Runtime.CompilerServices;

namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Represents an append listener that reads a store's head on an interval, and yields it whenever it changes. One
/// listener serves every subscription to the store, so the store reads its head once per interval however many
/// subscriptions there are.
/// </summary>
internal sealed class PollingAppendListener(
    Func<CancellationToken, Task<long?>> readHeadAsync,
    TimeSpan interval,
    TimeProvider? timeProvider = null) : IAppendListener
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async IAsyncEnumerable<long?> ListenAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // The timer starts before the first read so that no tick is lost while that read is yielded.
        using var timer = new PeriodicTimer(interval, _timeProvider);

        // Each read sees every earlier change, so the listener is listening from its first read.
        var head = await readHeadAsync(cancellationToken).ConfigureAwait(false);
        yield return head;

        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            var latest = await readHeadAsync(cancellationToken).ConfigureAwait(false);

            if (latest == head)
                continue;

            head = latest;
            yield return head;
        }
    }
}
