using System.Globalization;
using System.Text;
using System.Text.Json;
using MongoDB.Bson;

namespace WasteCaseIntakeProcessor.Staging;

/// <summary>
/// Turns a source record's JSON into the BSON staged as its payload, and back, without changing it: field order kept,
/// numbers with a fraction as decimals (so <c>87.30</c> stays <c>87.30</c>), and no Mongo extended JSON either way.
/// </summary>
public static class StagedPayload
{
    /// <summary>The BSON to stage for a JSON object.</summary>
    public static BsonDocument FromJson(JsonElement json) =>
        json.ValueKind == JsonValueKind.Object
            ? (BsonDocument)ToBson(json)
            : throw new ArgumentException("A staged payload must be a JSON object.", nameof(json));

    /// <summary>The JSON a staged payload was made from.</summary>
    public static string ToJson(BsonDocument payload)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
            Write(writer, payload);

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static BsonValue ToBson(JsonElement json) =>
        json.ValueKind switch
        {
            JsonValueKind.Object => new BsonDocument(
                json.EnumerateObject().Select(property => new BsonElement(property.Name, ToBson(property.Value)))
            ),
            JsonValueKind.Array => new BsonArray(json.EnumerateArray().Select(ToBson)),
            JsonValueKind.String => new BsonString(json.GetString()),
            JsonValueKind.Number => Number(json),
            JsonValueKind.True => BsonBoolean.True,
            JsonValueKind.False => BsonBoolean.False,
            _ => BsonNull.Value,
        };

    private static BsonValue Number(JsonElement json)
    {
        if (json.TryGetInt32(out var int32))
            return new BsonInt32(int32);
        if (json.TryGetInt64(out var int64))
            return new BsonInt64(int64);
        if (decimal.TryParse(json.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            return new BsonDecimal128(number);

        return new BsonDouble(json.GetDouble());
    }

    private static void Write(Utf8JsonWriter writer, BsonValue value)
    {
        switch (value.BsonType)
        {
            case BsonType.Document:
                writer.WriteStartObject();
                foreach (var element in value.AsBsonDocument)
                {
                    writer.WritePropertyName(element.Name);
                    Write(writer, element.Value);
                }
                writer.WriteEndObject();
                break;
            case BsonType.Array:
                writer.WriteStartArray();
                foreach (var item in value.AsBsonArray)
                    Write(writer, item);
                writer.WriteEndArray();
                break;
            case BsonType.String:
                writer.WriteStringValue(value.AsString);
                break;
            case BsonType.Int32:
                writer.WriteNumberValue(value.AsInt32);
                break;
            case BsonType.Int64:
                writer.WriteNumberValue(value.AsInt64);
                break;
            case BsonType.Decimal128:
                writer.WriteNumberValue(value.AsDecimal);
                break;
            case BsonType.Double:
                writer.WriteNumberValue(value.AsDouble);
                break;
            case BsonType.Boolean:
                writer.WriteBooleanValue(value.AsBoolean);
                break;
            case BsonType.Null:
                writer.WriteNullValue();
                break;
            default:
                throw new NotSupportedException($"A staged payload can't hold BSON {value.BsonType}.");
        }
    }
}
