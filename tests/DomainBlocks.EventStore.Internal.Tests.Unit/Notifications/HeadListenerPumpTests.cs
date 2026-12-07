using System.Threading.Channels;
using DomainBlocks.EventStore.Internal.Notifications;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using NUnit.Framework;
using Shouldly;

namespace DomainBlocks.EventStore.Internal.Tests.Unit.Notifications;

public class HeadListenerPumpTests
{
    private ScriptedHeadListener _listener = null!;
    private HeadSignal _signal = null!;
    private FakeLogger _logger = null!;
    private CancellationTokenSource _cancellationTokenSource = null!;
    private Task _run = null!;

    [SetUp]
    public void SetUp()
    {
        _listener = new ScriptedHeadListener();
        _signal = new HeadSignal();
        _logger = new FakeLogger();
        _cancellationTokenSource = new CancellationTokenSource();
        _run = Task.CompletedTask;
    }

    [TearDown]
    public async Task TearDown()
    {
        await _cancellationTokenSource.CancelAsync();
        await _run.WaitAsync(TimeSpan.FromSeconds(5));
        _cancellationTokenSource.Dispose();
    }

    [TestCase(7L)]
    [TestCase(null)]
    public async Task RunAsync_ItemReceived_ChangesSignal(long? head)
    {
        var session = await StartAsync();

        await session.WriteAsync(head);

        (await _signal.WaitAsync(0, CancellationToken.None)).ShouldBe(new HeadSignalState(head, 1));
    }

    [Test]
    public async Task RunAsync_ListenerFails_RestartsAndLogsError()
    {
        var session = await StartAsync(restartDelay: TimeSpan.Zero);
        var error = new InvalidOperationException("transport failed");

        session.Complete(error);
        var restarted = await _listener.NextSessionAsync();
        await restarted.WriteAsync(3);

        (await _signal.WaitAsync(0, CancellationToken.None)).Head.ShouldBe(3);
        RestartRecords().ShouldHaveSingleItem().Exception.ShouldBe(error);
    }

    [Test]
    public async Task RunAsync_ListenerEndsRepeatedly_RestartsAndCountsAttemptsUntilListening()
    {
        var session = await StartAsync(restartDelay: TimeSpan.Zero);

        session.Complete();
        session = await _listener.NextSessionAsync();
        session.Complete();
        session = await _listener.NextSessionAsync();
        await session.WriteAsync(null);
        session.Complete();
        await _listener.NextSessionAsync();

        RestartRecords().Select(record => record.GetStructuredStateValue("Attempt")).ShouldBe(["1", "2", "1"]);
    }

    [Test]
    public async Task RunAsync_ListenerStops_WaitsForRestartDelay()
    {
        var timeProvider = new FakeTimeProvider();
        var session = await StartAsync(TimeSpan.FromSeconds(1), timeProvider);

        session.Complete();
        await WaitUntilAsync(() => RestartRecords().Length == 1);
        timeProvider.Advance(TimeSpan.FromMilliseconds(499));
        await Task.Delay(50);
        _listener.SessionCount.ShouldBe(1);

        timeProvider.Advance(TimeSpan.FromMilliseconds(501));
        await _listener.NextSessionAsync();
    }

    [Test]
    public async Task RunAsync_CanceledWhileListening_Completes()
    {
        await StartAsync();

        await _cancellationTokenSource.CancelAsync();

        await _run.WaitAsync(TimeSpan.FromSeconds(5));
        RestartRecords().ShouldBeEmpty();
    }

    [Test]
    public async Task RunAsync_CanceledWhileWaitingToRestart_Completes()
    {
        var session = await StartAsync(TimeSpan.FromSeconds(1), new FakeTimeProvider());
        session.Complete();
        await WaitUntilAsync(() => RestartRecords().Length == 1);

        await _cancellationTokenSource.CancelAsync();

        await _run.WaitAsync(TimeSpan.FromSeconds(5));
        _listener.SessionCount.ShouldBe(1);
    }

    [TestCase(1, 0.0, 500)]
    [TestCase(2, 0.0, 1_000)]
    [TestCase(3, 0.5, 3_000)]
    [TestCase(10, 0.0, 15_000)]
    [TestCase(10, 1.0, 30_000)]
    public void GetRestartDelay_Attempt_DoublesWithJitterUpToMax(int attempt, double jitter, int expectedMilliseconds)
    {
        var delay = HeadListenerPump.GetRestartDelay(
            attempt, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), jitter);

        delay.ShouldBe(TimeSpan.FromMilliseconds(expectedMilliseconds));
    }

    private Task<ChannelWriter<long?>> StartAsync(TimeSpan? restartDelay = null, TimeProvider? timeProvider = null)
    {
        var pump = new HeadListenerPump(_listener, _signal, _logger, timeProvider, restartDelay, restartDelay);
        _run = pump.RunAsync(_cancellationTokenSource.Token);
        return _listener.NextSessionAsync();
    }

    private FakeLogRecord[] RestartRecords() =>
        _logger.Collector.GetSnapshot().Where(record => record.Id.Name == "HeadListenerRestarting").ToArray();

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var timeout = Task.Delay(TimeSpan.FromSeconds(5));

        while (!condition())
        {
            timeout.IsCompleted.ShouldBeFalse();
            await Task.Delay(1);
        }
    }
}
