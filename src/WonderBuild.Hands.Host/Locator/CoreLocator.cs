using System;
using System.Collections.Generic;
using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Core.Locator;
using WonderBuild.Hands.Host.Core.Outline;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Rpc;
using CoreRange = WonderBuild.Hands.Host.Core.Range;

namespace WonderBuild.Hands.Host.Locator;

/// <summary>
/// The host's entry to the Hands core (src/WonderBuild.Hands.Host/Core, ported from the TypeScript core): the locator
/// methods the host calls, taking its editor types. Each answers as the locator answered when the core ran in
/// TypeScript: an error the core raises, or a parameter the locator refused, surfaces as -32603 with
/// "The locator could not answer {method}: {message}". Stateless and thread-safe; call it off the editor's UI thread
/// (a large file can take tens of milliseconds).
/// </summary>
public sealed class CoreLocator
{
    /// <summary>locator/findAnchor: the first match of <paramref name="anchor"/>, ignoring indentation, spacing and wrapping; null when absent.</summary>
    public TextRange? FindAnchor(OpenDocument document, string anchor) => Answer("locator/findAnchor", () =>
    {
        if (anchor == null || JsText.IsBlank(anchor)) throw MissingParameter("anchor");
        var span = NormalizedTextScanner.FindNormalizedAnchorRange(Snapshot(document), anchor);
        return span == null ? (TextRange?)null : ToTextRange(new CoreRange(span.StartPos, span.EndPos));
    });

    /// <summary>Whether <see cref="FindAnchor"/> finds <paramref name="anchor"/>: the anchor-lost check, run on every watched change.</summary>
    public bool HasAnchor(OpenDocument document, string anchor) => FindAnchor(document, anchor) != null;

    /// <summary>
    /// locator/locateAndPlan: locates the change and plans its edit (the plan, or a refusal with its stage and reason).
    /// <paramref name="symbols"/> null is an editor without symbols for the file (sent as none).
    /// </summary>
    public LocateAndPlanResult LocateAndPlan(OpenDocument document, IReadOnlyList<DocumentSymbol>? symbols, LocateMutationPayload payload, PlanMode mode, bool? symbolProviderKnown = null) =>
        Answer("locator/locateAndPlan", () =>
        {
            var snapshot = Snapshot(document);
            if (payload == null) throw MissingParameter("payload");
            return Core.LocateAndPlan.Run(new LocateAndPlanInput(snapshot, Symbols(symbols), payload, mode, symbolProviderKnown));
        });

    /// <summary>locator/verifyEdit: checks an applied plan against the document before and after the edit.</summary>
    public PostEditVerificationResult VerifyEdit(EditPlan plan, LocateMutationPayload payload, string languageId,
        string beforeText, IReadOnlyList<DocumentSymbol>? beforeSymbols, string afterText, IReadOnlyList<DocumentSymbol>? afterSymbols) =>
        Answer("locator/verifyEdit", () =>
        {
            if (plan == null) throw MissingParameter("plan");
            if (payload == null) throw MissingParameter("payload");
            if (languageId == null) throw MissingParameter("languageId");
            if (beforeText == null) throw MissingParameter("before.text");
            if (afterText == null) throw MissingParameter("after.text");
            // The host always sent both symbol lists, none as an empty one.
            return EditPlan.VerifyEdit(plan, payload, languageId, new DocumentState(beforeText, Symbols(beforeSymbols)), new DocumentState(afterText, Symbols(afterSymbols)));
        });

    /// <summary>locator/checkIndentation of a paste: the text it inserted against the armed text.</summary>
    public IndentationCheckResult CheckPastedIndentation(string pasted, string? expected) => Answer("locator/checkIndentation", () =>
    {
        if (expected == null) throw MissingParameter("expected");
        if (pasted == null) throw MissingParameter("pasted or document");
        return IndentationCheck.CheckPaste(pasted, expected);
    });

    /// <summary>locator/checkIndentation of a saved file: the lines from <paramref name="startLine"/> against the armed text.</summary>
    public IndentationCheckResult CheckSavedIndentation(string document, int startLine, string? expected) => Answer("locator/checkIndentation", () =>
    {
        if (expected == null) throw MissingParameter("expected");
        if (document == null) throw MissingParameter("pasted or document");
        if (startLine < 0) throw MissingParameter("startLine");
        return IndentationCheck.CheckSaved(document, startLine, expected);
    });

