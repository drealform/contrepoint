using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;

namespace WonderBuild.Core.Llm.Schemas;

public static class UnifiedToolRegistry
{
    private static readonly object _syncLock = new();

    /// <summary>Everything one registration produces, published in a single write so readers never see half of it.</summary>
    private sealed record Registry(IReadOnlyList<StructuredOutputSpec> Specs, AITool[] AiTools, IReadOnlyList<object> GeminiTools, string ManifestJson);

    private static Registry _registry = new(Array.Empty<StructuredOutputSpec>(), Array.Empty<AITool>(), Array.Empty<object>(), "[]");

    public static StructuredOutputSpec RequestFilesSpec => EnsureInitializedAndGet(0);
    public static StructuredOutputSpec SubmitPlanSpec => EnsureInitializedAndGet(1);
    public static StructuredOutputSpec StageSingleCodeSpec => EnsureInitializedAndGet(2);
    public static StructuredOutputSpec StageBatchCodeSpec => EnsureInitializedAndGet(3);

    public static IReadOnlyList<StructuredOutputSpec> AllSpecs
    {
        get
        {
            return EnsureInitialized().Specs;
        }
    }

    /// <summary>
    /// Deterministic JSON rendering of the static tool header (name, description, schema per tool, ordinal order).
    /// Used for diagnostics and byte/token accounting of segment T0.
    /// </summary>
    public static string ToolsManifestJson
    {
        get
        {
            return EnsureInitialized().ManifestJson;
        }
    }

    public static void RegisterSpecs(IReadOnlyList<StructuredOutputSpec> specs)
    {
        ArgumentNullException.ThrowIfNull(specs);

        lock (_syncLock)
        {
            var aiTools = new List<AITool>(specs.Count);
            var geminiDeclarations = new List<object>(specs.Count);
            var manifest = new List<object>(specs.Count);

            foreach (var spec in specs)
            {
                var rawSchema = spec.Schema;
                aiTools.Add(new SchemaCarrierTool(spec.ToolName, spec.ToolDescription, rawSchema));
                manifest.Add(new { name = spec.ToolName, description = spec.ToolDescription, parameters = rawSchema });

                var geminiSchema = ConvertToGeminiResponseSchema(rawSchema);
                geminiDeclarations.Add(new
                {
                    name = spec.ToolName,
                    description = spec.ToolDescription,
                    parameters = geminiSchema
                });
            }

            var geminiTools = new object[]
            {
                new Dictionary<string, object>
                {
                    ["functionDeclarations"] = geminiDeclarations
                }
            };
            Volatile.Write(ref _registry, new Registry(specs, aiTools.ToArray(), geminiTools, JsonSerializer.Serialize(manifest)));
        }
    }

    /// <summary>
    /// The registered tools. Their descriptions come from the prompt catalog, so the orchestration layer registers them
    /// once the prompts are loaded and again after every reload (OrchestrationToolRegistration).
    /// </summary>
    private static Registry EnsureInitialized()
    {
        var current = Volatile.Read(ref _registry);
        return current.Specs.Count > 0
            ? current
            : throw new InvalidOperationException("[UnifiedToolRegistry] No tool specs are registered: the prompts are not loaded yet.");
    }

    private static StructuredOutputSpec EnsureInitializedAndGet(int index)
    {
        return EnsureInitialized().Specs[index];
    }

    public static void ApplyUnifiedTools(ChatOptions chatOptions, string? targetToolName)
    {
        ArgumentNullException.ThrowIfNull(chatOptions);

        chatOptions.Tools = EnsureInitialized().AiTools;
        chatOptions.ToolMode = !string.IsNullOrWhiteSpace(targetToolName)
            ? ChatToolMode.RequireSpecific(targetToolName)
            : ChatToolMode.None;
        chatOptions.AllowMultipleToolCalls = false;
    }

    /// <summary>
    /// Every tool, with a call required: to <paramref name="targetToolName"/> only, or with null to any of them (the
    /// prompt names the one to call; LlmRequest.AnyTool).
    /// </summary>
    public static void ApplyUnifiedToolsGemini(Dictionary<string, object> payload, string? targetToolName)
    {
        ArgumentNullException.ThrowIfNull(payload);

        payload["tools"] = EnsureInitialized().GeminiTools;
        payload["toolConfig"] = string.IsNullOrWhiteSpace(targetToolName)
            ? new { functionCallingConfig = (object)new { mode = "ANY" } }
            : new { functionCallingConfig = (object)new { mode = "ANY", allowedFunctionNames = new[] { targetToolName } } };
    }

    /// <summary>
    /// Converts a JSON Schema into Gemini's OpenAPI subset, which has no $ref. References are inlined by resolving them
    /// as JSON pointers against the root: schema generators emit both "#/$defs/X" and pointers to the first inline
    /// occurrence of a reused type (e.g. "#/properties/options/items/properties/changes/items").
    /// </summary>
    public static object ConvertToGeminiResponseSchema(JsonElement schema) =>
        ConvertSchemaNode(schema, new SchemaConversionContext(schema));

    private sealed record SchemaConversionContext(JsonElement Root)
    {
        public HashSet<string> ExpandingRefs { get; } = new(StringComparer.Ordinal);
    }

    private static object ConvertSchemaNode(JsonElement schema, SchemaConversionContext context)
    {
        if (schema.ValueKind == JsonValueKind.True) return new Dictionary<string, object> { ["type"] = "string" };
        if (schema.ValueKind != JsonValueKind.Object) return new Dictionary<string, object>();

