using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace WonderBuild.Contracts.Workspace;

/// <summary>
/// The workspace outline's file-kind table as fileKinds.json holds it, read once: the one copy every .NET reader takes
/// (the Hands host's FileKinds, the app's WorkspaceFileKinds). The file's source is
/// WonderBuild.Hands/src/core/outline/fileKinds.json, which the VS Code plugin reads too; this assembly embeds it.
/// </summary>
public sealed class FileKindsJson
{
    private const string ResourceName = "fileKinds.json";

    private static readonly Lazy<FileKindsJson> Loaded = new(Load);

    /// <summary>The table.</summary>
    public static FileKindsJson Table => Loaded.Value;

    private FileKindsJson(IReadOnlyList<string> code, IReadOnlyList<KeyValuePair<string, string>> markup, IReadOnlyList<string> binary,
        int maxFileBytes, int sniffBytes, int maxListedFilesPerFolder)
    {
        Code = code;
        Markup = markup;
        Binary = binary;
        MaxFileBytes = maxFileBytes;
        SniffBytes = sniffBytes;
        MaxListedFilesPerFolder = maxListedFilesPerFolder;
    }

    /// <summary>Extensions outlined from the editor's symbols (lower case, with the dot), in the file's order.</summary>
    public IReadOnlyList<string> Code { get; }

    /// <summary>Extensions outlined from their text, each with its format's name ("xaml", "tscn"), in the file's order.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Markup { get; }

    /// <summary>Extensions of binary files, in the file's order.</summary>
    public IReadOnlyList<string> Binary { get; }

    /// <summary>maxFileBytes: larger files are neither outlined nor listed.</summary>
    public int MaxFileBytes { get; }

    /// <summary>sniffBytes: the bytes read to tell text from binary and to sniff markup.</summary>
    public int SniffBytes { get; }

    /// <summary>maxListedFilesPerFolder: a folder with more listed-only files is collapsed to one line.</summary>
    public int MaxListedFilesPerFolder { get; }

    private static FileKindsJson Load()
    {
        using var stream = typeof(FileKindsJson).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The file-kind table ({ResourceName}) is not embedded in {typeof(FileKindsJson).Assembly.GetName().Name}.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        return new FileKindsJson(
            root.GetProperty("code").EnumerateArray().Select(e => Text(e, "code")).ToArray(),
            root.GetProperty("markup").EnumerateObject().Select(p => new KeyValuePair<string, string>(p.Name, Text(p.Value, "markup." + p.Name))).ToArray(),
            root.GetProperty("binary").EnumerateArray().Select(e => Text(e, "binary")).ToArray(),
            root.GetProperty("maxFileBytes").GetInt32(),
            root.GetProperty("sniffBytes").GetInt32(),
            root.GetProperty("maxListedFilesPerFolder").GetInt32());
    }

    private static string Text(JsonElement element, string where) =>
        element.GetString() ?? throw new InvalidOperationException($"The file-kind table ({ResourceName}) has a null entry in '{where}'.");
}
