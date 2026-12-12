// -----------------------------------------------------------------------
// <copyright file="RedisJournal.cs" company="Petabridge, LLC">
//      Copyright (C) 2013-2021 .NET Foundation <https://github.com/akkadotnet/akka.net>
// </copyright>
// -----------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Akka.Actor;
using Akka.Configuration;
using Akka.Event;
using Akka.Persistence.Journal;
using Akka.Util.Internal;
using StackExchange.Redis;

#nullable enable
namespace Akka.Persistence.Redis.Journal
{
    public class RedisJournal : AsyncWriteJournal
    {
        protected static readonly RedisPersistence Extension = RedisPersistence.Get(Context.System);

        // The journal protocol uses one null result per successful AtomicWrite.
        private static readonly IImmutableList<Exception> SingleWriteSuccess = ImmutableList<Exception>.Empty.Add(null!);

        private readonly RedisSettings _settings;
        private readonly JournalHelper _journalHelper;
        private readonly IConnectionMultiplexer _connection;
        private readonly bool _ownsConnection;
        private readonly ILoggingAdapter _log;
        private readonly RedisTopologyRefresher _topology;

        public IDatabase Database { get; }
        public bool IsClustered { get; }

        public RedisJournal(Config journalConfig)
        {
            _settings = RedisSettings.Create(journalConfig.WithFallback(Extension.DefaultJournalConfig));
            _journalHelper = new JournalHelper(Context.System, _settings.KeyPrefix);

            var resolved = RedisConnectionResolver.Resolve(Context.System, _settings, Self.Path.Name);
            _connection = resolved.Connection;
            _ownsConnection = resolved.OwnsConnection;
            Database = resolved.Database;
            IsClustered = resolved.IsClustered;

            _log = Context.GetLogger();
            _topology = RedisTopologyRefresher.Create(_connection, _log);
        }

        protected override void PostStop()
        {
            if (_ownsConnection)
                _connection.Dispose();
            base.PostStop();
        }

        public override async Task<long> ReadHighestSequenceNrAsync(string persistenceId, long fromSequenceNr, CancellationToken cancellationToken)
        {
            // Redis driver does not support cancellation token
            cancellationToken.ThrowIfCancellationRequested();

            var highestSequenceNr =
                await Database.StringGetAsync(_journalHelper.GetHighestSequenceNrKey(persistenceId, IsClustered));
            return highestSequenceNr.IsNull ? 0L : (long) highestSequenceNr;
        }

        public override async Task ReplayMessagesAsync(
            IActorContext context,
            string persistenceId,
            long fromSequenceNr,
            long toSequenceNr,
            long max,
            Action<IPersistentRepresentation> recoveryCallback)
        {
            var journals = await Database.SortedSetRangeByScoreAsync(
                _journalHelper.GetJournalKey(persistenceId, IsClustered),
                fromSequenceNr,
                toSequenceNr,
                skip: 0L,
                take: max);

            foreach (var journal in journals)
                recoveryCallback(_journalHelper.PersistentFromBytes(journal));
        }

        protected override async Task DeleteMessagesToAsync(string persistenceId, long toSequenceNr, CancellationToken cancellationToken)
        {
            // Redis driver does not support cancellation token
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await Database.SortedSetRemoveRangeByScoreAsync(
                    _journalHelper.GetJournalKey(persistenceId, IsClustered),
                    -1,
                    toSequenceNr,
                    flags: CommandFlags.DemandMaster);
            }
            catch (RedisCommandException ex) when (_topology.IsReplicaRefusal(ex))
            {
                _topology.TriggerBackgroundRefresh(persistenceId, nameof(DeleteMessagesToAsync), ex);
                throw;
            }
        }

        protected override async Task<IImmutableList<Exception>> WriteMessagesAsync(IEnumerable<AtomicWrite> messages, CancellationToken cancellationToken)
        {
            // Redis driver does not support cancellation token
            cancellationToken.ThrowIfCancellationRequested();

            // Enumerating messages applies event adapters. Start each write in order, before awaiting any of them.
            Task? first = null;
            List<Task>? writes = null;
            foreach (var message in messages)
            {
                if (first is null)
                    first = WriteBatchAsync(message);
                else
                    (writes ??= new List<Task> { first }).Add(WriteBatchAsync(message));
            }

            if (first is null)
                return ImmutableList<Exception>.Empty;

            if (writes is null)
            {
                return await first.ContinueWith(static task => task.IsFaulted
                    ? ImmutableList.Create(TryUnwrapException(task.Exception!))
                    : SingleWriteSuccess, cancellationToken);
            }

            return await Task<IImmutableList<Exception>>.Factory.ContinueWhenAll(
                writes.ToArray(),
                static tasks => tasks.Select(t => t.IsFaulted ? TryUnwrapException(t.Exception!) : null!)
                    .ToImmutableList(), cancellationToken);
        }

        private async Task WriteBatchAsync(AtomicWrite aw)
        {
            var payloads = aw.Payload.AsInstanceOf<IImmutableList<IPersistentRepresentation>>();
            var key = _journalHelper.GetJournalKey(aw.PersistenceId, IsClustered);
            var transaction = Database.CreateTransaction();
            if (payloads.Count == 1)
            {
                var payload = payloads[0];
                var bytes = _journalHelper.PersistentToBytes(payload.WithTimestamp(DateTime.UtcNow.Ticks));
                _ = transaction.SortedSetAddAsync(key, bytes, payload.SequenceNr, CommandFlags.DemandMaster);
            }
            else
            {
                var entries = new SortedSetEntry[payloads.Count];
                var index = 0;
                foreach (var payload in payloads)
                {
                    var bytes = _journalHelper.PersistentToBytes(payload.WithTimestamp(DateTime.UtcNow.Ticks));
                    entries[index++] = new SortedSetEntry(bytes, payload.SequenceNr);
                }

                _ = transaction.SortedSetAddAsync(key, entries, CommandFlags.DemandMaster);
            }

            // set highest sequence number key
            _ = transaction.StringSetAsync(
                _journalHelper.GetHighestSequenceNrKey(aw.PersistenceId, IsClustered),
                aw.HighestSequenceNr,
                flags: CommandFlags.DemandMaster);

            bool transactionSucceeded;
            try
            {
                transactionSucceeded = await transaction.ExecuteAsync();
            }
            catch (RedisCommandException ex) when (_topology.IsReplicaRefusal(ex))
            {
                _topology.TriggerBackgroundRefresh(aw.PersistenceId, nameof(WriteBatchAsync), ex);
                throw;
            }

            if (!transactionSucceeded)
                throw new Exception(
                    $"{nameof(WriteMessagesAsync)}: failed to write {nameof(IPersistentRepresentation)} to redis");
        }
    }
}
