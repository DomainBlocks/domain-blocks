using MongoDB.Bson;
using MongoDB.Driver;

namespace DomainBlocks.EventStore.MongoDB;

internal sealed class PreCommitQuery(IMongoCollection<BsonDocument> eventLog)
{
    // Sorting on the unique stream index's fields lets $first find each stream's head with one index lookup (a
    // DISTINCT_SCAN), where a $max would read every index entry of each stream.
    private static readonly BsonDocument StreamHeadsSortStage = new("$sort", new BsonDocument
    {
        { EventLogEntry.FieldNames.StreamId, -1 },
        { EventLogEntry.FieldNames.StreamPosition, -1 }
    });

    private static readonly BsonDocument StreamHeadsGroupStage = new("$group", new BsonDocument
    {
        { "_id", $"${EventLogEntry.FieldNames.StreamId}" },
        { "version", new BsonDocument("$first", $"${EventLogEntry.FieldNames.StreamPosition}") }
    });

    // Projecting only the commit ID keeps the lookup covered by the commit ID index, and tells its results apart from
    // the stream heads.
    private static readonly BsonDocument CommitIdProjectStage = new("$project", new BsonDocument
    {
        { "_id", 0 },
        { EventLogEntry.FieldNames.CommitId, 1 }
    });

    private readonly IMongoCollection<BsonDocument> _eventLog = eventLog
        .WithReadConcern(ReadConcern.Majority)
        .WithReadPreference(ReadPreference.Primary);

    // A snapshot read returns the data as it was at one point in time, which a majority read doesn't promise, even
    // within one command. So the commit ID lookup sees exactly the appends that the stream heads include. A repeat of
    // an append that the lookup misses claims positions from a head before that append's events, so it conflicts on
    // the unique stream index instead of writing the events again.
    private readonly IMongoCollection<BsonDocument> _snapshotEventLog = eventLog
        .WithReadConcern(ReadConcern.Snapshot)
        .WithReadPreference(ReadPreference.Primary);

    private readonly string _eventLogName = eventLog.CollectionNamespace.CollectionName;
    private readonly HashSet<BsonValue> _dedup = [];
    private readonly BsonArray _commitIds = [];
    private readonly BsonArray _streamIds = [];

    public void AddCommitId(BsonValue commitId)
    {
        if (_dedup.Add(commitId))
            _commitIds.Add(commitId);
    }

    public void AddStreamId(BsonValue streamId)
    {
        if (_dedup.Add(streamId))
            _streamIds.Add(streamId);
    }

    public void Reset()
    {
        _dedup.Clear();
        _commitIds.Clear();
        _streamIds.Clear();
    }

    /// <summary>
    /// Finds the head version of each stream and which of the commit IDs are committed, with one command.
    /// </summary>
    public async Task ExecuteIntoAsync(
        HashSet<Guid> existingCommitIds,
        Dictionary<string, long> headStreamVersions,
        CancellationToken cancellationToken = default)
    {
        var pipeline = new List<BsonDocument>
        {
            new(
                "$match",
                new BsonDocument(EventLogEntry.FieldNames.StreamId, new BsonDocument("$in", _streamIds))),

            StreamHeadsSortStage,
            StreamHeadsGroupStage
        };

        var hasCommitIds = _commitIds.Count > 0;

        if (hasCommitIds)
            pipeline.Add(CreateCommitIdLookupStage());

        // An aggregate's first batch holds 101 documents unless the command sets a batch size, and the server leaves
        // the cursor open when the results fill the batch exactly. The query returns at most one document per stream
        // and per commit ID, so a batch size one above their number returns them all in the first reply and closes
        // the cursor.
        var options = new AggregateOptions { BatchSize = _streamIds.Count + _commitIds.Count + 1 };
        var collection = hasCommitIds ? _snapshotEventLog : _eventLog;

        var cursor = await collection
            .AggregateAsync<BsonDocument>(pipeline, options, cancellationToken)
            .ConfigureAwait(false);

        await cursor
            .ForEachAsync(
                x =>
                {
                    if (x.TryGetValue(EventLogEntry.FieldNames.CommitId, out var commitId))
                        existingCommitIds.Add(commitId.AsGuid);
                    else
                        headStreamVersions[x["_id"].AsString] = x["version"].AsInt64;
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    private BsonDocument CreateCommitIdLookupStage()
    {
        // The commit ID index holds only each append's first event, so the lookup must match it to use the index.
        var match = new BsonDocument("$match", new BsonDocument
        {
            { EventLogEntry.FieldNames.CommitId, new BsonDocument("$in", _commitIds) },
            { EventLogEntry.FieldNames.CommitIndex, 0 }
        });

        return new BsonDocument("$unionWith", new BsonDocument
        {
            { "coll", _eventLogName },
            { "pipeline", new BsonArray { match, CommitIdProjectStage } }
        });
    }
}