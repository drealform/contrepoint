using System;
using System.Collections.Generic;
using System.IO;

namespace WonderBuild.Hands.Host.Editor;

/// <summary>
/// The VS Code language id of a file, from its extension. The locator core reads it for a few language rules (brace
/// languages, Rust lifetimes, markup); editors that name their languages differently map them through here.
/// </summary>
public static class LanguageIds
{
    private static readonly Dictionary<string, string> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "csharp",
        [".csx"] = "csharp",
        [".vb"] = "vb",
        [".fs"] = "fsharp",
        [".ts"] = "typescript",
        [".mts"] = "typescript",
        [".cts"] = "typescript",
        [".tsx"] = "typescriptreact",
        [".js"] = "javascript",
        [".mjs"] = "javascript",
        [".cjs"] = "javascript",
        [".jsx"] = "javascriptreact",
        [".json"] = "json",
        [".py"] = "python",
        [".rs"] = "rust",
        [".go"] = "go",
        [".java"] = "java",
        [".kt"] = "kotlin",
        [".c"] = "c",
        [".h"] = "c",
        [".cpp"] = "cpp",
        [".cc"] = "cpp",
        [".cxx"] = "cpp",
        [".hpp"] = "cpp",
        [".hh"] = "cpp",
        [".gd"] = "gdscript",
        [".xaml"] = "xml",
        [".axaml"] = "xml",
        [".xml"] = "xml",
        [".csproj"] = "xml",
        [".props"] = "xml",
        [".targets"] = "xml",
        [".html"] = "html",
        [".htm"] = "html",
        [".razor"] = "razor",
        [".cshtml"] = "razor",
        [".css"] = "css",
        [".scss"] = "scss",
        [".md"] = "markdown",
        [".yml"] = "yaml",
        [".yaml"] = "yaml",
        [".ps1"] = "powershell",
        [".psm1"] = "powershell",
        [".sh"] = "shellscript",
        [".bat"] = "bat",
        [".cmd"] = "bat",
        [".sql"] = "sql",
        [".lua"] = "lua",
        [".php"] = "php",
        [".rb"] = "ruby",
        [".swift"] = "swift",
        [".tscn"] = "godot-resource",
    };

    public static string Of(string filePath) =>
        ByExtension.TryGetValue(Path.GetExtension(filePath), out var id) ? id : "plaintext";
}
