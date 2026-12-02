using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Prs.Api.Services;

/// <summary>Accepts times as "09:52" or "09:52:00" (forms and apps send both); writes "HH:mm:ss".</summary>
public sealed class LenientTimeOnlyConverter : JsonConverter<TimeOnly>
{
    private static readonly string[] Formats = ["HH:mm:ss", "HH:mm", "H:mm", "HH:mm:ss.FFFFFFF"];

    public override TimeOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        TimeOnly.TryParseExact(reader.GetString(), Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t : throw new JsonException("Times look like 09:30.");

    public override void Write(Utf8JsonWriter writer, TimeOnly value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
}
