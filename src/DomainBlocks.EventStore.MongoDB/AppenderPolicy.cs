using DomainBlocks.MongoDB.Sequencing;
using MongoDB.Bson;
using MongoDB.Driver;

namespace DomainBlocks.EventStore.MongoDB;

internal sealed class AppenderPolicy(IMongoCollection<BsonDocument> eventLog) :
    IMongoSequencedAppenderPolicy<AppendContext>
{
    private static readonly ClientSessionOptions CausallyConsistent = new() { CausalConsistency = true };

    private static readonly ProjectionDefinition<BsonDocument> CommitIdProjection =
        Builders<BsonDocument>.Projection.Include(EventLogEntry.FieldNames.CommitId);

    private readonly IMongoClient _client = eventLog.Database.Client;

    private readonly IMongoCollection<BsonDocument> _eventLog = eventLog
        .WithReadConcern(ReadConcern.Majority)
        .WithReadPreference(ReadPreference.Primary);

    private readonly PreCommitQuery _preCommitQuery = new(eventLog);
    private readonly Buffers _buffers = new();

    public async Task OnBatchCommittingAsync(
        IReadOnlyList<AppendRequest<AppendContext>> batch,
        CancellationToken cancellationToken)
    {
        _buffers.ClearAll();
        _preCommitQuery.Reset();

        foreach (var request in batch)
        {
            var firstEvent = request.Documents[0];
            _preCommitQuery.AddStreamId(firstEvent[EventLogEntry.FieldNames.StreamId]);

            if (request.Context.CommitId is not null)
                _preCommitQuery.AddCommitId(firstEvent[EventLogEntry.FieldNames.CommitId]);
        }

        await _preCommitQuery
            .ExecuteIntoAsync(_buffers.ExistingCommitIds, _buffers.HeadStreamVersions, cancellationToken)
            .ConfigureAwait(false);

        var writtenAtUtc = DateTime.UtcNow;

        foreach (var request in batch)
        {
            if (request.Context.CommitId is { } commitId && _buffers.ExistingCommitIds.Contains(commitId))
            {
                request.TryComplete();
                continue;
            }

            var streamId = request.Context.StreamId;
            var expectedStreamState = request.Context.ExpectedStreamState;
            var streamVersion = _buffers.HeadStreamVersions.GetValueOrDefault(streamId, -1L);

            var observedStreamState = streamVersion < 0
                ? ObservedStreamState.DoesNotExist<StreamPosition>()
                : ObservedStreamState.AtVersion(StreamPosition.FromInt64(streamVersion));

            if (!expectedStreamState.Matches(observedStreamState))
            {
                request.TryComplete(new StreamAppendConflictException<StreamPosition>(
                    streamId,
                    expectedStreamState,
                    observedStreamState));

                continue;
            }

            foreach (var doc in request.Documents)
            {
                doc[EventLogEntry.FieldNames.StreamPosition] = ++streamVersion;
                doc[EventLogEntry.FieldNames.CreatedAtUtc] = writtenAtUtc;
            }

            _buffers.HeadStreamVersions[streamId] = streamVersion;
        }
    }

    public async ValueTask<ConflictResolution> OnConflictAsync(
        AppendConflict<AppendContext> conflict,
        CancellationToken cancellationToken)
    {
        // MongoDB does not populate WriteError.Details for duplicate key errors (code 11000). The only signal is the
        // error message, which includes the index name. Matching on it is fragile, but it is the only option that the
        // driver exposes.
        if (conflict.ErrorMessage?.Contains(EventLogIndexNames.UniqueStreamVersion) is not true)
        {
            var message = conflict.ErrorMessage is not null ? $"'{conflict.ErrorMessage}'" : "none";

            return ConflictResolution.Fail(
                new AppendConflictException(
                    $"Unknown conflict. Message: {message}.",
                    conflict.OriginatingException));
        }

        if (conflict.Context.CommitId is not null)
        {
            // Another store instance may have committed this append while this one prepared it, at the same stream
            // positions, so the event at the conflicting position tells whether this append is a repeat. Finding
            // nothing means the conflicting append was rolled back.
            var conflictingDocument = conflict.Documents[conflict.DocumentIndex];
            var filter = StreamPositionFilter(conflictingDocument);

            var conflictingEvent = await FindAfterConflictAsync(filter, conflict, cancellationToken)
                .ConfigureAwait(false);

            if (conflictingEvent is null)
                return ConflictResolution.Retry;

            if (conflictingEvent.GetValue(EventLogEntry.FieldNames.CommitId, BsonNull.Value) ==
                conflictingDocument[EventLogEntry.FieldNames.CommitId])
            {
                return ConflictResolution.Succeed;
            }
        }

        var expectedStreamState = conflict.Context.ExpectedStreamState;
        var canRetry = expectedStreamState.Kind is ExpectedStreamStateKind.Any or ExpectedStreamStateKind.Exists;

        return canRetry
            ? ConflictResolution.Retry
            : ConflictResolution.Fail(new StreamAppendConflictException<StreamPosition>(
                conflict.Context.StreamId,
                expectedStreamState,
                innerException: conflict.OriginatingException));
    }

    // A causally consistent read after the conflict's time sees the documents that the append conflicted with, even
    // on a newly elected primary whose majority view still lags.
    private async Task<BsonDocument?> FindAfterConflictAsync(
        FilterDefinition<BsonDocument> filter,
        AppendConflict<AppendContext> conflict,
        CancellationToken cancellationToken)
    {
        using var session = await _client
            .StartSessionAsync(CausallyConsistent, cancellationToken)
            .ConfigureAwait(false);

        session.AdvanceOperationTime(conflict.OperationTime);

        return await _eventLog
            .Find(session, filter)
            .Project(CommitIdProjection)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static FilterDefinition<BsonDocument> StreamPositionFilter(BsonDocument document)
    {
        var builder = Builders<BsonDocument>.Filter;

        return builder.Eq(EventLogEntry.FieldNames.StreamId, document[EventLogEntry.FieldNames.StreamId]) &
            builder.Eq(EventLogEntry.FieldNames.StreamPosition, document[EventLogEntry.FieldNames.StreamPosition]);
    }

    private sealed class Buffers
    {
        public readonly HashSet<Guid> ExistingCommitIds = [];
        public readonly Dictionary<string, long> HeadStreamVersions = [];

        public void ClearAll()
        {
            ExistingCommitIds.Clear();
            HeadStreamVersions.Clear();
        }
    }
}