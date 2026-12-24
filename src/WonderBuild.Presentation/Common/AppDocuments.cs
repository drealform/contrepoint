using System;
using System.IO;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// The documents that ship with the app: <c>&lt;bin&gt;\Docs\manifesto.md</c>, <c>manual.md</c> and <c>reference.md</c>
/// (the manual links to the reference by its file name), copied from the repository's <c>docs</c> folder, and
/// <c>CHANGELOG.md</c> from its root, by WonderBuild.Presentation.csproj.
/// </summary>
public static class AppDocuments
{
    public const string ManifestoFileName = "manifesto.md";
    public const string ManualFileName = "manual.md";
    public const string ReferenceFileName = "reference.md";
    public const string ChangelogFileName = "CHANGELOG.md";

    // INVARIANT: next to this assembly, not AppContext.BaseDirectory: a Godot host's base directory is the engine's
    // (as PromptCatalogService.BinDefaultsFolder). Single-file builds have no Location and fall back to the exe folder.
    public static string Folder => Path.Combine(AssemblyFolder ?? AppContext.BaseDirectory, "Docs");

    public static string ManifestoPath => Path.Combine(Folder, ManifestoFileName);

    public static string ManualPath => Path.Combine(Folder, ManualFileName);

    public static string ReferencePath => Path.Combine(Folder, ReferenceFileName);

    public static string ChangelogPath => Path.Combine(Folder, ChangelogFileName);

    private static string? AssemblyFolder =>
        string.IsNullOrEmpty(typeof(AppDocuments).Assembly.Location)
            ? null
            : Path.GetDirectoryName(typeof(AppDocuments).Assembly.Location);
}
