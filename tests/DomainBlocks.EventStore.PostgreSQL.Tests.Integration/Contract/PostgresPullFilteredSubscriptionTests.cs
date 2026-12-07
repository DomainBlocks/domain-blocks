using DomainBlocks.Testing.Integration.EventStore.Contract;
using DomainBlocks.Testing.Integration.EventStore.PostgreSQL;
using NUnit.Framework;

namespace DomainBlocks.EventStore.PostgreSQL.Tests.Integration.Contract;

/// <summary>
/// Runs the filtered subscription contract against level-triggered subscriptions, which pull by position when a
/// head notification arrives. They are woken only by polling until the store has a native notifier.
/// </summary>
[TestFixture]
public class PostgresPullFilteredSubscriptionTests() :
    EventStoreFilteredSubscriptionTests<StreamPosition, LogPosition>(
        new PostgresEventStoreTestHarness(o => o.LevelTriggeredPollInterval = TimeSpan.FromMilliseconds(20)));
