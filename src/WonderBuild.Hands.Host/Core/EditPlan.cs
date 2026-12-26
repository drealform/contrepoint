using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using WonderBuild.Core.Models;
using WonderBuild.Hands.Host.Core.Locator;

namespace WonderBuild.Hands.Host.Core;

/// <summary>
/// How the plan is used. The two flows differ in four rules: Direct refuses code edited since the change was generated, Arm
/// warns (<see cref="LocateMutationPayload.RefuseIfEdited"/> makes it refuse too); Direct refuses a degraded (signature-only) location, Arm
/// accepts it and the editor warns; Arm leaves a whole-file replacement's conflict check to the editor; Direct writes
/// nothing for a delete, Arm keeps the aligned replacement text as the change's expected text.
/// </summary>
public enum PlanMode
{
    /// <summary>Arm &amp; Locate ("arm" on the wire).</summary>
    Arm,

    /// <summary>Direct apply ("direct" on the wire).</summary>
    Direct,
}

/// <summary>Where planning refused: locating, the conflict check, or validating the replacement.</summary>
public enum RefusalStage
{
    Locator,
    Drift,
    Validation,
}

/// <summary>A plan (<see cref="EditPlan"/>) or a refusal (<see cref="EditPlanRefusal"/>).</summary>
public abstract record EditPlanResult
{
    private protected EditPlanResult()
    {
    }

    public abstract bool Ok { get; }
}

