using DomainBlocks.Testing.Integration.EventStore;
using NUnit.Framework;
using Shouldly;

namespace DomainBlocks.EventStore.MongoDB.Tests.Integration;

public class MongoEventStoreInstancesTests
{
    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task AppendAsync_OtherInstanceRepeatAtSamePosition_Succeeds(CancellationToken ct)
    {
        await using var scenario = await TwoInstanceScenario.StartAsync(ct);
        var commitId = Guid.NewGuid();
        var noStream = ExpectedStreamState.DoesNotExist<StreamPosition>();

        // The repeat reads before the first append commits, so it claims the same stream position.
        var repeat = await scenario.StartSecondAppendHeldBeforeCommitAsync("stream-1", noStream, commitId, ct);
        await scenario.AppendAsync("stream-1", noStream, commitId, ct);
        scenario.ReleaseSecondAppend();

        await repeat;
        (await scenario.CountEventsAsync("stream-1", ct)).ShouldBe(1);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task AppendAsync_OtherInstanceRepeatHeldBeforeRead_WritesOnce(CancellationToken ct)
    {
        await using var scenario = await TwoInstanceScenario.StartAsync(ct);
        var commitId = Guid.NewGuid();
        var any = ExpectedStreamState.Any<StreamPosition>();

        // The first append commits after the repeat starts but before it reads, so the repeat's stream head read
        // sees it, and so must its commit ID lookup.
        var repeat = await scenario.StartSecondAppendHeldBeforeReadAsync("stream-1", any, commitId, ct);
        await scenario.AppendAsync("stream-1", any, commitId, ct);
        scenario.ReleaseSecondAppend();

        await repeat;
        (await scenario.CountEventsAsync("stream-1", ct)).ShouldBe(1);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task AppendAsync_OtherInstanceRepeatHeldBeforeReadWithVersion_Succeeds(CancellationToken ct)
    {
        await using var scenario = await TwoInstanceScenario.StartAsync(ct);
        var commitId = Guid.NewGuid();
        var noStream = ExpectedStreamState.DoesNotExist<StreamPosition>();

        // The first append commits after the repeat starts but before it reads, so the repeat's stream head read
        // sees it, and so must its commit ID lookup.
        var repeat = await scenario.StartSecondAppendHeldBeforeReadAsync("stream-1", noStream, commitId, ct);
        await scenario.AppendAsync("stream-1", noStream, commitId, ct);
        scenario.ReleaseSecondAppend();

        await repeat;
        (await scenario.CountEventsAsync("stream-1", ct)).ShouldBe(1);
    }

    [Test]
    [CancelAfter(TestTimeouts.DefaultMillis)]
    public async Task AppendAsync_OtherInstanceConflictAtSamePosition_ThrowsConflict(CancellationToken ct)
    {
        await using var scenario = await TwoInstanceScenario.StartAsync(ct);
        var noStream = ExpectedStreamState.DoesNotExist<StreamPosition>();

        // The second append reads before the first commits, so it claims the same stream position.
        var second = await scenario.StartSecondAppendHeldBeforeCommitAsync("stream-1", noStream, Guid.NewGuid(), ct);
        await scenario.AppendAsync("stream-1", noStream, Guid.NewGuid(), ct);
        scenario.ReleaseSecondAppend();

        await second.ShouldThrowAsync<StreamAppendConflictException<StreamPosition>>();
        (await scenario.CountEventsAsync("stream-1", ct)).ShouldBe(1);
    }
}