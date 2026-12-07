using System.Runtime.CompilerServices;
using DomainBlocks.EventStore.Codecs;
using DomainBlocks.EventStore.Filtering;
using DomainBlocks.EventStore.Internal;
using DomainBlocks.EventStore.Internal.Feeds;
using DomainBlocks.EventStore.Internal.LevelTriggered;
using DomainBlocks.EventStore.Internal.Notifications;
using DomainBlocks.EventStore.Internal.Subscriptions;
using DomainBlocks.EventStore.PostgreSQL.Feeds;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace DomainBlocks.EventStore.PostgreSQL;

public static class PostgresEventStore
{
    /// <remarks>
    /// <paramref name="replicationConnectionStringFallback"/> applies when
    /// <see cref="PostgresReplicationOptions.ConnectionString"/> is not set. It takes precedence over the data source's
    /// connection string, which has no password unless security info is persisted.
    /// </remarks>
    internal static PostgresEventStore<TEvent> Create<TEvent>(
        NpgsqlDataSource dataSource,
        IEventCodec<TEvent, PostgresEventData, string> eventCodec,
        PostgresEventStoreOptions options,
        PostgresEventStoreAdminOptions adminOptions,
        ILogger? logger,
        bool ownsDataSource,
        string? replicationConnectionStringFallback)
        where TEvent : notnull
    {
        var names = new SchemaObjectNames(options.Schema);

        // Create the feed first, so that a validation error can't leave the appender's loop running.
        var feed = CreateFeed(dataSource, names, options, eventCodec, logger, replicationConnectionStringFallback);
        var appender = new BatchingAppender(dataSource, names, options, logger);

        var reader = new EventLogReader<TEvent>(
            dataSource,
            new EventLogSql(names),
            options.ReadPageSize,
            eventCodec);

        return new PostgresEventStore<TEvent>(
            dataSource,
            ownsDataSource,
            options,
            adminOptions,
            appender,
            reader,
            feed,
            eventCodec,
            logger);
    }

    private static RefCountedFeed<EventLogRow<TEvent>, long> CreateFeed<TEvent>(
        NpgsqlDataSource dataSource,
        SchemaObjectNames names,
        PostgresEventStoreOptions options,
        IEventDecoder<TEvent, PostgresEventData, string> decoder,
        ILogger? logger,
        string? replicationConnectionStringFallback)
        where TEvent : notnull
    {
        var replicationOptions = options.Replication;
        var connectionString = replicationOptions.ConnectionString
                               ?? replicationConnectionStringFallback
                               ?? dataSource.ConnectionString;

        var slotNameGenerator = new SlotNameGenerator(names);

        var resumeOptions = new FeedResumeOptions
        {
            RetryDelay = replicationOptions.RetryDelay,
            MaxRetryDelay = replicationOptions.MaxRetryDelay,
            MaxRetryAttempts = replicationOptions.MaxRetryAttempts
        };

        ReplicationEventLogFeed.ValidateOptions(replicationOptions);

        var resumePolicy = new FeedResumePolicy(EventLogFeedTransientErrors.IsTransient, resumeOptions, logger);

        return new RefCountedFeed<EventLogRow<TEvent>, long>(() =>
            new ReplicationEventLogFeed<TEvent>(
                connectionString,
                dataSource,
                slotNameGenerator,
                names,
                replicationOptions,
                decoder,
                resumePolicy,
                logger));
    }
}

