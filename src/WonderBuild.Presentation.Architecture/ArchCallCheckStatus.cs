using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Architecture;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// How complete a project's cached call data is: the editor may answer for only some anchors in time
/// (<see cref="SkippedTargets"/>, each "file:symbol" as the editor reports it). Partial data lists fewer calls than the
/// code makes, so "calls nothing" from it is not evidence.
/// </summary>
public sealed record ArchCallCheckStatus(bool IsComplete, IReadOnlyList<string> SkippedTargets)
{
    /// <summary>True when any of <paramref name="anchors"/> is among the anchors the editor did not check.</summary>
    public bool SkippedAnyOf(IEnumerable<ArchAnchor> anchors)
    {
        if (SkippedTargets.Count == 0) return false;
        var skipped = SkippedTargets.Select(Split).ToList();
        return anchors.Any(a =>
        {
            string file = Normalize(a.RelativeFilePath);
            return skipped.Any(s => string.Equals(s.Symbol, a.SymbolPath, StringComparison.Ordinal)
                                    && (s.File.EndsWith("/" + file, StringComparison.OrdinalIgnoreCase)
                                        || string.Equals(s.File, file, StringComparison.OrdinalIgnoreCase)));
        });
    }

    // "src/A.cs:A.Run" → ("src/A.cs", "A.Run"): the symbol follows the first ':' after any drive ("C:"), since a
    // symbol name can hold ':' too ("Foo::bar", ObjC selectors).
    private static (string File, string Symbol) Split(string target)
    {
        int start = target.Length > 2 && target[1] == ':' && char.IsLetter(target[0]) ? 2 : 0;
        int colon = target.IndexOf(':', start);
        return colon <= 0 ? (Normalize(target), string.Empty) : (Normalize(target[..colon]), target[(colon + 1)..]);
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('.', '/');
}
