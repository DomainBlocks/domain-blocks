namespace DomainBlocks.EventStore.Internal.Notifications;

/// <summary>
/// What a <see cref="HeadSignal"/> has seen: the highest head notified, or <see langword="null"/> if none has been, and
/// a version that moves on every change, including a wake that carries no head.
/// </summary>
internal readonly record struct HeadSignalState(long? Head, long Version);
