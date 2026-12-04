using System;
using System.Collections.Generic;
using System.Text.Json;

namespace WonderBuild.Core.Llm.Schemas;

internal static class JsonSchemaRefInliner
{
    public static JsonElement Inline(JsonElement schema)
    {
        var definitions = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        CollectDefinitions(schema, definitions);

        var inlined = InlineNode(schema, definitions, new HashSet<string>(StringComparer.Ordinal));
        return JsonDocument.Parse(JsonSerializer.Serialize(inlined)).RootElement;
    }

    private static void CollectDefinitions(JsonElement schema, Dictionary<string, JsonElement> definitions)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (schema.TryGetProperty("$defs", out var defs))
        {
            foreach (var property in defs.EnumerateObject())
            {
                definitions[property.Name] = property.Value;
            }
        }

        if (schema.TryGetProperty("definitions", out var legacyDefs))
        {
            foreach (var property in legacyDefs.EnumerateObject())
            {
                definitions[property.Name] = property.Value;
            }
        }
    }

    private static object? InlineNode(JsonElement schema, Dictionary<string, JsonElement> definitions, HashSet<string> resolvingRefs)
    {
        if (schema.ValueKind == JsonValueKind.True || schema.ValueKind == JsonValueKind.False)
        {
            return schema.GetBoolean();
        }

        if (schema.ValueKind == JsonValueKind.String)
        {
            return schema.GetString();
        }

        if (schema.ValueKind == JsonValueKind.Number)
        {
            return JsonValueToObject(schema);
        }

        if (schema.ValueKind == JsonValueKind.Array)
        {
            var list = new List<object?>();
            foreach (var item in schema.EnumerateArray())
            {
                list.Add(InlineNode(item, definitions, resolvingRefs));
            }
            return list;
        }

        if (schema.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (schema.TryGetProperty("$ref", out var refProperty))
        {
            var reference = refProperty.GetString();
            if (!string.IsNullOrEmpty(reference))
            {
                var segmentIndex = reference.LastIndexOf('/');
                var key = segmentIndex >= 0 ? reference.Substring(segmentIndex + 1) : reference;

                if (definitions.TryGetValue(key, out var definition) && resolvingRefs.Add(key))
                {
                    var inlined = InlineNode(definition, definitions, resolvingRefs);
                    resolvingRefs.Remove(key);
                    return inlined;
                }
            }

            return new Dictionary<string, object?>();
        }

        var result = new Dictionary<string, object?>();

        foreach (var property in schema.EnumerateObject())
        {
            if (property.Name == "$defs" || property.Name == "definitions")
            {
                continue;
            }

            result[property.Name] = InlineNode(property.Value, definitions, resolvingRefs);
        }

        return result;
    }

    private static object JsonValueToObject(JsonElement element)
    {
        if (element.TryGetInt32(out var intValue))
        {
            return intValue;
        }

        if (element.TryGetInt64(out var longValue))
        {
            return longValue;
        }

        if (element.TryGetDouble(out var doubleValue))
        {
            return doubleValue;
        }

        return element.GetRawText();
    }
}
