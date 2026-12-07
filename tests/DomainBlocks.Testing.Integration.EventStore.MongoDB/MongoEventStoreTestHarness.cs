using DomainBlocks.EventStore;
using DomainBlocks.EventStore.ContractMapping;
using DomainBlocks.EventStore.MongoDB;
using DomainBlocks.EventStore.TypeMapping;
using DomainBlocks.Serialization.Abstractions;
using DomainBlocks.Serialization.Google.Protobuf;
using DomainBlocks.Serialization.MongoDB.Bson;
using DomainBlocks.Serialization.SystemTextJson;
using DomainBlocks.Testing.Integration.MongoDB;
using MongoDB.Bson;

namespace DomainBlocks.Testing.Integration.EventStore.MongoDB;

public sealed class MongoEventStoreTestHarness(Action<MongoEventStoreOptions>? configure = null) :
    IEventStoreTestHarness<StreamPosition, LogPosition>
{
    public MongoEventStoreOptions Options { get; private set; } = null!;

    public StoreCapabilities Capabilities =>
        StoreCapabilities.IdempotentAppends |
        StoreCapabilities.FilteredReads |
        StoreCapabilities.FilteredSubscriptions |
        (Options.LevelTriggeredPollInterval is null ? StoreCapabilities.SubscriptionsFallBehind : 0);

    public IReadOnlyList<EventFormat> SupportedFormats { get; } =
        [EventFormat.Bson, EventFormat.Json, EventFormat.Protobuf];

    public async Task InitializeAsync(string name)
    {
        var options = new MongoEventStoreOptions { DatabaseName = name };
        configure?.Invoke(options);

        await MongoEventStoreAdmin.EnsureInitializedAsync(MongoTestEnvironment.MongoClient, options);
        Options = options;
    }

    public async Task ResetAsync()
    {
        await MongoTestEnvironment.MongoClient.DropDatabaseAsync(Options.DatabaseName);
        await MongoEventStoreAdmin.EnsureInitializedAsync(MongoTestEnvironment.MongoClient, Options);
    }

    public Task DropAsync() => MongoTestEnvironment.MongoClient.DropDatabaseAsync(Options.DatabaseName);

    public MongoEventStoreBuilder<object> CreateBuilder(string loggerNameSuffix = "")
    {
        return new MongoEventStoreBuilder<object>()
            .UseClient(MongoTestEnvironment.MongoClient)
            .UseOptions(Options)
            .UseLogger(MongoTestEnvironment.LoggerFactory.CreateLogger($"MongoEventStore{loggerNameSuffix}"));
    }

    public IEventStore<object, string, StreamPosition, LogPosition> CreateEventStore(
        EventTypeMap eventTypeMap,
        EventFormat? eventFormat = null,
        IEnumerable<IEventContractMapper<object>>? contractMappers = null,
        string loggerNameSuffix = "")
    {
        var builder = CreateBuilder(loggerNameSuffix)
            .ConfigureCodec(x => x
                .UseEventTypeMap(eventTypeMap)
                .UseEventSerializer(EventSerializerFor(eventFormat ?? EventFormat.Json))
                .AddContractMappers([.. contractMappers ?? []]));

        return builder.Build();
    }

    public StreamPosition CreateStreamPosition(ulong value) => new(value);

    public LogPosition CreateLogPosition(ulong value) => new(value);

    public async Task<string?> DescribeAsync()
    {
        var serverVersion = await MongoTestEnvironment.GetServerVersionAsync();

        return
            $"MongoEventStore: database {Options.DatabaseName}, append batch size {Options.AppendMaxBatchSize}, " +
            $"append queue capacity {Options.AppendQueueCapacity}; server {serverVersion}";
    }

    private static IObjectSerializer<BsonValue> EventSerializerFor(EventFormat format) => format switch
    {
        EventFormat.Bson => new BsonDocumentObjectSerializer(),
        EventFormat.Protobuf => new ProtobufBytesObjectSerializer().AsBsonValueSerializer(),
        EventFormat.Json => new JsonUtf8BytesObjectSerializer().AsBsonValueSerializer(),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null)
    };
}