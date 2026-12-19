using System.Text.Json;
using System.Text.Json.Nodes;
using WonderBuild.Core.Models;
using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Core.Locator;
using WonderBuild.Hands.Host.Core.Outline;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using OutlineSymbol = WonderBuild.Core.Ipc.OutlineSymbol;
using Range = WonderBuild.Hands.Host.Core.Range;

namespace WonderBuild.Hands.Host.Tests.Core.Oracle;

/// <summary>
/// The C# core's answer to one frozen case, in the shape the TypeScript core gave it, compared as the live differential
/// tests (LocatorCoreDifferentialTests, EditCoreDifferentialTests, OutlineDifferentialTests, removed with the core) compared it. Each method
/// returns the differences, none when the C# answers as the core did.
/// </summary>
internal static class OracleReplay
{
    public static IEnumerable<string> Check(IReadOnlyList<OracleCase> all, int index)
    {
        var c = all[index];
        return c.Method switch
        {
            "locator/probeLocatorCore" => Probe(c),
            "locator/locateAndPlan" => LocateAndPlanCase(c),
            "locator/verifyEdit" => VerifyEditCase(c),
            "locator/checkIndentation" => CheckIndentationCase(c),
            "locator/alignIndentation" => AlignCase(c),
            "locator/outlineFile" => OutlineCase(c),
            "locator/fileKinds" => FileKindsCase(c),
            "locator/collapseFolders" => CollapseCase(c, all),
            "locator/glob" => GlobCase(c),
            "js/toUpperCase" or "js/toLowerCase" or "js/trim" or "js/whitespace" or "js/canonicalize" or "js/toLowerCaseStrings" => JsCase(c),
            _ => [$"unknown method {c.Method}"],
        };
    }

    // --- Reading the wire ---