        if (schema.TryGetProperty("$ref", out var refProperty) && refProperty.GetString() is { Length: > 0 } reference)
        {
            if (!TryResolvePointer(context.Root, reference, out var target))
            {
                throw new InvalidOperationException($"Schema reference '{reference}' cannot be resolved for Gemini conversion.");
            }

            // A self-referencing type cannot be inlined; Gemini gets an open object at the recursion point.
            if (!context.ExpandingRefs.Add(reference)) return new Dictionary<string, object> { ["type"] = "object" };
            try
            {
                return ConvertSchemaNode(target, context);
            }
            finally
            {
                context.ExpandingRefs.Remove(reference);
            }
        }

        if (schema.TryGetProperty("anyOf", out var anyOf) || schema.TryGetProperty("oneOf", out anyOf))
        {
            var nonNullBranch = TryExtractNonNullBranch(anyOf);
            if (nonNullBranch.ValueKind != JsonValueKind.Undefined)
            {
                return ConvertSchemaNode(nonNullBranch, context);
            }
        }

        var result = new Dictionary<string, object?>();

        foreach (var property in schema.EnumerateObject())
        {
            switch (property.Name)
            {
                case "type":
                    var typeName = GetGeminiType(property.Value);
                    if (!string.IsNullOrEmpty(typeName)) result["type"] = typeName;
                    break;
                case "properties":
                    result["properties"] = ConvertProperties(property.Value, context);
                    break;
                case "items":
                    result["items"] = ConvertSchemaNode(property.Value, context);
                    break;
                case "required":
                    result["required"] = ToStringArray(property.Value);
                    break;
                case "enum":
                    result["enum"] = ToStringArray(property.Value);
                    break;
                case "description":
                case "format":
                    result[property.Name] = property.Value.GetString();
                    break;
                case "nullable":
                    result[property.Name] = property.Value.GetBoolean();
                    break;
                case "minLength":
                case "maxLength":
                case "minItems":
                case "maxItems":
                case "minimum":
                case "maximum":
                    result[property.Name] = ToScalar(property.Value);
                    break;
            }
        }

        return result;
    }

    private static Dictionary<string, object> ConvertProperties(JsonElement properties, SchemaConversionContext context)
    {
        var result = new Dictionary<string, object>();
        if (properties.ValueKind != JsonValueKind.Object) return result;

        foreach (var prop in properties.EnumerateObject())
        {
            result[prop.Name] = ConvertSchemaNode(prop.Value, context);
        }

        return result;
    }

    /// <summary>
    /// Resolves a local JSON pointer ("#", "#/a/b/0", with ~0/~1 escapes) against the root schema. Shared with
    /// JsonSchemaRefInliner.
    /// </summary>
    internal static bool TryResolvePointer(JsonElement root, string reference, out JsonElement target)
    {
        target = root;
        if (reference == "#") return true;
        if (!reference.StartsWith("#/", StringComparison.Ordinal)) return false;

        foreach (var rawToken in reference[2..].Split('/'))
        {
            var token = Uri.UnescapeDataString(rawToken).Replace("~1", "/").Replace("~0", "~");
            if (target.ValueKind == JsonValueKind.Object && target.TryGetProperty(token, out var child))
            {
                target = child;
            }
            else if (target.ValueKind == JsonValueKind.Array && int.TryParse(token, out var index) && index >= 0 && index < target.GetArrayLength())
            {
                target = target[index];
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    private static JsonElement TryExtractNonNullBranch(JsonElement anyOf)
    {
        if (anyOf.ValueKind != JsonValueKind.Array || anyOf.GetArrayLength() != 2) return default;
        var first = anyOf[0];
        var second = anyOf[1];

        if (IsNullType(first)) return second;
        if (IsNullType(second)) return first;
        return default;
    }

    private static bool IsNullType(JsonElement schema)
    {
        return schema.ValueKind == JsonValueKind.Object
            && schema.TryGetProperty("type", out var type)
            && type.ValueKind == JsonValueKind.String
            && type.GetString() == "null";
    }

    private static string? GetGeminiType(JsonElement type)
    {
        if (type.ValueKind == JsonValueKind.String)
        {
            return type.GetString() switch
            {
                "null" => null,
                "boolean" => "boolean",
                "integer" => "integer",
                "number" => "number",
                "string" => "string",
                "array" => "array",
                "object" => "object",
                _ => null
            };
        }

        if (type.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in type.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() != "null")
                {
                    return GetGeminiType(item);
                }
            }
        }

        return null;
    }

    private static List<string> ToStringArray(JsonElement element)
    {
        var result = new List<string>();
        if (element.ValueKind != JsonValueKind.Array) return result;

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String) result.Add(item.GetString() ?? string.Empty);
        }

        return result;
    }

    private static object ToScalar(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Number => element.TryGetInt32(out var intVal) ? (object)intVal : element.GetDouble(),
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => element.GetRawText()
        };
    }

    private sealed class SchemaCarrierTool : AIFunction
    {
        private readonly JsonElement _schema;

        public SchemaCarrierTool(string name, string description, JsonElement schema)
        {
            Name = name;
            Description = description;
            _schema = schema;
        }

        public override string Name { get; }
        public override string Description { get; }
        public override JsonElement JsonSchema => _schema;

        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            throw new NotSupportedException($"SchemaCarrierTool '{Name}' is a structured schema carrier and does not support local invocation.");
        }
    }
}