using DomainBlocks.EventStore.Internal.Notifications;
using NUnit.Framework;
using Shouldly;

namespace DomainBlocks.EventStore.Internal.Tests.Unit.Notifications;

public class SequenceSignalTests
{
    private static readonly TimeSpan NotCompletedWithin = TimeSpan.FromMilliseconds(50);

    private SequenceSignalSource<long> _source = null!;

    private SequenceSignal<long> Signal => _source.Signal;

    [SetUp]
    public void SetUp() => _source = new SequenceSignalSource<long>(-1);

    [Test]
    public void Current_New_IsInitialValue()
    {
        Signal.Current.ShouldBe(-1);
    }

    [TestCase(8, 8)]
    [TestCase(7, 7)]
    [TestCase(6, 7)]
    public void Advance_AfterSeven_KeepsHighestValue(long value, long expected)
    {
        _source.Advance(7);

        _source.Advance(value);

        Signal.Current.ShouldBe(expected);
    }

    [Test]
    public void Advance_OtherPrimitiveType_RaisesCurrent()
    {
        var source = new SequenceSignalSource<ulong>(0);

        source.Advance(3);

        source.Signal.Current.ShouldBe(3UL);
    }

    [Test]
    public void Constructor_NonPrimitiveType_Throws()
    {
        Should.Throw<NotSupportedException>(() => new SequenceSignalSource<decimal>(0));
    }

    [TestCase(-1, 0)]
    [TestCase(2, 3)]
    public async Task WaitAboveAsync_AlreadyAbove_ReturnsCurrent(long value, long current)
    {
        _source.Advance(current);

        (await Signal.WaitAboveAsync(value, CancellationToken.None)).ShouldBe(current);
    }

    [TestCase(-1)]
    [TestCase(3)]
    public async Task WaitAboveAsync_NotAbove_DoesNotComplete(long value)
    {
        _source.Advance(value);

        var wait = Signal.WaitAboveAsync(value, CancellationToken.None);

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
    public async Task WaitAboveAsync_SeveralAdvancesSinceSeen_ReturnsLatest()
    {
        _source.Advance(2);
        _source.Advance(9);

        (await Signal.WaitAboveAsync(1, CancellationToken.None)).ShouldBe(9);
    }

    [Test]
    public async Task WaitAboveAsync_ManyWaiters_AllReturnOnOneAdvance()
    {
        var waits = Enumerable.Range(0, 3).Select(_ => Signal.WaitAboveAsync(-1, CancellationToken.None)).ToArray();

        _source.Advance(1);

        (await Task.WhenAll(waits)).ShouldAllBe(value => value == 1);
    }

    [Test]
    public async Task WaitAboveAsync_Canceled_ThrowsOperationCanceled()
    {
        using var cancellationTokenSource = new CancellationTokenSource();
        var wait = Signal.WaitAboveAsync(-1, cancellationTokenSource.Token);

        await cancellationTokenSource.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(wait);
    }

    [Test]
    public async Task WaitAboveAsync_ClosedWhileWaiting_ThrowsObjectDisposed()
    {
        var wait = Signal.WaitAboveAsync(-1, CancellationToken.None);

        _source.Close();

        await Should.ThrowAsync<ObjectDisposedException>(wait);
    }

    [Test]
    public async Task WaitAboveAsync_AfterClose_ThrowsObjectDisposedEvenIfAbove()
    {
        _source.Advance(1);
        _source.Close();

        await Should.ThrowAsync<ObjectDisposedException>(() => Signal.WaitAboveAsync(-1, CancellationToken.None));
    }

    [Test]
    public void Advance_AfterClose_KeepsCurrent()
    {
        _source.Advance(1);
        _source.Close();

        _source.Advance(2);

        Signal.Current.ShouldBe(1);
    }

    [Test]
    public async Task WaitAboveAsync_ConcurrentAdvances_EveryWaiterReachesFinalValue()
    {
        const long finalValue = 10_000;

        var waiters = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            var seen = -1L;

            while (seen != finalValue)
            {
                var current = await Signal.WaitAboveAsync(seen, CancellationToken.None);
                current.ShouldBeGreaterThan(seen);
                seen = current;
            }
        })).ToArray();

        var advancers = Enumerable.Range(0, 4).Select(offset => Task.Run(() =>
        {
            for (long value = offset; value <= finalValue; value += 4)
                _source.Advance(value);
        }));

        await Task.WhenAll(advancers);
        await Task.WhenAll(waiters).WaitAsync(TimeSpan.FromSeconds(10));
        Signal.Current.ShouldBe(finalValue);
    }

    private static async Task ShouldNotCompleteAsync(Task task)
    {
        var completed = await Task.WhenAny(task, Task.Delay(NotCompletedWithin));

        completed.ShouldNotBe(task);
    }
}
