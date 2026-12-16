using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

[assembly: InternalsVisibleTo("TownSuite.WorkQueues.Postgres")]
[assembly: InternalsVisibleTo("TownSuite.WorkQueues.Redis")]
[assembly: InternalsVisibleTo("TownSuite.WorkQueues.SqlServer")]
[assembly: InternalsVisibleTo("TownSuite.WorkQueues.Sqlite")]
[assembly: InternalsVisibleTo("TownSuite.WorkQueues.Testing")]

namespace TownSuite.WorkQueues;

/// <summary>
/// Deserializes JSON payloads written by either the current System.Text.Json serializer
/// or the legacy Newtonsoft.Json TypeNameHandling.All format used in v1.x.
///
/// For most payloads (POCOs, nested objects) System.Text.Json handles the old format
/// automatically by ignoring the "$type" property. The one exception is collections:
/// Newtonsoft serialised them as {"$type":"...","$values":[...]} rather than a plain
/// JSON array, at the root and in any property that holds a collection. This helper
/// detects that wrapper at any depth and replaces it with the array before deserialising,
/// so existing queued messages are not lost on upgrade.
/// </summary>
internal static class LegacyJsonDeserializer
{
    internal static T? Deserialize<T>(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json);
        }
        catch (JsonException) when (json.Contains("\"$type\"") && json.Contains("\"$values\""))
        {
            return (T?)ExtractValues(json, typeof(T));
        }
    }

    internal static object? Deserialize(string json, Type type)
    {
        try
        {
            return JsonSerializer.Deserialize(json, type);
        }
        catch (JsonException) when (json.Contains("\"$type\"") && json.Contains("\"$values\""))
        {
            return ExtractValues(json, type);
        }
    }

    private static object? ExtractValues(string json, Type type)
    {
        var unwrapped = Unwrap(JsonNode.Parse(json));
        return unwrapped == null ? null : JsonSerializer.Deserialize(unwrapped.ToJsonString(), type);
    }

    // Replaces every {"$type":…,"$values":[…]} wrapper with its array, at any depth.
    private static JsonNode? Unwrap(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj when obj.TryGetPropertyValue("$values", out var values) && values is JsonArray wrapped:
                obj.Remove("$values");
                return Unwrap(wrapped);

            case JsonObject obj:
                foreach (var name in obj.Select(p => p.Key).ToArray())
                {
                    var child = obj[name];
                    var unwrapped = Unwrap(child);
                    if (!ReferenceEquals(child, unwrapped)) obj[name] = unwrapped;
                }
                return obj;

            case JsonArray array:
                for (int i = 0; i < array.Count; i++)
                {
                    var child = array[i];
                    var unwrapped = Unwrap(child);
                    if (!ReferenceEquals(child, unwrapped)) array[i] = unwrapped;
                }
                return array;

            default:
                return node;
        }
    }
}
