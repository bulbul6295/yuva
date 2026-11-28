using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Yuva;

internal sealed class BlockedSitesConverter : JsonConverter<string[]>
{
    public override string[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var value = document.RootElement;
        IEnumerable<JsonElement> rows = value.ValueKind switch
        {
            JsonValueKind.Array => value.EnumerateArray(),
            JsonValueKind.Object => value.EnumerateObject()
                .Where(entry => int.TryParse(entry.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < 20)
                .OrderBy(entry => int.Parse(entry.Name, CultureInfo.InvariantCulture))
                .Select(entry => entry.Value),
            _ => []
        };
        return CanonicalSites(rows.Select(row => row.ValueKind == JsonValueKind.String ? row.GetString() : null));
    }

    public override void Write(Utf8JsonWriter writer, string[] value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var host in CanonicalSites(value))
            writer.WriteStringValue(host);
        writer.WriteEndArray();
    }

    public static string[] CanonicalSites(IEnumerable<string?> sources) => sources
        .OfType<string>().Where(IsCanonicalHost).Distinct(StringComparer.Ordinal).Take(20).ToArray();

    private static bool IsCanonicalHost(string host)
    {
        if (host.Length is < 3 or > 253)
            return false;
        var labels = host.Split('.');
        return labels.Length > 1 && labels[^1].Any(char.IsAsciiLetterLower) && labels.All(label =>
            label.Length is >= 1 and <= 63 && label[0] != '-' && label[^1] != '-' &&
            label.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-'));
    }
}
