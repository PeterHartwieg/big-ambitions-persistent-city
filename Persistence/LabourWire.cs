using System;
using Newtonsoft.Json;
using PersistentCity.Core;

namespace PersistentCity.Persistence
{
    public static partial class SaveCodec
    {
        private sealed class LabourConverter : JsonConverter<LabourMarketState>
        {
            internal static LabourMarketState Read(string wire)
            {
                try { return LabourMarketState.FromWire(wire); }
                catch (FormatException) { throw new SaveValidationException("Invalid labour market."); }
            }

            public override void WriteJson(JsonWriter writer, LabourMarketState? value, JsonSerializer serializer)
                => writer.WriteValue(value!.ToWire());

            public override LabourMarketState ReadJson(JsonReader reader, Type type, LabourMarketState? value, bool existing, JsonSerializer serializer)
                => reader.TokenType == JsonToken.String ? Read((string)reader.Value!) : throw new SaveValidationException("Invalid labour market.");
        }
    }
}