    /// <summary>locator/outlineFile: a file's outline for the symbol map (markup from its text, other files from the symbols).</summary>
    public OutlineFileResult OutlineFile(string filePath, string? text, IReadOnlyList<DocumentSymbol>? symbols) => Answer("locator/outlineFile", () =>
    {
        if (filePath == null) throw MissingParameter("filePath");
        return SymbolOutline.OutlineFile(filePath, text ?? "", symbols == null ? Array.Empty<DocumentSymbol>() : SymbolDepth.Cap(symbols));
    });

    /// <summary>locator/collapseFolders on files counted per folder: the folders to collapse, the table's limit when <paramref name="limit"/> is not positive.</summary>
    public IReadOnlyList<CollapsedFolder> CollapseFolders(IReadOnlyList<FolderFileCounts> counts, int? limit) =>
        Answer("locator/collapseFolders", () =>
        {
            if (counts == null) throw new RpcException(RpcException.InvalidParams, "Missing or invalid required parameter: 'files' or 'counts'");
            return Core.Outline.FileKinds.CollapseFolders(counts, limit);
        });

    /// <summary>locator/fileKinds: the outline's file-kind table.</summary>
    public FileKindsTable FileKinds => Core.Outline.FileKinds.Table;

    /// <summary>The document as the core reads it; a missing one, or a missing field, refused as the locator refused it.</summary>
    private static TextSnapshot Snapshot(OpenDocument document)
    {
        if (document == null) throw MissingParameter("document");
        if (document.Text == null) throw MissingParameter("document.text");
        if (document.FilePath == null) throw MissingParameter("document.fileName");
        if (document.LanguageId == null) throw MissingParameter("document.languageId");
        return new(document.Text, document.FilePath, document.LanguageId, document.Version);
    }

    /// <summary>
    /// The editor's symbols as the core takes them (none: an empty list); a missing detail is "". A tree deeper than
    /// <see cref="SymbolDepth.DefaultMax"/> levels is cut there (see <see cref="SymbolDepth"/>): every tree enters the core here
    /// or, for the outline, through <see cref="OutlineFile"/>.
    /// </summary>
    public static IReadOnlyList<SymbolNode> Symbols(IReadOnlyList<DocumentSymbol>? symbols) =>
        symbols == null || symbols.Count == 0 ? Array.Empty<SymbolNode>() : Convert(SymbolDepth.Cap(symbols));

    private static IReadOnlyList<SymbolNode> Convert(IReadOnlyList<DocumentSymbol>? symbols)
    {
        if (symbols == null || symbols.Count == 0) return Array.Empty<SymbolNode>();
        var nodes = new SymbolNode[symbols.Count];
        for (int i = 0; i < nodes.Length; i++)
        {
            var s = symbols[i];
            nodes[i] = new SymbolNode(s.Name, (SymbolKind)s.Kind, ToCoreRange(s.Range), ToCoreRange(s.SelectionRange), Convert(s.Children), s.Detail ?? "");
        }
        return nodes;
    }

    public static CoreRange ToCoreRange(TextRange r) => new(r.Start.Line, r.Start.Character, r.End.Line, r.End.Character);

    public static TextRange ToTextRange(CoreRange r) =>
        new(new TextPosition(r.Start.Line, r.Start.Character), new TextPosition(r.End.Line, r.End.Character));

    /// <summary>The core's answer; what it throws, as the locator reported it.</summary>
    private static T Answer<T>(string method, Func<T> call)
    {
        try
        {
            return call();
        }
        catch (Exception ex) when (ex is not RpcException and not OperationCanceledException)
        {
            throw new RpcException(RpcException.InternalError, $"The locator could not answer {method}: {ex.Message}");
        }
        catch (RpcException ex) when (ex.Code == RpcException.InvalidParams)
        {
            throw new RpcException(RpcException.InternalError, $"The locator could not answer {method}: {ex.Message}");
        }
    }

    private static RpcException MissingParameter(string name) =>
        new(RpcException.InvalidParams, $"Missing or invalid required parameter: '{name}'");
}
