using System.Threading.Channels;
using DomainBlocks.EventStore.Internal.Notifications;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using NUnit.Framework;
using Shouldly;

namespace DomainBlocks.EventStore.Internal.Tests.Unit.Notifications;

public class AppendListenerPumpTests
{
    private ScriptedAppendListener _listener = null!;
    private SequenceSignalSource<long> _headSignalSource = null!;
    private FakeLogger _logger = null!;
    private CancellationTokenSource _cancellationTokenSource = null!;
    private Task _run = null!;

    [SetUp]
    public void SetUp()
    {
        _listener = new ScriptedAppendListener();
        _headSignalSource = new SequenceSignalSource<long>(-1);
        _logger = new FakeLogger();
        _cancellationTokenSource = new CancellationTokenSource();
        _run = Task.CompletedTask;
    }

    // Every test ends by canceling the pump, most of them while it is listening, and checking that it completes.
    [TearDown]
    public async Task TearDown()
    {
        await _cancellationTokenSource.CancelAsync();
        await _run.WaitAsync(TimeSpan.FromSeconds(5));
        _cancellationTokenSource.Dispose();
    }

    [Test]
    public async Task RunAsync_HeadReceived_AdvancesSignal()
    {
        var session = await StartAsync();

        await session.WriteAsync(7);

        (await _headSignalSource.Signal.WaitForAsync(0, CancellationToken.None)).ShouldBe(7);
    }

    [Test]
    public async Task RunAsync_EmptyLogReceived_LeavesSignalAtInitialValue()
    {
        var session = await StartAsync();

        await session.WriteAsync(null);
        await WaitUntilAsync(() => _logger.Collector.Count == 1);

        _headSignalSource.Current.ShouldBe(-1);
    }

    [Test]
    public async Task RunAsync_ListenerFails_RestartsAndLogsError()
    {
        var session = await StartAsync(restartDelay: TimeSpan.Zero);
        var error = new InvalidOperationException("transport failed");

        session.Complete(error);
        var restarted = await _listener.NextSessionAsync();
        await restarted.WriteAsync(3);

        (await _headSignalSource.Signal.WaitForAsync(0, CancellationToken.None)).ShouldBe(3);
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
    public async Task RunAsync_CanceledWhileWaitingToRestart_Completes()
    {
        var session = await StartAsync(TimeSpan.FromSeconds(1), new FakeTimeProvider());
        session.Complete();
        await WaitUntilAsync(() => RestartRecords().Length == 1);

        await _cancellationTokenSource.CancelAsync();

        await _run.WaitAsync(TimeSpan.FromSeconds(5));
        _listener.SessionCount.ShouldBe(1);
    }

    [Test]
    public async Task RunAsync_SourceDisposedWhileListening_CompletesWithoutRestarting()
    {
        var session = await StartAsync(restartDelay: TimeSpan.Zero);
        await session.WriteAsync(1);
        await _headSignalSource.Signal.WaitForAsync(1, CancellationToken.None);

        _headSignalSource.Dispose();
        await session.WriteAsync(2);

        await _run.WaitAsync(TimeSpan.FromSeconds(5));
        RestartRecords().ShouldBeEmpty();
        _listener.SessionCount.ShouldBe(1);
    }

    [Test]
    public async Task RunAsync_SourceDisposedWhileWaitingToRestart_CompletesWithoutRestarting()
    {
        var timeProvider = new FakeTimeProvider();
        var session = await StartAsync(TimeSpan.FromSeconds(1), timeProvider);
        session.Complete();
        await WaitUntilAsync(() => RestartRecords().Length == 1);

        _headSignalSource.Dispose();
        timeProvider.Advance(TimeSpan.FromSeconds(1));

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
        var delay = AppendListenerPump.GetRestartDelay(
            attempt, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), jitter);

        delay.ShouldBe(TimeSpan.FromMilliseconds(expectedMilliseconds));
    }

    private Task<ChannelWriter<long?>> StartAsync(TimeSpan? restartDelay = null, TimeProvider? timeProvider = null)
    {
        var pump = new AppendListenerPump(
            _listener, _headSignalSource, _logger, timeProvider, restartDelay, restartDelay);
        _run = pump.RunAsync(_cancellationTokenSource.Token);
        return _listener.NextSessionAsync();
    }

    private FakeLogRecord[] RestartRecords() =>
        _logger.Collector.GetSnapshot().Where(record => record.Id.Name == "AppendListenerRestarting").ToArray();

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
