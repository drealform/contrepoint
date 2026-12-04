using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WonderBuild.Core.Orchestration.Pipelines;

/// <summary>
/// Repairs a change set whose <c>changes</c> list holds option-shaped wrappers instead of changes, which Claude Haiku
/// sent twice on 2026-11-25: <c>"changes": [{"id","title","options","changes": [...]}]</c>. Parsed as is, the wrapper
/// becomes one change without a file, or, since the answer parser keeps the JSON object with the most changes, the inner
/// wrapper wins and the plan loses its notes and risks. A single wrapper's changes become the plan's changes; with more
/// wrappers, each becomes an alternative (the first recommended); options nested in a wrapper join the plan's options.
/// </summary>
public static class ChangeListShapeRepair
{
    /// <summary>
    /// <paramref name="json"/> with the wrappers repaired, or unchanged when it is not one JSON object or has none.
    /// <paramref name="repaired"/> counts the wrappers.
    /// </summary>
    public static string Repair(string json, out int repaired)
    {
        repaired = 0;
        if (string.IsNullOrWhiteSpace(json)) return json;
        try
        {
            return RepairCore(json, out repaired);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or FormatException or ArgumentException)
        {
            // Never worse than no repair: the caller parses the answer as it came.
            Serilog.Log.Warning(ex, "[PHASE 1] The change-list repair failed; the answer is parsed as it came.");
            repaired = 0;
            return json;
        }
    }

    private static string RepairCore(string json, out int repaired)
    {
        repaired = 0;

        JsonObject? root;
        try
        {
            root = JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return json;
        }

        if (root?["changes"] is not JsonArray changes) return json;
        var wrappers = changes.OfType<JsonObject>().Where(IsWrapper).ToList();
        if (wrappers.Count == 0) return json;

        var options = root["options"] as JsonArray ?? new JsonArray();
        bool hadOptions = options.Count > 0;
        var plainChanges = changes.Where(c => c is not JsonObject o || !IsWrapper(o)).Select(Clone).ToList();
        bool flatten = wrappers.Count == 1 && !hadOptions;

        var directChanges = new JsonArray(plainChanges.ToArray());
        for (int i = 0; i < wrappers.Count; i++)
        {
            var wrapper = wrappers[i];
            if (wrapper["options"] is JsonArray nestedOptions)
            {
                foreach (var option in nestedOptions) options.Add(Clone(option));
            }

            if (wrapper["changes"] is not JsonArray inner || inner.Count == 0) continue;
            if (flatten)
            {
                foreach (var change in inner) directChanges.Add(Clone(change));
                continue;
            }

            options.Add(new JsonObject
            {
                ["id"] = Text(wrapper["id"]) ?? $"option-{i + 1}",
                ["title"] = Text(wrapper["title"]) ?? Text(wrapper["id"]) ?? $"Option {i + 1}",
                ["description"] = Text(wrapper["description"]) ?? string.Empty,
                ["recommended"] = !hadOptions && i == 0,
                ["changes"] = Clone(inner),
            });
        }

        root["changes"] = directChanges;
        if (options.Count > 0) root["options"] = options is { Parent: null } ? options : Clone(options);
        repaired = wrappers.Count;
        return root.ToJsonString();
    }

    /// <summary>An entry of the change list that is not a change: no path, and a list of changes or options of its own.</summary>
    private static bool IsWrapper(JsonObject item) =>
        !item.ContainsKey("path")
        && (item["changes"] is JsonArray || item["options"] is JsonArray || (item.ContainsKey("changes") && item.ContainsKey("options")));

    private static JsonNode? Clone(JsonNode? node) => node?.DeepClone();

    /// <summary>A scalar as text (a number id as its digits); null for null, objects and arrays.</summary>
    private static string? Text(JsonNode? node) => node is JsonValue value
        ? (value.TryGetValue(out string? text) ? text : value.ToJsonString())
        : null;
}
