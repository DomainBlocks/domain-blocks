using Microsoft.Extensions.Logging;

namespace DomainBlocks.EventStore.Internal.Notifications;

internal static partial class AppendListenerLogMessages
{
    [LoggerMessage(LogLevel.Debug, "[append listener: {Listener}] listening")]
    internal static partial void AppendListenerListening(this ILogger logger, string listener);

    [LoggerMessage(
        LogLevel.Warning,
        "[append listener: {Listener}, attempt: {Attempt}] stopped; restarting in {Delay}")]
    internal static partial void AppendListenerRestarting(
        this ILogger logger,
        Exception? exception,
        string listener,
        int attempt,
        TimeSpan delay);
}
