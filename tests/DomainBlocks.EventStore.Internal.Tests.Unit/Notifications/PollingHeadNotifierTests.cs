using System.Threading.Channels;
using DomainBlocks.EventStore.Internal.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using NUnit.Framework;
using Shouldly;

namespace DomainBlocks.EventStore.Internal.Tests.Unit.Notifications;

public class PollingHeadNotifierTests
{
    private const int TestTimeoutMillis = 5 * 1000;

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Poll_HeadFound_NotifiesListener(CancellationToken ct)
    {
        var log = new TestLog(new LogPosition(4));
        await using var notifier = log.CreateNotifier();
        await using var listener = await notifier.ListenAsync(ct);

        var wait = listener.WaitAsync(ct);
        await log.PollAsync(ct);

        (await wait).ShouldBe(new LogPosition(4));
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Poll_HeadUnchanged_DoesNotNotifyAgain(CancellationToken ct)
    {
        var log = new TestLog(new LogPosition(4));
        await using var notifier = log.CreateNotifier();
        await using var listener = await notifier.ListenAsync(ct);
        await log.PollAsync(ct);
        await listener.WaitAsync(ct);

        var wait = listener.WaitAsync(ct);
        await log.PollAsync(ct);

        // Polls run in turn, so the previous poll has finished notifying once the next one reads the head.
        await log.PollAsync(ct);
        wait.IsCompleted.ShouldBeFalse();
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Poll_HeadAdvanced_NotifiesNewHead(CancellationToken ct)
    {
        var log = new TestLog(new LogPosition(4));
        await using var notifier = log.CreateNotifier();
        await using var listener = await notifier.ListenAsync(ct);
        await log.PollAsync(ct);
        await listener.WaitAsync(ct);

        log.Head = new LogPosition(9);
        await log.PollAsync(ct);

        (await listener.WaitAsync(ct)).ShouldBe(new LogPosition(9));
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Poll_EmptyLog_DoesNotNotify(CancellationToken ct)
    {
        var log = new TestLog(head: null);
        await using var notifier = log.CreateNotifier();
        await using var listener = await notifier.ListenAsync(ct);

        var wait = listener.WaitAsync(ct);
        await log.PollAsync(ct);
        await log.PollAsync(ct);

        wait.IsCompleted.ShouldBeFalse();
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Poll_ReadFails_LogsAndPollsAgain(CancellationToken ct)
    {
        var logger = new FakeLogger();
        var log = new TestLog(new LogPosition(4)) { Error = new InvalidOperationException() };
        await using var notifier = log.CreateNotifier(logger);
        await using var listener = await notifier.ListenAsync(ct);

        var wait = listener.WaitAsync(ct);
        await log.PollAsync(ct);

        log.Error = null;
        await log.PollAsync(ct);

        (await wait).ShouldBe(new LogPosition(4));
        logger.Collector.GetSnapshot().ShouldContain(r => r.Level == LogLevel.Warning && r.Exception != null);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task Poll_NoListener_DoesNotReadHead(CancellationToken ct)
    {
        var log = new TestLog(new LogPosition(4));
        await using var notifier = log.CreateNotifier();

        log.TimeProvider.Advance(Interval * 3);
        await Task.Delay(50, ct);

        log.ReadCount.ShouldBe(0);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task NotifyAsync_WithoutPoll_NotifiesListener(CancellationToken ct)
    {
        var log = new TestLog(head: null);
        await using var notifier = log.CreateNotifier();
        await using var listener = await notifier.ListenAsync(ct);

        await notifier.NotifyAsync(new LogPosition(2), ct);

        (await listener.WaitAsync(ct)).ShouldBe(new LogPosition(2));
        log.ReadCount.ShouldBe(0);
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task DisposeAsync_WhilePolling_StopsPollsAndFailsWait(CancellationToken ct)
    {
        var log = new TestLog(new LogPosition(4));
        var notifier = log.CreateNotifier();
        var listener = await notifier.ListenAsync(ct);
        var wait = listener.WaitAsync(ct);

        await notifier.DisposeAsync();
        log.TimeProvider.Advance(Interval * 3);
        await Task.Delay(50, ct);

        log.ReadCount.ShouldBe(0);
        await Should.ThrowAsync<ObjectDisposedException>(wait.AsTask());
    }

    [Test]
    public void Constructor_NonPositiveInterval_ThrowsArgumentOutOfRangeException()
    {
        Should.Throw<ArgumentOutOfRangeException>(() =>
            new PollingHeadNotifier(_ => ValueTask.FromResult<LogPosition?>(null), TimeSpan.Zero));
    }

    private sealed class TestLog(LogPosition? head)
    {
        private readonly Channel<int> _reads = Channel.CreateUnbounded<int>();

        public FakeTimeProvider TimeProvider { get; } = new();

        public LogPosition? Head { get; set; } = head;

        public Exception? Error { get; set; }

        public int ReadCount { get; private set; }

        public PollingHeadNotifier CreateNotifier(ILogger? logger = null)
        {
            return new PollingHeadNotifier(ReadHeadAsync, Interval, logger, TimeProvider);
        }

        /// <summary>
        /// Advances time to the next poll, and waits until it reads the head.
        /// </summary>
        public async Task PollAsync(CancellationToken cancellationToken)
        {
            TimeProvider.Advance(Interval);
            await _reads.Reader.ReadAsync(cancellationToken);
        }

        private ValueTask<LogPosition?> ReadHeadAsync(CancellationToken cancellationToken)
        {
            // The result is taken before the test is signalled, so the test can change it for the next poll.
            var result = Error is { } error ? ValueTask.FromException<LogPosition?>(error) : ValueTask.FromResult(Head);

            ReadCount++;
            _reads.Writer.TryWrite(ReadCount);

            return result;
        }
    }
}
