using System;
using WonderBuild.Core.Models;

namespace WonderBuild.Hands.Host.Core;

/// <summary>What an action implies for locating and applying; derived only from the action itself.</summary>
/// <param name="IsDelete">Removes a block or a whole symbol (not a file).</param>
public sealed record ActionTraits(MutationAction Action, bool IsInsert, bool IsDelete, bool IsWholeSymbol, bool IsFileOperation);

/// <summary>The mutation actions (core/mutationActions.ts).</summary>
public static class MutationActions
{
    private static readonly MutationAction[] Current =
    [
        MutationAction.InsertBefore, MutationAction.ReplaceBlock, MutationAction.DeleteBlock, MutationAction.ReplaceSymbol,
        MutationAction.DeleteSymbol, MutationAction.CreateFile, MutationAction.ReplaceFile, MutationAction.DeleteFile,
    ];

    /// <summary>
    /// Reads the action of a payload; anything but one of the current action names (any case, trimmed) is rejected with
    /// "Unknown mutation action '...'.".
    /// </summary>
    public static ActionTraits TraitsOf(string? raw)
    {
        string key = JsText.ToLower(JsText.Trim(raw ?? ""));
        MutationAction? found = null;
        foreach (var a in Current)
        {
            if (a.ToString().ToLowerInvariant() == key)
            {
                found = a;
                break;
            }
        }
        // A missing action reads 'undefined' in the core's message (the wire leaves it out; null is never sent).
        if (found is not { } action) throw new InvalidOperationException($"Unknown mutation action '{raw ?? "undefined"}'.");

        return new ActionTraits(
            action,
            IsInsert: action == MutationAction.InsertBefore,
            IsDelete: action is MutationAction.DeleteBlock or MutationAction.DeleteSymbol,
            IsWholeSymbol: action is MutationAction.ReplaceSymbol or MutationAction.DeleteSymbol,
            IsFileOperation: action is MutationAction.CreateFile or MutationAction.ReplaceFile or MutationAction.DeleteFile);
    }
}