/// <summary>
/// Represents an event store backed by PostgreSQL. Create one with <see cref="PostgresEventStoreBuilder{TEvent}"/>.
/// </summary>
/// <remarks>
/// Disposing the store disposes its data source only if the builder created it. A subscription that is live when the
/// store is disposed throws <see cref="ObjectDisposedException"/>.
/// </remarks>
public sealed class PostgresEventStore<TEvent> : IEventStore<TEvent, string, StreamPosition, LogPosition>
    where TEvent : notnull
{
    // The catch-up readers wait for the feed's mark to become visible. A level-triggered subscription has no feed, so
    // it gives them a mark below every position.
    private const long NoFeedMark = -1;

    private readonly NpgsqlDataSource _dataSource;
    private readonly bool _ownsDataSource;
    private readonly PostgresEventStoreOptions _options;
    private readonly PostgresEventStoreAdminOptions _adminOptions;
    private readonly IAppender _appender;
    private readonly EventLogReader<TEvent> _reader;
    private readonly RefCountedFeed<EventLogRow<TEvent>, long> _feed;
    private readonly PollingHeadNotifier? _headNotifier;
    private readonly IEventCodec<TEvent, PostgresEventData, string> _eventCodec;
    private readonly ILogger? _logger;

    internal PostgresEventStore(
        NpgsqlDataSource dataSource,
        bool ownsDataSource,
        PostgresEventStoreOptions options,
        PostgresEventStoreAdminOptions adminOptions,
        IAppender appender,
        EventLogReader<TEvent> reader,
        RefCountedFeed<EventLogRow<TEvent>, long> feed,
        IEventCodec<TEvent, PostgresEventData, string> eventCodec,
        ILogger? logger)
    {
        _dataSource = dataSource;
        _ownsDataSource = ownsDataSource;
        _options = options;
        _adminOptions = adminOptions;
        _appender = appender;
        _reader = reader;
        _feed = feed;
        _eventCodec = eventCodec;
        _logger = logger;

        _headNotifier = options.LevelTriggeredPollInterval is { } pollInterval
            ? new PollingHeadNotifier(ReadHeadAsync, pollInterval, logger)
            : null;
    }

    /// <summary>
    /// Creates the schema, types, tables, functions, and publication the store uses, if they do not exist. Idempotent
    /// and safe to call concurrently from several processes.
    /// </summary>
    public Task EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        return PostgresEventStoreAdmin.EnsureInitializedAsync(_dataSource, _options, _adminOptions, cancellationToken);
    }

    public async Task AppendAsync(
        string streamId,
        IEnumerable<AppendableEvent<TEvent>> events,
        ExpectedStreamState<StreamPosition>? expectedState = null,
        Guid? commitId = null,
        AppendOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(streamId);
        ArgumentNullException.ThrowIfNull(events);
        ThrowIfContainsNul(streamId, nameof(streamId));

        expectedState ??= ExpectedStreamState.Any<StreamPosition>();
        // Time-ordered, so new commit IDs sort to the end of the commit ID index instead of landing on random pages.
        commitId ??= Guid.CreateVersion7();
        options ??= AppendOptions.Default;

        var encodedEvents = _eventCodec.Encode(events).ToArray();

        if (encodedEvents.Length == 0)
            return;

        foreach (var (_, eventData, metadata) in encodedEvents)
        {
            if (eventData.IsJson)
                ThrowIfContainsNul(eventData.Json, nameof(events));

            if (metadata is not null)
                ThrowIfContainsNul(metadata, nameof(events));
        }

        var request = new AppendRequest(streamId, expectedState.Value, commitId.Value, encodedEvents);

        await _appender.AppendAsync(request, options.Timeout, cancellationToken).ConfigureAwait(false);
    }

    public IAsyncEnumerable<ReadEvent<TEvent, string, StreamPosition, LogPosition>> ReadAll(
        ReadDirection direction = ReadDirection.Forward,
        ReadOrigin<LogPosition>? origin = null,
        ReadAllOptions? options = null)
    {
        return Impl();

        async IAsyncEnumerable<ReadEvent<TEvent, string, StreamPosition, LogPosition>> Impl(
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            origin ??= direction == ReadDirection.Forward ? ReadOrigin.Start : ReadOrigin.End;
            options ??= ReadAllOptions.Default;

            if (direction.ProducesEmptyReadFrom(origin))
                yield break;

            var firstKeyExclusive = EventLogSql.FirstKeyExclusive(direction, origin);

            var events = _reader.ReadAllAsync(
                direction,
                firstKeyExclusive,
                options.MaxCount,
                options.IncludeMetadata,
                options.Filter,
                cancellationToken);

            await foreach (var e in events.ConfigureAwait(false))
                yield return e;
        }
    }

    public IAsyncEnumerable<ReadEvent<TEvent, string, StreamPosition, LogPosition>> ReadStream(
        string streamId,
        ReadDirection direction = ReadDirection.Forward,
        ReadOrigin<StreamPosition>? origin = null,
        ReadStreamOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(streamId);

        return Impl();

        async IAsyncEnumerable<ReadEvent<TEvent, string, StreamPosition, LogPosition>> Impl(
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            origin ??= direction == ReadDirection.Forward ? ReadOrigin.Start : ReadOrigin.End;
            options ??= ReadStreamOptions.Default;

            if (direction.ProducesEmptyReadFrom(origin))
            {
                await ThrowIfStreamNotFoundAsync(streamId, options, cancellationToken).ConfigureAwait(false);
                yield break;
            }

            var firstKeyExclusive = EventLogSql.FirstKeyExclusive(direction, origin);
            var isEmpty = true;

            var events = _reader.ReadStreamAsync(
                streamId,
                direction,
                firstKeyExclusive,
                options.MaxCount,
                options.IncludeMetadata,
                options.Filter,
                cancellationToken);

            await foreach (var e in events.ConfigureAwait(false))
            {
                isEmpty = false;
                yield return e;
            }

            // An empty result may only mean that the origin is past the end of the stream, so check whether the stream
            // exists.
            if (isEmpty)
                await ThrowIfStreamNotFoundAsync(streamId, options, cancellationToken).ConfigureAwait(false);
        }
    }

    public IAsyncEnumerable<SubscriptionMessage<TEvent, string, StreamPosition, LogPosition>> SubscribeToAll(
        SubscriptionOrigin<LogPosition>? origin = null,
        SubscriptionOptions? options = null)
    {
        options ??= SubscriptionOptions.Default;
        var correlationId = CorrelationId.ReserveOrGenerate(options.CorrelationId);

        var catchUpReader = new PostgresAllCatchUpReader<TEvent>(
            _reader,
            options.Filter,
            options,
            correlationId,
            _logger);

        if (_headNotifier is not null)
        {
            return new LevelTriggeredSubscription<TEvent, long, LogPosition>(
                _headNotifier,
                catchUpReader,
                NoFeedMark,
                origin,
                correlationId,
                _logger);
        }

        return new SubscriptionAsyncEnumerable<TEvent, EventLogRow<TEvent>, long, LogPosition>(
            _feed,
            catchUpReader,
            options.Filter,
            origin,
            options.QueueCapacity,
            correlationId,
            _logger);
    }

    public IAsyncEnumerable<SubscriptionMessage<TEvent, string, StreamPosition, LogPosition>> SubscribeToStream(
        string streamId,
        SubscriptionOrigin<StreamPosition>? origin = null,
        SubscriptionOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(streamId);

        options ??= SubscriptionOptions.Default;
        var correlationId = CorrelationId.ReserveOrGenerate(options.CorrelationId);

        var catchUpReader = new PostgresStreamCatchUpReader<TEvent>(
            _reader,
            streamId,
            options.Filter,
            options,
            correlationId,
            _logger);

        if (_headNotifier is not null)
        {
            return new LevelTriggeredSubscription<TEvent, long, StreamPosition>(
                _headNotifier,
                catchUpReader,
                NoFeedMark,
                origin,
                correlationId,
                _logger);
        }

        return new SubscriptionAsyncEnumerable<TEvent, EventLogRow<TEvent>, long, StreamPosition>(
            _feed,
            catchUpReader,
            EventFilter.StreamIds(streamId) & options.Filter,
            origin,
            options.QueueCapacity,
            correlationId,
            _logger);
    }

    public async ValueTask DisposeAsync()
    {
        await _appender.DisposeAsync().ConfigureAwait(false);
        await _feed.DisposeAsync().ConfigureAwait(false);

        if (_headNotifier is not null)
            await _headNotifier.DisposeAsync().ConfigureAwait(false);

        if (_ownsDataSource)
            await _dataSource.DisposeAsync().ConfigureAwait(false);
    }

    // The head only prompts a pull, so it is read without the replication barrier. The pull reads behind it.
    private async ValueTask<LogPosition?> ReadHeadAsync(CancellationToken cancellationToken)
    {
        var max = await _reader.GetMaxPositionAsync(cancellationToken).ConfigureAwait(false);
        return max is { } position ? LogPosition.FromInt64(position) : null;
    }

    private async Task ThrowIfStreamNotFoundAsync(
        string streamId,
        ReadStreamOptions options,
        CancellationToken cancellationToken)
    {
        if (options.StreamNotFoundBehavior == StreamNotFoundBehavior.Throw &&
            !await _reader.StreamExistsAsync(streamId, cancellationToken).ConfigureAwait(false))
        {
            throw new StreamNotFoundException(streamId);
        }
    }

    // A NUL is rejected for each caller here, so one bad payload cannot fault a whole batch of unrelated appends.
    private static void ThrowIfContainsNul(string value, string paramName)
    {
        if (value.Contains('\0') || value.Contains("\\u0000", StringComparison.Ordinal))
            throw new ArgumentException("PostgreSQL text values cannot contain NUL characters.", paramName);
    }
}