// -----------------------------------------------------------------------
// <copyright file="ActorPathResolver.cs" company="Akka.NET Project">
//      Copyright (C) 2013-2021 .NET Foundation <https://github.com/akkadotnet/akka.net>
// </copyright>
// -----------------------------------------------------------------------

using System;
using Akka.Actor;
using MessagePack;
using SerializerFoundation;

namespace CustomSerialization.MsgPack.Serialization
{
    /// <summary>
    /// Serves <see cref="ActorPath"/> and its subtypes. Put it before
    /// <see cref="MessagePackFormatterFactory.Default"/> in the chain.
    /// </summary>
    public sealed partial class ActorPathFormatterFactory : MessagePackFormatterFactory
    {
        public override object CreateFormatter<TWriteBuffer, TReadBuffer>(Type type)
        {
            if (type == typeof(ActorPath))
                return new ActorPathFormatter<TWriteBuffer, TReadBuffer, ActorPath>();
            if (type == typeof(ChildActorPath))
                return new ActorPathFormatter<TWriteBuffer, TReadBuffer, ChildActorPath>();
            if (type == typeof(RootActorPath))
                return new ActorPathFormatter<TWriteBuffer, TReadBuffer, RootActorPath>();
            return null;
        }
    }

    public sealed partial class ActorPathFormatter<TWriteBuffer, TReadBuffer, T> : IMessagePackFormatter<TWriteBuffer, TReadBuffer, T>
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
        where TReadBuffer : struct, IReadBuffer, allows ref struct
        where T : ActorPath
    {
        private IMessagePackFormatter<TWriteBuffer, TReadBuffer, string> _stringFormatter;

        public void Initialize(MessagePackFormatterResolver resolver)
        {
            _stringFormatter = resolver.GetFormatter<TWriteBuffer, TReadBuffer, string>();
        }

        public void Serialize(ref TWriteBuffer buffer, ref SerializeState state, T value)
        {
            if (value == null)
            {
                buffer.WriteNil();

                return;
            }

            _stringFormatter.Serialize(ref buffer, ref state, value.ToSerializationFormat());
        }

        public void Deserialize(ref TReadBuffer buffer, ref DeserializeState state, ref T value)
        {
            if (buffer.TryReadNil())
            {
                value = null;
                return;
            }

            string path = null;
            _stringFormatter.Deserialize(ref buffer, ref state, ref path);
            value = ActorPath.TryParse(path, out var actorPath) ? (T) actorPath : null;
        }
    }
}