/// <summary>The exact edit for a located target: which text to replace and with what.</summary>
/// <param name="LocatedRange">The located code, conflict-checked: what Arm &amp; Locate highlights before an insertion moves the caret.</param>
/// <param name="EditRange">The span the edit replaces (empty for an insertion at the end of the file).</param>
/// <param name="Text">The text that replaces EditRange (aligned to the target's indentation).</param>
/// <param name="NextBaselineText">The baseline for the file's next change: the sent baseline with this edit applied; null without a baseline.</param>
/// <param name="Warnings">Messages for the user about how the edit was adjusted (Arm &amp; Locate shows them); null when none.</param>
public sealed record EditPlan(
    ActionTraits Traits,
    TargetRangeResolution Resolution,
    Range LocatedRange,
    Range EditRange,
    string Text,
    string? NextBaselineText,
    IReadOnlyList<string>? Warnings) : EditPlanResult
{
    public override bool Ok => true;

    /// <summary>
    /// Plans an edit (core/editPlan.ts planEdit). Every editor plans with this and then only presents (Arm &amp; Locate)
    /// or applies (direct apply) the plan.
    /// </summary>
    public static EditPlanResult PlanEdit(TextSnapshot document, LocateMutationPayload payload, TargetRangeResolution resolution, PlanMode mode)
    {
        var traits = MutationActions.TraitsOf(payload.Action);
        var targetRange = resolution.Range;
        if (targetRange == null)
        {
            return new EditPlanRefusal(RefusalStage.Locator, $"Target '{payload.TargetSymbol ?? payload.Anchor ?? "undefined"}' not found.");
        }
        if (mode == PlanMode.Direct && resolution.IsDegradedSignatureOnly)
        {
            return new EditPlanRefusal(RefusalStage.Locator,
                $"Cannot direct-apply '{payload.TargetSymbol ?? "null"}': AST is degraded and symbol bounds could not be verified.");
        }

        var locatedRange = EditSpan(document, targetRange, traits);

        // Arm & Locate selects code edited since the change was generated and warns: the developer decides what to paste.
        var warnings = new List<string>();
        bool skipDriftCheck = mode == PlanMode.Arm && traits.Action == MutationAction.ReplaceFile;
        if (!skipDriftCheck && DriftValidator.FindDrift(document, locatedRange, payload.Drift) is { } drift)
        {
            if (mode == PlanMode.Direct || payload.RefuseIfEdited)
            {
                return new EditPlanRefusal(RefusalStage.Drift, drift.Refusal, locatedRange);
            }
            warnings.Add(drift.Warning);
        }

        // A replacement without the symbol's attributes/doc comment would delete them. Direct apply refuses it (the model's
        // slip is reported, not worked around); Arm & Locate selects from the declaration down instead, so they stay, and warns.
        var omitted = OmittedPreamble(document, locatedRange, payload, traits);
        if (omitted != null)
        {
            int? offset = mode == PlanMode.Arm ? SymbolPreamble.DeclarationLineOffset(document.GetText(locatedRange), payload.Anchor) : null;
            if (offset == null)
            {
                return new EditPlanRefusal(RefusalStage.Validation, SymbolPreamble.OmittedPreambleReason(payload.TargetSymbol, omitted), locatedRange);
            }
            locatedRange = new Range(new Position(locatedRange.Start.Line + offset.Value, 0), locatedRange.End);
            warnings.Add(SymbolPreamble.KeptPreambleWarning(payload.TargetSymbol, omitted));
        }

        string rawCode = mode == PlanMode.Direct && traits.IsDelete ? "" : (payload.ExpectedReplacement ?? "");
        var editRange = locatedRange;
        string text;
        if (traits.Action == MutationAction.ReplaceFile)
        {
            text = rawCode;
        }
        else if (traits.IsInsert)
        {
            var insertPos = ComputeAdditionInsertPosition(
                document,
                locatedRange,
                payload.Anchor != null && !JsText.IsBlank(payload.Anchor),
                resolution.SymbolKind,
                resolution.DocumentSymbol);
            var addition = BuildAdditionLineReplacement(document, insertPos, rawCode);
            editRange = addition.Range;
            text = addition.Payload;
        }
        else
        {
            int anchorLine = locatedRange.Start.Line;
            string targetLineText = document.LineCount > 0 ? document.LineAt(anchorLine).Text : "";
            string targetIndent = LeadingIndent(targetLineText);
            text = mode == PlanMode.Direct && traits.IsDelete ? "" : IndentationAligner.AlignIndentation(rawCode, targetIndent, false, document.LanguageId, document.GetText(locatedRange));
        }

        return new EditPlan(
            traits,
            resolution,
            locatedRange,
            editRange,
            text,
            NextBaselineAfter(payload, document.GetText(), editRange, traits.IsDelete ? "" : text),
            warnings.Count > 0 ? warnings : null);
    }

    /// <summary>
    /// Checks an applied plan (core/editPlan.ts verifyEdit): delimiter and markup balance, and that the edit removed no
    /// symbol besides its target. The editor reverts the edit when this fails.
    /// INVARIANT: the target is the symbol the locator chose, not its name looked up again, which would repeat its mistakes.
    /// </summary>
    public static PostEditVerificationResult VerifyEdit(EditPlan plan, LocateMutationPayload payload, string languageId, DocumentState before, DocumentState after) =>
        AstVerifier.VerifyPostEditIntegrity(Verification(plan.Traits, plan.Resolution.ResolvedTargetSymbol, plan.Resolution.PreserveMembers, payload, languageId, before, after)
            with { Target = plan.Resolution.DocumentSymbol, EditedRange = plan.LocatedRange });

    /// <summary>
    /// <c>locator/verifyEdit</c>: <see cref="VerifyEdit(EditPlan, LocateMutationPayload, string, DocumentState, DocumentState)"/>
    /// with only what it reads of the plan: its traits and the target the locator resolved.
    /// </summary>
    public static PostEditVerificationResult VerifyEdit(
        ActionTraits traits, string? resolvedTargetSymbol, bool? preserveMembers,
        LocateMutationPayload payload, string languageId, DocumentState before, DocumentState after) =>
        AstVerifier.VerifyPostEditIntegrity(Verification(traits, resolvedTargetSymbol, preserveMembers, payload, languageId, before, after));

    private static PostEditVerificationInput Verification(
        ActionTraits traits, string? resolvedTargetSymbol, bool? preserveMembers,
        LocateMutationPayload payload, string languageId, DocumentState before, DocumentState after) =>
        new(languageId, before.Text, after.Text, before.Symbols, after.Symbols, resolvedTargetSymbol ?? payload.TargetSymbol, traits.Action.ToString(), preserveMembers == true);

    /// <summary>
    /// The lines an edit covers: an insertion keeps the located range; any other edit starts at column 0 so existing
    /// leading spaces are replaced; a whole-symbol action also owns the doc comment directly above the symbol.
    /// </summary>
    public static Range EditSpan(TextSnapshot document, Range targetRange, ActionTraits traits)
    {
        if (traits.IsInsert) return new Range(targetRange.Start, targetRange.End);
        int startLine = traits.IsWholeSymbol
            ? SymbolPreamble.StartIncludingDocComment(line => document.LineAt(line).Text, targetRange.Start.Line)
            : targetRange.Start.Line;
        var span = new Range(new Position(startLine, 0), targetRange.End);
        return traits.IsDelete ? WholeLineDeleteSpan(document, span) : span;
    }

    /// <summary>
    /// A delete takes its lines whole, line breaks included, so no empty lines are left where the code was; when a blank
    /// line separated it from both neighbours, one of the two goes with it. When code follows on its last line, the delete
    /// runs from its first character up to that code, which takes its place and its indentation.
    /// </summary>
    public static Range WholeLineDeleteSpan(TextSnapshot document, Range span)
    {
        string endLine = document.LineAt(span.End.Line).Text;
        // The end clamped to its line: a negative character is the line's start.
        int endCharacter = Math.Clamp(span.End.Character, 0, endLine.Length);
        string rest = endLine.Substring(endCharacter);
        if (!JsText.IsBlank(rest))
        {
            var start = new Position(span.Start.Line, document.LineAt(span.Start.Line).FirstNonWhitespaceCharacterIndex);
            return new Range(start, new Position(span.End.Line, endCharacter + rest.Length - JsText.TrimStart(rest).Length));
        }
        bool Blank(int line) => line >= 0 && line < document.LineCount && document.LineAt(line).IsEmptyOrWhitespace;

        int after = span.End.Line + 1;
        if (Blank(after) && (span.Start.Line == 0 || Blank(span.Start.Line - 1))) after++;
        if (after < document.LineCount) return new Range(span.Start, new Position(after, 0));

        // It runs to the end of the file: the line break before it goes instead
        var from = span.Start.Line > 0 ? document.LineAt(span.Start.Line - 1).Range.End : span.Start;
        return new Range(from, document.LineAt(document.LineCount - 1).Range.End);
    }

    /// <summary>
    /// A ReplaceSymbol overwrites the language server's span, attributes and doc comment included; a replacement that
    /// drops them would delete them silently, so it is refused (the model must repeat them, changed or not).
    /// </summary>
    private static IReadOnlyList<string>? OmittedPreamble(TextSnapshot document, Range span, LocateMutationPayload payload, ActionTraits traits)
    {
        if (traits.Action != MutationAction.ReplaceSymbol) return null;
        return SymbolPreamble.FindOmittedPreamble(document.GetText(span), payload.Anchor, payload.ExpectedReplacement ?? "");
    }

    /// <summary>
    /// The baseline for the file's next change: the sent baseline with this edit applied, or (without one) null, so the
    /// live text at completion is taken instead.
    /// </summary>
    public static string? NextBaselineAfter(LocateMutationPayload payload, string liveText, Range range, string replacement)
    {
        if (!DriftValidator.HasBaseline(payload.Drift)) return null;
        // Lines matched as the conflict check matched them: a re-indented line it accepted maps onto its baseline line, so
        // the edit replaces that line instead of being glued in front of it.
        return new BaselineComparison(payload.BaselineText!, liveText, ignoreIndentation: !DriftValidator.IndentationIsMeaning(payload.FilePath)).ApplyEdit(
            new LivePosition(range.Start.Line, range.Start.Character), new LivePosition(range.End.Line, range.End.Character), replacement);
    }

    private static bool IsContainerKind(SymbolKind kind) => kind is SymbolKind.Class or SymbolKind.Interface or SymbolKind.Struct
        or SymbolKind.Namespace or SymbolKind.Module or SymbolKind.Package or SymbolKind.Enum;

    /// <summary>Type containers: an anchor on their header puts new code before them. Namespaces and modules always take it inside.</summary>
    private static bool IsTypeKind(SymbolKind kind) => kind is SymbolKind.Class or SymbolKind.Interface or SymbolKind.Struct or SymbolKind.Enum;

    // /^\s*(?:\[[^\]]+\]|@[A-Za-z_$][\w$.]*|\/\/\/|##)/
    private static readonly Regex AttributeOrDocCommentLine =
        new($@"^{JsText.Space}*(?:\[[^\]]+\]|@[A-Za-z_$][A-Za-z0-9_$.]*|///|##)", RegexOptions.CultureInvariant);

    // /^\s*\};?\s*$/
    private static readonly Regex LoneClosingBrace = new($@"^{JsText.Space}*\}};?{JsText.Space}*\z", RegexOptions.CultureInvariant);

    private static bool HasChildren(SymbolNode? s) => s?.Children is { Count: > 0 };

    /// <summary>Line whose indentation a new member of the container should copy: its last member, else the line above the closing delimiter.</summary>
    private static int MemberIndentLine(SymbolNode container, int closingLine)
    {
        var children = container.Children;
        return children is { Count: > 0 }
            ? children[children.Count - 1].Range.Start.Line
            : Math.Max(container.Range.Start.Line, closingLine - 1);
    }

    /// <summary>The nearest non-blank line above <paramref name="line"/>, or the line itself when there is none.</summary>
    private static int CodeLineAbove(TextSnapshot document, int line)
    {
        for (int above = line - 1; above >= 0; above--)
        {
            if (!JsText.IsBlank(document.LineAt(above).Text)) return above;
        }
        return line;
    }

    private static int WalkUpLeadingAttributesAndDocComments(TextSnapshot document, int startLine, int minLine = 0)
    {
        int line = startLine;
        while (line > minLine)
        {
            if (AttributeOrDocCommentLine.IsMatch(document.LineAt(line - 1).Text)) line--;
            else break;
        }
        return line;
    }

    /// <summary>Where an insertion goes: the line it is put before, the line whose indentation it takes, and whether it goes past the end.</summary>
    public static AdditionInsertPosition ComputeAdditionInsertPosition(
        TextSnapshot document,
        Range effectiveRange,
        bool hasAnchor,
        SymbolKind? symbolKind = null,
        SymbolNode? documentSymbol = null)
    {
        bool isContainer = (symbolKind is { } k && IsContainerKind(k)) || HasChildren(documentSymbol);

        int containerDeclEndLine = documentSymbol?.SelectionRange != null
            ? documentSymbol.SelectionRange.End.Line
            : effectiveRange.Start.Line;

        bool anchoredOnContainerHeader = hasAnchor && documentSymbol != null && effectiveRange.Start.Line <= containerDeclEndLine;

        // Tier 0: the anchor is a type's own declaration line. InsertBefore means before the anchor, which stays: the new
        // code goes before the type, above its attributes and doc comments. Never redirected inside: a later ReplaceSymbol
        // of the type would replace the inserted code away.
        SymbolKind? containerKind = documentSymbol?.Kind ?? symbolKind;
        if (anchoredOnContainerHeader && containerKind is { } ck && IsTypeKind(ck))
        {
            int headerLine = Math.Min(documentSymbol!.Range.Start.Line, effectiveRange.Start.Line);
            return new AdditionInsertPosition(WalkUpLeadingAttributesAndDocComments(document, headerLine), headerLine, false);
        }

        // Tier 1: Container-level addition (no anchor, or anchored on a namespace/module header): the new code becomes the
        // container's first member
        if (isContainer && (!hasAnchor || anchoredOnContainerHeader))
        {
            if (HasChildren(documentSymbol))
            {
                var firstChild = documentSymbol!.Children![0];
                int minMemberLine = Math.Min(document.LineCount - 1, containerDeclEndLine + 1);
                int firstMemberLine = WalkUpLeadingAttributesAndDocComments(document, firstChild.Range.Start.Line, minMemberLine);
                return new AdditionInsertPosition(firstMemberLine, firstChild.Range.Start.Line, false);
            }

            if (!hasAnchor && effectiveRange.End.Line > effectiveRange.Start.Line)
            {
                string endLineText = JsText.Trim(document.LineAt(effectiveRange.End.Line).Text);
                if (endLineText.StartsWith('}'))
                {
                    return new AdditionInsertPosition(effectiveRange.End.Line, Math.Max(effectiveRange.Start.Line, effectiveRange.End.Line - 1), false);
                }
            }
        }

        // Tier 2: InsertBefore an inner member, statement, XAML tag, or .tscn node
        if (hasAnchor)
        {
            int targetStartLine = effectiveRange.Start.Line;
            if (HasChildren(documentSymbol))
            {
                var matchingChild = documentSymbol!.Children!.FirstOrDefault(c =>
                    c.SelectionRange.Start.Line == effectiveRange.Start.Line ||
                    (c.Range.Start.Line <= effectiveRange.Start.Line && effectiveRange.Start.Line <= c.SelectionRange.End.Line));
                if (matchingChild != null) targetStartLine = Math.Min(targetStartLine, matchingChild.Range.Start.Line);
            }

            int minInnerLine = documentSymbol != null ? containerDeclEndLine + 1 : 0;
            int insertLine = WalkUpLeadingAttributesAndDocComments(document, targetStartLine, Math.Min(targetStartLine, minInnerLine));
            // Before the container's own closing delimiter the new code is a member, so it takes member indentation.
            bool closesContainer = isContainer && documentSymbol != null && effectiveRange.Start.Line == documentSymbol.Range.End.Line;
            // Without a symbol (no language server), code put before a lone closing brace goes inside its block: it takes the
            // indentation of the nearest code above, the block's last member or statement, not the brace's own.
            bool beforeLoneBrace = documentSymbol == null && LoneClosingBrace.IsMatch(document.LineAt(effectiveRange.Start.Line).Text);
            return new AdditionInsertPosition(
                insertLine,
                closesContainer
                    ? MemberIndentLine(documentSymbol!, effectiveRange.Start.Line)
                    : beforeLoneBrace ? CodeLineAbove(document, effectiveRange.Start.Line) : effectiveRange.Start.Line,
                false);
        }

        int nextLine = effectiveRange.End.Line + 1;
        return new AdditionInsertPosition(nextLine, effectiveRange.Start.Line, nextLine >= document.LineCount);
    }

    /// <summary>
    /// The edit that inserts <paramref name="rawCode"/> at <paramref name="insertPos"/>: the insertion line is replaced
    /// by the aligned code followed by that line (a blank line between them for multi-line code that is not markup), or
    /// past the end, the code is appended on a new line.
    /// </summary>
    public static AdditionLineReplacement BuildAdditionLineReplacement(TextSnapshot document, AdditionInsertPosition insertPos, string rawCode)
    {
        var (insertLine, indentLine, isAtOrPastEof) = insertPos;

        if (isAtOrPastEof || document.LineCount == 0)
        {
            string targetLineText = document.LineCount > 0 ? document.LineAt(Math.Min(indentLine, document.LineCount - 1)).Text : "";
            string aligned = IndentationAligner.AlignIndentation(rawCode, LeadingIndent(targetLineText), false, document.LanguageId);
            if (!aligned.StartsWith('\n')) aligned = "\n" + aligned;
            var caret = document.LineCount > 0 ? document.LineAt(document.LineCount - 1).Range.End : new Position(0, 0);
            return new AdditionLineReplacement(new Range(caret, caret), aligned);
        }

        string existingLine = document.LineAt(insertLine).Text;
        string targetIndent = LeadingIndent(document.LineAt(indentLine).Text);

        string trimmedExisting = JsText.Trim(existingLine);
        bool isClosingMarkupTag = trimmedExisting.StartsWith("</", StringComparison.Ordinal);
        if (isClosingMarkupTag && indentLine == insertLine) targetIndent += "    ";

        string alignedNewCode = IndentationAligner.AlignIndentation(rawCode, targetIndent, false, document.LanguageId);
        bool isMarkupLine = trimmedExisting.StartsWith('<');
        string separator = alignedNewCode.Contains('\n') && !isMarkupLine ? "\n\n" : "\n";
        return new AdditionLineReplacement(
            new Range(new Position(insertLine, 0), new Position(insertLine, existingLine.Length)),
            alignedNewCode + separator + existingLine);
    }

    /// <summary>The line's leading spaces and tabs (/^[ \t]*/).</summary>
    private static string LeadingIndent(string line)
    {
        int n = 0;
        while (n < line.Length && line[n] is ' ' or '\t') n++;
        return line.Substring(0, n);
    }
}

/// <summary>Why no edit can be planned; the editor shows <see cref="RevealRange"/> (when set) so the user sees where it was aimed.</summary>
public sealed record EditPlanRefusal(RefusalStage Stage, string Reason, Range? RevealRange = null) : EditPlanResult
{
    public override bool Ok => false;
}

/// <summary>A document's text and its language-server symbols at one moment (symbols null when the server gave none).</summary>
public sealed record DocumentState(string Text, IReadOnlyList<SymbolNode>? Symbols);

/// <summary>Where an insertion goes (see <see cref="EditPlan.ComputeAdditionInsertPosition"/>).</summary>
public readonly record struct AdditionInsertPosition(int InsertLine, int IndentLine, bool IsAtOrPastEof);

/// <summary>The span an insertion replaces and the text that replaces it.</summary>
public sealed record AdditionLineReplacement(Range Range, string Payload);
