using DomainBlocks.EventStore.Internal.Feeds;
using Microsoft.Extensions.Logging.Testing;
using NUnit.Framework;
using Shouldly;
using static DomainBlocks.EventStore.Internal.Tests.Unit.Feeds.ScriptedSession;

namespace DomainBlocks.EventStore.Internal.Tests.Unit.Feeds;

public class EventLogFeedTests
{
    private const int TestTimeoutMillis = 5 * 1000;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan StabilityPeriod = TimeSpan.FromMinutes(2);

    private static readonly FeedResumeOptions FastRetryOptions = new()
    {
        RetryDelay = TimeSpan.FromMilliseconds(10),
        MaxRetryDelay = TimeSpan.FromMilliseconds(50)
    };

    private static readonly FeedResumePolicy FastResumePolicy = CreateResumePolicy(FastRetryOptions);

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Connect_WhenSessionYieldsRows_NotifiesAllObservers(CancellationToken ct)
    {
        await using var feed = CreateFeed(new ScriptedSession("s1", Row(1), Row(2), Row(3)));

        var observer1 = new RecordingObserver();
        var observer2 = new RecordingObserver();
        using var attachment1 = feed.Attach(observer1);
        using var attachment2 = feed.Attach(observer2);
        await feed.ConnectAsync(ct);

        (await observer1.ReadAsync(3, ct)).ShouldBe(["row:1", "row:2", "row:3"]);
        (await observer2.ReadAsync(3, ct)).ShouldBe(["row:1", "row:2", "row:3"]);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Connect_WhenDeliveringRow_RaisesHighWaterMarkBeforeNotifying(CancellationToken ct)
    {
        await using var feed = CreateFeed(new ScriptedSession("s1", Row(7)));

        var observer = new HighWaterMarkRecordingObserver();
        using var attachment = feed.Attach(observer);
        await feed.ConnectAsync(ct);

        // The observer holds the row until it knows the feed.
        observer.Feed = feed;
        observer.ReleaseOnNext();

        (await observer.HighWaterMarkOnNext.WaitAsync(ct)).ShouldBe(7);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task ConnectAsync_SessionStartsWithMark_PublishesMark(CancellationToken ct)
    {
        await using var feed = CreateFeed(new ScriptedSession("s1") { InitialMark = 3 });

        await feed.ConnectAsync(ct);

        feed.HighWaterMark.ShouldBe(3);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task ConnectAsync_SessionWithoutRows_PublishesSessionMark(CancellationToken ct)
    {
        // The session's -1 is below a long's default, so the feed must take the first session's mark as it is.
        await using var feed = CreateFeed(new ScriptedSession("s1"));

        await feed.ConnectAsync(ct);

        feed.HighWaterMark.ShouldBe(-1);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Connect_LaterSessionWithoutRows_KeepsHighWaterMark(CancellationToken ct)
    {
        await using var feed = CreateFeed(
            new ScriptedSession("s1", Row(5), Throw(new IOException("lost"))),
            new ScriptedSession("s2"));

        var observer = new RecordingObserver();
        using var attachment = feed.Attach(observer);
        await feed.ConnectAsync(ct);

        // The feed takes the second session's mark before it resets observers.
        (await observer.ReadAsync(2, ct)).ShouldBe(["row:5", "reset"]);
        feed.HighWaterMark.ShouldBe(5);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Connect_WhenSessionFailsTransiently_ReconnectsAndResetsBeforeNewRows(CancellationToken ct)
    {
        await using var feed = CreateFeed(
            new ScriptedSession("s1", Row(1), Row(2), Throw(new IOException("lost"))),
            new ScriptedSession("s2", Row(3), Row(4)));

        var observer = new RecordingObserver();
        using var attachment = feed.Attach(observer);
        await feed.ConnectAsync(ct);

        (await observer.ReadAsync(5, ct)).ShouldBe(["row:1", "row:2", "reset", "row:3", "row:4"]);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Connect_WhenSessionEndsNormally_ReconnectsAndResets(CancellationToken ct)
    {
        await using var feed = CreateFeed(
            new ScriptedSession("s1", Row(1), End()),
            new ScriptedSession("s2", Row(2)));

        var observer = new RecordingObserver();
        using var attachment = feed.Attach(observer);
        await feed.ConnectAsync(ct);

        (await observer.ReadAsync(3, ct)).ShouldBe(["row:1", "reset", "row:2"]);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Connect_WhenSessionResumes_ReconnectsWithoutReset(CancellationToken ct)
    {
        await using var feed = CreateFeed(
            new ScriptedSession("s1", Row(1), Row(2), Throw(new IOException("lost"))),
            new ScriptedSession("s2", Row(3)) { IsResumed = true });

        var observer = new RecordingObserver();
        using var attachment = feed.Attach(observer);
        await feed.ConnectAsync(ct);

        (await observer.ReadAsync(3, ct)).ShouldBe(["row:1", "row:2", "row:3"]);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task DisposeAsync_Connected_StopsSessionBeforeDisposeAsyncCoreContinues(CancellationToken ct)
    {
        var session = new ScriptedSession("s1");
        var sessionDisposeCount = -1;

        var feed = new DelegateFeed(
            _ => Task.FromResult<IFeedSession<long, long>>(session),
            FastResumePolicy,
            onDisposing: () => sessionDisposeCount = session.DisposeCount);

        await feed.ConnectAsync(ct);
        await feed.DisposeAsync();

        sessionDisposeCount.ShouldBe(1);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task DisposeAsync_CalledTwice_RunsDisposeAsyncCoreOnce(CancellationToken ct)
    {
        var feed = CreateFeed(new ScriptedSession("s1"));

        await feed.ConnectAsync(ct);
        await feed.DisposeAsync();
        await feed.DisposeAsync();

        feed.DisposeCount.ShouldBe(1);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task DisposeAsync_NeverConnected_CompletesAndNotifiesObservers(CancellationToken ct)
    {
        var feed = CreateFeed();

        var observer = new RecordingObserver();
        using var attachment = feed.Attach(observer);

        await feed.DisposeAsync();

        await feed.Completion.WaitAsync(ct);
        (await observer.Error.WaitAsync(ct)).ShouldBeOfType<ObjectDisposedException>();
    }

    [Test]
    public async Task ConnectAsync_AfterDispose_Throws()
    {
        var feed = CreateFeed();

        await feed.DisposeAsync();

        await feed.ConnectAsync().ShouldThrowAsync<ObjectDisposedException>();
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Connect_WhenSessionFailsNonTransiently_FaultsCompletionAndNotifiesObservers(CancellationToken ct)
    {
        var exception = new InvalidOperationException("misconfigured");
        await using var feed = CreateFeed(new ScriptedSession("s1", Row(1), Throw(exception)));

        var observer1 = new RecordingObserver();
        var observer2 = new RecordingObserver();
        using var attachment1 = feed.Attach(observer1);
        using var attachment2 = feed.Attach(observer2);
        await feed.ConnectAsync(ct);

        var thrown = await feed.Completion.WaitAsync(ct).ShouldThrowAsync<InvalidOperationException>();
        thrown.ShouldBeSameAs(exception);
        (await observer1.Error.WaitAsync(ct)).ShouldBeSameAs(exception);
        (await observer2.Error.WaitAsync(ct)).ShouldBeSameAs(exception);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Connect_SessionFailsNonTransiently_CompletesBeforeNotifying(CancellationToken ct)
    {
        await using var feed = CreateFeed(
            new ScriptedSession("s1", Row(1), Throw(new InvalidOperationException("misconfigured"))));

        var observer = new CompletionRecordingObserver();
        using var attachment = feed.Attach(observer);
        await feed.ConnectAsync(ct);

        // The observer holds the row until it knows the feed.
        observer.Feed = feed;
        observer.ReleaseOnNext();

        (await observer.IsCompletedOnError.WaitAsync(ct)).ShouldBeTrue();
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Connect_WhenSessionCreationFailsTransiently_RetriesThenConnects(CancellationToken ct)
    {
        var attempts = 0;

        await using var feed = new DelegateFeed(
            _ =>
            {
                attempts++;
                return attempts < 3
                    ? throw new IOException("not yet")
                    : Task.FromResult<IFeedSession<long, long>>(new ScriptedSession("s1", Row(1)));
            },
            FastResumePolicy);

        var observer = new RecordingObserver();
        using var attachment = feed.Attach(observer);
        await feed.ConnectAsync(ct);

        (await observer.ReadAsync(1, ct)).ShouldBe(["row:1"]);
        attempts.ShouldBe(3);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task ConnectAsync_FeedsSharePolicy_LogRetriesWithOwnFeedId(CancellationToken ct)
    {
        var logger = new FakeLogger();
        var resumePolicy = new FeedResumePolicy(static ex => ex is IOException, FastRetryOptions, logger);

        await ConnectAfterOneFailureAsync();
        await ConnectAfterOneFailureAsync();

        var startedFeedIds = FeedIds(logger, "started");

        startedFeedIds.Distinct().Count().ShouldBe(2);
        FeedIds(logger, "failed to connect").ShouldBe(startedFeedIds);

        async Task ConnectAfterOneFailureAsync()
        {
            var attempts = 0;

            await using var feed = new DelegateFeed(
                _ => ++attempts < 2
                    ? throw new IOException("not yet")
                    : Task.FromResult<IFeedSession<long, long>>(new ScriptedSession("s1")),
                resumePolicy,
                logger);

            await feed.ConnectAsync(ct);
        }

        static string?[] FeedIds(FakeLogger logger, string message) =>
        [
            .. logger.Collector
                .GetSnapshot()
                .Where(x => x.Message.Contains(message))
                .Select(x => x.GetStructuredStateValue("FeedId"))
        ];
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task ConnectAsync_TransientCancellationAtCreate_RetriesThenConnects(CancellationToken ct)
    {
        var attempts = 0;

        // A driver can report a timeout as a cancellation that the caller didn't ask for.
        await using var feed = new DelegateFeed(
            _ => ++attempts < 2
                ? throw new OperationCanceledException("Timed out.")
                : Task.FromResult<IFeedSession<long, long>>(new ScriptedSession("s1", Row(1))),
            new FeedResumePolicy(static ex => ex is OperationCanceledException, FastRetryOptions));

        var observer = new RecordingObserver();
        using var attachment = feed.Attach(observer);
        await feed.ConnectAsync(ct);

        (await observer.ReadAsync(1, ct)).ShouldBe(["row:1"]);
        attempts.ShouldBe(2);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Connect_NoRetries_FaultsOnFirstFailure(CancellationToken ct)
    {
        var attempts = 0;
        var exception = new IOException("down");

        await using var feed = new DelegateFeed(
            _ =>
            {
                attempts++;
                throw exception;
            },
            CreateResumePolicy(new FeedResumeOptions { MaxRetryAttempts = 0 }));

        var observer = new RecordingObserver();
        using var attachment = feed.Attach(observer);

        await feed.ConnectAsync(ct).ShouldThrowAsync<IOException>();
        (await observer.Error.WaitAsync(ct)).ShouldBeSameAs(exception);
        attempts.ShouldBe(1);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Connect_WhenRetriesAreExhausted_Faults(CancellationToken ct)
    {
        var exception = new IOException("still down");

        await using var feed = new DelegateFeed(
            _ => throw exception,
            CreateResumePolicy(new FeedResumeOptions
            {
                MaxRetryAttempts = 2,
                RetryDelay = TimeSpan.FromMilliseconds(1),
                MaxRetryDelay = TimeSpan.FromMilliseconds(1)
            }));

        var observer = new RecordingObserver();
        using var attachment = feed.Attach(observer);

        await feed.ConnectAsync(ct).ShouldThrowAsync<IOException>();
        (await observer.Error.WaitAsync(ct)).ShouldBeSameAs(exception);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Attach_AfterNonTransientFailure_Throws(CancellationToken ct)
    {
        var exception = new InvalidOperationException("misconfigured");
        await using var feed = CreateFeed(new ScriptedSession("s1", Throw(exception)));

        await feed.ConnectAsync(ct);
        await feed.Completion.WaitAsync(ct).ShouldThrowAsync<InvalidOperationException>();

        var attachException = Should.Throw<InvalidOperationException>(() => feed.Attach(new RecordingObserver()));
        attachException.InnerException.ShouldBeSameAs(exception);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task ConnectAsync_CompletesOnlyAfterSessionIsEstablished(CancellationToken ct)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var feed = new DelegateFeed(
            async _ =>
            {
                await release.Task;
                return new ScriptedSession("s1", Row(1));
            },
            FastResumePolicy);

        var connectTask = feed.ConnectAsync(ct);

        await Task.Delay(100, ct);
        connectTask.IsCompleted.ShouldBeFalse();

        release.SetResult();

        await connectTask;
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task ConnectAsync_WhenCancelledDuringRetryBackoff_StopsTheFeed(CancellationToken ct)
    {
        await using var feed = new DelegateFeed(
            _ => throw new IOException("down"),
            CreateResumePolicy(new FeedResumeOptions
            {
                RetryDelay = TimeSpan.FromMinutes(1),
                MaxRetryDelay = TimeSpan.FromMinutes(1)
            }));

        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connectCts.CancelAfter(100);

        await feed.ConnectAsync(connectCts.Token).ShouldThrowAsync<OperationCanceledException>();

        // Stopping is the feed's own doing, and what it holds across sessions waits for its owner to dispose it.
        feed.DisposeCount.ShouldBe(0);

        var exception = Should.Throw<InvalidOperationException>(() => feed.Attach(new RecordingObserver()));
        exception.Message.ShouldBe("Cannot attach to a completed feed.");
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Attach_AfterConnectionIsDisposed_Throws(CancellationToken ct)
    {
        var session = new ScriptedSession("s1");
        var feed = CreateFeed(session);

        await feed.ConnectAsync(ct);
        await feed.DisposeAsync();

        session.DisposeCount.ShouldBe(1);

        var exception = Should.Throw<InvalidOperationException>(() => feed.Attach(new RecordingObserver()));
        exception.Message.ShouldBe("Cannot attach to a completed feed.");
    }

    [Test]
    public void Constructor_NonPrimitiveStructMark_Throws()
    {
        var exception = Should.Throw<TypeInitializationException>(() =>
            new UnusedFeed());

        exception.InnerException.ShouldBeOfType<NotSupportedException>();
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task ConnectAsync_CalledTwice_Throws(CancellationToken ct)
    {
        await using var feed = CreateFeed(new ScriptedSession("s1"));

        await feed.ConnectAsync(ct);

        await feed.ConnectAsync(ct).ShouldThrowAsync<InvalidOperationException>();
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Connect_SessionFailsAtOnce_DisposesSessionAndBacksOff(CancellationToken ct)
    {
        var clock = new RecordingTimeProvider();
        var first = new ScriptedSession("s1", Throw(new IOException("lost")));
        await using var feed = CreateFeed([first, new ScriptedSession("s2", Row(1)) { IsResumed = true }], clock);

        var observer = new RecordingObserver();
        using var attachment = feed.Attach(observer);
        await feed.ConnectAsync(ct);

        var reconnection = observer.ReadAsync(1, ct);
        (await ReadDelayAsync(reconnection, clock, ct)).ShouldNotBeNull();
        first.DisposeCount.ShouldBe(1);

        clock.Advance(RetryDelay);
        (await reconnection).ShouldBe(["row:1"]);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Connect_SessionFailsJustBeforeStabilityPeriod_CountsAsFailedAttempt(CancellationToken ct)
    {
        var clock = new RecordingTimeProvider();
        var error = new IOException("lost");
        var justUnder = StabilityPeriod - TimeSpan.FromTicks(1);

        await using var feed = CreateFeed(
            [new ScriptedSession("s1", Do(() => clock.Advance(justUnder)), Throw(error))],
            clock,
            maxRetryAttempts: 0);

        var observer = new RecordingObserver();
        using var attachment = feed.Attach(observer);
        await feed.ConnectAsync(ct);

        (await observer.Error.WaitAsync(ct)).ShouldBeSameAs(error);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Connect_SessionFailsAfterStabilityPeriod_ReconnectsAfterRetryDelay(CancellationToken ct)
    {
        var clock = new RecordingTimeProvider();

        await using var feed = CreateFeed(
            [
                new ScriptedSession("s1", Do(() => clock.Advance(StabilityPeriod)), Throw(new IOException("lost"))),
                new ScriptedSession("s2", Row(1)) { IsResumed = true }
            ],
            clock,
            maxRetryAttempts: 0);

        var observer = new RecordingObserver();
        using var attachment = feed.Attach(observer);
        await feed.ConnectAsync(ct);

        var reconnection = observer.ReadAsync(1, ct);
        (await ReadDelayAsync(reconnection, clock, ct)).ShouldBe(RetryDelay);

        clock.Advance(RetryDelay);
        (await reconnection).ShouldBe(["row:1"]);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Connect_SessionDeliversRowThenFails_ReconnectsAfterRetryDelay(CancellationToken ct)
    {
        var clock = new RecordingTimeProvider();

        await using var feed = CreateFeed(
            [
                new ScriptedSession("s1", Row(1), Throw(new IOException("lost"))),
                new ScriptedSession("s2", Row(2)) { IsResumed = true }
            ],
            clock,
            maxRetryAttempts: 0);

        var observer = new RecordingObserver();
        using var attachment = feed.Attach(observer);
        await feed.ConnectAsync(ct);

        (await observer.ReadAsync(1, ct)).ShouldBe(["row:1"]);

        var reconnection = observer.ReadAsync(1, ct);
        (await ReadDelayAsync(reconnection, clock, ct)).ShouldBe(RetryDelay);

        clock.Advance(RetryDelay);
        (await reconnection).ShouldBe(["row:2"]);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Connect_SessionEndsWithoutError_CountsAsFailedAttempt(CancellationToken ct)
    {
        var clock = new RecordingTimeProvider();
        await using var feed = CreateFeed([new ScriptedSession("s1", End())], clock, maxRetryAttempts: 0);

        var observer = new RecordingObserver();
        using var attachment = feed.Attach(observer);
        await feed.ConnectAsync(ct);

        (await observer.Error.WaitAsync(ct)).ShouldBeOfType<FeedSessionEndedException>();
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Connect_SessionsKeepFailing_FaultsAtMaxRetryAttempts(CancellationToken ct)
    {
        var clock = new RecordingTimeProvider();
        var lastError = new IOException("lost again");

        await using var feed = CreateFeed(
            [new ScriptedSession("s1", Throw(new IOException("lost"))), new ScriptedSession("s2", Throw(lastError))],
            clock,
            maxRetryAttempts: 1);

        var observer = new RecordingObserver();
        using var attachment = feed.Attach(observer);
        await feed.ConnectAsync(ct);

        await clock.ReadTimerAsync(ct);
        clock.Advance(RetryDelay);

        (await observer.Error.WaitAsync(ct)).ShouldBeSameAs(lastError);
    }

    // Returns the delay that the feed starts before it reconnects, or null if it reconnects at once. Nothing but the
    // test ends a delay, so the next session can connect first only if the feed reconnected at once.
    private static async Task<TimeSpan?> ReadDelayAsync(
        Task<string[]> reconnection,
        RecordingTimeProvider clock,
        CancellationToken ct)
    {
        var delay = clock.ReadTimerAsync(ct).AsTask();
        return await Task.WhenAny(delay, reconnection) == delay ? await delay : null;
    }

    private static DelegateFeed CreateFeed(params IFeedSession<long, long>[] sessions) =>
        CreateFeed(new Queue<IFeedSession<long, long>>(sessions), FastResumePolicy);

    // Delays and the stability period run on the given clock, so a test decides when they pass. With no retries, a
    // failure that counts as a failed attempt faults the feed, and one that ends a working session doesn't.
    private static DelegateFeed CreateFeed(
        IFeedSession<long, long>[] sessions,
        RecordingTimeProvider clock,
        int maxRetryAttempts = int.MaxValue)
    {
        var resumePolicy = CreateResumePolicy(new FeedResumeOptions
        {
            MaxRetryAttempts = maxRetryAttempts,
            RetryDelay = RetryDelay,
            MaxRetryDelay = RetryDelay,
            StabilityPeriod = StabilityPeriod,
            TimeProvider = clock
        });

        return CreateFeed(new Queue<IFeedSession<long, long>>(sessions), resumePolicy);
    }

    private static DelegateFeed CreateFeed(Queue<IFeedSession<long, long>> sessions, FeedResumePolicy resumePolicy)
    {
        return new DelegateFeed(
            _ => Task.FromResult(sessions.Count > 0
                ? sessions.Dequeue()
                : throw new InvalidOperationException("The test ran out of scripted sessions.")),
            resumePolicy);
    }

    private static FeedResumePolicy CreateResumePolicy(FeedResumeOptions options) =>
        new(static ex => ex is IOException, options);

    private sealed class CompletionRecordingObserver : IFeedObserver<long>
    {
        private readonly TaskCompletionSource _onNextReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource<bool> _isCompletedOnError =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IEventLogFeed<long, long>? Feed { get; set; }

        public Task<bool> IsCompletedOnError => _isCompletedOnError.Task;

        public void ReleaseOnNext() => _onNextReleased.TrySetResult();

        public ValueTask OnNextAsync(long position, CancellationToken cancellationToken) => new(_onNextReleased.Task);

        public ValueTask OnResetAsync(CancellationToken cancellationToken) => default;

        public ValueTask OnErrorAsync(Exception exception, CancellationToken cancellationToken)
        {
            _isCompletedOnError.TrySetResult(Feed.ShouldNotBeNull().Completion.IsCompleted);
            return default;
        }
    }

    private sealed class HighWaterMarkRecordingObserver : IFeedObserver<long>
    {
        private readonly TaskCompletionSource _onNextReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource<long> _highWaterMarkOnNext =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IEventLogFeed<long, long>? Feed { get; set; }

        public Task<long> HighWaterMarkOnNext => _highWaterMarkOnNext.Task;

        public void ReleaseOnNext() => _onNextReleased.TrySetResult();

        public async ValueTask OnNextAsync(long position, CancellationToken cancellationToken)
        {
            await _onNextReleased.Task;
            _highWaterMarkOnNext.TrySetResult(Feed!.HighWaterMark);
        }

        public ValueTask OnResetAsync(CancellationToken cancellationToken) => default;

        public ValueTask OnErrorAsync(Exception exception, CancellationToken cancellationToken) => default;
    }

    // The runtime may copy a struct with two fields as two writes, so a read could see half of one.
    private readonly record struct TwoPartMark(int High, int Low) : IComparable<TwoPartMark>
    {
        public int CompareTo(TwoPartMark other) => (High, Low).CompareTo((other.High, other.Low));
    }

    private sealed class UnusedFeed() : EventLogFeed<long, TwoPartMark>(FastResumePolicy)
    {
        protected override Task<IFeedSession<long, TwoPartMark>> CreateSessionAsync(
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}