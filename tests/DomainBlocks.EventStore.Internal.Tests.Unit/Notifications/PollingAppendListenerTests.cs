using DomainBlocks.EventStore.Internal.Notifications;
using Microsoft.Extensions.Time.Testing;
using NUnit.Framework;
using Shouldly;

namespace DomainBlocks.EventStore.Internal.Tests.Unit.Notifications;

public class PollingAppendListenerTests
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(5);

    private FakeTimeProvider _timeProvider = null!;
    private CancellationTokenSource _cancellationTokenSource = null!;
    private long? _head;
    private int _readCount;
    private Exception? _readError;

    [SetUp]
    public void SetUp()
    {
        _timeProvider = new FakeTimeProvider();
        _cancellationTokenSource = new CancellationTokenSource();
        _head = null;
        _readCount = 0;
        _readError = null;
    }

    [TearDown]
    public void TearDown() => _cancellationTokenSource.Dispose();

    [TestCase(5L)]
    [TestCase(null)]
    public async Task ListenAsync_Started_YieldsFirstReadHead(long? head)
    {
        _head = head;
        await using var listen = Listen();

        (await listen.MoveNextAsync().AsTask().WaitAsync(WaitTimeout)).ShouldBeTrue();

        listen.Current.ShouldBe(head);
    }

    [Test]
    public async Task ListenAsync_HeadChanged_YieldsNewHeadAfterInterval()
    {
        _head = 5;
        await using var listen = await StartAsync();
        _head = 8;

        var next = listen.MoveNextAsync().AsTask();
        _timeProvider.Advance(Interval);

        (await next.WaitAsync(WaitTimeout)).ShouldBeTrue();
        listen.Current.ShouldBe(8);
    }

    [Test]
    public async Task ListenAsync_HeadUnchanged_ReadsAgainButYieldsNothing()
    {
        _head = 5;
        await using var listen = await StartAsync();

        var next = listen.MoveNextAsync().AsTask();
        _timeProvider.Advance(Interval);
        await WaitUntilAsync(() => _readCount == 2);

        await Task.Delay(50);
        next.IsCompleted.ShouldBeFalse();
        await _cancellationTokenSource.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(next);
    }

    [Test]
    public async Task ListenAsync_BeforeInterval_DoesNotReadAgain()
    {
        _head = 5;
        await using var listen = await StartAsync();

        var next = listen.MoveNextAsync().AsTask();
        _timeProvider.Advance(Interval - TimeSpan.FromTicks(1));

        await Task.Delay(50);
        _readCount.ShouldBe(1);
        await _cancellationTokenSource.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(next);
    }

    [Test]
    public async Task ListenAsync_ReadFails_Throws()
    {
        await using var listen = await StartAsync();
        _readError = new TimeoutException();

        var next = listen.MoveNextAsync().AsTask();
        _timeProvider.Advance(Interval);

        await Should.ThrowAsync<TimeoutException>(next.WaitAsync(WaitTimeout));
    }

    private IAsyncEnumerator<long?> Listen()
    {
        var listener = new PollingAppendListener(ReadHeadAsync, Interval, _timeProvider);
        return listener.ListenAsync(_cancellationTokenSource.Token).GetAsyncEnumerator();
    }

    private async Task<IAsyncEnumerator<long?>> StartAsync()
    {
        var listen = Listen();
        (await listen.MoveNextAsync().AsTask().WaitAsync(WaitTimeout)).ShouldBeTrue();
        return listen;
    }

    private Task<long?> ReadHeadAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _readCount);
        return _readError is null ? Task.FromResult(_head) : Task.FromException<long?>(_readError);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var timeout = Task.Delay(WaitTimeout);

        while (!condition())
        {
            timeout.IsCompleted.ShouldBeFalse();
            await Task.Delay(1);
        }
    }
}
