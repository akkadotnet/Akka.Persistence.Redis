// -----------------------------------------------------------------------
//  <copyright file="HostingPersistenceSpec.cs" company="Akka.NET Project">
//      Copyright (C) 2013-2025 .NET Foundation <https://github.com/akkadotnet/akka.net>
//  </copyright>
// -----------------------------------------------------------------------

using System;
using System.Threading.Tasks;
using Akka.Actor;
using Akka.Hosting;
using Akka.Persistence.Hosting;
using Akka.Persistence.Query;
using Akka.Persistence.Redis.Hosting;
using Akka.Persistence.Redis.Query;
using Akka.Persistence.Redis.Serialization;
using Akka.Streams;
using Akka.Streams.Dsl;
using FluentAssertions;
using Xunit;

namespace Akka.Persistence.Redis.Tests.Hosting;

/// <summary>
/// The journal, snapshot store and read journal work through the Hosting extension, with dynamic type
/// loading on or off. Payloads are byte[], which has a serializer built into Akka.NET.
/// </summary>
[Collection("RedisSpec")]
public class HostingPersistenceSpec : Akka.Hosting.TestKit.TestKit
{
    private readonly RedisFixture _fixture;

    public HostingPersistenceSpec(ITestOutputHelper output, RedisFixture fixture)
        : base(nameof(HostingPersistenceSpec), output: output)
    {
        _fixture = fixture;
    }

    protected override void ConfigureAkka(AkkaConfigurationBuilder builder, IServiceProvider provider)
    {
        builder.WithRedisPersistence(_fixture.ConnectionString);
    }

    [Fact]
    public async Task Journal_snapshot_store_and_read_journal_should_work()
    {
        var serializer = Sys.Serialization.FindSerializerForType(typeof(SelectedSnapshot));
        serializer.Should().BeOfType<PersistentSnapshotSerializer>();
        serializer.Identifier.Should().Be(48);

        var persistenceId = "hosting-" + Guid.NewGuid().ToString("N");
        var payload = new byte[] { 1, 2, 3 };
        var probe = CreateTestProbe();

        var writer = Sys.ActorOf(Props.Create(() => new PayloadActor(persistenceId, probe.Ref)));
        writer.Tell(payload);
        await probe.ExpectMsgAsync<SaveSnapshotSuccess>(TimeSpan.FromSeconds(10));

        Sys.ActorOf(Props.Create(() => new PayloadActor(persistenceId, probe.Ref)));
        (await probe.ExpectMsgAsync<byte[]>(TimeSpan.FromSeconds(10))).Should().Equal(payload);

        var events = await Sys.ReadJournalFor<RedisReadJournal>(RedisReadJournal.Identifier)
            .CurrentEventsByPersistenceId(persistenceId, 0L, long.MaxValue)
            .RunWith(Sink.Seq<EventEnvelope>(), Sys.Materializer());
        events.Should().ContainSingle();
    }

    internal sealed class PayloadActor : ReceivePersistentActor
    {
        public PayloadActor(string persistenceId, IActorRef probe)
        {
            PersistenceId = persistenceId;
            Command<byte[]>(bytes => Persist(bytes, SaveSnapshot));
            Command<SaveSnapshotSuccess>(success => probe.Tell(success));
            Recover<SnapshotOffer>(offer => probe.Tell(offer.Snapshot));
        }

        public override string PersistenceId { get; }
    }
}

/// <summary>
/// A journal without a snapshot store still gets the plugin's default HOCON, which names the snapshot serializer.
/// The read journal keeps its path when the journal has a custom identifier.
/// </summary>
[Collection("RedisSpec")]
public class JournalOnlyHostingPersistenceSpec : Akka.Hosting.TestKit.TestKit
{
    private readonly RedisFixture _fixture;

    public JournalOnlyHostingPersistenceSpec(ITestOutputHelper output, RedisFixture fixture)
        : base(nameof(JournalOnlyHostingPersistenceSpec), output: output)
    {
        _fixture = fixture;
    }

    protected override void ConfigureAkka(AkkaConfigurationBuilder builder, IServiceProvider provider)
    {
        builder.WithRedisPersistence(_fixture.ConnectionString, PersistenceMode.Journal, pluginIdentifier: "custom");
    }

    [Fact]
    public async Task Journal_and_read_journal_should_work_without_a_snapshot_store()
    {
        var persistenceId = "journal-only-" + Guid.NewGuid().ToString("N");
        var writer = Sys.ActorOf(Props.Create(() => new HostingPersistenceSpec.PayloadActor(persistenceId, TestActor)));
        writer.Tell(new byte[] { 1, 2, 3 });

        await AwaitAssertAsync(async () =>
        {
            var events = await Sys.ReadJournalFor<RedisReadJournal>(RedisReadJournal.Identifier)
                .CurrentEventsByPersistenceId(persistenceId, 0L, long.MaxValue)
                .RunWith(Sink.Seq<EventEnvelope>(), Sys.Materializer());
            events.Should().ContainSingle();
        }, TimeSpan.FromSeconds(10));
    }
}
