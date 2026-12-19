using System.Text.Json.Serialization;
using WonderBuild.Core.Attributes;

namespace WonderBuild.Core.Ipc;

/// <summary>
/// One outline symbol. <c>Signature</c> is host-dependent (LSP <c>detail</c> in VS Code, header text in Visual Studio),
/// so the Architecture DAG's signature hash never uses it; it reads the declaration header from the file text instead.
/// </summary>
[GenerateTypeScript]
public sealed record OutlineSymbol(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("startLine")] int StartLine,
    [property: JsonPropertyName("endLine")] int EndLine,
    [property: JsonPropertyName("children")] IReadOnlyList<OutlineSymbol>? Children = null,
    [property: JsonPropertyName("signature")] string? Signature = null
);

[GenerateTypeScript]
public sealed record FileSymbolOutline(
    [property: JsonPropertyName("filePath")] string FilePath,
    [property: JsonPropertyName("symbols")] IReadOnlyList<OutlineSymbol> Symbols,
    [property: JsonPropertyName("isGenerated")] bool IsGenerated = false
);

/// <summary>Asks the editor for the workspace outline (<c>workspace/getSymbolMap</c>).</summary>
/// <param name="MaxFiles">The most code and markup files outlined; listed files do not count.</param>
/// <param name="CustomExcludes">The workspace's exclusion patterns, on top of the editor's default ones.</param>
/// <param name="ActiveReferenceRuleIds">The reference rules whose hints markup outlines carry; null or empty: every rule.</param>
/// <param name="ScopePatterns">The selected scopes: a cut outline keeps their files first. Null for none.</param>
/// <param name="MaxListedFilesPerFolder">
/// The workspace's "fold folders over N path-only files": a folder with more listed files is collapsed to one line.
/// Null: the file-kind table's limit (500); an older editor ignores it and keeps that.
/// </param>
[GenerateTypeScript]
public sealed record WorkspaceSymbolMapRequest(
    [property: JsonPropertyName("maxFiles")] int MaxFiles,
    [property: JsonPropertyName("customExcludes")] IReadOnlyList<string>? CustomExcludes = null,
    [property: JsonPropertyName("activeReferenceRuleIds")] IReadOnlyList<string>? ActiveReferenceRuleIds = null,
    [property: JsonPropertyName("scopePatterns")] IReadOnlyList<string>? ScopePatterns = null,
    [property: JsonPropertyName("maxListedFilesPerFolder")] int? MaxListedFilesPerFolder = null
);

/// <param name="MatchedFileCount">
/// The source files in the outline scope that the editor found, outlined or not; 0 is an empty workspace, while
/// files found with no <see cref="Outlines"/> is a failed outline. Null from an editor that does not report it.
/// Listed files are not counted.
/// </param>
/// <param name="ListedFiles">
/// Text files that are neither code nor markup (the file-kind table in WonderBuild.Hands/src/core/outline/fileKinds.ts):
/// known by their path alone, with no outline, and never counted toward the outline's file limit. Files in
/// <see cref="CollapsedFolders"/> are not among them. Null from an editor that does not list them.
/// </param>
/// <param name="CollapsedFolders">
/// Folders with too many listed files to name each (more than the request's
/// <see cref="WorkspaceSymbolMapRequest.MaxListedFilesPerFolder"/>, 500 by default, subfolders included): one line each. Code and
/// markup files inside them are still outlined. Null from an editor that does not collapse folders.
/// </param>
[GenerateTypeScript]
public sealed record WorkspaceSymbolMapPayload(
    [property: JsonPropertyName("outlines")] IReadOnlyList<FileSymbolOutline> Outlines,
    [property: JsonPropertyName("workspaceRoot")] string? WorkspaceRoot = null,
    [property: JsonPropertyName("workspaceRoots")] IReadOnlyList<string>? WorkspaceRoots = null,
    [property: JsonPropertyName("matchedFileCount")] int? MatchedFileCount = null,
    [property: JsonPropertyName("listedFiles")] IReadOnlyList<string>? ListedFiles = null,
    [property: JsonPropertyName("collapsedFolders")] IReadOnlyList<CollapsedFolderSummary>? CollapsedFolders = null
);

/// <summary>A folder the outline shows as one line: its listed files' count, in all and per extension.</summary>
/// <param name="FolderPath">The folder's path, as outline file paths are written (absolute).</param>
/// <param name="FileCount">Every listed file under it, its subfolders included.</param>
/// <param name="Extensions">The count per extension (lower case with its dot, "" for none), most files first.</param>
[GenerateTypeScript]
public sealed record CollapsedFolderSummary(
    [property: JsonPropertyName("folderPath")] string FolderPath,
    [property: JsonPropertyName("fileCount")] int FileCount,
    [property: JsonPropertyName("extensions")] IReadOnlyList<FileExtensionCount>? Extensions = null
);

[GenerateTypeScript]
public sealed record FileExtensionCount(
    [property: JsonPropertyName("extension")] string Extension,
    [property: JsonPropertyName("count")] int Count
);
