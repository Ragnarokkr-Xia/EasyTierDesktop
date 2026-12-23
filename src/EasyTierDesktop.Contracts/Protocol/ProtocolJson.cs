using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace EasyTierDesktop.Contracts.Protocol;

public static class ProtocolJson
{
    public static readonly JsonSerializerOptions Options = CreateOptions();

    public static readonly JsonElement EmptyObject =
        JsonDocument.Parse("{}").RootElement.Clone();

    public static JsonTypeInfo<T> TypeInfo<T>() =>
        ProtocolJsonContext.Default.GetTypeInfo(typeof(T)) as JsonTypeInfo<T>
        ?? throw new NotSupportedException(
            $"Type '{typeof(T).FullName}' is not registered in {nameof(ProtocolJsonContext)}.");

    public static JsonElement ToElement<T>(T value) =>
        JsonSerializer.SerializeToElement(value, TypeInfo<T>());

    public static T? FromElement<T>(JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return default;
        }

        return JsonSerializer.Deserialize(element, TypeInfo<T>());
    }

    public static byte[] ToUtf8Bytes<T>(T value, bool indented = false)
    {
        var typeInfo = TypeInfo<T>();
        if (!indented)
        {
            return JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            JsonSerializer.Serialize(writer, value, typeInfo);
        }

        return stream.ToArray();
    }

    public static string ToJsonString<T>(T value, bool indented = false) =>
        Encoding.UTF8.GetString(ToUtf8Bytes(value, indented));

    public static T? FromJsonString<T>(string json) =>
        JsonSerializer.Deserialize(json, TypeInfo<T>());

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            TypeInfoResolver = ProtocolJsonContext.Default,
        };
        return options;
    }
}
