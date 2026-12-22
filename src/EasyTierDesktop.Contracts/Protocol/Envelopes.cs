using System.Text.Json;
using System.Text.Json.Serialization;

namespace EasyTierDesktop.Contracts.Protocol;

public sealed class RequestEnvelope
{
    public string Kind { get; set; } = "req";
    public long Id { get; set; }
    public string Op { get; set; } = "";
    public JsonElement Payload { get; set; } = ProtocolJson.EmptyObject;
}

public sealed class ResponseEnvelope
{
    public string Kind { get; set; } = "res";
    public long Id { get; set; }
    public bool Ok { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Payload { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ErrorPayload? Error { get; set; }
}

public sealed class EventEnvelope
{
    public string Kind { get; set; } = "evt";
    public string Topic { get; set; } = "";
    public JsonElement Payload { get; set; } = ProtocolJson.EmptyObject;
}

public sealed class ErrorPayload
{
    public string Code { get; set; } = "";
    public string Message { get; set; } = "";
}
