using System;
using System.Collections.Generic;
using static WonderBuild.Hands.Host.Core.Locator.NormalizedTextScanner;

namespace WonderBuild.Hands.Host.Core.Locator;

/// <summary>Whether a target is a file-root target (imports, usings, file-level declarations) rather than a code symbol.</summary>
public sealed record FileLevelAnalysisResult(bool IsFileLevel, string? Warning = null);

/// <summary>
/// The range a change replaces, deletes or inserts before (core/locator/anchorMatcher.ts): the symbol's range from the
/// language server (or a fallback), narrowed to the change's anchor. Refusals throw <see cref="InvalidOperationException"/>
/// with the core's message.
/// </summary>
public static class AnchorMatcher
{
    /// <summary>Sources precise enough for strict direct apply.</summary>
    private static readonly HashSet<ResolutionSource> TrustedSources = new() { ResolutionSource.Ast, ResolutionSource.Markup, ResolutionSource.Anchor };

    /// <summary>
    /// The last segment of a path, '/' and '\' both separating (empty segments skipped): path.basename as the host runs the
    /// core (its Node shim), whatever the operating system.
    /// </summary>
    internal static string BaseName(string path)
    {
        int end = path.Length;
        while (end > 0 && path[end - 1] is '/' or '\\') end--;
        int start = end;
        while (start > 0 && path[start - 1] is not ('/' or '\\')) start--;
        return path.Substring(start, end - start);
    }

    /// <summary>
    /// File-level targets (imports, usings, top-level code) name the file itself as their symbol, extension included; an
    /// empty symbol is treated the same way.
    /// </summary>
    public static FileLevelAnalysisResult AnalyzeFileLevelConsistency(LocateMutationPayload payload, string? documentFileName)
    {
        string docName = !string.IsNullOrEmpty(documentFileName) ? documentFileName : !string.IsNullOrEmpty(payload.FilePath) ? payload.FilePath : "";
        string? rawSymbol = payload.TargetSymbol == null ? null : JsText.Trim(payload.TargetSymbol);
        return new FileLevelAnalysisResult(string.IsNullOrEmpty(rawSymbol) || JsText.ToLower(BaseName(rawSymbol)) == JsText.ToLower(BaseName(docName)));
    }

    public static bool IsFileLevelTarget(LocateMutationPayload payload, string? documentFileName) =>
        AnalyzeFileLevelConsistency(payload, documentFileName).IsFileLevel;

    public static Range ComputeFullDocumentRange(TextSnapshot document)
    {
        int lastLine = Math.Max(0, document.LineCount - 1);
        int endChar = document.LineCount > 0 ? document.LineAt(lastLine).Text.Length : 0;
        return new Range(new Position(0, 0), new Position(lastLine, endChar));
    }

    /// <summary>
    /// The symbol lookup a change needs before its range can be resolved, or null when it needs none (a whole-file
    /// replacement, or a file-level target such as usings). The editor runs the lookup and passes its result to
    /// <see cref="ResolveTargetRange"/>.
    /// </summary>
    public static SymbolLookupRequest? SymbolLookupFor(LocateMutationPayload payload, string? documentFileName)
    {
        var traits = MutationActions.TraitsOf(payload.Action);
        if (traits.Action == WonderBuild.Core.Models.MutationAction.ReplaceFile) return null;
        if (AnalyzeFileLevelConsistency(payload, documentFileName).IsFileLevel) return null;
        string? targetSymbol = payload.TargetSymbol == null ? null : JsText.Trim(payload.TargetSymbol);
        if (string.IsNullOrEmpty(targetSymbol)) return null;
        return new SymbolLookupRequest(
            targetSymbol,
            payload.Anchor == null ? null : JsText.Trim(payload.Anchor),
            // A whole-symbol delete passes empty code, which SymbolMatching reads as "decide by the anchor's declaration line"
            traits.IsWholeSymbol && !traits.IsInsert ? (traits.IsDelete ? "" : payload.ExpectedReplacement) : null);
    }

    private static string Warn(List<string> warnings, string message)
    {
        Logger.Warn("anchorMatcher", message);
        warnings.Add($"Contrepoint: {message}");
        return message;
    }

    private static InvalidOperationException Refuse(string message) => new(message);

