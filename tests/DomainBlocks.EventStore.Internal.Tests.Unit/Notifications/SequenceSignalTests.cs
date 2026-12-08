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

    [TestCase(7, 8, 8)]
    [TestCase(7, 7, 7)]
    [TestCase(7, 6, 7)]
    public void Advance_AfterInitialValue_KeepsHighestValue(long initialValue, long nextValue, long expectedValue)
    {
        _source.Advance(initialValue);

        _source.Advance(nextValue);

        Signal.Current.ShouldBe(expectedValue);
    }

    [Test]
    public void Advance_OtherPrimitiveType_RaisesCurrent()
    {
        using var source = new SequenceSignalSource<ulong>(0);

        source.Advance(3);

        source.Signal.Current.ShouldBe(3UL);
    }

    [Test]
    public void Constructor_NonPrimitiveType_Throws()
    {
        Should.Throw<NotSupportedException>(() => new SequenceSignalSource<decimal>(0));
    }

    [TestCase(0, 0)]
    [TestCase(2, 3)]
    public async Task WaitForAsync_AlreadyReached_ReturnsCurrent(long value, long current)
    {
        _source.Advance(current);

        (await Signal.WaitForAsync(value, CancellationToken.None)).ShouldBe(current);
    }

    [TestCase(0)]
    [TestCase(4)]
    public async Task WaitForAsync_NotReached_DoesNotComplete(long value)
    {
        _source.Advance(value - 1);

        var wait = Signal.WaitForAsync(value, CancellationToken.None);

        await ShouldNotCompleteAsync(wait);
    }

    [Test]
    public async Task WaitForAsync_AdvancedButNotReached_KeepsWaitingUntilReached()
    {
        var wait = Signal.WaitForAsync(6, CancellationToken.None);

        _source.Advance(5);
        await ShouldNotCompleteAsync(wait);
        _source.Advance(6);

        (await wait).ShouldBe(6);
    }

    [Test]
    public async Task WaitForAsync_ManyWaiters_AllReturnOnOneAdvance()
    {
        var waits = Enumerable
            .Range(0, 3)
            .Select(_ => Signal.WaitForAsync(0, CancellationToken.None))
            .ToArray();

        _source.Advance(1);

        (await Task.WhenAll(waits)).ShouldAllBe(value => value == 1);
    }

    [Test]
    public async Task WaitForAsync_Canceled_ThrowsOperationCanceled()
    {
        using var cancellationTokenSource = new CancellationTokenSource();
        var wait = Signal.WaitForAsync(0, cancellationTokenSource.Token);

        await cancellationTokenSource.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(wait);
    }

    [Test]
    public async Task WaitForAsync_DisposedWhileWaiting_ThrowsObjectDisposed()
    {
        var wait = Signal.WaitForAsync(0, CancellationToken.None);

        _source.Dispose();

        await Should.ThrowAsync<ObjectDisposedException>(wait);
    }

    [Test]
    public async Task WaitForAsync_AfterDispose_ThrowsObjectDisposedEvenIfReached()
    {
        _source.Advance(1);
        _source.Dispose();

        await Should.ThrowAsync<ObjectDisposedException>(() => Signal.WaitForAsync(0, CancellationToken.None));
    }

    [Test]
    public void Advance_AfterDispose_ThrowsObjectDisposed()
    {
        _source.Dispose();

        Should.Throw<ObjectDisposedException>(() => _source.Advance(1));
    }

    [Test]
    public void Dispose_AlreadyDisposed_DoesNothing()
    {
        _source.Dispose();

        Should.NotThrow(_source.Dispose);
    }

    [Test]
    public async Task WaitForAsync_ConcurrentAdvances_EveryWaiterReachesFinalValue()
    {
        const long finalValue = 10_000;

        var waiters = Enumerable
            .Range(0, 4)
            .Select(_ => Task.Run(async () =>
            {
                var seen = -1L;

                while (seen != finalValue)
                {
                    var current = await Signal.WaitForAsync(seen + 1, CancellationToken.None);
                    current.ShouldBeGreaterThan(seen);
                    seen = current;
                }
            }))
            .ToArray();

        var advancers = Enumerable
            .Range(0, 4)
            .Select(offset => Task.Run(() =>
            {
                for (long value = offset; value <= finalValue; value += 4)
                    _source.Advance(value);
            }));

        await Task.WhenAll(advancers);
        await Task.WhenAll(waiters).WaitAsync(TimeSpan.FromSeconds(10));
        Signal.Current.ShouldBe(finalValue);
    }

    private static async Task ShouldNotCompleteAsync(Task task) =>
        (await Task.WhenAny(task, Task.Delay(NotCompletedWithin))).ShouldNotBe(task);
}
