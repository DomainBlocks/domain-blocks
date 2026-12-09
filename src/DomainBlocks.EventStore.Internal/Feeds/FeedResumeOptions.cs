namespace DomainBlocks.EventStore.Internal.Feeds;

internal sealed class FeedResumeOptions
{
    public static readonly FeedResumeOptions Default = new();

    /// <summary>
    /// Gets or sets how many times in a row the feed retries before it faults. A failed attempt to create a session
    /// counts, and so does a session that fails before it delivers an item or has stayed up for
    /// <see cref="StabilityPeriod"/>.
    /// </summary>
    public int MaxRetryAttempts { get; set; } = int.MaxValue;

    /// <summary>
    /// Gets or sets the delay before the first retry, which grows exponentially, with jitter, up to
    /// <see cref="MaxRetryDelay"/>.
    /// </summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Gets or sets the longest delay between retries.
    /// </summary>
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Gets or sets how long a session must stay up to count as working, unless it delivers an item first. After the
    /// failure that ends a working session, the feed reconnects after <see cref="RetryDelay"/>, and its count of
    /// retries and its backoff start again.
    /// </summary>
    public TimeSpan StabilityPeriod { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Gets or sets the clock that times the delays and the stability period.
    /// </summary>
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;
}