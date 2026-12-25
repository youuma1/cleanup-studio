using System;
using System.Linq;
using System.Text.Json;
namespace CleanupStudio;

internal sealed class LegacyJson
{
    internal static readonly JsonSerializerOptions Options = new() { AllowDuplicateProperties = false, PropertyNameCaseInsensitive = true };
    public int MaxJsonLength { get; set; } = 2097152;
    public static string Serialize(object value) => JsonSerializer.Serialize(value, Options);
    public T Deserialize<T>(string text)
    {
        if (text.Length > MaxJsonLength) throw new ArgumentException("JSON exceeds max length.", nameof(text));
        try
        {
            if (typeof(T) == typeof(object[])) return (T)DeserializeObject(text);
            return JsonSerializer.Deserialize<T>(text, Options);
        }
        catch (JsonException ex) { throw new ArgumentException("Invalid JSON", ex); }
    }
    public object DeserializeObject(string text) => ConvertValue(Deserialize<JsonElement>(text));
    static object ConvertValue(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().ToDictionary(p => p.Name, p => ConvertValue(p.Value)),
        JsonValueKind.Array => e.EnumerateArray().Select(ConvertValue).ToArray(),
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.GetInt64(),
        JsonValueKind.Null => null,
        _ => e.GetBoolean()
    };
}
internal enum WindowMode { Normal, Minimized, Maximized }
