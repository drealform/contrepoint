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

        var inlined = InlineNode(schema, schema, definitions, new HashSet<string>(StringComparer.Ordinal));
        return JsonDocument.Parse(JsonSerializer.Serialize(inlined)).RootElement;
    }

    /// <summary>
    /// The schema a reference points to. References are JSON pointers against the root: schema generators emit both
    /// "#/$defs/X" and pointers to the first inline occurrence of a reused type (UnifiedToolRegistry.ConvertToGeminiResponseSchema).
    /// A reference that is no pointer into the root falls back to a root definition of its last segment's name.
    /// </summary>
    private static bool TryResolveReference(JsonElement root, Dictionary<string, JsonElement> definitions, string reference, out JsonElement target)
    {
        if (UnifiedToolRegistry.TryResolvePointer(root, reference, out target)) return true;

        var segmentIndex = reference.LastIndexOf('/');
        var key = segmentIndex >= 0 ? reference.Substring(segmentIndex + 1) : reference;
        return definitions.TryGetValue(key, out target);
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

    private static object? InlineNode(JsonElement schema, JsonElement root, Dictionary<string, JsonElement> definitions, HashSet<string> resolvingRefs)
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
                list.Add(InlineNode(item, root, definitions, resolvingRefs));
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
            // A reference already being expanded is a cycle: it ends in an open schema at the recursion point.
            if (!string.IsNullOrEmpty(reference)
                && TryResolveReference(root, definitions, reference, out var target)
                && resolvingRefs.Add(reference))
            {
                var inlined = InlineNode(target, root, definitions, resolvingRefs);
                resolvingRefs.Remove(reference);
                return inlined;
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

            result[property.Name] = InlineNode(property.Value, root, definitions, resolvingRefs);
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
