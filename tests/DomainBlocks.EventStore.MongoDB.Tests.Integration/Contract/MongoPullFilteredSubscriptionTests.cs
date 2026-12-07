using DomainBlocks.Testing.Integration.EventStore.Contract;
using DomainBlocks.Testing.Integration.EventStore.MongoDB;
using NUnit.Framework;

namespace DomainBlocks.EventStore.MongoDB.Tests.Integration.Contract;

/// <summary>
/// Runs the filtered subscription contract against level-triggered subscriptions, which pull by position when a
/// head notification arrives. They are woken only by polling until the store has a native notifier.
/// </summary>
[TestFixture]
public class MongoPullFilteredSubscriptionTests() :
    EventStoreFilteredSubscriptionTests<StreamPosition, LogPosition>(
        new MongoEventStoreTestHarness(o => o.LevelTriggeredPollInterval = TimeSpan.FromMilliseconds(20)));
