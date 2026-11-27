using MongoDB.Driver.Core.Configuration;
using MongoDB.Driver.Core.Events;

namespace DomainBlocks.EventStore.MongoDB.Tests.Integration;

/// <summary>
/// Holds the next command with a given name that a client starts, until it's released. It's armed once.
/// </summary>
internal sealed class CommandHold
{
    // Long enough for any test, short enough that a test that never releases the hold still ends.
    private static readonly TimeSpan MaxHold = TimeSpan.FromSeconds(30);

    private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ManualResetEventSlim _released = new();
    private string? _heldCommandName;

    public Task Held => _held.Task;

    public void Subscribe(ClusterBuilder builder) => builder.Subscribe<CommandStartedEvent>(OnCommandStarted);

    public void HoldNext(string commandName) => Volatile.Write(ref _heldCommandName, commandName);

    public void Release() => _released.Set();

    private void OnCommandStarted(CommandStartedEvent e)
    {
        var armed = Volatile.Read(ref _heldCommandName);

        if (armed != e.CommandName || Interlocked.CompareExchange(ref _heldCommandName, null, armed) != armed)
            return;

        _held.SetResult();

        // The driver raises the event before it sends the command, so blocking here holds the command back.
        _released.Wait(MaxHold);
    }
}