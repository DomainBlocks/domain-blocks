using Microsoft.Extensions.Logging;

namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Feeds a listener's notifications into a signal, and restarts the listener with backoff whenever it stops. Listener
/// failures go no further than the log, so they never reach a subscription.
/// </summary>
internal sealed class HeadListenerPump(
    IHeadListener listener,
    HeadSignal signal,
    ILogger logger,
    TimeProvider? timeProvider = null,
    TimeSpan? initialRestartDelay = null,
    TimeSpan? maxRestartDelay = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly TimeSpan _initialRestartDelay = initialRestartDelay ?? TimeSpan.FromSeconds(1);
    private readonly TimeSpan _maxRestartDelay = maxRestartDelay ?? TimeSpan.FromSeconds(30);
    private readonly string _listenerName = listener.GetType().Name;

    /// <summary>
    /// Runs the listener until canceled, then completes. Never faults.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        // Consecutive restarts without the listener getting as far as listening.
        var attempt = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            Exception? error = null;
            var isListening = false;

            try
            {
                await foreach (var head in listener.ListenAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (!isListening)
                    {
                        isListening = true;
                        attempt = 0;
                        logger.HeadListenerListening(_listenerName);
                    }

                    if (head is { } value)
                        signal.Advance(value);
                    else
                        signal.Wake();
                }
            }
            catch (Exception ex)
            {
                error = ex;
            }

            if (cancellationToken.IsCancellationRequested)
                return;

            attempt++;
            var delay = GetRestartDelay(attempt, _initialRestartDelay, _maxRestartDelay, Random.Shared.NextDouble());

            // The delay starts before the log line, so a test clock advanced once the line appears moves it.
            var restart = Task.Delay(delay, _timeProvider, cancellationToken);
            logger.HeadListenerRestarting(error, _listenerName, attempt, delay);

            await restart.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>
    /// Doubles the delay from <paramref name="initialDelay"/> per attempt up to <paramref name="maxDelay"/>, then
    /// scales it by between a half and one by <paramref name="jitter"/>, a number from 0 to 1.
    /// </summary>
    internal static TimeSpan GetRestartDelay(int attempt, TimeSpan initialDelay, TimeSpan maxDelay, double jitter)
    {
        var backoff = Math.Min(
            initialDelay.TotalMilliseconds * Math.Pow(2, attempt - 1),
            maxDelay.TotalMilliseconds);

        return TimeSpan.FromMilliseconds(backoff * (1 + jitter) / 2);
    }
}