    /// <summary>
    /// The range a change replaces, deletes or inserts before. <paramref name="symbolResult"/> is the outcome of the lookup
    /// <see cref="SymbolLookupFor"/> asked for (required when it asked for one). Throws when the target cannot be located
    /// safely; weaker matches the user should check come back in Warnings.
    /// </summary>
    public static TargetRangeResolution ResolveTargetRange(
        TextSnapshot document,
        LocateMutationPayload payload,
        bool strict = false,
        SymbolResolutionResult? symbolResult = null)
    {
        var traits = MutationActions.TraitsOf(payload.Action);
        bool isFullSymbol = traits.IsWholeSymbol;
        var warnings = new List<string>();
        if (traits.Action == WonderBuild.Core.Models.MutationAction.ReplaceFile)
        {
            return new TargetRangeResolution
            {
                Range = ComputeFullDocumentRange(document),
                Source = ResolutionSource.Ast,
                IsDegradedSignatureOnly = false,
                Reason = "Full file replacement target (ReplaceFile).",
            };
        }

        bool isDelete = traits.IsDelete;
        bool isNew = traits.IsInsert;
        string? anchor = payload.Anchor == null ? null : JsText.Trim(payload.Anchor);
        bool hasAnchor = !string.IsNullOrEmpty(anchor);

        var analysis = AnalyzeFileLevelConsistency(payload, document.FileName);
        bool isFileLevel = analysis.IsFileLevel;
        string? effectiveTargetSymbol = isFileLevel || payload.TargetSymbol == null ? null : JsText.Trim(payload.TargetSymbol);
        bool hasTarget = !string.IsNullOrEmpty(effectiveTargetSymbol);
        string fileName = BaseName(document.FileName);

        Range? scopeRange = null;
        var resolutionSource = ResolutionSource.None;
        bool isDegradedSignatureOnly = false;
        SymbolKind? symbolKind = null;
        SymbolNode? documentSymbol = null;
        string? resolvedTargetSymbol = null;
        bool? preserveMembers = null;
        bool boundsGuessed = false;
        // Where else the change fits, when nothing tells which place is meant: Arm & Locate selects the first and names these.
        OtherPlaces? others = null;
        void WarnOfOthers(int selectedLine)
        {
            if (others != null) Warn(warnings, NormalizedTextScanner.SelectedFirstMessage(selectedLine, others));
        }

        if (analysis.Warning == null && !string.IsNullOrEmpty(payload.TargetSymbol) && isFileLevel)
        {
            Logger.Info("anchorMatcher",
                $"Target '{payload.TargetSymbol}' identified as file-level target for '{document.FileName}'. Bypassing AST symbol lookup.");
        }

        // 1. Resolve symbol boundaries via AST or fallback
        bool insertsAbsentSymbol = false;
        SymbolNode? declaredAtAnchor = null;
        if (hasTarget)
        {
            var symbolRes = symbolResult
                ?? throw Refuse($"Internal error: no symbol lookup result for '{effectiveTargetSymbol}' (see symbolLookupFor).");

            // An insertion whose target the language server confirms does not exist yet (the symbol being created) is
            // located by its anchor alone, file-wide; nothing is replaced and an ambiguous anchor is handled below.
            var knownSymbols = symbolRes.SymbolsWithoutTarget;
            insertsAbsentSymbol = isNew && hasAnchor && knownSymbols != null;
            // A Replace/Delete naming a symbol that does not exist (e.g. a rename's new name) is resolved through its anchor
            // when that verbatim line uniquely sits in an existing declaration's header: the anchor names what is edited.
            declaredAtAnchor = !isNew && hasAnchor && knownSymbols != null
                ? FindDeclarationAtAnchor(document, anchor!, knownSymbols)
                : null;
            if (insertsAbsentSymbol)
            {
                Logger.Info("anchorMatcher", $"'{effectiveTargetSymbol}' is not in the AST yet; locating InsertBefore by anchor file-wide.");
                var soleType = IsClosingBraceAnchor(anchor!) ? FindSoleTopLevelType(knownSymbols!) : null;
                if (soleType != null)
                {
                    scopeRange = soleType.Range;
                    resolutionSource = ResolutionSource.Ast;
                    symbolKind = soleType.Kind;
                    documentSymbol = soleType;
                }
            }
            else if (declaredAtAnchor != null)
            {
                Logger.Info("anchorMatcher", $"'{effectiveTargetSymbol}' is not in the AST; the anchor names the existing declaration '{declaredAtAnchor.Name}'.");
                scopeRange = declaredAtAnchor.Range;
                resolutionSource = ResolutionSource.Ast;
                symbolKind = declaredAtAnchor.Kind;
                documentSymbol = declaredAtAnchor;
                resolvedTargetSymbol = declaredAtAnchor.Name;
            }
            else if (symbolRes.Ambiguous && (strict || symbolRes.Range == null))
            {
                Logger.Warn("anchorMatcher", symbolRes.Reason);
                throw Refuse(symbolRes.Reason);
            }
            else if (symbolRes.Range == null)
            {
                if (strict)
                {
                    string errMsg = $"Target symbol '{effectiveTargetSymbol}' could not be resolved in AST ({symbolRes.Reason}).";
                    Logger.Error("anchorMatcher", $"[Strict Direct Apply] {errMsg}");
                    throw Refuse(errMsg);
                }

                // No direct anchor search here: SymbolLocator gives no range only when its declaration search, which takes
                // the anchor wherever it matches in the file, found nothing either.
                string message = $"Target symbol '{effectiveTargetSymbol}' could not be resolved. Reason: {symbolRes.Reason}";
                Logger.Error("anchorMatcher", message);
                throw Refuse(message);
            }

            if (!insertsAbsentSymbol && declaredAtAnchor == null)
            {
                if (strict && !TrustedSources.Contains(symbolRes.Source))
                {
                    string errMsg = $"Cannot direct-apply to '{effectiveTargetSymbol}': no language-server range ({symbolRes.AstFailureReason ?? "Language Server AST is unavailable"}); only a {symbolRes.Source.Name()} match was found. Use Arm & Locate instead.";
                    Logger.Error("anchorMatcher", $"[Strict Direct Apply] {errMsg}");
                    throw Refuse(errMsg);
                }

                scopeRange = symbolRes.Range;
                others = symbolRes.OtherPlaces;
                resolutionSource = symbolRes.Source;
                isDegradedSignatureOnly = symbolRes.IsDegradedSignatureOnly;
                symbolKind = symbolRes.SymbolKind;
                documentSymbol = symbolRes.DocumentSymbol;
                preserveMembers = symbolRes.PreserveMembers;
                boundsGuessed = symbolRes.BoundsGuessed == true;
                if (symbolRes.BoundsGuessed == true && symbolRes.Range != null)
                {
                    Warn(warnings, $"'{effectiveTargetSymbol}' has unbalanced braces, so where it ends (L{symbolRes.Range.End.Line + 1}) is a guess. Check the selection before pasting.");
                }
                if (!string.IsNullOrEmpty(symbolRes.AnchorInOtherSymbol))
                {
                    Warn(warnings, $"The change's anchor is in '{symbolRes.AnchorInOtherSymbol}', but it names '{effectiveTargetSymbol}'; located '{effectiveTargetSymbol}' by its name. Check the selection, or fix the plan.");
                }
            }
        }

        // 2. Full Symbol Mode: Always trust the Language Server's AST range, starting at column 0
        if (scopeRange != null && (isFullSymbol || (isDelete && !hasAnchor)))
        {
            var fullSymbolRange = new Range(new Position(scopeRange.Start.Line, 0), scopeRange.End);
            WarnOfOthers(documentSymbol?.SelectionRange.Start.Line ?? scopeRange.Start.Line);
            return new TargetRangeResolution
            {
                Range = fullSymbolRange,
                Source = resolutionSource,
                IsDegradedSignatureOnly = isDegradedSignatureOnly,
                Reason = $"Selected symbol '{effectiveTargetSymbol}' via {resolutionSource.Name()}",
                SymbolContainerRange = fullSymbolRange,
                SymbolKind = symbolKind,
                DocumentSymbol = documentSymbol,
                ResolvedTargetSymbol = resolvedTargetSymbol,
                PreserveMembers = preserveMembers,
                Warnings = warnings.Count > 0 ? warnings : null,
            };
        }

        if (!hasAnchor)
        {
            if (strict && !isFullSymbol && !isNew)
            {
                throw Refuse(
                    $"Surgical '{payload.Action}' mutation on '{(hasTarget ? effectiveTargetSymbol : payload.FilePath)}' has no search anchor. Refusing to overwrite full symbol scope.");
            }

            var fallbackScope = scopeRange != null ? new Range(new Position(scopeRange.Start.Line, 0), scopeRange.End) : null;
            if (scopeRange != null) WarnOfOthers(documentSymbol?.SelectionRange.Start.Line ?? scopeRange.Start.Line);
            return new TargetRangeResolution
            {
                Range = fallbackScope,
                Source = resolutionSource,
                IsDegradedSignatureOnly = isDegradedSignatureOnly,
                Reason = scopeRange != null ? "No anchor provided; using symbol scope." : "No anchor or targetSymbol provided.",
                SymbolContainerRange = fallbackScope,
                SymbolKind = symbolKind,
                DocumentSymbol = documentSymbol,
                Warnings = warnings.Count > 0 ? warnings : null,
            };
        }

        // If scopeRange is a 1-line degraded signature, search from that signature line to EOF. Otherwise the search also
        // covers the symbol's doc comment: a block edit may target it (a type's remarks a change makes stale), and some
        // language servers leave it outside the symbol's range (Roslyn starts at the attributes), as a whole-symbol replace
        // already allows for. Only doc comments directly above are taken, never an ordinary comment or other code.
        int startLine = scopeRange != null
            ? (isDegradedSignatureOnly ? scopeRange.Start.Line : SymbolPreamble.StartIncludingDocComment(line => document.LineAt(line).Text, scopeRange.Start.Line))
            : 0;
        int endLine = scopeRange != null && !isDegradedSignatureOnly ? scopeRange.End.Line : document.LineCount - 1;

        // 3. Find normalized anchor inside scope. An insertion anchored on a type's lone closing brace means the type's own
        // brace, never the first inner one (the first member's end). The type is known from the language server, or, without
        // one, from balanced braces (its range then ends on its own brace) whose declaration line says it is a type.
        bool isType = (resolutionSource == ResolutionSource.Ast && IsTypeSymbol(symbolKind))
            || (resolutionSource == ResolutionSource.BraceHeuristic && !boundsGuessed && scopeRange != null
                && DeclaresType(document, scopeRange, effectiveTargetSymbol));
        var anchorSpan = isNew && scopeRange != null && isType && IsClosingBraceAnchor(anchor!)
            ? ClosingBraceSpan(document, scopeRange)
            : FindNormalizedAnchorRange(document, anchor!, startLine, endLine);
        // An insertion goes to the anchor's own line: when the named symbol only holds a line that resembles it and the file has
        // the line itself, once, that line is meant (a new overload put before another member).
        if (isNew && scopeRange != null && anchorSpan != null && !IsClosingBraceAnchor(anchor!) && ResemblesOnly(document, anchor!, anchorSpan, startLine, endLine))
        {
            anchorSpan = null;
        }
        // Where the anchor was searched: an ambiguity refusal lists the matches of that same search.
        int searchFrom = startLine, searchTo = endLine;
        bool searchedFileWide = false;

        // 4. The anchor is the verbatim text the edit replaces. When all of it matches exactly once in the file and that
        // match overlaps the symbol but runs past it (e.g. two adjacent fields named by the first), it is taken whole, as the
        // markup locator does for a comment above a tag: cutting it to the symbol would leave the rest behind.
        if (scopeRange != null && !isNew && !isDegradedSignatureOnly && anchorSpan == null)
        {
            var whole = ExactAnchorOverlapping(document, anchor!, startLine, endLine);
            if (whole != null)
            {
                anchorSpan = whole;
                Warn(warnings, $"The anchor runs past '{effectiveTargetSymbol}' (L{startLine + 1}-L{endLine + 1}); selected all of it (L{whole.StartPos.Line + 1}-L{whole.EndPos.Line + 1}).");
            }
        }

        if (anchorSpan == null && hasTarget)
        {
            // In manual mode, if degraded signature picked the wrong overload, allow global fallback
            if (!strict && isDegradedSignatureOnly)
            {
                var globalFallback = FindNormalizedAnchorRange(document, anchor!, 0, document.LineCount - 1);
                if (globalFallback != null)
                {
                    anchorSpan = globalFallback;
                    (searchFrom, searchTo) = (0, document.LineCount - 1);
                    others = null; // the whole file's matches are counted below
                }
            }

            // An insertion removes nothing, so an anchor found outside the named symbol (e.g. the file's namespace line for
            // new usings) is still a safe insertion point; it is then file-level, not inside the symbol. Ambiguity is handled below.
            if (anchorSpan == null && isNew)
            {
                anchorSpan = FindNormalizedAnchorRange(document, anchor!, 0, document.LineCount - 1);
                if (anchorSpan != null)
                {
                    (searchFrom, searchTo) = (0, document.LineCount - 1);
                    others = null;
                    searchedFileWide = true;
                    Logger.Info("anchorMatcher", $"InsertBefore anchor lies outside '{effectiveTargetSymbol}'; inserting at file level (L{anchorSpan.StartPos.Line + 1}).");
                    scopeRange = null;
                    symbolKind = null;
                    documentSymbol = null;
                }
            }

            if (anchorSpan == null)
            {
                throw Refuse($"Surgical anchor not found inside target symbol '{effectiveTargetSymbol}' (lines {startLine + 1}-{endLine + 1}).");
            }
        }

        // Without a target the search above already covered the whole file (no scope), and a missing anchor with a target
        // was refused above: from here on there is a target, or no scope at all.
        // After a file-wide fallback the matches are the file's, so the refusal names the file, not the symbol.
        string where = hasTarget && !searchedFileWide ? effectiveTargetSymbol! : fileName;
        if (anchorSpan == null)
        {
            if (strict)
            {
                throw Refuse($"Surgical anchor could not be located in '{where}'.");
            }

            return new TargetRangeResolution
            {
                Range = null,
                Source = resolutionSource,
                IsDegradedSignatureOnly = isDegradedSignatureOnly,
                Reason = "Anchor match failed; fell back to scopeRange.",
                SymbolContainerRange = null,
                SymbolKind = symbolKind,
                DocumentSymbol = documentSymbol,
                Warnings = warnings,
            };
        }

        // INVARIANT: an anchor that matches more than one place is refused by direct apply, which writes without anyone looking.
        // Arm & Locate selects the first and names the others: the developer decides (the user, 2026-12-22).
        int matchCount = anchorSpan.MatchCount ?? 1;
        if (matchCount > 1 && strict)
        {
            throw Refuse(NormalizedTextScanner.AmbiguousAnchorMessage(document, anchor!, matchCount, where, searchFrom, searchTo));
        }
        others = OtherPlaces.Join(NormalizedTextScanner.OtherMatches(document, anchor!, matchCount, searchFrom, searchTo), others);
        WarnOfOthers(anchorSpan.StartPos.Line);

        var fullContainerRange = scopeRange != null
            ? new Range(
                new Position(Math.Min(scopeRange.Start.Line, anchorSpan.StartPos.Line), 0),
                anchorSpan.EndPos.Line > scopeRange.End.Line ? anchorSpan.EndPos : scopeRange.End)
            : null;

        return new TargetRangeResolution
        {
            Range = new Range(anchorSpan.StartPos, anchorSpan.EndPos),
            Source = resolutionSource != ResolutionSource.None ? resolutionSource : ResolutionSource.Ast,
            IsDegradedSignatureOnly = false,
            Reason = "Anchor matched successfully.",
            SymbolContainerRange = fullContainerRange,
            SymbolKind = symbolKind,
            DocumentSymbol = documentSymbol,
            ResolvedTargetSymbol = resolvedTargetSymbol,
            Warnings = warnings,
        };
    }

