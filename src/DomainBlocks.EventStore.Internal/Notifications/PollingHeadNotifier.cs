using Microsoft.Extensions.Logging;

namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Notifies listeners when a poll finds that the head has advanced, and also on each notification made in this process.
/// It is the baseline for a store without a native notifier, and needs nothing from the writers in other processes.
/// </summary>
/// <remarks>
/// Polling starts when the first listener starts listening, and stops when the notifier is disposed. A failed poll is
/// logged and retried at the next interval: the notifier never gives up, as a subscriber's own reads decide when it
/// fails.
/// </remarks>
/// <param name="readHead">
/// Reads the position of the last event in the log, or <see langword="null"/> if the log has no events.
/// </param>
/// <param name="interval">The time between polls.</param>
/// <param name="logger">The logger for failed polls.</param>
/// <param name="timeProvider">The time provider, or <see langword="null"/> for the system's.</param>
internal sealed class PollingHeadNotifier(
    Func<CancellationToken, ValueTask<LogPosition?>> readHead,
    TimeSpan interval,
    ILogger? logger = null,
    TimeProvider? timeProvider = null) : IHeadNotifier
{
    private readonly TimeSpan _interval = interval > TimeSpan.Zero
        ? interval
        : throw new ArgumentOutOfRangeException(nameof(interval), interval, "The interval must be positive.");

    private readonly InProcessHeadNotifier _localNotifier = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Lock _lock = new();
    private Task? _pollTask;
    private bool _isDisposed;

    public ValueTask NotifyAsync(LogPosition head, CancellationToken cancellationToken = default)
    {
        return _localNotifier.NotifyAsync(head, cancellationToken);
    }

    public async ValueTask<IHeadListener> ListenAsync(CancellationToken cancellationToken = default)
    {
        var listener = await _localNotifier.ListenAsync(cancellationToken).ConfigureAwait(false);

        lock (_lock)
        {
            if (!_isDisposed)
                _pollTask ??= PollAsync(_disposeCts.Token);
        }

        return listener;
    }

    public async ValueTask DisposeAsync()
    {
        Task? pollTask;

        lock (_lock)
        {
            if (_isDisposed)
                return;

            _isDisposed = true;
            pollTask = _pollTask;
        }

        await _disposeCts.CancelAsync().ConfigureAwait(false);

        if (pollTask is not null)
            await pollTask.ConfigureAwait(false);

        _disposeCts.Dispose();
        await _localNotifier.DisposeAsync().ConfigureAwait(false);
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        // The first head found is notified too. A listener may have read before an append that this poll is the first
        // to see.
        LogPosition? lastHead = null;

        using var timer = new PeriodicTimer(_interval, timeProvider ?? TimeProvider.System);

        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                LogPosition? head;

                try
                {
                    head = await readHead(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    logger?.HeadPollFailed(ex);
                    continue;
                }

                if (head is not { } h || h.Value <= lastHead?.Value)
                    continue;

                lastHead = h;
                await _localNotifier.NotifyAsync(h, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }
}
