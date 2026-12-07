using DomainBlocks.EventStore.Internal.LevelTriggered;
using DomainBlocks.EventStore.Internal.Notifications;
using DomainBlocks.EventStore.Internal.Subscriptions;
using DomainBlocks.EventStore.Internal.Tests.Unit.Subscriptions;
using NUnit.Framework;
using Shouldly;

namespace DomainBlocks.EventStore.Internal.Tests.Unit.LevelTriggered;

public class LevelTriggeredSubscriptionTests
{
    private const int TestTimeoutMillis = 5 * 1000;
    private const long ReadMark = -1;

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task GetAsyncEnumerator_FromStart_ListensThenReplaysUpToEndThenCatchesUp(CancellationToken ct)
    {
        var calls = new List<string>();
        await using var notifier = new TestNotifier(calls);
        var reader = new TestCatchUpReader(calls, end: 2) { EventPositions = [1, 2] };

        await using var enumerator = Subscribe(notifier, reader, SubscriptionOrigin.Start).GetAsyncEnumerator(ct);

        (await NextPositionsAsync(enumerator, 3)).ShouldBe(["1", "2", "caught up"]);
        calls.ShouldBe(["listen", $"catch-up at {ReadMark}", "read from -1 to 2", "dispose"]);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task GetAsyncEnumerator_FromEndWhenNotified_PullsAfterPinnedEnd(CancellationToken ct)
    {
        var calls = new List<string>();
        await using var notifier = new TestNotifier(calls);
        var reader = new TestCatchUpReader(calls, end: 7);

        await using var enumerator = Subscribe(notifier, reader, SubscriptionOrigin.End).GetAsyncEnumerator(ct);
        (await NextPositionsAsync(enumerator, 1)).ShouldBe(["caught up"]);

        calls.Clear();
        reader.End = 9;
        reader.EventPositions = [8, 9];
        await notifier.NotifyAsync(new LogPosition(9), ct);

        (await NextPositionsAsync(enumerator, 2)).ShouldBe(["8", "9"]);
        calls.ShouldBe([$"catch-up at {ReadMark}", "read from 7 to 9"]);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task GetAsyncEnumerator_FromEndOfEmptySequenceWhenNotified_PullsFromStart(CancellationToken ct)
    {
        var calls = new List<string>();
        await using var notifier = new TestNotifier(calls);
        var reader = new TestCatchUpReader(calls, end: null);

        await using var enumerator = Subscribe(notifier, reader, SubscriptionOrigin.End).GetAsyncEnumerator(ct);
        (await NextPositionsAsync(enumerator, 1)).ShouldBe(["caught up"]);

        reader.End = 2;
        reader.EventPositions = [0, 1, 2];
        await notifier.NotifyAsync(new LogPosition(2), ct);

        (await NextPositionsAsync(enumerator, 3)).ShouldBe(["0", "1", "2"]);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task GetAsyncEnumerator_AfterPositionBeyondEnd_SkipsEventsUpToIt(CancellationToken ct)
    {
        var calls = new List<string>();
        await using var notifier = new TestNotifier(calls);
        var reader = new TestCatchUpReader(calls, end: 3);
        var origin = SubscriptionOrigin.After(new LogPosition(5));

        await using var enumerator = Subscribe(notifier, reader, origin).GetAsyncEnumerator(ct);
        (await NextPositionsAsync(enumerator, 1)).ShouldBe(["caught up"]);

        reader.End = 7;
        reader.EventPositions = [4, 5, 6, 7];
        await notifier.NotifyAsync(new LogPosition(7), ct);

        (await NextPositionsAsync(enumerator, 2)).ShouldBe(["6", "7"]);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task GetAsyncEnumerator_NotifiedWithNothingNew_WaitsWithoutCatchingUpAgain(CancellationToken ct)
    {
        var calls = new List<string>();
        await using var notifier = new TestNotifier(calls);
        var reader = new TestCatchUpReader(calls, end: 1) { EventPositions = [1] };

        await using var enumerator = Subscribe(notifier, reader, SubscriptionOrigin.Start).GetAsyncEnumerator(ct);
        (await NextPositionsAsync(enumerator, 2)).ShouldBe(["1", "caught up"]);

        // A spurious notification pulls nothing, so the subscriber is still waiting for the event that follows.
        await notifier.NotifyAsync(new LogPosition(1), ct);
        var next = enumerator.MoveNextAsync().AsTask();

        reader.End = 2;
        reader.EventPositions = [2];
        await notifier.NotifyAsync(new LogPosition(2), ct);

        (await next).ShouldBeTrue();
        Describe(enumerator.Current).ShouldBe("2");
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task GetAsyncEnumerator_NotifierDisposedWhileWaiting_ThrowsObjectDisposedException(
        CancellationToken ct)
    {
        var calls = new List<string>();
        var notifier = new TestNotifier(calls);
        var reader = new TestCatchUpReader(calls, end: null);

        await using var enumerator = Subscribe(notifier, reader, SubscriptionOrigin.Start).GetAsyncEnumerator(ct);
        await enumerator.MoveNextAsync();
        var next = enumerator.MoveNextAsync().AsTask();

        await notifier.DisposeAsync();

        await Should.ThrowAsync<ObjectDisposedException>(next);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task GetAsyncEnumerator_CanceledWhileWaiting_ThrowsOperationCanceledException(CancellationToken ct)
    {
        var calls = new List<string>();
        await using var notifier = new TestNotifier(calls);
        var reader = new TestCatchUpReader(calls, end: null);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var subscription = Subscribe(notifier, reader, SubscriptionOrigin.Start);

        await using var enumerator = subscription.GetAsyncEnumerator(cts.Token);
        await enumerator.MoveNextAsync();
        var next = enumerator.MoveNextAsync().AsTask();

        await cts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(next);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task DisposeAsync_WhileCaughtUp_StopsListening(CancellationToken ct)
    {
        var calls = new List<string>();
        await using var notifier = new TestNotifier(calls);
        var reader = new TestCatchUpReader(calls, end: null);

        var enumerator = Subscribe(notifier, reader, SubscriptionOrigin.Start).GetAsyncEnumerator(ct);
        await enumerator.MoveNextAsync();

        await enumerator.DisposeAsync();

        calls[^1].ShouldBe("stop listening");
    }

    private static LevelTriggeredSubscription<string, long, LogPosition> Subscribe(
        IHeadNotifier notifier,
        TestCatchUpReader reader,
        SubscriptionOrigin<LogPosition> origin)
    {
        return new LevelTriggeredSubscription<string, long, LogPosition>(
            notifier,
            reader,
            ReadMark,
            origin,
            CorrelationId.ReserveGenerated(),
            logger: null);
    }

    private static async Task<List<string>> NextPositionsAsync(
        IAsyncEnumerator<SubscriptionMessage<string, string, StreamPosition, LogPosition>> enumerator,
        int count)
    {
        var messages = new List<string>();

        for (var i = 0; i < count; i++)
        {
            (await enumerator.MoveNextAsync()).ShouldBeTrue();
            messages.Add(Describe(enumerator.Current));
        }

        return messages;
    }

    private static string Describe(SubscriptionMessage<string, string, StreamPosition, LogPosition> message)
    {
        return message.Event is { } e ? e.Context.LogPosition.ToString() : message.IsCaughtUp ? "caught up" : "other";
    }

    /// <summary>
    /// Notes each catch-up's mark, and creates a catch-up up to <see cref="End"/> holding the events at
    /// <see cref="EventPositions"/>.
    /// </summary>
    private sealed class TestCatchUpReader(List<string> calls, long? end) :
        CatchUpReader<string, LogPosition, long>(static _ => false, SubscriptionOptions.Default, "sub-1", logger: null)
    {
        public long? End { get; set; } = end;

        public IReadOnlyList<long> EventPositions { get; set; } = [];

        protected override ValueTask<CatchUp<string, LogPosition>> ReadCoreAsync(
            SubscriptionOrigin<LogPosition> origin,
            long highWaterMark,
            CancellationToken cancellationToken)
        {
            calls.Add($"catch-up at {highWaterMark}");

            return ValueTask.FromResult<CatchUp<string, LogPosition>>(
                new TestCatchUp(origin, End, ResiliencePipeline, calls, EventPositions));
        }
    }

    /// <summary>
    /// Notifies in process, and notes when a listener starts and stops listening.
    /// </summary>
    private sealed class TestNotifier(List<string> calls) : IHeadNotifier
    {
        private readonly InProcessHeadNotifier _inner = new();

        public ValueTask NotifyAsync(LogPosition head, CancellationToken cancellationToken = default)
        {
            return _inner.NotifyAsync(head, cancellationToken);
        }

        public async ValueTask<IHeadListener> ListenAsync(CancellationToken cancellationToken = default)
        {
            calls.Add("listen");
            return new NotedListener(await _inner.ListenAsync(cancellationToken), calls);
        }

        public ValueTask DisposeAsync() => _inner.DisposeAsync();

        private sealed class NotedListener(IHeadListener inner, List<string> calls) : IHeadListener
        {
            public ValueTask<LogPosition> WaitAsync(CancellationToken cancellationToken = default)
            {
                return inner.WaitAsync(cancellationToken);
            }

            public ValueTask DisposeAsync()
            {
                calls.Add("stop listening");
                return inner.DisposeAsync();
            }
        }
    }
}
