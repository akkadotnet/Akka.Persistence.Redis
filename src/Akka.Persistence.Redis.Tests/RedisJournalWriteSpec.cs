// -----------------------------------------------------------------------
// <copyright file="RedisJournalWriteSpec.cs" company="Akka.NET Project">
//      Copyright (C) 2013-2021 .NET Foundation <https://github.com/akkadotnet/akka.net>
// </copyright>
// -----------------------------------------------------------------------

#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading.Tasks;
using Akka.Actor;
using Xunit;

namespace Akka.Persistence.Redis.Tests;

[Collection("RedisSpec")]
public sealed class RedisJournalWriteSpec : Akka.TestKit.Xunit.TestKit
{
    private readonly IActorRef _journal;

    public RedisJournalWriteSpec(ITestOutputHelper output, RedisFixture fixture)
        : base(RedisJournalSpec.Config(fixture, RedisJournalSpec.Database), nameof(RedisJournalWriteSpec), output)
    {
        _journal = Persistence.Instance.Apply(Sys).JournalFor("akka.persistence.journal.redis");
    }

    [Fact(DisplayName = "Redis journal preserves ordering and per-AtomicWrite rejection in a multi-write request")]
    public async Task Should_PreserveSequenceAndMapSerializationRejection_When_WritingAtomicWrites()
    {
        var persistenceId = "redis-journal-write-" + Guid.NewGuid().ToString("N");
        var writes = new IPersistentEnvelope[]
        {
            new AtomicWrite(new Persistent("single", 1, persistenceId)),
            new AtomicWrite(ImmutableList.Create<IPersistentRepresentation>(
                new Persistent("multi-2", 2, persistenceId),
                new Persistent("multi-3", 3, persistenceId))),
            new AtomicWrite(new Persistent(new UnserializablePayload(), 4, persistenceId)),
            new AtomicWrite(new Persistent("after-rejection", 5, persistenceId))
        };

        _journal.Tell(new WriteMessages(writes, TestActor, actorInstanceId: 41), TestActor);

        await ExpectReplyAsync<WriteMessagesSuccessful>();
        AssertSuccessfulWrite(await ExpectReplyAsync<WriteMessageSuccess>(), persistenceId, 1, "single");
        AssertSuccessfulWrite(await ExpectReplyAsync<WriteMessageSuccess>(), persistenceId, 2, "multi-2");
        AssertSuccessfulWrite(await ExpectReplyAsync<WriteMessageSuccess>(), persistenceId, 3, "multi-3");

        var rejected = await ExpectReplyAsync<WriteMessageRejected>();
        Assert.Equal(41, rejected.ActorInstanceId);
        Assert.Equal(persistenceId, rejected.Persistent.PersistenceId);
        Assert.Equal(4, rejected.Persistent.SequenceNr);
        Assert.IsType<UnserializablePayload>(rejected.Persistent.Payload);
        Assert.NotNull(rejected.Cause);

        AssertSuccessfulWrite(await ExpectReplyAsync<WriteMessageSuccess>(), persistenceId, 5, "after-rejection");

        _journal.Tell(new ReplayMessages(0, long.MaxValue, long.MaxValue, persistenceId, TestActor), TestActor);
        var replayed = new List<IPersistentRepresentation>();
        for (var i = 0; i < 4; i++)
        {
            var message = await ExpectReplyAsync<ReplayedMessage>();
            replayed.Add(message.Persistent);
        }

        var recovery = await ExpectReplyAsync<RecoverySuccess>();
        Assert.Equal(5, recovery.HighestSequenceNr);
        Assert.Equal(new long[] { 1, 2, 3, 5 }, replayed.Select(message => message.SequenceNr));
        Assert.Equal(new object[] { "single", "multi-2", "multi-3", "after-rejection" },
            replayed.Select(message => message.Payload));
    }

    [Fact(DisplayName = "Redis journal rejects every event in a single AtomicWrite when one event cannot be serialized")]
    public async Task Should_NotStorePartialAtomicWrite_When_SerializationFails()
    {
        var persistenceId = "redis-journal-atomic-failure-" + Guid.NewGuid().ToString("N");
        var atomicWrite = new AtomicWrite(ImmutableList.Create<IPersistentRepresentation>(
            new Persistent("valid-before-failure", 1, persistenceId),
            new Persistent(new UnserializablePayload(), 2, persistenceId)));

        _journal.Tell(new WriteMessages(new[] { atomicWrite }, TestActor, actorInstanceId: 42), TestActor);

        await ExpectReplyAsync<WriteMessagesSuccessful>();
        for (var sequenceNr = 1; sequenceNr <= 2; sequenceNr++)
        {
            var rejected = await ExpectReplyAsync<WriteMessageRejected>();
            Assert.Equal(42, rejected.ActorInstanceId);
            Assert.Equal(persistenceId, rejected.Persistent.PersistenceId);
            Assert.Equal(sequenceNr, rejected.Persistent.SequenceNr);
            Assert.NotNull(rejected.Cause);
        }

        _journal.Tell(new ReplayMessages(0, long.MaxValue, long.MaxValue, persistenceId, TestActor), TestActor);
        var recovery = await ExpectReplyAsync<RecoverySuccess>();
        Assert.Equal(0, recovery.HighestSequenceNr);
    }

    private async Task<T> ExpectReplyAsync<T>()
    {
        return await ExpectMsgAsync<T>(TimeSpan.FromSeconds(10), cancellationToken: TestContext.Current.CancellationToken);
    }

    private static void AssertSuccessfulWrite(WriteMessageSuccess success, string persistenceId, long sequenceNr, string payload)
    {
        Assert.Equal(41, success.ActorInstanceId);
        Assert.Equal(persistenceId, success.Persistent.PersistenceId);
        Assert.Equal(sequenceNr, success.Persistent.SequenceNr);
        Assert.Equal(payload, success.Persistent.Payload);
    }

    private sealed class UnserializablePayload
    {
        public string Value => throw new SerializationException("Intentional test serialization failure.");
    }
}
