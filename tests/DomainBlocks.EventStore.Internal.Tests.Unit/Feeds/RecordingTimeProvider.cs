using System.Threading.Channels;
using Microsoft.Extensions.Time.Testing;

namespace DomainBlocks.EventStore.Internal.Tests.Unit.Feeds;

/// <summary>
/// A fake clock that records each timer it starts, so that a test can wait until the code under test starts a delay,
/// and then decide when the delay ends.
/// </summary>
internal sealed class RecordingTimeProvider : TimeProvider
{
    private readonly FakeTimeProvider _clock = new();
    private readonly Channel<TimeSpan> _timers = Channel.CreateUnbounded<TimeSpan>();

    public override TimeZoneInfo LocalTimeZone => _clock.LocalTimeZone;

    public override long TimestampFrequency => _clock.TimestampFrequency;

    public override DateTimeOffset GetUtcNow() => _clock.GetUtcNow();

    public override long GetTimestamp() => _clock.GetTimestamp();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = _clock.CreateTimer(callback, state, dueTime, period);
        _timers.Writer.TryWrite(dueTime);

        return timer;
    }

    public void Advance(TimeSpan delta) => _clock.Advance(delta);

    /// <summary>
    /// Waits for the next timer to start, and returns its due time.
    /// </summary>
    public ValueTask<TimeSpan> ReadTimerAsync(CancellationToken cancellationToken) =>
        _timers.Reader.ReadAsync(cancellationToken);
}