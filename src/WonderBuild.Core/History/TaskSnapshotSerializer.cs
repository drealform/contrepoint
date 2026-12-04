using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Serilog;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.History;

public static class TaskSnapshotSerializer
{
    /// <summary>2: one MutationAction per mutation (version 1 used Replace/Delete plus IsFullSymbol/IsFileLevel).</summary>
    public const int CurrentSchemaVersion = 2;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string Serialize(TaskGraphSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return JsonSerializer.Serialize(snapshot, Options);
    }

    public static TaskGraphSnapshot? Deserialize(string json, int schemaVersion = CurrentSchemaVersion)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        if (schemaVersion < CurrentSchemaVersion)
        {
            json = MigrateLegacyActions(json);
        }

        return JsonSerializer.Deserialize<TaskGraphSnapshot>(json, Options);
    }

    /// <summary>
    /// Rewrites version-1 targets (Action + IsFullSymbol + IsFileLevel) to the single action, and gives file-level code
    /// the file name as its symbol. Overlays take the action of their target, matched by scope and id, since ids are
    /// unique only within the direct targets or one alternative. A version-1 Replace whose overlay has no code and was
    /// dispatched ran as a deletion (empty code used to delete), so it becomes the matching Delete action.
    /// </summary>
    internal static string MigrateLegacyActions(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject root) return json;

        var targets = new Dictionary<(string Scope, string Id), LegacyTarget>(ScopedKeyComparer.Instance);
        foreach (var (scope, target) in TargetsOf(root))
        {
            bool wholeSymbol = ReadBool(target, "IsFullSymbol");
            bool fileLevel = ReadBool(target, "IsFileLevel");
            string? rawAction = ReadString(target, "Action");
            var action = ParseOrDefault(rawAction, wholeSymbol, "target");

            target["Action"] = action.ToString();
            target.Remove("IsFullSymbol");
            target.Remove("IsFileLevel");

            string? filePath = ReadString(target, "FilePath");
            if (fileLevel && !action.IsFileOperation() && filePath != null && !MutationActions.IsFileScope(ReadString(target, "TargetSymbol"), filePath))
            {
                target["TargetSymbol"] = Path.GetFileName(filePath);
            }

            if (ReadString(target, "Id") is { } id) targets[(scope, id)] = new LegacyTarget(action, wholeSymbol, IsLegacyReplace(rawAction));
        }

        if (root["Mutations"] is JsonArray overlays)
        {
            foreach (var overlay in overlays.OfType<JsonObject>())
            {
                string scope = NormalizeScope(ReadString(overlay, "ScopeId"));
                string? id = ReadString(overlay, "MutationId");
                string? rawAction = ReadString(overlay, "Action");

                MutationAction action;
                bool wholeSymbol;
                bool legacyReplace;
                if (id != null && targets.TryGetValue((scope, id), out var target))
                {
                    action = target.Action;
                    wholeSymbol = target.WholeSymbol;
                    legacyReplace = target.WasReplace || IsLegacyReplace(rawAction);
                }
                else
                {
                    action = ParseOrDefault(rawAction, false, "overlay");
                    wholeSymbol = false;
                    legacyReplace = IsLegacyReplace(rawAction);
                }

                if (legacyReplace && string.IsNullOrWhiteSpace(ReadString(overlay, "ReplacementCode")) && !action.IsFileOperation()
                    && WasDispatched(overlay))
                {
                    action = wholeSymbol || action.IsWholeSymbol() ? MutationAction.DeleteSymbol : MutationAction.DeleteBlock;
                }

                overlay["Action"] = action.ToString();
            }
        }

        return root.ToJsonString();
    }

    /// <summary>
    /// Whether a code-less version-1 overlay was really sent to the editor (and so ran as a deletion). A pending one may
    /// never have been generated, and a failed one has no code because generation failed; turning either into a Delete
    /// would delete code nobody asked to remove, so they stay a code-less Replace, which cannot be armed.
    /// </summary>
    private static bool WasDispatched(JsonObject overlay)
    {
        if (!string.IsNullOrWhiteSpace(ReadString(overlay, "ErrorMessage"))) return false;
        if (!overlay.TryGetPropertyValue("State", out var stateNode) || stateNode is not JsonValue stateValue) return false;

        MutationState? state = stateValue.TryGetValue(out string? name) && Enum.TryParse(name, true, out MutationState byName) ? byName
            : stateValue.TryGetValue(out int number) && Enum.IsDefined(typeof(MutationState), number) ? (MutationState)number
            : null;
        return state is MutationState.Active or MutationState.Copied or MutationState.Applied or MutationState.Conflict;
    }

    private sealed record LegacyTarget(MutationAction Action, bool WholeSymbol, bool WasReplace);

    private static bool IsLegacyReplace(string? raw) =>
        string.Equals(raw?.Trim(), "Replace", StringComparison.OrdinalIgnoreCase);

    /// <summary>An action no version wrote cannot be guessed safely; it falls back to ReplaceBlock but is logged, not hidden.</summary>
    private static MutationAction ParseOrDefault(string? raw, bool wholeSymbol, string kind)
    {
        if (MutationActions.TryParse(raw, wholeSymbol, out var parsed)) return parsed;
        Log.Warning("[History] Unknown legacy {Kind} action '{Action}' in a version-1 snapshot; restored as ReplaceBlock.", kind, raw ?? "(none)");
        return MutationAction.ReplaceBlock;
    }

    private static string NormalizeScope(string? scope) =>
        string.IsNullOrWhiteSpace(scope) ? ScopedMutationId.DirectScope : scope.Trim();

    private static IEnumerable<(string Scope, JsonObject Target)> TargetsOf(JsonObject root)
    {
        // "Plan" is the saved key of TaskGraphSnapshot.ChangeSet (pinned with JsonPropertyName).
        if (root["Plan"] is not JsonObject plan) yield break;

        if (plan["DirectTargets"] is JsonArray direct)
        {
            foreach (var target in direct.OfType<JsonObject>()) yield return (ScopedMutationId.DirectScope, target);
        }

        if (plan["Alternatives"] is JsonArray alternatives)
        {
            foreach (var alternative in alternatives.OfType<JsonObject>())
            {
                if (alternative["Targets"] is not JsonArray targets) continue;
                string scope = NormalizeScope(ReadString(alternative, "Id"));
                foreach (var target in targets.OfType<JsonObject>()) yield return (scope, target);
            }
        }
    }

    private sealed class ScopedKeyComparer : IEqualityComparer<(string Scope, string Id)>
    {
        public static readonly ScopedKeyComparer Instance = new();

        public bool Equals((string Scope, string Id) x, (string Scope, string Id) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.Scope, y.Scope) && StringComparer.OrdinalIgnoreCase.Equals(x.Id, y.Id);

        public int GetHashCode((string Scope, string Id) key) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(key.Scope), StringComparer.OrdinalIgnoreCase.GetHashCode(key.Id));
    }

    private static string? ReadString(JsonObject node, string name) =>
        node.TryGetPropertyValue(name, out var value) && value is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    private static bool ReadBool(JsonObject node, string name) =>
        node.TryGetPropertyValue(name, out var value) && value is JsonValue v && v.TryGetValue(out bool b) && b;
}
