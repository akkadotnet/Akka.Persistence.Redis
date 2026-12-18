// -----------------------------------------------------------------------
// <copyright file="MsgPackSerializer.cs" company="Akka.NET Project">
//      Copyright (C) 2013-2021 .NET Foundation <https://github.com/akkadotnet/akka.net>
// </copyright>
// -----------------------------------------------------------------------

using System;
using Akka.Actor;
using Akka.Persistence;
using Akka.Serialization;
using Akka.Util;
using MessagePack;

namespace CustomSerialization.MsgPack.Serialization
{
    public class MsgPackSerializer : Serializer
    {
        #region Messages

        [MessagePackObject]
        public class PersistenceMessage
        {
            [SerializationConstructor]
            public PersistenceMessage(string persistenceId, long sequenceNr, string writerGuid, int serializerId,
                string manifest, byte[] payload)
            {
                PersistenceId = persistenceId;
                SequenceNr = sequenceNr;
                WriterGuid = writerGuid;
                SerializerId = serializerId;
                Manifest = manifest;
                Payload = payload;
            }

            [Key(0)] public string PersistenceId { get; }

            [Key(1)] public long SequenceNr { get; }

            [Key(2)] public string WriterGuid { get; }

            [Key(3)] public int SerializerId { get; }

            [Key(4)] public string Manifest { get; }

            [Key(5)] public byte[] Payload { get; }
        }

        #endregion

        private static readonly MessagePackSerializerOptions Options = new(
            MessagePackFormatterFactory.Combine(
                new ActorPathFormatterFactory(),
                MessagePackFormatterFactory.Default));

        public MsgPackSerializer(ExtendedActorSystem system) : base(system)
        {
        }

        public override byte[] ToBinary(object obj)
        {
            if (obj is IPersistentRepresentation repr)
                return PersistenceMessageSerializer(repr);

            return MessagePackSerializer.Serialize(obj.GetType(), obj, Options);
        }

        public override object FromBinary(byte[] bytes, Type type)
        {
            if (typeof(IPersistentRepresentation).IsAssignableFrom(type))
                return PersistenceMessageDeserializer(bytes);

            return MessagePackSerializer.Deserialize(type, bytes, Options);
        }

        public override int Identifier => 30;

        public override bool IncludeManifest => true;

        private byte[] PersistenceMessageSerializer(IPersistentRepresentation obj)
        {
            var serializer = system.Serialization.FindSerializerFor(obj.Payload);

            // get manifest
            var manifestSerializer = serializer as SerializerWithStringManifest;
            var payloadManifest = "";

            if (manifestSerializer != null)
            {
                var manifest = manifestSerializer.Manifest(obj.Payload);
                if (!string.IsNullOrEmpty(manifest))
                    payloadManifest = manifest;
            }
            else
            {
                if (serializer.IncludeManifest)
                    payloadManifest = obj.Payload.GetType().TypeQualifiedName();
            }

            var persistenceMessage = new PersistenceMessage(
                obj.PersistenceId,
                obj.SequenceNr,
                obj.WriterGuid,
                serializer.Identifier,
                payloadManifest,
                serializer.ToBinary(obj.Payload));

            return MessagePackSerializer.Serialize(persistenceMessage, Options);
        }

        private IPersistentRepresentation PersistenceMessageDeserializer(byte[] bytes)
        {
            var persistenceMessage = MessagePackSerializer.Deserialize<PersistenceMessage>(bytes, Options);

            var payload = system.Serialization.Deserialize(
                persistenceMessage.Payload,
                persistenceMessage.SerializerId,
                persistenceMessage.Manifest);

            return new Persistent(
                payload,
                persistenceMessage.SequenceNr,
                persistenceMessage.PersistenceId,
                persistenceMessage.Manifest,
                false,
                null,
                persistenceMessage.WriterGuid);
        }
    }
}