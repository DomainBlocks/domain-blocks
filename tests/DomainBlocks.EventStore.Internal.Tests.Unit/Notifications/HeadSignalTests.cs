using DomainBlocks.EventStore.Internal.Notifications;
using NUnit.Framework;
using Shouldly;

namespace DomainBlocks.EventStore.Internal.Tests.Unit.Notifications;

public class HeadSignalTests
{
    private static readonly TimeSpan NotCompletedWithin = TimeSpan.FromMilliseconds(50);

    [Test]
    public void Current_New_HasNoHeadAndVersionZero()
    {
        var signal = new HeadSignal();

        signal.Current.ShouldBe(new HeadSignalState(null, 0));
    }

    [Test]
    public void Advance_HigherHead_RecordsHeadAndMovesVersion()
    {
        var signal = new HeadSignal();

        signal.Advance(5);
        signal.Advance(7);

        signal.Current.ShouldBe(new HeadSignalState(7, 2));
    }

    [TestCase(7)]
    [TestCase(6)]
    public void Advance_HeadNotAboveCurrent_ChangesNothing(long head)
    {
        var signal = new HeadSignal();
        signal.Advance(7);

        signal.Advance(head);

        signal.Current.ShouldBe(new HeadSignalState(7, 1));
    }

    [Test]
    public void Wake_KeepsHeadAndMovesVersion()
    {
        var signal = new HeadSignal();
        signal.Advance(7);

        signal.Wake();

        signal.Current.ShouldBe(new HeadSignalState(7, 2));
    }

    [Test]
    public async Task WaitAsync_VersionAlreadyPastSeen_ReturnsCurrent()
    {
        var signal = new HeadSignal();
        signal.Advance(3);

        var state = await signal.WaitAsync(0, CancellationToken.None);

        state.ShouldBe(new HeadSignalState(3, 1));
    }

    [Test]
    public async Task WaitAsync_NoChangeSinceSeen_DoesNotComplete()
    {
        var signal = new HeadSignal();
        signal.Advance(3);

        var wait = signal.WaitAsync(1, CancellationToken.None);

        await ShouldNotCompleteAsync(wait);
    }

    [Test]
    public async Task WaitAsync_AdvancedWhileWaiting_ReturnsNewState()
    {
        var signal = new HeadSignal();
        var wait = signal.WaitAsync(0, CancellationToken.None);

        signal.Advance(4);

        (await wait).ShouldBe(new HeadSignalState(4, 1));
    }

    [Test]
    public async Task WaitAsync_WokenWhileWaiting_ReturnsNewVersion()
    {
        var signal = new HeadSignal();
        var wait = signal.WaitAsync(0, CancellationToken.None);

        signal.Wake();

        (await wait).ShouldBe(new HeadSignalState(null, 1));
    }

    [Test]
    public async Task WaitAsync_SeveralChangesSinceSeen_ReturnsLatestState()
    {
        var signal = new HeadSignal();
        signal.Advance(2);
        signal.Wake();
        signal.Advance(9);

        var state = await signal.WaitAsync(0, CancellationToken.None);

        state.ShouldBe(new HeadSignalState(9, 3));
    }

    [Test]
    public async Task WaitAsync_ManyWaiters_AllReturnOnOneChange()
    {
        var signal = new HeadSignal();
        var waits = Enumerable.Range(0, 3).Select(_ => signal.WaitAsync(0, CancellationToken.None)).ToArray();

        signal.Advance(1);

        var states = await Task.WhenAll(waits);
        states.ShouldAllBe(state => state == new HeadSignalState(1, 1));
    }

    [Test]
    public async Task WaitAsync_Cancelled_ThrowsOperationCanceled()
    {
        var signal = new HeadSignal();
        using var cancellationTokenSource = new CancellationTokenSource();
        var wait = signal.WaitAsync(0, cancellationTokenSource.Token);

        await cancellationTokenSource.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(wait);
    }

    [Test]
    public async Task WaitAsync_ClosedWhileWaiting_ThrowsObjectDisposed()
    {
        var signal = new HeadSignal();
        var wait = signal.WaitAsync(0, CancellationToken.None);

        signal.Close();

        await Should.ThrowAsync<ObjectDisposedException>(wait);
    }

    [Test]
    public async Task WaitAsync_AfterClose_ThrowsObjectDisposedEvenIfVersionIsPastSeen()
    {
        var signal = new HeadSignal();
        signal.Advance(1);
        signal.Close();

        await Should.ThrowAsync<ObjectDisposedException>(() => signal.WaitAsync(0, CancellationToken.None));
    }

    [Test]
    public void AdvanceAndWake_AfterClose_ChangeNothing()
    {
        var signal = new HeadSignal();
        signal.Advance(1);
        signal.Close();

        signal.Advance(2);
        signal.Wake();

        signal.Current.ShouldBe(new HeadSignalState(1, 1));
    }

    [Test]
    public void Close_Twice_DoesNotThrow()
    {
        var signal = new HeadSignal();
        signal.Close();

        Should.NotThrow(signal.Close);
    }

    private static async Task ShouldNotCompleteAsync(Task task)
    {
        var completed = await Task.WhenAny(task, Task.Delay(NotCompletedWithin));

        completed.ShouldNotBe(task);
    }
}