    /// <summary>
    /// The anchor's one exact match in the file (every line, whitespace-normalized; no token fallback), when it
    /// overlaps lines startLine-endLine; null when there is none, several, or it lies elsewhere.
    /// </summary>
    private static MatchSpan? ExactAnchorOverlapping(TextSnapshot document, string anchor, int startLine, int endLine)
    {
        var span = FindNormalizedAnchorRange(document, anchor, 0, document.LineCount - 1, exactOnly: true);
        if (span == null || (span.MatchCount ?? 1) != 1) return null;
        if (span.StartPos.Line > endLine || span.EndPos.Line < startLine) return null;
        return new MatchSpan(span.StartPos, span.EndPos, 1);
    }

    /// <summary>True when <paramref name="found"/> is not the anchor's first line, punctuation aside, and the file has the whole anchor elsewhere exactly once.</summary>
    private static bool ResemblesOnly(TextSnapshot document, string anchor, MatchSpan found, int startLine, int endLine)
    {
        if (FindNormalizedAnchorRange(document, anchor, startLine, endLine, exactOnly: true) != null) return false;
        string first = NormalizeSignatureTokens(anchor.Split('\n')[0]);
        if (first == NormalizeSignatureTokens(document.LineAt(found.StartPos.Line).Text)) return false;
        return FindNormalizedAnchorRange(document, anchor, 0, document.LineCount - 1, exactOnly: true) is { } whole && (whole.MatchCount ?? 1) == 1;
    }

