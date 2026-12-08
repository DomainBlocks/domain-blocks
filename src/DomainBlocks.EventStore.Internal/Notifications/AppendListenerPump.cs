using Microsoft.Extensions.Logging;

namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// Represents a pump that feeds a listener's heads into a store's head signal, and restarts the listener with backoff
/// whenever it stops. Listener failures go no further than the log, so they never reach a subscription.
/// </summary>
internal sealed class AppendListenerPump(
    IAppendListener listener,
    SequenceSignalSource<long> headSignalSource,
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
    /// Runs the listener until canceled or the head signal source is disposed, then completes. Never faults.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        // Consecutive restarts without the listener getting as far as listening.
        var attempt = 0;

        while (!cancellationToken.IsCancellationRequested && !headSignalSource.IsDisposed)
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
                        logger.AppendListenerListening(_listenerName);
                    }

                    if (head is { } value)
                        headSignalSource.Advance(value);
                }
            }
            catch (Exception ex)
            {
                error = ex;
            }

            // A disposed source also fails the advance, so this ends the pump rather than restarting the listener.
            if (cancellationToken.IsCancellationRequested || headSignalSource.IsDisposed)
                return;

            attempt++;
            var delay = GetRestartDelay(attempt, _initialRestartDelay, _maxRestartDelay, Random.Shared.NextDouble());

            // The delay starts before the log line, so a test clock advanced once the line appears moves it.
            var restart = Task.Delay(delay, _timeProvider, cancellationToken);
            logger.AppendListenerRestarting(error, _listenerName, attempt, delay);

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
