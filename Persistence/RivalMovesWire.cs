using System;
using Newtonsoft.Json;
using PersistentCity.Core;

namespace PersistentCity.Persistence
{
    public static partial class SaveCodec
    {
        private sealed class RivalMovesConverter : JsonConverter<RivalMoves>
        {
            internal static RivalMoves Read(string wire)
            {
                try { return RivalMoves.FromWire(wire); }
                catch (FormatException) { throw new SaveValidationException("Invalid rival moves."); }
            }
            public override void WriteJson(JsonWriter writer, RivalMoves? value, JsonSerializer serializer) => writer.WriteValue(value!.ToWire());
            public override RivalMoves ReadJson(JsonReader reader, Type type, RivalMoves? value, bool existing, JsonSerializer serializer)
                => reader.TokenType == JsonToken.String ? Read((string)reader.Value!) : throw new SaveValidationException("Invalid rival moves.");
        }
    }
}