    private static bool IsTypeSymbol(SymbolKind? kind) => kind != null && SymbolMatching.IsTypeSymbolKind(kind.Value);

    /// <summary>
    /// True when the first lines of a brace-matched range declare <paramref name="name"/> as a type (class, interface,
    /// struct, enum, record, trait, object, namespace, module or impl): what a language server's symbol kind would say,
    /// read from the code.
    /// </summary>
    private static bool DeclaresType(TextSnapshot document, Range range, string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        var declaration = JsText.Pattern(
            $"{JsText.Boundary}(class|interface|struct|enum|record|trait|object|namespace|module|impl){JsText.Space}+{JsText.Escape(name)}{JsText.Boundary}");
        int last = Math.Min(range.End.Line, range.Start.Line + 3);
        for (int line = range.Start.Line; line <= last; line++)
        {
            if (JsText.IsMatch(declaration, document.LineAt(line).Text, "anchorMatcher")) return true;
        }
        return false;
    }

    /// <summary>
    /// An InsertBefore anchor consisting only of a closing brace on a type can only mean "before the type's own closing
    /// brace" (append a member); matching it against inner member braces is always wrong.
    /// </summary>
    private static bool IsClosingBraceAnchor(string anchor)
    {
        string trimmed = JsText.Trim(anchor);
        return trimmed is "}" or "};";
    }

