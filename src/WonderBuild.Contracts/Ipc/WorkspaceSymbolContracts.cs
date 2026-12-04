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

/// <param name="MatchedFileCount">
/// The source files in the outline scope that the editor found, outlined or not; 0 is an empty workspace, while
/// files found with no <see cref="Outlines"/> is a failed outline. Null from an editor that does not report it.
/// </param>
[GenerateTypeScript]
public sealed record WorkspaceSymbolMapPayload(
    [property: JsonPropertyName("outlines")] IReadOnlyList<FileSymbolOutline> Outlines,
    [property: JsonPropertyName("workspaceRoot")] string? WorkspaceRoot = null,
    [property: JsonPropertyName("workspaceRoots")] IReadOnlyList<string>? WorkspaceRoots = null,
    [property: JsonPropertyName("matchedFileCount")] int? MatchedFileCount = null
);