    private static string? Str(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    private static int? Int(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? v.GetValue<int>() : null;

    private static bool? Bool(JsonNode? n) => n is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? v.GetValue<bool>() : null;

    private static TextSnapshot Doc(JsonNode d) => new(Str(d["text"])!, Str(d["fileName"])!, Str(d["languageId"])!);

    private static Range RangeOf(JsonNode r) =>
        new(Int(r["start"]!["line"])!.Value, Int(r["start"]!["character"])!.Value, Int(r["end"]!["line"])!.Value, Int(r["end"]!["character"])!.Value);

    private static TextRange TextRangeOf(JsonNode r) =>
        new(new TextPosition(Int(r["start"]!["line"])!.Value, Int(r["start"]!["character"])!.Value), new TextPosition(Int(r["end"]!["line"])!.Value, Int(r["end"]!["character"])!.Value));

    private static List<SymbolNode> Symbols(JsonNode? n) =>
        (n as JsonArray ?? []).Select(s => new SymbolNode(Str(s!["name"])!, (SymbolKind)Int(s["kind"])!.Value, RangeOf(s["range"]!), RangeOf(s["selectionRange"]!),
            Symbols(s["children"]), Str(s["detail"]))).ToList();

    private static List<DocumentSymbol> DocumentSymbols(JsonNode? n) =>
        (n as JsonArray ?? []).Select(s => new DocumentSymbol(Str(s!["name"])!, Str(s["detail"]) ?? "", Int(s["kind"])!.Value, TextRangeOf(s["range"]!),
            TextRangeOf(s["selectionRange"]!), DocumentSymbols(s["children"]))).ToList();

    private static LocateMutationPayload Payload(JsonNode p) => new(
        Str(p["mutationId"])!, Str(p["filePath"])!, Str(p["action"])!, Str(p["targetSymbol"]), Str(p["anchor"]), Str(p["expectedReplacement"]), null, Str(p["baselineText"]));

    private static JsonNode? Reparse(JsonNode? n) => JsonNode.Parse(n?.ToJsonString() ?? "null");

    /// <summary>
    /// Intended by rule rather than by case (too many to list): since 2026-12-19 an anchor, or a name, that matches more
    /// than one place is refused instead of the first match being taken (Arm &amp; Locate, the locator's text fallbacks), and
    /// the refusal names the places. C# gives these messages only for such a match, so an answer carrying one differs from
    /// the core's for that reason. Tests: AnchorMatcherTests.ArmAndLocateRefusesAnAnchorMatchingSeveralPlaces_NamingThem,
    /// SymbolLocatorTests' ambiguity cases.
    /// </summary>
    private static bool RefusedAsAmbiguous(JsonNode? expected, JsonNode? actual)
    {
        string text = actual?.ToJsonString() ?? string.Empty;
        // Several lines name the symbol and no anchor tells them apart: the core took the first and often scanned braces
        // from it, which hides the guess in its answer. The count is the ported scan's, which these answers checked.
        if (text.Contains("and nothing tells which one is meant", StringComparison.Ordinal)) return true;
        // An anchor refusal only where the core's own answer shows it chose among several places (its refusal or
        // first-match warning, a candidate count, or the text fallback's anchor match): elsewhere it is a difference.
        // Or where the core refused too, for another reason: only the wording changes.
        string core = expected?.ToJsonString() ?? string.Empty;
        // Or where the core went on with the first of the places the refusal lists, which its answer does not say.
        return text.Contains("Ambiguous anchor: it matches", StringComparison.Ordinal)
            && (CoreSawSeveral.Any(marker => core.Contains(marker, StringComparison.Ordinal))
                || core.Contains("\"ok\":false", StringComparison.Ordinal)
                || CoreTookTheFirstListed(expected, text));
    }

    private static bool CoreTookTheFirstListed(JsonNode? expected, string refusal)
    {
        var first = System.Text.RegularExpressions.Regex.Match(refusal, @"\(lines (\d+), ");
        if (!first.Success) return false;
        var range = expected?["plan"]?["resolution"]?["range"] ?? expected?["ok"]?["symbolResult"]?["range"];
        int? line = range?["start"]?["line"]?.GetValue<int>();
        return line + 1 == int.Parse(first.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static readonly string[] CoreSawSeveral =
    [
        "Ambiguous surgical anchor", "Anchor matches ", "candidates found", "Matched full anchor span", "loose-substring",
    ];

    private static IEnumerable<string> Differs(string what, JsonNode? expected, JsonNode? actual, Func<string> context) =>
        JsonNode.DeepEquals(expected, actual) || RefusedAsAmbiguous(expected, actual) ? [] : [$"{what}: {FirstDifference(expected, actual, "$")}\n  core {OracleFixture.Show(expected)}\n  C#   {OracleFixture.Show(actual)}\n  {context()}"];

    /// <summary>Where two answers first differ, with both values: the whole answers are cut to a length that may hide it.</summary>
    private static string FirstDifference(JsonNode? expected, JsonNode? actual, string path)
    {
        if (expected is JsonObject eo && actual is JsonObject ao)
        {
            foreach (string key in eo.Select(p => p.Key).Union(ao.Select(p => p.Key)))
            {
                eo.TryGetPropertyValue(key, out var ev);
                ao.TryGetPropertyValue(key, out var av);
                if (!JsonNode.DeepEquals(ev, av)) return FirstDifference(ev, av, $"{path}.{key}");
            }
        }
        else if (expected is JsonArray ea && actual is JsonArray aa)
        {
            for (int i = 0; i < Math.Max(ea.Count, aa.Count); i++)
            {
                var ev = i < ea.Count ? ea[i] : null;
                var av = i < aa.Count ? aa[i] : null;
                if (!JsonNode.DeepEquals(ev, av)) return FirstDifference(ev, av, $"{path}[{i}]");
            }
        }
        else if (expected is JsonValue ev && actual is JsonValue av && ev.TryGetValue(out string? es) && av.TryGetValue(out string? @as))
        {
            int at = 0;
            while (at < es.Length && at < @as.Length && es[at] == @as[at]) at++;
            int from = Math.Max(0, at - 60);
            return $"first differs at {path}, character {at} (core {es.Length} chars, C# {@as.Length}): core …{OracleFixture.Show(es[from..], 300)} / C# …{OracleFixture.Show(@as[from..], 300)}";
        }
        return $"first differs at {path}: core {OracleFixture.Show(expected, 300)} / C# {OracleFixture.Show(actual, 300)}";
    }

    private static IEnumerable<string> Differs(string what, string expected, string actual, Func<string> context) =>
        expected == actual ? [] : [$"{what}: core {OracleFixture.Show(expected)}\n  C#   {OracleFixture.Show(actual)}\n  {context()}"];

    // --- locator/probeLocatorCore (LocatorCoreDifferentialTests) ---

    private static IEnumerable<string> Probe(OracleCase c)
    {
        string fn = Str(c.Params["fn"])!;
        var a = c.Params["args"]!.AsObject();
        var expected = c.Error != null ? JsonValue.Create("core failed: " + c.Error) : c.Result;
        JsonNode? actual;
        try
        {
            actual = Reparse(ProbeAnswer(fn, a));
        }
        catch (Exception err)
        {
            actual = JsonValue.Create($"C# threw {err.GetType().Name}: {err.Message}");
        }
        foreach (string d in Differs(fn, expected, actual, () => "args " + OracleFixture.Show(a, 1500))) yield return d;
        if (fn == "anchor") foreach (string d in AnchorScanAgrees(a, c.Result)) yield return d;
    }

    private static readonly CoreLocator HostLocator = new();

    /// <summary>The host's anchor search (CoreLocator.FindAnchor, locator/findAnchor on the whole document): its answer must be the core's.</summary>
    private static IEnumerable<string> AnchorScanAgrees(JsonObject a, JsonNode? expected)
    {
        string anchor = Str(a["anchor"]) ?? "";
        if ((Int(a["startLine"]) ?? 0) != 0 || a["endLine"] != null || a["options"] != null || JsText.IsBlank(anchor)) yield break;
        string text = Str(a["document"]!["text"])!;
        var range = HostLocator.FindAnchor(new OpenDocument("C:/w/File.cs", text, 1, "csharp", false), anchor);
        var found = range is not { } r ? null : new JsonObject
        {
            ["start"] = new JsonObject { ["line"] = r.Start.Line, ["character"] = r.Start.Character },
            ["end"] = new JsonObject { ["line"] = r.End.Line, ["character"] = r.End.Character },
        };
        var core = expected == null ? null : new JsonObject { ["start"] = expected["start"]?.DeepClone(), ["end"] = expected["end"]?.DeepClone() };
        foreach (string d in Differs("CoreLocator.FindAnchor", core, found, () => "anchor " + OracleFixture.Show(anchor))) yield return d;
    }

    private static JsonNode? ProbeAnswer(string fn, JsonObject a)
    {
        switch (fn)
        {
            case "snapshot":
            {
                var d = Doc(a["document"]!);
                var lines = new JsonArray();
                for (int i = 0; i < d.LineCount; i++)
                {
                    var l = d.LineAt(i);
                    lines.Add(new JsonArray(l.Text, l.FirstNonWhitespaceCharacterIndex, l.IsEmptyOrWhitespace));
                }
                return new JsonObject { ["eol"] = d.Eol, ["lines"] = lines };
            }
            case "strings":
            {
                string s = Str(a["text"])!, other = Str(a["other"]) ?? "";
                return new JsonObject
                {
                    ["normalizeLine"] = NormalizedTextScanner.NormalizeLine(s),
                    ["normalizeSignatureTokens"] = NormalizedTextScanner.NormalizeSignatureTokens(s),
                    ["sanitizeLlmSnippet"] = NormalizedTextScanner.SanitizeLlmSnippet(s),
                    ["extractBaseIdentifier"] = NormalizedTextScanner.ExtractBaseIdentifier(s),
                    ["extractParentQualifier"] = NormalizedTextScanner.ExtractParentQualifier(s),
                    ["isSemanticMatch"] = TextMatcher.IsSemanticMatch(s, other),
                    ["normalizeSymbolPath"] = SymbolPath.NormalizeSymbolPath(s),
                    ["symbolPathSegments"] = new JsonArray(SymbolPath.SymbolPathSegments(s).Select(x => (JsonNode?)x).ToArray()),
                    ["bareSymbolName"] = SymbolPath.BareSymbolName(s),
                    ["markupTagBalance"] = MarkupLocator.MarkupTagBalance(s),
                };
            }
            case "scan":
            {
                string text = Str(a["text"])!;
                string? language = Str(a["languageId"]);
                long sum = 0;
                int count = 0;
                BraceScanner.ScanCodeChars(text, (i, ch) =>
                {
                    sum = (sum * 31 + i * 7L + ch) % 2147483647;
                    count++;
                    return false;
                }, language);
                var regexEnds = new JsonArray();
                int lineEnd = text.IndexOfAny(['\r', '\n']);
                string firstLine = lineEnd < 0 ? text : text.Substring(0, lineEnd);
                for (int i = 0; i < firstLine.Length; i++)
                {
                    if (firstLine[i] == '/') regexEnds.Add(BraceScanner.RegexLiteralEndOnLine(firstLine, i, language));
                }
                var braces = BraceScanner.CountCodeBraces(text, language);
                return new JsonObject
                {
                    ["sum"] = sum, ["count"] = count,
                    ["braces"] = new JsonObject { ["openBraces"] = braces.OpenBraces, ["closeBraces"] = braces.CloseBraces },
                    ["terminator"] = BraceScanner.FindStatementTerminator(text, language),
                    ["regexEnds"] = regexEnds,
                };
            }
            case "anchor":
            {
                var options = a["options"] is JsonObject o ? new AnchorSearchOptions(Strict: Bool(o["strict"]) ?? false, ExactOnly: Bool(o["exactOnly"]) ?? false) : null;
                return SpanNode(NormalizedTextScanner.FindNormalizedAnchorRange(Doc(a["document"]!), Str(a["anchor"])!, Int(a["startLine"]) ?? 0, Int(a["endLine"]), options));
            }
            case "uniqueAnchor":
                return NormalizedTextScanner.FindUniqueAnchorLines(Doc(a["document"]!), Str(a["anchor"])!) is { } span ? new JsonObject { ["start"] = span.Start, ["end"] = span.End } : null;
            case "health":
            {
                var h = BraceScanner.IsAstRangeHealthy(Doc(a["document"]!), RangeOf(a["range"]!), Int(a["kind"]) is int k ? (SymbolKind)k : null);
                return new JsonObject { ["healthy"] = h.Healthy, ["reason"] = h.Reason };
            }
            case "extendToStatementEnd":
                return RangeNode(SymbolMatching.ExtendToStatementEnd(Doc(a["document"]!), RangeOf(a["range"]!)));
            case "balancedBlock":
            {
                var doc = Doc(a["document"]!);
                int line = Int(a["line"])!.Value;
                return Guarded(() => SymbolResultNode(BraceScanner.ScanBalancedBlock(doc, line)));
            }
            case "declaration":
                return SignatureDisambiguator.ResolveDeclarationLine(Doc(a["document"]!), Str(a["targetSymbol"])!, Str(a["anchor"])) is { } m
                    ? new JsonObject { ["line"] = m.Line, ["candidateCount"] = m.CandidateCount, ["disambiguatedBy"] = m.DisambiguatedBy, ["matchedSpan"] = SpanNode(m.MatchedSpan) }
                    : null;
            case "markup":
            {
                var markup = MarkupLocator.LocateMarkupElement(Doc(a["document"]!), Str(a["targetSymbol"])!, Str(a["anchor"]), Str(a["replacement"]));
                return new JsonObject { ["range"] = RangeNode(markup.Range), ["reason"] = markup.Reason };
            }
            case "preamble":
            {
                var lines = a["lines"]!.AsArray().Select(l => Str(l)!).ToArray();
                string original = Str(a["original"])!;
                string? anchor = Str(a["anchor"]);
                string replacement = Str(a["replacement"])!;
                return new JsonObject
                {
                    ["start"] = SymbolPreamble.StartIncludingDocComment(l => lines[l], Int(a["start"])!.Value),
                    ["omitted"] = SymbolPreamble.FindOmittedPreamble(original, anchor, replacement) is { } omitted ? new JsonArray(omitted.Select(x => (JsonNode?)x).ToArray()) : null,
                    ["offset"] = SymbolPreamble.DeclarationLineOffset(original, anchor),
                };
            }
            case "symbols":
            {
                var symbols = Symbols(a["symbols"]);
                string name = Str(a["name"])!;
                var at = SymbolPath.FindSymbolAtPath(symbols, name);
                return new JsonObject
                {
                    ["atPath"] = at == null ? null : new JsonArray(at.Name, at.Range.Start.Line),
                    ["byName"] = new JsonArray(SymbolMatching.FindSymbolsByName(symbols, name).Select(s => (JsonNode?)new JsonArray(s.Name, s.Range.Start.Line)).ToArray()),
                };
            }
            case "locate":
                return Locate(a);
            default:
                throw new InvalidOperationException($"Unknown probe '{fn}'");
        }
    }

    private static JsonObject Locate(JsonObject a)
    {
        var document = Doc(a["document"]!);
        var symbols = Symbols(a["symbols"]);
        bool strict = Bool(a["strict"]) ?? false, symbolProviderKnown = Bool(a["symbolProviderKnown"]) ?? false;
        var p = a["payload"]!;
        return Guarded(() =>
        {
            var payload = new LocateMutationPayload("m", document.FileName, Str(p["action"])!, Str(p["targetSymbol"]), Str(p["anchor"]), Str(p["expectedReplacement"]));
            var request = AnchorMatcher.SymbolLookupFor(payload, document.FileName);
            SymbolResolutionResult? astResult = null, symbolResult = null;
            if (request != null)
            {
                if (symbols.Count == 0)
                {
                    astResult = new SymbolResolutionResult { Source = ResolutionSource.None, IsDegradedSignatureOnly = false, Reason = "LSP returned 0 document symbols.", NoDocumentSymbols = true };
                }
                else
                {
                    astResult = SymbolMatching.MatchSymbolInTree(document, symbols, request).Result ?? new SymbolResolutionResult
                    {
                        Source = ResolutionSource.None, IsDegradedSignatureOnly = false, Reason = $"Symbol '{request.TargetSymbol}' not found in AST.", SymbolsWithoutTarget = symbols,
                    };
                }
                symbolResult = SymbolLocator.LocateSymbolRange(document, request, astResult, new SymbolFallbackOptions { SymbolProviderKnown = symbolProviderKnown });
            }
            var resolution = Guarded(() => ResolutionNode(AnchorMatcher.ResolveTargetRange(document, payload, new AnchorSearchOptions(Strict: strict), symbolResult)));
            return new JsonObject
            {
                ["request"] = request == null ? null : new JsonObject { ["targetSymbol"] = request.TargetSymbol, ["anchor"] = request.Anchor, ["fullSymbolReplacement"] = request.FullSymbolReplacement },
                ["astResult"] = SymbolResultNode(astResult),
                ["symbolResult"] = SymbolResultNode(symbolResult),
                ["resolution"] = resolution,
            };
        });
    }

    private static JsonObject PositionNode(Position p) => new() { ["line"] = p.Line, ["character"] = p.Character };

    private static JsonObject? RangeNode(Range? r) => r == null ? null : new JsonObject { ["start"] = PositionNode(r.Start), ["end"] = PositionNode(r.End) };

    private static JsonObject? SpanNode(MatchSpan? s) => s == null ? null : new JsonObject
    {
        ["start"] = PositionNode(s.StartPos), ["end"] = PositionNode(s.EndPos), ["partial"] = s.IsPartialFallback, ["count"] = s.MatchCount,
    };

    private static JsonObject? SymbolResultNode(SymbolResolutionResult? r) => r == null ? null : new JsonObject
    {
        ["range"] = RangeNode(r.Range), ["source"] = r.Source.Name(), ["degraded"] = r.IsDegradedSignatureOnly, ["reason"] = r.Reason,
        ["astFailureReason"] = r.AstFailureReason, ["boundsGuessed"] = r.BoundsGuessed, ["noDocumentSymbols"] = r.NoDocumentSymbols,
        ["symbolsWithoutTarget"] = r.SymbolsWithoutTarget?.Count, ["symbolKind"] = r.SymbolKind == null ? null : (int)r.SymbolKind,
        ["documentSymbol"] = r.DocumentSymbol?.Name, ["preserveMembers"] = r.PreserveMembers, ["anchorInOtherSymbol"] = r.AnchorInOtherSymbol,
    };

    private static JsonObject ResolutionNode(TargetRangeResolution r) => new()
    {
        ["range"] = RangeNode(r.Range), ["source"] = r.Source.Name(), ["degraded"] = r.IsDegradedSignatureOnly, ["reason"] = r.Reason,
        ["container"] = RangeNode(r.SymbolContainerRange), ["symbolKind"] = r.SymbolKind == null ? null : (int)r.SymbolKind,
        ["documentSymbol"] = r.DocumentSymbol?.Name, ["resolvedTargetSymbol"] = r.ResolvedTargetSymbol, ["preserveMembers"] = r.PreserveMembers,
        ["warnings"] = r.Warnings == null ? null : new JsonArray(r.Warnings.Select(w => (JsonNode?)w).ToArray()),
    };

    /// <summary>The probe's probeError: { ok: value } or { error: message }.</summary>
    private static JsonObject Guarded(Func<JsonNode?> run)
    {
        try
        {
            return new JsonObject { ["ok"] = run() };
        }
        catch (InvalidOperationException err)
        {
            return new JsonObject { ["error"] = err.Message };
        }
    }

    // --- locateAndPlan, verifyEdit, checkIndentation, alignIndentation (EditCoreDifferentialTests) ---

    private static JsonNode? WireRange(Range? r) => RangeNode(r);

    private static JsonArray Strings(IEnumerable<string>? items) => new((items ?? []).Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());

    private static JsonObject Summarize(TargetRangeResolution r) => new()
    {
        ["source"] = r.Source.Name(),
        ["isDegradedSignatureOnly"] = r.IsDegradedSignatureOnly,
        ["reason"] = r.Reason,
        ["warnings"] = Strings(r.Warnings),
        ["range"] = WireRange(r.Range),
        ["symbolContainerRange"] = WireRange(r.SymbolContainerRange),
        ["symbolKind"] = r.SymbolKind is { } k ? (int)k : null,
        ["symbolName"] = r.DocumentSymbol?.Name,
        ["resolvedTargetSymbol"] = r.ResolvedTargetSymbol,
        ["preserveMembers"] = r.PreserveMembers,
    };

    private static JsonObject WirePlan(EditPlanResult result) => result switch
    {
        EditPlanRefusal x => new JsonObject { ["ok"] = false, ["stage"] = x.Stage.ToString(), ["reason"] = x.Reason, ["revealRange"] = WireRange(x.RevealRange) },
        EditPlan p => new JsonObject
        {
            ["ok"] = true,
            ["traits"] = new JsonObject
            {
                ["action"] = p.Traits.Action.ToString(), ["isInsert"] = p.Traits.IsInsert, ["isDelete"] = p.Traits.IsDelete,
                ["isWholeSymbol"] = p.Traits.IsWholeSymbol, ["isFileOperation"] = p.Traits.IsFileOperation,
            },
            ["resolution"] = Summarize(p.Resolution),
            ["locatedRange"] = WireRange(p.LocatedRange),
            ["editRange"] = WireRange(p.EditRange),
            ["text"] = p.Text,
            ["nextBaselineText"] = p.NextBaselineText,
            ["warnings"] = Strings(p.Warnings),
        },
        _ => throw new InvalidOperationException(),
    };

    /// <summary>The JSON without null-valued properties: the core leaves undefined fields out and writes some as null.</summary>
    private static JsonNode? Strip(JsonNode? n)
    {
        switch (n)
        {
            case JsonObject o:
                var copy = new JsonObject();
                foreach (var (key, value) in o)
                {
                    if (value != null) copy[key] = Strip(value);
                }
                return copy;
            case JsonArray a:
                return new JsonArray(a.Select(Strip).ToArray());
            default:
                return n?.DeepClone();
        }
    }

    private static JsonNode? Expected(OracleCase c) => c.Error != null ? JsonValue.Create("error: " + c.Error) : c.Result;

    private static string CoreError(string method, Exception ex) => $"The locator could not answer {method}: {ex.Message}";

    private static IEnumerable<string> LocateAndPlanCase(OracleCase c)
    {
        var p = c.Params;
        JsonNode? actual;
        try
        {
            var mode = Str(p["mode"]) == "direct" ? PlanMode.Direct : PlanMode.Arm;
            var result = LocateAndPlan.Run(new LocateAndPlanInput(Doc(p["document"]!), Symbols(p["symbols"]), Payload(p["payload"]!), mode, Bool(p["symbolProviderKnown"])));
            actual = new JsonObject { ["plan"] = WirePlan(result.Plan), ["resolution"] = result.Resolution is { } r ? Summarize(r) : null };
        }
        catch (Exception ex)
        {
            actual = JsonValue.Create("error: " + CoreError(c.Method, ex));
        }
        return Differs("locateAndPlan", Strip(Expected(c)), Strip(actual),
            () => $"mode={Str(p["mode"])} payload={OracleFixture.Show(p["payload"])} doc={OracleFixture.Show(p["document"]!["text"])}");
    }

    private static IEnumerable<string> VerifyEditCase(OracleCase c)
    {
        var p = c.Params;
        JsonNode? actual;
        try
        {
            var plan = p["plan"]!;
            var t = plan["traits"]!;
            var traits = new ActionTraits(Enum.Parse<MutationAction>(Str(t["action"])!), Bool(t["isInsert"])!.Value, Bool(t["isDelete"])!.Value,
                Bool(t["isWholeSymbol"])!.Value, Bool(t["isFileOperation"])!.Value);
            var resolution = plan["resolution"]!;
            var before = p["before"]!;
            var after = p["after"]!;
            var r = EditPlan.VerifyEdit(traits, Str(resolution["resolvedTargetSymbol"]), Bool(resolution["preserveMembers"]), Payload(p["payload"]!), Str(p["languageId"])!,
                new DocumentState(Str(before["text"])!, before["symbols"] == null ? null : Symbols(before["symbols"])),
                new DocumentState(Str(after["text"])!, after["symbols"] == null ? null : Symbols(after["symbols"])));
            actual = new JsonObject { ["valid"] = r.Valid, ["failureStage"] = r.FailureStage?.ToString(), ["reason"] = r.Reason };
        }
        catch (Exception ex)
        {
            actual = JsonValue.Create("error: " + CoreError(c.Method, ex));
        }
        return Differs("verifyEdit", Strip(Expected(c)), Strip(actual),
            () => $"lang={Str(p["languageId"])} payload={OracleFixture.Show(p["payload"])} after={OracleFixture.Show(p["after"]!["text"])}");
    }

    private static JsonObject WireCheck(IndentationCheckResult r) => new()
    {
        ["mismatch"] = r.Mismatch is { } m ? new JsonObject
        {
            ["line"] = m.Line, ["expectedWidth"] = m.ExpectedWidth, ["actualWidth"] = m.ActualWidth, ["expectedLine"] = m.ExpectedLine, ["actualLine"] = m.ActualLine,
        } : null,
        ["firstLine"] = r.FirstLine,
        ["repairs"] = r.Repairs == null ? null : new JsonArray(r.Repairs.Select(x => (JsonNode?)new JsonObject
        {
            ["pastedLine"] = x.PastedLine, ["expectedIndent"] = x.ExpectedIndent, ["actualIndentLength"] = x.ActualIndentLength,
        }).ToArray()),
    };

    private static IEnumerable<string> CheckIndentationCase(OracleCase c)
    {
        var p = c.Params;
        string expectedText = Str(p["expected"])!;
        JsonNode? actual;
        try
        {
            actual = Str(p["pasted"]) is { } pasted
                ? WireCheck(IndentationCheck.CheckPaste(pasted, expectedText))
                : WireCheck(IndentationCheck.CheckSaved(Str(p["document"])!, Int(p["startLine"])!.Value, expectedText));
        }
        catch (Exception ex)
        {
            actual = JsonValue.Create("error: " + CoreError(c.Method, ex));
        }
        return Differs(p.ContainsKey("pasted") ? "checkIndentation(paste)" : "checkIndentation(saved)", Strip(Expected(c)), Strip(actual),
            () => $"params={OracleFixture.Show(p, 1500)}");
    }

    private static IEnumerable<string> AlignCase(OracleCase c)
    {
        var p = c.Params;
        var expected = c.Error != null ? JsonValue.Create("error: " + c.Error) : c.Result?["text"]?.DeepClone();
        JsonNode? actual;
        try
        {
            actual = JsonValue.Create(IndentationAligner.AlignIndentation(Str(p["code"])!, Str(p["targetIndent"])!, Bool(p["isNew"]) ?? false, Str(p["languageId"])));
        }
        catch (Exception ex)
        {
            actual = JsonValue.Create("error: " + CoreError(c.Method, ex));
        }
        return Differs("alignIndentation", expected, actual,
            () => $"indent={OracleFixture.Show(p["targetIndent"])} isNew={p["isNew"]} lang={p["languageId"]} code={OracleFixture.Show(p["code"])}");
    }

    // --- outlineFile, fileKinds, collapseFolders, glob (OutlineDifferentialTests) ---

    private static JsonNode? Canonical(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                var sorted = new JsonObject();
                foreach (var (key, value) in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (value == null) continue;
                    sorted[key] = Canonical(value);
                }
                return sorted;
            case JsonArray array:
                return new JsonArray(array.Select(Canonical).ToArray());
            default:
                return node?.DeepClone();
        }
    }

    private static readonly JsonSerializerOptions Compact = new() { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string CanonicalText(JsonNode? node) => Canonical(node)?.ToJsonString(Compact) ?? "null";

    private static JsonNode OutlineNode(OutlineSymbol s)
    {
        var obj = new JsonObject { ["name"] = s.Name, ["kind"] = s.Kind, ["startLine"] = s.StartLine, ["endLine"] = s.EndLine };
        if (s.Children != null) obj["children"] = new JsonArray(s.Children.Select(OutlineNode).ToArray());
        if (s.Signature != null) obj["signature"] = s.Signature;
        return obj;
    }

    private static IEnumerable<string> OutlineCase(OracleCase c)
    {
        var p = c.Params;
        string path = Str(p["filePath"])!;
        string expected = c.Error != null ? "throws: " + c.Error : CanonicalText(c.Result);
        string actual;
        try
        {
            var result = SymbolOutline.OutlineFile(path, Str(p["text"]) ?? "", p["symbols"] is JsonArray s && s.Count > 0 ? DocumentSymbols(s) : null);
            actual = CanonicalText(new JsonObject
            {
                ["symbols"] = new JsonArray(result.Symbols.Select(OutlineNode).ToArray()),
                ["markup"] = result.Markup is { } m ? FileKinds.WireName(m) : null,
            });
        }
        catch (Exception ex)
        {
            actual = "throws: " + ex.Message;
        }
        return Differs("outlineFile", expected, actual, () => $"path={path} text={OracleFixture.Show(p["text"])}");
    }

    private static IEnumerable<string> FileKindsCase(OracleCase c)
    {
        var core = c.Result!;
        var table = FileKinds.Table;
        var differences = new List<string>();
        differences.AddRange(Differs("code", string.Join(",", core["code"]!.AsArray().Select(Str)), string.Join(",", table.Code), () => ""));
        differences.AddRange(Differs("markup", string.Join(",", core["markup"]!.AsObject().Select(p => $"{p.Key}={Str(p.Value)}")),
            string.Join(",", table.Markup.Select(p => $"{p.Key}={FileKinds.WireName(p.Value)}")), () => ""));
        differences.AddRange(Differs("binary", string.Join(",", core["binary"]!.AsArray().Select(Str)), string.Join(",", table.Binary), () => ""));
        differences.AddRange(Differs("numbers", $"{core["maxFileBytes"]} {core["sniffBytes"]} {core["maxListedFilesPerFolder"]}",
            $"{table.MaxFileBytes} {table.SniffBytes} {table.MaxListedFilesPerFolder}", () => ""));
        return differences;
    }

    private static string PortFolders(IReadOnlyList<CollapsedFolder> folders) =>
        CanonicalText(new JsonObject
        {
            ["folders"] = new JsonArray(folders.Select(f => (JsonNode)new JsonObject
            {
                ["folder"] = f.Folder,
                ["fileCount"] = f.FileCount,
                ["extensions"] = new JsonArray(f.Extensions.Select(e => (JsonNode)new JsonObject { ["extension"] = e.Extension, ["count"] = e.Count }).ToArray()),
            }).ToArray()),
        });

    private static Dictionary<string, int>? Counts(JsonNode? n) =>
        n is JsonObject o ? o.ToDictionary(p => p.Key, p => Int(p.Value)!.Value, StringComparer.Ordinal) : null;

    /// <summary>The counts as the fixture's writer sent them (CoreLocator's wire: folder, listed, binary).</summary>
    internal static JsonArray WireCounts(IReadOnlyList<FolderFileCounts> counts) =>
        new(counts.Select(c => (JsonNode?)new JsonObject
        {
            ["folder"] = c.Folder,
            ["listed"] = c.Listed == null ? null : new JsonObject(c.Listed.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))),
            ["binary"] = c.Binary == null ? null : new JsonObject(c.Binary.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))),
        }).ToArray());