    /// <summary>
    /// The innermost declaration whose header (its doc comment, then the start of its range through its name) contains the
    /// anchor's unique match. INVARIANT: the doc comment counts: Roslyn starts a member's range below it, and an anchor
    /// copied from the file starts above it (a rename's declaration was refused when its anchor began at '/// &lt;summary&gt;').
    /// </summary>
    private static SymbolNode? FindDeclarationAtAnchor(TextSnapshot document, string anchor, IReadOnlyList<SymbolNode> symbols)
    {
        var span = FindNormalizedAnchorRange(document, anchor, 0, document.LineCount - 1);
        if (span == null || (span.MatchCount ?? 1) > 1) return null;

        int line = span.StartPos.Line;
        string LineText(int at) => document.LineAt(at).Text;
        SymbolNode? header = null;
        void Visit(IReadOnlyList<SymbolNode>? nodes)
        {
            foreach (var node in nodes ?? Array.Empty<SymbolNode>())
            {
                if (SymbolPreamble.StartIncludingDocComment(LineText, node.Range.Start.Line) <= line && line <= node.SelectionRange.End.Line) header = node;
                Visit(node.Children);
            }
        }
        Visit(symbols);
        return header != null && BraceScanner.IsAstRangeHealthy(document, header.Range, header.Kind).Healthy ? header : null;
    }

