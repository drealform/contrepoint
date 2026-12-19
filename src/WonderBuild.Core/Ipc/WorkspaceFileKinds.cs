using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Contracts.Workspace;

namespace WonderBuild.Core.Ipc;

/// <summary>
/// The workspace outline's file kinds by extension, from the table the editors' Hands use
/// (WonderBuild.Hands/src/core/outline/fileKinds.json, read by <see cref="FileKindsJson"/>): code is outlined from
/// symbols, markup from its text, every other text file is listed by path.
/// </summary>
public static class WorkspaceFileKinds
{
    private static readonly Lazy<(HashSet<string> Code, HashSet<string> Markup)> Table = new(Load);

    /// <summary>Whether the extension is one the outline outlines (code or markup), rather than lists by path.</summary>
    public static bool IsOutlinedByExtension(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        string extension = ExtensionOf(filePath);
        return extension.Length > 0 && (Table.Value.Code.Contains(extension) || Table.Value.Markup.Contains(extension));
    }

    /// <summary>As the Hands core reads it: the file name's extension with its dot; "" for none (".gitignore" has none).</summary>
    public static string ExtensionOf(string filePath)
    {
        string posix = filePath.Replace('\\', '/');
        string name = posix[(posix.LastIndexOf('/') + 1)..];
        int dot = name.LastIndexOf('.');
        return dot > 0 ? name[dot..].ToLowerInvariant() : string.Empty;
    }

    private static (HashSet<string> Code, HashSet<string> Markup) Load()
    {
        var json = FileKindsJson.Table;
        var code = new HashSet<string>(json.Code, StringComparer.OrdinalIgnoreCase);
        var markup = new HashSet<string>(json.Markup.Select(p => p.Key), StringComparer.OrdinalIgnoreCase);
        return (code, markup);
    }
}
