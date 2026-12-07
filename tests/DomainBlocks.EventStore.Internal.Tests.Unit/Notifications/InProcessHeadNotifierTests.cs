using DomainBlocks.EventStore.Internal.Notifications;
using NUnit.Framework;
using Shouldly;

namespace DomainBlocks.EventStore.Internal.Tests.Unit.Notifications;

public class InProcessHeadNotifierTests
{
    private const int TestTimeoutMillis = 5 * 1000;

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task NotifyAsync_WhileWaiting_CompletesWaitWithHead(CancellationToken ct)
    {
        await using var notifier = new InProcessHeadNotifier();
        await using var listener = await notifier.ListenAsync(ct);

        var wait = listener.WaitAsync(ct);
        await notifier.NotifyAsync(new LogPosition(3), ct);

        (await wait).ShouldBe(new LogPosition(3));
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task NotifyAsync_BeforeWait_CompletesNextWait(CancellationToken ct)
    {
        await using var notifier = new InProcessHeadNotifier();
        await using var listener = await notifier.ListenAsync(ct);

        await notifier.NotifyAsync(new LogPosition(3), ct);

        (await listener.WaitAsync(ct)).ShouldBe(new LogPosition(3));
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task NotifyAsync_SeveralBeforeWait_CoalescesToGreatestHead(CancellationToken ct)
    {
        await using var notifier = new InProcessHeadNotifier();
        await using var listener = await notifier.ListenAsync(ct);

        await notifier.NotifyAsync(new LogPosition(5), ct);
        await notifier.NotifyAsync(new LogPosition(3), ct);

        (await listener.WaitAsync(ct)).ShouldBe(new LogPosition(5));

        var nextWait = listener.WaitAsync(ct);
        nextWait.IsCompleted.ShouldBeFalse();
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task NotifyAsync_SeveralListeners_NotifiesEach(CancellationToken ct)
    {
        await using var notifier = new InProcessHeadNotifier();
        await using var listener1 = await notifier.ListenAsync(ct);
        await using var listener2 = await notifier.ListenAsync(ct);

        await notifier.NotifyAsync(new LogPosition(7), ct);

        (await listener1.WaitAsync(ct)).ShouldBe(new LogPosition(7));
        (await listener2.WaitAsync(ct)).ShouldBe(new LogPosition(7));
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task NotifyAsync_AfterDispose_ThrowsObjectDisposedException(CancellationToken ct)
    {
        var notifier = new InProcessHeadNotifier();
        await notifier.DisposeAsync();

        await Should.ThrowAsync<ObjectDisposedException>(notifier.NotifyAsync(new LogPosition(1), ct).AsTask());
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task ListenAsync_AfterDispose_ThrowsObjectDisposedException(CancellationToken ct)
    {
        var notifier = new InProcessHeadNotifier();
        await notifier.DisposeAsync();

        await Should.ThrowAsync<ObjectDisposedException>(notifier.ListenAsync(ct).AsTask());
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task WaitAsync_AnotherWaitOutstanding_ThrowsInvalidOperationException(CancellationToken ct)
    {
        await using var notifier = new InProcessHeadNotifier();
        await using var listener = await notifier.ListenAsync(ct);

        _ = listener.WaitAsync(ct);

        await Should.ThrowAsync<InvalidOperationException>(listener.WaitAsync(ct).AsTask());
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task WaitAsync_Canceled_NextWaitReceivesLaterNotification(CancellationToken ct)
    {
        await using var notifier = new InProcessHeadNotifier();
        await using var listener = await notifier.ListenAsync(ct);
        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var canceledWait = listener.WaitAsync(waitCts.Token);
        await waitCts.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(canceledWait.AsTask());

        await notifier.NotifyAsync(new LogPosition(2), ct);

        (await listener.WaitAsync(ct)).ShouldBe(new LogPosition(2));
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task WaitAsync_AfterListenerDisposed_ThrowsObjectDisposedException(CancellationToken ct)
    {
        await using var notifier = new InProcessHeadNotifier();
        var listener = await notifier.ListenAsync(ct);
        await listener.DisposeAsync();

        await notifier.NotifyAsync(new LogPosition(1), ct);

        await Should.ThrowAsync<ObjectDisposedException>(listener.WaitAsync(ct).AsTask());
    }

    [Test]
    [CancelAfter(TestTimeoutMillis)]
    public async Task DisposeAsync_WhileWaiting_FailsWaitWithObjectDisposedException(CancellationToken ct)
    {
        var notifier = new InProcessHeadNotifier();
        var listener = await notifier.ListenAsync(ct);
        var wait = listener.WaitAsync(ct);

        await notifier.DisposeAsync();

        await Should.ThrowAsync<ObjectDisposedException>(wait.AsTask());
    }
}
