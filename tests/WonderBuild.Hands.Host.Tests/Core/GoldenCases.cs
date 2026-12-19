using System.Text.Json;
using System.Text.Json.Nodes;
using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Core.Locator;
using Range = WonderBuild.Hands.Host.Core.Range;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>
/// The core's golden files (goldenCases.ts): a document, the language server's symbols, a change and a mode go in; the
/// plan (or the refusal) comes out. Read from the copies in tests/WonderBuild.Hands.Host.Tests/Core/Oracle/Fixtures/golden
/// (found by walking up from the test's folder), taken from WonderBuild.Hands/src/core/golden, which went away with the
/// TypeScript core. Their expected outcomes are the TypeScript core's and are final, like the oracle fixtures.
/// </summary>
internal static class GoldenCases
{
    private static readonly string[] Candidates =
    [
        Path.Combine("tests", "WonderBuild.Hands.Host.Tests", "Core", "Oracle", "Fixtures", "golden"),
    ];

    public static string GoldenDir
    {
        get
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                foreach (string candidate in Candidates)
                {
                    string path = Path.Combine(dir.FullName, candidate);
                    if (Directory.Exists(path) && Directory.EnumerateFiles(path, "*.json").Any()) return path;
                }
            }
            throw new DirectoryNotFoundException("The golden files (Core/Oracle/Fixtures/golden) were not found above " + AppContext.BaseDirectory);
        }
    }

    /// <summary>Every case: (file name, case).</summary>
    public static IEnumerable<(string File, JsonObject Case)> Load()
    {
        foreach (string file in Directory.EnumerateFiles(GoldenDir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            foreach (var c in JsonNode.Parse(File.ReadAllText(file))!.AsArray())
            {
                yield return (Path.GetFileName(file), c!.AsObject());
            }
        }
    }

    public static string DocumentText(JsonObject c)
    {
        var document = c["document"]!.AsObject();
        string eol = document["eol"]?.GetValue<string>() ?? "\n";
        return string.Join(eol, document["lines"]!.AsArray().Select(l => l!.GetValue<string>()));
    }

    public static TextSnapshot Snapshot(JsonObject c)
    {
        var document = c["document"]!.AsObject();
        return new TextSnapshot(DocumentText(c), document["path"]!.GetValue<string>(), document["language"]!.GetValue<string>(),
            eol: document["eol"]?.GetValue<string>() ?? "\n");
    }

    public static Range RangeOf(JsonNode r)
    {
        var a = r.AsArray();
        return new Range(a[0]!.GetValue<int>(), a[1]!.GetValue<int>(), a[2]!.GetValue<int>(), a[3]!.GetValue<int>());
    }

    public static List<SymbolNode> Symbols(JsonObject c)
    {
        static SymbolNode Convert(JsonNode n)
        {
            var s = n.AsObject();
            var range = RangeOf(s["range"]!);
            return new SymbolNode(
                s["name"]!.GetValue<string>(),
                Enum.Parse<SymbolKind>(s["kind"]!.GetValue<string>()),
                range,
                s["selection"] is { } sel ? RangeOf(sel) : range,
                (s["children"]?.AsArray() ?? []).Select(ch => Convert(ch!)).ToList(),
                "");
        }
        return (c["symbols"]?.AsArray() ?? []).Select(s => Convert(s!)).ToList();
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    public static LocateMutationPayload Payload(JsonObject c)
    {
        var p = c["payload"]!.AsObject();
        string? baseline = Str(p["baselineText"]);
        if (baseline == "document") baseline = DocumentText(c);
        return new LocateMutationPayload(
            $"golden-{c["name"]!.GetValue<string>()}",
            c["document"]!["path"]!.GetValue<string>(),
            p["action"]!.GetValue<string>(),
            Str(p["targetSymbol"]),
            Str(p["anchor"]) ?? "",
            Str(p["expectedReplacement"]),
            null,
            baseline);
    }

    public static PlanMode Mode(JsonObject c) => c["mode"]!.GetValue<string>() == "direct" ? PlanMode.Direct : PlanMode.Arm;

    public static LocateAndPlanInput Input(JsonObject c) =>
        new(Snapshot(c), Symbols(c), Payload(c), Mode(c), c["symbolProviderKnown"] is JsonValue k ? k.GetValue<bool>() : null);

    private static JsonArray AsRange(Range r) => new(r.Start.Line, r.Start.Character, r.End.Line, r.End.Character);

    /// <summary>The outcome in golden form: what any implementation must reproduce.</summary>
    public static JsonObject Outcome(JsonObject c, LocateAndPlanResult result)
    {
        if (result.Plan is EditPlanRefusal refusal)
        {
            return new JsonObject { ["ok"] = false, ["stage"] = refusal.Stage.ToString(), ["reason"] = refusal.Reason };
        }
        var plan = (EditPlan)result.Plan;
        var doc = Snapshot(c);
        string text = doc.GetText();
        string after = text.Substring(0, doc.OffsetAt(plan.EditRange.Start)) + plan.Text + text.Substring(doc.OffsetAt(plan.EditRange.End));
        return new JsonObject
        {
            ["ok"] = true,
            ["source"] = plan.Resolution.Source.Name(),
            ["degraded"] = plan.Resolution.IsDegradedSignatureOnly,
            ["warnings"] = new JsonArray((plan.Resolution.Warnings ?? []).Select(w => (JsonNode?)JsonValue.Create(w)).ToArray()),
            ["locatedRange"] = AsRange(plan.LocatedRange),
            ["editRange"] = AsRange(plan.EditRange),
            ["text"] = plan.Text,
            ["nextBaselineText"] = plan.NextBaselineText,
            ["resultLines"] = new JsonArray(System.Text.RegularExpressions.Regex.Split(after, "\r\n|\r|\n").Select(l => (JsonNode?)JsonValue.Create(l)).ToArray()),
        };
    }

    public static string Show(JsonNode? n) => n?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "null";
}
