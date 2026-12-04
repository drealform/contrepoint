using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Level1;

/// <summary>
/// Which uncovered files Map the rest sends. Left out: files that never hold a step (generated code, database
/// migrations, files that only declare interfaces or enums) and files an earlier Map the rest found no step in whose
/// outline has not changed since (<see cref="ArchLevel1Graph.NoStepFiles"/>).
/// </summary>
public static class ArchRestFiles
{
    private static readonly HashSet<string> ContainerKinds = new(StringComparer.OrdinalIgnoreCase) { "namespace", "module", "package" };
    private static readonly HashSet<string> DeclarationOnlyKinds = new(StringComparer.OrdinalIgnoreCase) { "interface", "enum" };

    /// <summary>The outline hash <see cref="ArchCheckedFile.OutlineHash"/> stores: the whole file's symbols, without its text.</summary>
    public static string OutlineHash(FileSymbolOutline outline) => ArchSymbolUtilities.ComputeSignatureHash(outline, null);

    /// <summary>
    /// True for a file that never holds a step: generated, in a <c>Migrations</c> folder, or declaring only interfaces
    /// and enums (inside namespaces). A file without an outline is not judged here.
    /// </summary>
    public static bool NeverBehavior(string relativeFilePath, FileSymbolOutline? outline)
    {
        if (outline == null) return false;
        if (outline.IsGenerated) return true;
        var segments = relativeFilePath.Replace('\\', '/').Split('/');
        if (segments.Take(segments.Length - 1).Any(s => string.Equals(s, "Migrations", StringComparison.OrdinalIgnoreCase))) return true;

        var declared = TopLevelDeclarations(outline.Symbols).ToList();
        return declared.Count > 0 && declared.All(s => DeclarationOnlyKinds.Contains(s.Kind));
    }

    /// <summary>
    /// <paramref name="uncovered"/> without the files that never hold a step and the ones in
    /// <paramref name="noStepFiles"/> whose outline still has the stored hash, in their order.
    /// </summary>
    public static IReadOnlyList<string> Filter(
        IEnumerable<string> uncovered, IReadOnlyList<ArchCheckedFile>? noStepFiles, Func<string, FileSymbolOutline?> outlineOf)
    {
        var checkedHash = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in noStepFiles ?? Array.Empty<ArchCheckedFile>()) checkedHash[f.RelativeFilePath] = f.OutlineHash;
        var result = new List<string>();
        foreach (var file in uncovered)
        {
            var outline = outlineOf(file);
            if (NeverBehavior(file, outline)) continue;
            if (outline != null && checkedHash.TryGetValue(file, out var hash) && string.Equals(hash, OutlineHash(outline), StringComparison.Ordinal)) continue;
            result.Add(file);
        }
        return result;
    }

    private static IEnumerable<OutlineSymbol> TopLevelDeclarations(IReadOnlyList<OutlineSymbol>? symbols)
    {
        foreach (var symbol in symbols ?? Array.Empty<OutlineSymbol>())
        {
            if (ContainerKinds.Contains(symbol.Kind))
            {
                foreach (var inner in TopLevelDeclarations(symbol.Children)) yield return inner;
            }
            else
            {
                yield return symbol;
            }
        }
    }
}
