using System;
using System.IO;

namespace WonderBuild.Core.Models;

public static class MutationActions
{
    public static bool IsWholeSymbol(this MutationAction action) => action is MutationAction.ReplaceSymbol or MutationAction.DeleteSymbol;

    public static bool IsDeletion(this MutationAction action) =>
        action is MutationAction.DeleteBlock or MutationAction.DeleteSymbol or MutationAction.DeleteFile;

    /// <summary>
    /// Deletes located without code: a symbol by its name, a file by its path. They skip synthesis and are ready at once.
    /// A DeleteBlock still goes through synthesis, which can correct its verbatim anchor.
    /// </summary>
    public static bool NeedsNoCode(this MutationAction action) =>
        action is MutationAction.DeleteSymbol or MutationAction.DeleteFile;

    public static bool IsFileOperation(this MutationAction action) =>
        action is MutationAction.CreateFile or MutationAction.ReplaceFile or MutationAction.DeleteFile;

    /// <summary>Work the user does by hand: it is marked done or rejected, never armed or applied.</summary>
    public static bool IsManual(this MutationAction action) => action == MutationAction.Manual;

    /// <summary>
    /// INVARIANT: every change on its way to the editor passes here, and a Manual change never does.
    /// Only an explicit delete removes code: any other action without code is refused, never turned into a deletion.
    /// CreateFile is the exception: an empty new file (__init__.py, py.typed, .gitkeep) is a valid result, and Hands
    /// refuses an empty create over a file that already has content.
    /// </summary>
    public static MutationAction EnsureDispatchable(this MutationAction action, string? replacementCode)
    {
        if (action.IsManual()) throw new InvalidOperationException("A Manual change is done by the user; it cannot be sent to the editor.");

        return action.IsDeletion() || action == MutationAction.CreateFile || !string.IsNullOrWhiteSpace(replacementCode)
            ? action
            : throw new InvalidOperationException($"{action} has no code to apply; only a Delete action may remove code.");
    }

    /// <summary>
    /// Code outside any member (imports, usings, top-level statements) names the file itself as its symbol, extension
    /// included, so it cannot be mistaken for a member.
    /// </summary>
    public static bool IsFileScope(string? targetSymbol, string? filePath) =>
        !string.IsNullOrWhiteSpace(targetSymbol) && !string.IsNullOrWhiteSpace(filePath) &&
        string.Equals(targetSymbol.Trim(), Path.GetFileName(filePath), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads current names and the legacy encoding (Replace/Delete plus a whole-symbol flag, 'new'/'add' aliases) used
    /// by stored history and older plans.
    /// </summary>
    public static bool TryParse(string? raw, bool legacyWholeSymbol, out MutationAction action)
    {
        action = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string key = raw.Trim().Replace("_", string.Empty).Replace("-", string.Empty).Replace(" ", string.Empty).ToLowerInvariant();
        MutationAction? parsed = key switch
        {
            "insertbefore" or "insert" or "new" or "add" => MutationAction.InsertBefore,
            "replaceblock" => MutationAction.ReplaceBlock,
            "deleteblock" => MutationAction.DeleteBlock,
            "replacesymbol" => MutationAction.ReplaceSymbol,
            "deletesymbol" => MutationAction.DeleteSymbol,
            "replace" => legacyWholeSymbol ? MutationAction.ReplaceSymbol : MutationAction.ReplaceBlock,
            "delete" or "remove" => legacyWholeSymbol ? MutationAction.DeleteSymbol : MutationAction.DeleteBlock,
            "createfile" => MutationAction.CreateFile,
            "replacefile" => MutationAction.ReplaceFile,
            "deletefile" => MutationAction.DeleteFile,
            "manual" => MutationAction.Manual,
            _ => null
        };

        if (parsed is not { } value) return false;
        action = value;
        return true;
    }

}