    private static IEnumerable<string> CollapseCase(OracleCase c, IReadOnlyList<OracleCase> all)
    {
        var p = c.Params;
        int? limit = Int(p["limit"]);
        string actual;
        try
        {
            if (p["counts"] is JsonArray counts)
            {
                var wire = counts.Select(n => new FolderFileCounts(Str(n!["folder"])!, Counts(n["listed"]), Counts(n["binary"]))).ToList();
                actual = PortFolders(FileKinds.CollapseFolders(wire, limit));
            }
            else
            {
                actual = PortFolders(FileKinds.CollapseFolders(StringList(p["files"]), StringList(p["binary"]), limit));
            }
        }
        catch (Exception ex)
        {
            actual = "throws: " + ex.Message;
        }
        var differences = Differs("collapseFolders", c.Error != null ? "throws: " + c.Error : CanonicalText(c.Result), actual, () => $"params={OracleFixture.Show(p, 1500)}").ToList();

        // The counts the core was sent were counted by the C# from the files case they link to: counting must still give them.
        if (c.Link is int link && p["counts"] is JsonArray sent)
        {
            var files = all[link].Params;
            JsonNode counted;
            try
            {
                counted = WireCounts(FileKinds.CountFilesByFolder(StringList(files["files"]), StringList(files["binary"])));
            }
            catch (Exception ex)
            {
                counted = JsonValue.Create("throws: " + ex.Message);
            }
            differences.AddRange(Differs("countFilesByFolder", CanonicalText(sent), CanonicalText(counted), () => $"files={OracleFixture.Show(files, 1500)}"));
        }
        return differences;
    }

