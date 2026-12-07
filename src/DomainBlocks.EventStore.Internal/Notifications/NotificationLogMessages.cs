using Microsoft.Extensions.Logging;

namespace DomainBlocks.EventStore.Internal.Notifications;

internal static partial class NotificationLogMessages
{
    [LoggerMessage(LogLevel.Warning, "[notifier: polling] failed to read the head; retrying at the next poll")]
    internal static partial void HeadPollFailed(this ILogger logger, Exception exception);
}
