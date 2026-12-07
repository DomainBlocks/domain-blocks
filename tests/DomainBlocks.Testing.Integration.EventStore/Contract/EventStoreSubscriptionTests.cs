using DomainBlocks.EventStore;
using DomainBlocks.EventStore.TypeMapping;
using DomainBlocks.Testing.Events;
using NUnit.Framework;
using Shouldly;

namespace DomainBlocks.Testing.Integration.EventStore.Contract;

public abstract class EventStoreSubscriptionTests<TStreamPos, TLogPos>(
    IEventStoreTestHarness<TStreamPos, TLogPos> harness) :
    EventStoreTestBase<TStreamPos, TLogPos>(harness)
    where TStreamPos : notnull
    where TLogPos : notnull
{
    private IEventStore<object, string, TStreamPos, TLogPos> EventStore { get; set; } = null!;

    // The subscription tests read the whole log, so each starts from an empty one.
    protected override bool ResetLogBeforeEachTest => true;

    [SetUp]
    public void SetUp()
    {
        var eventTypeMap = new EventTypeMapBuilder().Add<TestEvent>().Build();
        EventStore = CreateEventStore(eventTypeMap);
    }

    [TearDown]
    public async Task TearDown()
    {
        if (EventStore is { } eventStore)
            await eventStore.DisposeAsync();
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToAll_FromStart_ReadsCatchUpThenLiveEvents(CancellationToken cancellationToken)
    {
        var streamId = NewStreamId();
        var catchUpEvents = CreateEvents("catch-up-1", "catch-up-2");
        await EventStore.AppendAsync(streamId, catchUpEvents, cancellationToken: cancellationToken);

        await using var enumerator = EventStore
            .SubscribeToAll(SubscriptionOrigin.Start)
            .GetAsyncEnumerator(cancellationToken);

        (await GetNextEventAsync(enumerator)).Payload.ShouldBe(catchUpEvents[0]);
        (await GetNextEventAsync(enumerator)).Payload.ShouldBe(catchUpEvents[1]);
        await ShouldBeCaughtUpAsync(enumerator);

        var liveEvent = new TestEvent { Value = "live" };
        await EventStore.AppendAsync(streamId, [liveEvent], cancellationToken: cancellationToken);

        (await GetNextEventAsync(enumerator)).Payload.ShouldBe(liveEvent);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToAll_WithDefaultOrigin_IgnoresExistingAndReadsLiveEvents(
        CancellationToken cancellationToken)
    {
        var streamId = NewStreamId();
        await EventStore.AppendAsync(streamId, CreateEvents("existing"), cancellationToken: cancellationToken);

        await using var enumerator = EventStore.SubscribeToAll().GetAsyncEnumerator(cancellationToken);

        await ShouldBeCaughtUpAsync(enumerator);

        var liveEvent = new TestEvent { Value = "live" };
        await EventStore.AppendAsync(streamId, [liveEvent], cancellationToken: cancellationToken);

        (await GetNextEventAsync(enumerator)).Payload.ShouldBe(liveEvent);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToAll_FromStartWhenStoreIsEmpty_EmitsCaughtUpThenReadsLiveEvent(
        CancellationToken cancellationToken)
    {
        await using var enumerator = EventStore
            .SubscribeToAll(SubscriptionOrigin.Start)
            .GetAsyncEnumerator(cancellationToken);

        await ShouldBeCaughtUpAsync(enumerator);

        var liveEvent = new TestEvent { Value = "first" };
        await EventStore.AppendAsync(NewStreamId(), [liveEvent], cancellationToken: cancellationToken);

        (await GetNextEventAsync(enumerator)).Payload.ShouldBe(liveEvent);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToAll_AfterPosition_ExcludesBoundaryAndReadsFollowingEvents(
        CancellationToken cancellationToken)
    {
        var streamId = NewStreamId();
        var events = CreateEvents("event-0", "event-1", "event-2");
        await EventStore.AppendAsync(streamId, events, cancellationToken: cancellationToken);

        var storedEvents = await EventStore.ReadAll().ToArrayAsync(cancellationToken);
        var boundary = storedEvents[0].Context.LogPosition;

        await using var enumerator = EventStore
            .SubscribeToAll(SubscriptionOrigin.After(boundary))
            .GetAsyncEnumerator(cancellationToken);

        (await GetNextEventAsync(enumerator)).Payload.ShouldBe(events[1]);
        (await GetNextEventAsync(enumerator)).Payload.ShouldBe(events[2]);
        await ShouldBeCaughtUpAsync(enumerator);

        var liveEvent = new TestEvent { Value = "live" };
        await EventStore.AppendAsync(streamId, [liveEvent], cancellationToken: cancellationToken);
        (await GetNextEventAsync(enumerator)).Payload.ShouldBe(liveEvent);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToAll_AfterFinalPosition_EmitsCaughtUpThenReadsLiveEvent(
        CancellationToken cancellationToken)
    {
        var streamId = NewStreamId();
        await EventStore.AppendAsync(streamId, CreateEvents("existing"), cancellationToken: cancellationToken);

        var finalPosition = (await EventStore.ReadAll().SingleAsync(cancellationToken)).Context.LogPosition;

        await using var enumerator = EventStore
            .SubscribeToAll(SubscriptionOrigin.After(finalPosition))
            .GetAsyncEnumerator(cancellationToken);

        await ShouldBeCaughtUpAsync(enumerator);

        var liveEvent = new TestEvent { Value = "live" };
        await EventStore.AppendAsync(streamId, [liveEvent], cancellationToken: cancellationToken);
        (await GetNextEventAsync(enumerator)).Payload.ShouldBe(liveEvent);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToAll_WithMultipleStreams_ObservesAllEvents(CancellationToken cancellationToken)
    {
        var stream1 = NewStreamId();
        var stream2 = NewStreamId();
        var events = CreateEvents("stream-1-event", "stream-2-event", "stream-1-event-2");

        await EventStore.AppendAsync(stream1, [events[0]], cancellationToken: cancellationToken);
        await EventStore.AppendAsync(stream2, [events[1]], cancellationToken: cancellationToken);
        await EventStore.AppendAsync(stream1, [events[2]], cancellationToken: cancellationToken);

        await using var enumerator = EventStore
            .SubscribeToAll(SubscriptionOrigin.Start)
            .GetAsyncEnumerator(cancellationToken);

        var observed = new[]
        {
            await GetNextEventAsync(enumerator),
            await GetNextEventAsync(enumerator),
            await GetNextEventAsync(enumerator)
        };

        observed.Select(x => x.Payload).ShouldBe(events);
        observed.Select(x => x.Context.StreamId).ShouldBe([stream1, stream2, stream1]);
        observed.Select(x => x.Context.LogPosition).Distinct().Count().ShouldBe(3);
        await ShouldBeCaughtUpAsync(enumerator);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToStream_FromStart_ObservesRequestedStreamOnly(CancellationToken cancellationToken)
    {
        var targetStream = NewStreamId();
        var otherStream = NewStreamId();
        var targetEvents = CreateEvents("target-1", "target-2");

        await EventStore.AppendAsync(targetStream, [targetEvents[0]], cancellationToken: cancellationToken);
        await EventStore.AppendAsync(otherStream, CreateEvents("other-1"), cancellationToken: cancellationToken);
        await EventStore.AppendAsync(targetStream, [targetEvents[1]], cancellationToken: cancellationToken);

        await using var enumerator = EventStore
            .SubscribeToStream(targetStream, SubscriptionOrigin.Start)
            .GetAsyncEnumerator(cancellationToken);

        (await GetNextEventAsync(enumerator)).Payload.ShouldBe(targetEvents[0]);
        (await GetNextEventAsync(enumerator)).Payload.ShouldBe(targetEvents[1]);
        await ShouldBeCaughtUpAsync(enumerator);

        await EventStore.AppendAsync(otherStream, CreateEvents("other-live"), cancellationToken: cancellationToken);
        var targetLiveEvent = new TestEvent { Value = "target-live" };
        await EventStore.AppendAsync(targetStream, [targetLiveEvent], cancellationToken: cancellationToken);

        (await GetNextEventAsync(enumerator)).Payload.ShouldBe(targetLiveEvent);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToStream_WithDefaultOrigin_IgnoresExistingAndReadsTargetLiveEvents(
        CancellationToken cancellationToken)
    {
        var targetStream = NewStreamId();
        var otherStream = NewStreamId();

        await EventStore.AppendAsync(
            targetStream,
            CreateEvents("existing-target"),
            cancellationToken: cancellationToken);

        await EventStore.AppendAsync(otherStream, CreateEvents("existing-other"), cancellationToken: cancellationToken);

        await using var enumerator = EventStore.SubscribeToStream(targetStream).GetAsyncEnumerator(cancellationToken);
        await ShouldBeCaughtUpAsync(enumerator);

        await EventStore.AppendAsync(otherStream, CreateEvents("other-live"), cancellationToken: cancellationToken);
        var targetLiveEvent = new TestEvent { Value = "target-live" };
        await EventStore.AppendAsync(targetStream, [targetLiveEvent], cancellationToken: cancellationToken);

        (await GetNextEventAsync(enumerator)).Payload.ShouldBe(targetLiveEvent);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToStream_AfterPosition_ExcludesBoundaryAndOtherStreams(
        CancellationToken cancellationToken)
    {
        var targetStream = NewStreamId();
        var otherStream = NewStreamId();
        var targetEvents = CreateEvents("target-0", "target-1", "target-2");

        await EventStore.AppendAsync(targetStream, targetEvents, cancellationToken: cancellationToken);

        await EventStore.AppendAsync(
            otherStream,
            CreateEvents("other-0", "other-1"),
            cancellationToken: cancellationToken);

        var storedTargetEvents = await EventStore.ReadStream(targetStream).ToArrayAsync(cancellationToken);
        var boundary = storedTargetEvents[0].Context.StreamPosition;

        await using var enumerator = EventStore
            .SubscribeToStream(targetStream, SubscriptionOrigin.After(boundary))
            .GetAsyncEnumerator(cancellationToken);

        var first = await GetNextEventAsync(enumerator);
        var second = await GetNextEventAsync(enumerator);
        first.Payload.ShouldBe(targetEvents[1]);
        first.Context.StreamId.ShouldBe(targetStream);
        second.Payload.ShouldBe(targetEvents[2]);
        second.Context.StreamId.ShouldBe(targetStream);
        await ShouldBeCaughtUpAsync(enumerator);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToAll_WithAppendedEvent_PreservesEventContextAndMetadata(
        CancellationToken cancellationToken)
    {
        var streamId = NewStreamId();
        var expected = new TestEvent { Value = "with-metadata" };

        var appendable = AppendableEvent.Create<object>(
            expected,
            [new KeyValuePair<string, string>("tenant", "test-tenant")]);

        await EventStore.AppendAsync(streamId, [appendable], cancellationToken: cancellationToken);
        var stored = await EventStore.ReadStream(streamId).SingleAsync(cancellationToken);

        await using var enumerator = EventStore
            .SubscribeToAll(SubscriptionOrigin.Start)
            .GetAsyncEnumerator(cancellationToken);

        var observed = await GetNextEventAsync(enumerator);
        observed.Payload.ShouldBe(expected);
        observed.Metadata["tenant"].ShouldBe("test-tenant");
        observed.Context.StreamId.ShouldBe(streamId);
        observed.Context.StreamPosition.ShouldBe(stored.Context.StreamPosition);
        observed.Context.LogPosition.ShouldBe(stored.Context.LogPosition);
        await ShouldBeCaughtUpAsync(enumerator);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToStream_WhenStreamDoesNotExist_EmitsCaughtUpThenObservesFirstEvent(
        CancellationToken cancellationToken)
    {
        var streamId = NewStreamId();

        await using var enumerator = EventStore
            .SubscribeToStream(streamId, SubscriptionOrigin.Start)
            .GetAsyncEnumerator(cancellationToken);

        await ShouldBeCaughtUpAsync(enumerator);

        var firstEvent = new TestEvent { Value = "first" };
        await EventStore.AppendAsync(streamId, [firstEvent], cancellationToken: cancellationToken);

        (await GetNextEventAsync(enumerator)).Payload.ShouldBe(firstEvent);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToAll_WithEventsAppendedDuringCatchUp_ObservesEachEvent(
        CancellationToken cancellationToken)
    {
        var streamId = NewStreamId();

        var catchUpEvents = Enumerable.Range(0, 100)
            .Select(x => new TestEvent { Value = $"catch-up-{x}" })
            .ToArray();

        await EventStore.AppendAsync(streamId, catchUpEvents, cancellationToken: cancellationToken);

        await using var enumerator = EventStore
            .SubscribeToAll(SubscriptionOrigin.Start)
            .GetAsyncEnumerator(cancellationToken);

        List<TestEvent> observed =
        [
            (await GetNextEventAsync(enumerator)).Payload.ShouldBeOfType<TestEvent>()
        ];

        var liveEvent = new TestEvent { Value = "appended-during-catch-up" };

        await EventStore.AppendAsync(streamId, [liveEvent], cancellationToken: cancellationToken);

        for (var i = 1; i < catchUpEvents.Length; i++)
            observed.Add((await GetNextEventAsync(enumerator)).Payload.ShouldBeOfType<TestEvent>());

        await ShouldBeCaughtUpAsync(enumerator);
        observed.Add((await GetNextEventAsync(enumerator)).Payload.ShouldBeOfType<TestEvent>());
        observed.ShouldBe(catchUpEvents.Append(liveEvent));
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToAll_WhenQueueOverflows_ReportsFellBehindAndRecovers(
        CancellationToken cancellationToken)
    {
        RequireCapability(StoreCapabilities.SubscriptionsFallBehind);

        await using var enumerator = EventStore
            .SubscribeToAll(
                SubscriptionOrigin.Start,
                new SubscriptionOptions { QueueCapacity = 1 })
            .GetAsyncEnumerator(cancellationToken);

        await ShouldBeCaughtUpAsync(enumerator);

        var expected = Enumerable.Range(0, 100)
            .Select(x => new TestEvent { Value = $"base-overflow-{x}" })
            .ToArray();

        await EventStore.AppendAsync(NewStreamId(), expected, cancellationToken: cancellationToken);

        var observed = await ReadUntilRecoveredAsync(enumerator);
        observed.Events.ShouldBe(expected);
        observed.FellBehindCount.ShouldBeGreaterThan(0);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToStream_FromEndWhenOtherStreamsFillQueueFirst_ObservesEventsAppendedSince(
        CancellationToken cancellationToken)
    {
        var targetStream = NewStreamId();
        var otherStream = NewStreamId();

        await using var enumerator = EventStore
            .SubscribeToStream(targetStream, options: new SubscriptionOptions { QueueCapacity = 1 })
            .GetAsyncEnumerator(cancellationToken);

        // A second subscription shows when the live feed has delivered all the appended events.
        await using var witness = EventStore
            .SubscribeToAll(SubscriptionOrigin.Start)
            .GetAsyncEnumerator(cancellationToken);

        await ShouldBeCaughtUpAsync(enumerator);
        await ShouldBeCaughtUpAsync(witness);

        // The subscription is not being read while more events are appended to another stream than its queue holds,
        // followed by one to its own. A store that queues every event for a stream subscription overflows the queue
        // before the subscription has observed an event of its own, and has to recover from where it started rather
        // than from a later end. A store that only queues the events of the stream delivers the target event live.
        var otherEvents = CreateEvents("other-1", "other-2");
        await EventStore.AppendAsync(otherStream, otherEvents, cancellationToken: cancellationToken);

        var targetEvent = new TestEvent { Value = "target" };
        await EventStore.AppendAsync(targetStream, [targetEvent], cancellationToken: cancellationToken);

        // Wait until the witness has seen every appended event before reading the subscription under test. The feed
        // delivers each event to all subscribers, so by then the subscription has been given them all.
        var appendedCount = otherEvents.Length + 1;

        for (var i = 0; i < appendedCount; i++)
            await GetNextEventAsync(witness);

        // The target event is the next event, whether or not the subscription fell behind on the way to it.
        do
        {
            (await enumerator.MoveNextAsync()).ShouldBeTrue();
        } while (enumerator.Current.Event is null);

        enumerator.Current.Event.Value.Payload.ShouldBe(targetEvent);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToAll_CancellationBeforeEnumeration_CancelsPromptly(CancellationToken cancellationToken)
    {
        using var subscriptionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await subscriptionCancellation.CancelAsync();

        await using var enumerator = EventStore
            .SubscribeToAll(SubscriptionOrigin.Start)
            .GetAsyncEnumerator(subscriptionCancellation.Token);

        await enumerator.MoveNextAsync().AsTask().ShouldThrowAsync<OperationCanceledException>();
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToAll_CancellationWhileWaitingForLiveEvent_CancelsPromptly(
        CancellationToken cancellationToken)
    {
        using var subscriptionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        await using var enumerator = EventStore
            .SubscribeToAll(SubscriptionOrigin.Start)
            .GetAsyncEnumerator(subscriptionCancellation.Token);

        await ShouldBeCaughtUpAsync(enumerator);
        await subscriptionCancellation.CancelAsync();

        await enumerator.MoveNextAsync().AsTask().ShouldThrowAsync<OperationCanceledException>();
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToAll_StoreDisposedWhileWaitingForLiveEvent_ThrowsObjectDisposed(
        CancellationToken cancellationToken)
    {
        await using var enumerator = EventStore.SubscribeToAll().GetAsyncEnumerator(cancellationToken);
        await ShouldBeCaughtUpAsync(enumerator);
        var moveNext = enumerator.MoveNextAsync().AsTask();

        await EventStore.DisposeAsync();

        await moveNext.ShouldThrowAsync<ObjectDisposedException>();
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToAll_TwoSubscribers_ObserveTheSameLiveEvents(CancellationToken cancellationToken)
    {
        await using var first = EventStore
            .SubscribeToAll(SubscriptionOrigin.Start)
            .GetAsyncEnumerator(cancellationToken);

        await using var second = EventStore
            .SubscribeToAll(SubscriptionOrigin.Start)
            .GetAsyncEnumerator(cancellationToken);

        await ShouldBeCaughtUpAsync(first);
        await ShouldBeCaughtUpAsync(second);

        var liveEvent = new TestEvent { Value = "live" };
        await EventStore.AppendAsync(NewStreamId(), [liveEvent], cancellationToken: cancellationToken);

        (await GetNextEventAsync(first)).Payload.ShouldBe(liveEvent);
        (await GetNextEventAsync(second)).Payload.ShouldBe(liveEvent);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToAll_TwoSubscribers_UnsubscribeIndependently(CancellationToken cancellationToken)
    {
        var first = EventStore
            .SubscribeToAll(SubscriptionOrigin.Start)
            .GetAsyncEnumerator(cancellationToken);

        await using var second = EventStore
            .SubscribeToAll(SubscriptionOrigin.Start)
            .GetAsyncEnumerator(cancellationToken);

        await ShouldBeCaughtUpAsync(first);
        await ShouldBeCaughtUpAsync(second);

        var firstLive = new TestEvent { Value = "first-live" };
        await EventStore.AppendAsync(NewStreamId(), [firstLive], cancellationToken: cancellationToken);
        (await GetNextEventAsync(first)).Payload.ShouldBe(firstLive);
        (await GetNextEventAsync(second)).Payload.ShouldBe(firstLive);

        await first.DisposeAsync();

        var secondLive = new TestEvent { Value = "second-live" };
        await EventStore.AppendAsync(NewStreamId(), [secondLive], cancellationToken: cancellationToken);
        (await GetNextEventAsync(second)).Payload.ShouldBe(secondLive);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToStream_WhenAnotherStreamHasLiveEventThatCannotBeDecoded_IsNotAffected(
        CancellationToken cancellationToken)
    {
        await using var enumerator = EventStore.SubscribeToStream("target").GetAsyncEnumerator(cancellationToken);
        await ShouldBeCaughtUpAsync(enumerator);

        await AppendEventThatCannotBeDecodedAsync("other", cancellationToken);
        var targetEvent = new TestEvent { Value = "target" };
        await EventStore.AppendAsync("target", [targetEvent], cancellationToken: cancellationToken);

        (await GetNextEventAsync(enumerator)).Payload.ShouldBe(targetEvent);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToAll_WhenLiveEventCannotBeDecoded_FailsOnlySubscriptionsThatSelectIt(
        CancellationToken cancellationToken)
    {
        await using var all = EventStore.SubscribeToAll().GetAsyncEnumerator(cancellationToken);
        await using var otherAll = EventStore.SubscribeToAll().GetAsyncEnumerator(cancellationToken);
        await using var stream = EventStore.SubscribeToStream("target").GetAsyncEnumerator(cancellationToken);
        await ShouldBeCaughtUpAsync(all);
        await ShouldBeCaughtUpAsync(otherAll);
        await ShouldBeCaughtUpAsync(stream);

        var firstEvent = new TestEvent { Value = "first" };
        await EventStore.AppendAsync("target", [firstEvent], cancellationToken: cancellationToken);
        await AppendEventThatCannotBeDecodedAsync("other", cancellationToken);
        var lastEvent = new TestEvent { Value = "last" };
        await EventStore.AppendAsync("target", [lastEvent], cancellationToken: cancellationToken);

        // Each subscription to the whole log is given what came before the event, and then fails.
        (await GetNextEventAsync(all)).Payload.ShouldBe(firstEvent);
        await Should.ThrowAsync<EventNameNotMappedException>(async () => await all.MoveNextAsync());
        (await GetNextEventAsync(otherAll)).Payload.ShouldBe(firstEvent);
        await Should.ThrowAsync<EventNameNotMappedException>(async () => await otherAll.MoveNextAsync());

        (await GetNextEventAsync(stream)).Payload.ShouldBe(firstEvent);
        (await GetNextEventAsync(stream)).Payload.ShouldBe(lastEvent);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToAll_AfterPositionBeyondEnd_ObservesOnlyEventsAfterIt(
        CancellationToken cancellationToken)
    {
        var events = CreateEvents("event-0", "event-1", "event-2", "event-3");
        var origin = SubscriptionOrigin.After(CreateLogPosition(2));

        await using var enumerator = EventStore.SubscribeToAll(origin).GetAsyncEnumerator(cancellationToken);
        await ShouldBeCaughtUpAsync(enumerator);

        // The log is empty, so the events take positions 0 to 3. All of them arrive live.
        foreach (var e in events)
            await EventStore.AppendAsync("target", [e], cancellationToken: cancellationToken);

        (await GetNextEventAsync(enumerator)).Payload.ShouldBe(events[3]);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task SubscribeToStream_AfterPositionBeyondEnd_ObservesOnlyEventsAfterIt(
        CancellationToken cancellationToken)
    {
        var events = CreateEvents("event-0", "event-1", "event-2", "event-3");
        var origin = SubscriptionOrigin.After(CreateStreamPosition(2));

        // An event of another stream comes first, so that positions in the stream differ from those in the log.
        await EventStore.AppendAsync("other", CreateEvents("other"), cancellationToken: cancellationToken);

        await using var enumerator = EventStore
            .SubscribeToStream("target", origin)
            .GetAsyncEnumerator(cancellationToken);

        await ShouldBeCaughtUpAsync(enumerator);

        // The stream is empty, so the events take positions 0 to 3 in it. All of them arrive live.
        foreach (var e in events)
            await EventStore.AppendAsync("target", [e], cancellationToken: cancellationToken);

        (await GetNextEventAsync(enumerator)).Payload.ShouldBe(events[3]);
    }

    private static string NewStreamId() => $"test-{Guid.NewGuid():N}";

    private static TestEvent[] CreateEvents(params string[] values) =>
        [.. values.Select(value => new TestEvent { Value = value })];

    private static async Task<ReadEvent<object, string, TStreamPos, TLogPos>> GetNextEventAsync(
        IAsyncEnumerator<SubscriptionMessage<object, string, TStreamPos, TLogPos>> enumerator)
    {
        (await enumerator.MoveNextAsync()).ShouldBeTrue();

        return enumerator.Current.Event.ShouldNotBeNull();
    }

    private static async Task ShouldBeCaughtUpAsync(
        IAsyncEnumerator<SubscriptionMessage<object, string, TStreamPos, TLogPos>> enumerator)
    {
        (await enumerator.MoveNextAsync()).ShouldBeTrue();
        enumerator.Current.Kind.ShouldBe(SubscriptionMessageKind.CaughtUp);
    }

    private static async Task<RecoveredEvents> ReadUntilRecoveredAsync(
        IAsyncEnumerator<SubscriptionMessage<object, string, TStreamPos, TLogPos>> enumerator)
    {
        var events = new List<TestEvent>();
        var fellBehindCount = 0;
        var caughtUpCount = 0;

        while (fellBehindCount == 0 || caughtUpCount < fellBehindCount)
        {
            (await enumerator.MoveNextAsync()).ShouldBeTrue();

            switch (enumerator.Current)
            {
                case { Event: { } e }:
                    events.Add(e.Payload.ShouldBeOfType<TestEvent>());
                    break;
                case { IsCaughtUp: true }:
                    caughtUpCount++;
                    break;
                case { IsFellBehind: true }:
                    fellBehindCount++;
                    break;
            }
        }

        return new RecoveredEvents([.. events], fellBehindCount);
    }

    // A separate store that maps the event appends it, because the store under test does not map it.
    private async Task AppendEventThatCannotBeDecodedAsync(string streamId, CancellationToken cancellationToken)
    {
        var eventTypeMap = new EventTypeMapBuilder().Add<TestEvent>().Add<UnmappedEvent>().Build();
        await using var eventStore = CreateEventStore(eventTypeMap, loggerNameSuffix: "_unmapped");

        await eventStore.AppendAsync(
            streamId,
            [AppendableEvent.Create<object>(new UnmappedEvent())],
            cancellationToken: cancellationToken);
    }

    private sealed record UnmappedEvent;

    private sealed class RecoveredEvents(TestEvent[] events, int fellBehindCount)
    {
        public TestEvent[] Events { get; } = events;
        public int FellBehindCount { get; } = fellBehindCount;
    }
}