    private static List<string> StringList(JsonNode? n) => (n as JsonArray ?? []).Select(x => Str(x)!).ToList();

    /// <summary>A glob's answers, compact: the matches and folder matches as strings of 0 and 1, one per path.</summary>
    internal static JsonObject GlobAnswer(string glob, IReadOnlyList<string> paths, bool ignoreCase)
    {
        var compiled = Glob.CompileGlob(glob, ignoreCase);
        return new JsonObject
        {
            ["source"] = Glob.GlobToRegExpSource(glob),
            ["escaped"] = Glob.EscapeGlob(glob),
            ["matches"] = string.Concat(paths.Select(path => compiled.Matches(path) ? '1' : '0')),
            ["folders"] = string.Concat(paths.Select(path => compiled.MatchesPathOrFolder(path) ? '1' : '0')),
        };
    }

    private static IEnumerable<string> GlobCase(OracleCase c)
    {
        var p = c.Params;
        var globs = StringList(p["globs"]);
        var paths = StringList(p["paths"]);
        bool ignoreCase = Bool(p["ignoreCase"]) ?? false;
        var core = c.Result!["globs"]!.AsArray();
        for (int g = 0; g < globs.Count; g++)
        {
            JsonNode actual;
            try
            {
                actual = GlobAnswer(globs[g], paths, ignoreCase);
            }
            catch (Exception ex)
            {
                actual = JsonValue.Create("throws: " + ex.Message);
            }
            foreach (string d in Differs($"glob {OracleFixture.Show(globs[g])} ignoreCase={ignoreCase}", core[g], actual, () => "paths " + OracleFixture.Show(p["paths"], 1500)))
            {
                yield return d;
            }
        }
    }

