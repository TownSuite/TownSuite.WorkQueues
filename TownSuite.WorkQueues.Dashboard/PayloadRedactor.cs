using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace TownSuite.WorkQueues.Dashboard;

/// <summary>How much of a payload a viewer is shown.</summary>
internal enum PayloadView
{
    /// <summary>Field names only; every value is masked.</summary>
    FieldNames,
    /// <summary>Values, with personal data masked.</summary>
    Values,
    /// <summary>Everything.</summary>
    Full
}

/// <summary>
/// Masks a stored JSON payload for display. It fails closed: anything it cannot match to a
/// property that is known not to hold personal data is masked.
/// </summary>
internal static class PayloadRedactor
{
    public const string Mask = "•••";

    public static JsonNode? Redact(string payload, Type? messageType, PayloadView view)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(payload); }
        catch (JsonException) { return JsonValue.Create("(the payload is not valid JSON)"); }

        return view switch
        {
            PayloadView.Full => root,
            // Without the type there is no telling which properties hold personal data.
            PayloadView.Values when messageType != null => MaskPersonal(root, messageType),
            _ => MaskAll(root)
        };
    }

    /// <summary>Reads a top-level string or GUID property by name, ignoring case.</summary>
    public static string? TopLevelValue(string payload, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                return property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString(),
                    JsonValueKind.Number => property.Value.GetRawText(),
                    _ => null
                };
            }
        }
        catch (JsonException) { }
        return null;
    }

    private static JsonNode? MaskAll(JsonNode? node) => node switch
    {
        null => null,
        JsonObject obj => new JsonObject(obj.Select(p => KeyValuePair.Create(p.Key, MaskAll(p.Value)))),
        JsonArray array => new JsonArray(array.Select(MaskAll).ToArray()),
        _ => JsonValue.Create(Mask)
    };

    private static JsonNode? MaskPersonal(JsonNode? node, Type? type)
    {
        if (node == null) return null;
        type = type == null ? null : Nullable.GetUnderlyingType(type) ?? type;

        switch (node)
        {
            case JsonObject obj:
                if (type != null && DictionaryValueType(type) is { } valueType)
                    return new JsonObject(obj.Select(p => KeyValuePair.Create(p.Key, MaskPersonal(p.Value, valueType))));
                if (type == null || !IsPlainObject(type)) return MaskAll(obj);

                var result = new JsonObject();
                foreach (var (name, value) in obj)
                {
                    // "$type" is the type annotation written by v1.x of the library, not data.
                    if (name == "$type") { result[name] = value?.DeepClone(); continue; }

                    var property = FindProperty(type, name);
                    result[name] = property == null || IsPersonal(type, property)
                        ? MaskSubtree(value)
                        : MaskPersonal(value, property.PropertyType);
                }
                return result;

            case JsonArray array:
                var elementType = type == null ? null : ElementType(type);
                return new JsonArray(array.Select(item => MaskPersonal(item, elementType)).ToArray());

            default:
                // A value is shown only when its declared type is a simple one.
                return type != null && IsSimple(type) ? node.DeepClone() : JsonValue.Create(Mask);
        }
    }

    // A masked property shows that it had a value, not what or how much.
    private static JsonNode? MaskSubtree(JsonNode? value) => value == null ? null : JsonValue.Create(Mask);

    private static PropertyInfo? FindProperty(Type type, string jsonName)
    {
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        return properties.FirstOrDefault(p => JsonName(p) == jsonName)
            ?? properties.FirstOrDefault(p => JsonName(p).Equals(jsonName, StringComparison.OrdinalIgnoreCase));
    }

    private static string JsonName(PropertyInfo property) =>
        property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name;

    // The attribute may sit on the property or, for a positional record, on the constructor parameter.
    private static bool IsPersonal(Type type, PropertyInfo property) =>
        property.IsDefined(typeof(PersonalDataAttribute), inherit: true)
        || type.GetConstructors().SelectMany(c => c.GetParameters()).Any(p =>
            string.Equals(p.Name, property.Name, StringComparison.OrdinalIgnoreCase)
            && p.IsDefined(typeof(PersonalDataAttribute), inherit: true));

    private static bool IsSimple(Type type) =>
        type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(Guid)
        || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan)
        || type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(Uri);

    private static bool IsPlainObject(Type type) =>
        !IsSimple(type) && type != typeof(object) && !typeof(IEnumerable).IsAssignableFrom(type)
        && !typeof(JsonNode).IsAssignableFrom(type) && type != typeof(JsonElement) && type != typeof(JsonDocument);

    private static Type? ElementType(Type type)
    {
        if (type == typeof(string)) return null;
        if (type.IsArray) return type.GetElementType();
        return EnumerableInterfaces(type)
            .Where(i => i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            .Select(i => i.GetGenericArguments()[0])
            .FirstOrDefault();
    }

    private static Type? DictionaryValueType(Type type) =>
        EnumerableInterfaces(type)
            .Where(i => i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            .Select(i => i.GetGenericArguments()[0])
            .Where(pair => pair.IsGenericType && pair.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)
                           && pair.GetGenericArguments()[0] == typeof(string))
            .Select(pair => pair.GetGenericArguments()[1])
            .FirstOrDefault();

    private static IEnumerable<Type> EnumerableInterfaces(Type type) =>
        (type.IsInterface ? new[] { type } : Array.Empty<Type>()).Concat(type.GetInterfaces()).Where(i => i.IsGenericType);
}
