using DomainBlocks.EventStore.Internal.Notifications;
using NUnit.Framework;
using Shouldly;

namespace DomainBlocks.EventStore.Internal.Tests.Unit.Notifications;

public class AppendSignalTests
{
    private static readonly TimeSpan NotCompletedWithin = TimeSpan.FromMilliseconds(50);

    private AppendSignalSource _source = null!;

    private AppendSignal Signal => _source.Signal;

    [SetUp]
    public void SetUp() => _source = new AppendSignalSource();

    [Test]
    public void Head_New_IsNull()
    {
        Signal.Head.ShouldBeNull();
    }

    [Test]
    public void Advance_HigherHead_RaisesHead()
    {
        _source.Advance(5);
        _source.Advance(7);

        Signal.Head.ShouldBe(7);
    }

    [TestCase(7)]
    [TestCase(6)]
    public void Advance_HeadNotAboveCurrent_KeepsHead(long head)
    {
        _source.Advance(7);

        _source.Advance(head);

        Signal.Head.ShouldBe(7);
    }

    [Test]
    public void Advance_NegativeHead_Throws()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => _source.Advance(-1));
    }

    [TestCase(null, 0)]
    [TestCase(2L, 3)]
    public async Task WaitAboveAsync_HeadAlreadyAbove_ReturnsHead(long? position, long head)
    {
        _source.Advance(head);

        (await Signal.WaitAboveAsync(position, CancellationToken.None)).ShouldBe(head);
    }

    [TestCase(null)]
    [TestCase(3L)]
    public async Task WaitAboveAsync_HeadNotAbove_DoesNotComplete(long? position)
    {
        if (position is { } head)
            _source.Advance(head);

        var wait = Signal.WaitAboveAsync(position, CancellationToken.None);

        await ShouldNotCompleteAsync(wait);
    }

    [Test]
    public async Task WaitAboveAsync_AdvancedButNotAbove_KeepsWaitingUntilAbove()
    {
        var wait = Signal.WaitAboveAsync(5, CancellationToken.None);

        _source.Advance(5);
        await ShouldNotCompleteAsync(wait);
        _source.Advance(6);

        (await wait).ShouldBe(6);
    }

    [Test]
    public async Task WaitAboveAsync_SeveralAdvancesSinceRead_ReturnsLatestHead()
    {
        _source.Advance(2);
        _source.Advance(9);

        (await Signal.WaitAboveAsync(1, CancellationToken.None)).ShouldBe(9);
    }

    [Test]
    public async Task WaitAboveAsync_ManyWaiters_AllReturnOnOneAdvance()
    {
        var waits = Enumerable.Range(0, 3).Select(_ => Signal.WaitAboveAsync(null, CancellationToken.None)).ToArray();

        _source.Advance(1);

        (await Task.WhenAll(waits)).ShouldAllBe(head => head == 1);
    }

    [Test]
    public async Task WaitAboveAsync_Canceled_ThrowsOperationCanceled()
    {
        using var cancellationTokenSource = new CancellationTokenSource();
        var wait = Signal.WaitAboveAsync(null, cancellationTokenSource.Token);

        await cancellationTokenSource.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(wait);
    }

    [Test]
    public async Task WaitAboveAsync_ClosedWhileWaiting_ThrowsObjectDisposed()
    {
        var wait = Signal.WaitAboveAsync(null, CancellationToken.None);

        _source.Close();

        await Should.ThrowAsync<ObjectDisposedException>(wait);
    }

    [Test]
    public async Task WaitAboveAsync_AfterClose_ThrowsObjectDisposedEvenIfHeadIsAbove()
    {
        _source.Advance(1);
        _source.Close();

        await Should.ThrowAsync<ObjectDisposedException>(() => Signal.WaitAboveAsync(null, CancellationToken.None));
    }

    [Test]
    public void Advance_AfterClose_KeepsHead()
    {
        _source.Advance(1);
        _source.Close();

        _source.Advance(2);

        Signal.Head.ShouldBe(1);
    }

    [Test]
    public async Task WaitAboveAsync_ConcurrentAdvances_EveryWaiterReachesFinalHead()
    {
        const long finalHead = 10_000;

        var waiters = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            long? seen = null;

            while (seen != finalHead)
            {
                var head = await Signal.WaitAboveAsync(seen, CancellationToken.None);
                head.ShouldBeGreaterThan(seen ?? -1);
                seen = head;
            }
        })).ToArray();

        var advancers = Enumerable.Range(0, 4).Select(offset => Task.Run(() =>
        {
            for (var head = offset; head <= finalHead; head += 4)
                _source.Advance(head);
        }));

        await Task.WhenAll(advancers);
        await Task.WhenAll(waiters).WaitAsync(TimeSpan.FromSeconds(10));
        Signal.Head.ShouldBe(finalHead);
    }

    private static async Task ShouldNotCompleteAsync(Task task)
    {
        var completed = await Task.WhenAny(task, Task.Delay(NotCompletedWithin));

        completed.ShouldNotBe(task);
    }
}
