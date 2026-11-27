using DomainBlocks.Testing.Events;
using DomainBlocks.Testing.Integration.MongoDB;
using MongoDB.Bson;
using MongoDB.Driver;

namespace DomainBlocks.EventStore.MongoDB.Tests.Integration;

/// <summary>
/// Runs two store instances against one isolated database, as two instances of an application would. The second
/// instance has a client of its own, whose commands can be held to order its append around the first instance's.
/// </summary>
internal sealed class TwoInstanceScenario : IAsyncDisposable
{
    private readonly MongoEventStoreOptions _options;
    private readonly IEventStore<object, string, StreamPosition, LogPosition> _firstStore;
    private readonly IEventStore<object, string, StreamPosition, LogPosition> _secondStore;
    private readonly MongoClient _secondClient;
    private readonly CommandHold _secondClientHold = new();

    private TwoInstanceScenario(MongoEventStoreOptions options)
    {
        var settings = MongoClientSettings.FromConnectionString(MongoTestEnvironment.ConnectionString);
        settings.ClusterConfigurator = _secondClientHold.Subscribe;

        _options = options;
        _secondClient = new MongoClient(settings);
        _firstStore = BuildStore(MongoTestEnvironment.MongoClient, options, "FirstInstance");
        _secondStore = BuildStore(_secondClient, options, "SecondInstance");
    }

    public static async Task<TwoInstanceScenario> StartAsync(CancellationToken ct)
    {
        var options = new MongoEventStoreOptions { DatabaseName = $"instances_{Guid.NewGuid():N}" };
        await MongoEventStoreAdmin.EnsureInitializedAsync(MongoTestEnvironment.MongoClient, options, ct);

        return new TwoInstanceScenario(options);
    }

    /// <summary>
    /// Appends one event through the first instance.
    /// </summary>
    public Task AppendAsync(
        string streamId,
        ExpectedStreamState<StreamPosition> expectedState,
        Guid commitId,
        CancellationToken ct)
    {
        return AppendAsync(_firstStore, streamId, expectedState, commitId, ct);
    }

    /// <summary>
    /// Starts appending one event through the second instance, and returns the append once its read is done and its
    /// commit is held until <see cref="ReleaseSecondAppend"/>.
    /// </summary>
    public async Task<Task> StartSecondAppendHeldBeforeCommitAsync(
        string streamId,
        ExpectedStreamState<StreamPosition> expectedState,
        Guid commitId,
        CancellationToken ct)
    {
        // The commit's transaction starts by claiming log positions from the sequence document.
        _secondClientHold.HoldNext("findAndModify");
        var append = AppendAsync(_secondStore, streamId, expectedState, commitId, ct);
        await _secondClientHold.Held.WaitAsync(ct);

        return append;
    }

    /// <summary>
    /// Starts appending one event through the second instance, and returns the append once its read is held until
    /// <see cref="ReleaseSecondAppend"/>.
    /// </summary>
    public async Task<Task> StartSecondAppendHeldBeforeReadAsync(
        string streamId,
        ExpectedStreamState<StreamPosition> expectedState,
        Guid commitId,
        CancellationToken ct)
    {
        // The stream head read and the commit ID lookup are one aggregate.
        _secondClientHold.HoldNext("aggregate");
        var append = AppendAsync(_secondStore, streamId, expectedState, commitId, ct);
        await _secondClientHold.Held.WaitAsync(ct);

        return append;
    }

    public void ReleaseSecondAppend() => _secondClientHold.Release();

    public Task<long> CountEventsAsync(string streamId, CancellationToken ct)
    {
        var filter = Builders<BsonDocument>.Filter.Eq(EventLogEntry.FieldNames.StreamId, streamId);

        return MongoTestEnvironment.MongoClient
            .GetDatabase(_options.DatabaseName)
            .GetCollection<BsonDocument>(_options.EventLogCollectionName)
            .CountDocumentsAsync(filter, cancellationToken: ct);
    }

    public async ValueTask DisposeAsync()
    {
        _secondClientHold.Release();
        await _secondStore.DisposeAsync();
        await _firstStore.DisposeAsync();
        _secondClient.Dispose();
        await MongoTestEnvironment.MongoClient.DropDatabaseAsync(_options.DatabaseName);
    }

    private static IEventStore<object, string, StreamPosition, LogPosition> BuildStore(
        IMongoClient client,
        MongoEventStoreOptions options,
        string loggerName)
    {
        return new MongoEventStoreBuilder<object>()
            .UseClient(client)
            .UseOptions(options)
            .ConfigureCodec(x => x.MapEvent<TestEvent>())
            .UseLogger(MongoTestEnvironment.LoggerFactory.CreateLogger(loggerName))
            .Build();
    }

    private static Task AppendAsync(
        IEventStore<object, string, StreamPosition, LogPosition> store,
        string streamId,
        ExpectedStreamState<StreamPosition> expectedState,
        Guid commitId,
        CancellationToken ct)
    {
        TestEvent[] events = [new() { Value = "e" }];
        return store.AppendAsync(streamId, events, expectedState, commitId, cancellationToken: ct);
    }
}