    // --- JavaScript string semantics the ports rely on (the JavaScript engine's answers over the whole BMP) ---

    private static IEnumerable<string> JsCase(OracleCase c)
    {
        var r = c.Result!;
        switch (c.Method)
        {
            case "js/toUpperCase":
            case "js/toLowerCase":
            {
                bool upper = c.Method == "js/toUpperCase";
                var changed = r.AsArray().ToDictionary(e => Int(e![0])!.Value, e => Str(e![1])!);
                for (int i = 0; i < 65536; i++)
                {
                    char ch = (char)i;
                    if (char.IsSurrogate(ch)) continue;
                    string expected = changed.TryGetValue(i, out string? s) ? s : ch.ToString();
                    string actual = upper ? JsText.ToUpper(ch) : JsText.ToLower(ch.ToString());
                    if (expected != actual) yield return $"{c.Method} U+{i:X4}: core {OracleFixture.Show(expected)}, C# {OracleFixture.Show(actual)}";
                }
                break;
            }
            case "js/trim":
            case "js/whitespace":
            {
                var set = r.AsArray().Select(e => Int(e)!.Value).ToHashSet();
                for (int i = 0; i < 65536; i++)
                {
                    char ch = (char)i;
                    bool expected = set.Contains(i);
                    bool actual = c.Method == "js/trim" ? JsText.Trim(ch.ToString()).Length == 0 : JsText.IsSpace(ch);
                    if (expected != actual) yield return $"{c.Method} U+{i:X4}: core {expected}, C# {actual}";
                }
                break;
            }
            case "js/canonicalize":
                foreach (var e in r.AsArray())
                {
                    char a = (char)Int(e![0])!.Value, b = (char)Int(e[1])!.Value;
                    bool expected = Int(e[2]) == 1;
                    bool actual = JsText.Canonicalize(a) == JsText.Canonicalize(b);
                    if (expected != actual) yield return $"/i U+{(int)a:X4} ~ U+{(int)b:X4}: core {expected}, C# {actual}";
                }
                break;
            case "js/toLowerCaseStrings":
                foreach (var e in r.AsArray())
                {
                    string s = Str(e![0])!, expected = Str(e[1])!, actual = JsText.ToLower(s);
                    if (expected != actual) yield return $"toLowerCase {OracleFixture.Show(s)}: core {OracleFixture.Show(expected)}, C# {OracleFixture.Show(actual)}";
                }
                break;
        }
    }
}
