using System.Runtime.CompilerServices;
using System.Threading.Channels;
using DomainBlocks.EventStore.Internal.Notifications;

namespace DomainBlocks.EventStore.Internal.Tests.Unit.Notifications;

/// <summary>
/// An append listener whose every listen is a session that the test scripts: it writes heads to the session, then
/// completes it to end the listen, or completes it with an error to fail it.
/// </summary>
internal sealed class ScriptedAppendListener : IAppendListener
{
    private readonly Channel<ChannelWriter<long?>> _sessions = Channel.CreateUnbounded<ChannelWriter<long?>>();

    public int SessionCount { get; private set; }

    public async Task<ChannelWriter<long?>> NextSessionAsync() =>
        await _sessions.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

    public async IAsyncEnumerable<long?> ListenAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var session = Channel.CreateUnbounded<long?>();
        SessionCount++;
        _sessions.Writer.TryWrite(session.Writer);

        await foreach (var head in session.Reader.ReadAllAsync(cancellationToken))
            yield return head;
    }
}
