using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace WonderBuild.Hands.Host.Rpc;

/// <summary>
/// A request's params, read as VS Code Hands reads them: a required value that is missing, null, blank or an empty
/// array is -32602; an optional value of the wrong type is treated as absent.
/// </summary>
public readonly struct RpcParams
{
    private readonly JsonElement _params;

    public RpcParams(JsonElement? @params)
    {
        _params = @params is { ValueKind: JsonValueKind.Object } p ? p : default;
    }

    public JsonElement Raw => _params;

    public bool IsObject => _params.ValueKind == JsonValueKind.Object;

    public JsonElement? Get(string name) =>
        IsObject && _params.TryGetProperty(name, out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            ? value
            : null;

    public string? OptionalString(string name) => Get(name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public bool OptionalBool(string name) => Get(name) is { ValueKind: JsonValueKind.True };

    public string RequireString(string name)
    {
        var value = OptionalString(name);
        if (string.IsNullOrWhiteSpace(value)) throw RpcException.MissingParameter(name);
        return value!;
    }

    public IReadOnlyList<string> RequireStringArray(string name)
    {
        if (Get(name) is not { ValueKind: JsonValueKind.Array } array || array.GetArrayLength() == 0) throw RpcException.MissingParameter(name);
        return array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();
    }
}
