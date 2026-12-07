using Microsoft.Extensions.Logging;

namespace DomainBlocks.EventStore.Internal.Notifications;

internal static partial class HeadListenerLogMessages
{
    [LoggerMessage(LogLevel.Debug, "[head listener: {Listener}] listening")]
    internal static partial void HeadListenerListening(this ILogger logger, string listener);

    [LoggerMessage(
        LogLevel.Warning,
        "[head listener: {Listener}, attempt: {Attempt}] stopped; restarting in {Delay}")]
    internal static partial void HeadListenerRestarting(
        this ILogger logger,
        Exception? exception,
        string listener,
        int attempt,
        TimeSpan delay);
}