    /// <summary>
    /// The file's only top-level type (types directly under namespaces count; nested types do not), or null when the file
    /// declares none or several. A "}" anchor for a member that does not exist yet can only target that type.
    /// </summary>
    private static SymbolNode? FindSoleTopLevelType(IReadOnlyList<SymbolNode> symbols)
    {
        var types = new List<SymbolNode>();
        void Collect(IReadOnlyList<SymbolNode>? nodes)
        {
            foreach (var node in nodes ?? Array.Empty<SymbolNode>())
            {
                if (IsTypeSymbol(node.Kind)) types.Add(node);
                else if (node.Kind is SymbolKind.Namespace or SymbolKind.Module) Collect(node.Children);
            }
        }
        Collect(symbols);
        return types.Count == 1 ? types[0] : null;
    }

    private static MatchSpan? ClosingBraceSpan(TextSnapshot document, Range typeRange)
    {
        int line = typeRange.End.Line;
        string text = document.LineAt(line).Text;
        // text.lastIndexOf('}', from): the search starts at from, clamped to the text.
        int from = Math.Min(Math.Max(0, typeRange.End.Character - 1), text.Length - 1);
        int column = from < 0 ? -1 : text.LastIndexOf('}', from);
        if (column < 0) return null;
        return new MatchSpan(new Position(line, column), new Position(line, column + 1), 1);
    }
}
