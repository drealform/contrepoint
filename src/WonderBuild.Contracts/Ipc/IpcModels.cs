using System.Text.Json.Serialization;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Ipc;

public record JsonRpcRequest<T>(
    [property: JsonPropertyName("jsonrpc")] string JsonRpc,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("method")] string Method,
    [property: JsonPropertyName("params")] T? Params = default
)
{
    public JsonRpcRequest(string id, string method, T? @params = default)
        : this("2.0", id, method, @params) { }
}

public record JsonRpcNotification<T>(
    [property: JsonPropertyName("jsonrpc")] string JsonRpc,
    [property: JsonPropertyName("method")] string Method,
    [property: JsonPropertyName("params")] T? Params = default
)
{
    public JsonRpcNotification(string method, T? @params = default)
        : this("2.0", method, @params) { }
}

public record JsonRpcError(
    [property: JsonPropertyName("code")] int Code,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("data")] object? Data = null
);

public record JsonRpcResponse<T>(
    [property: JsonPropertyName("jsonrpc")] string JsonRpc,
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("result")] T? Result = default,
    [property: JsonPropertyName("error")] JsonRpcError? Error = null
)
{
    [JsonIgnore]
    public bool IsSuccess => Error == null;

    [JsonIgnore]
    public bool Success => IsSuccess;

    [JsonIgnore]
    public T? Data => Result;
}

[GenerateTypeScript]
public record ActiveFileData(
    [property: JsonPropertyName("filePath")] string FilePath,
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("cursorLine")] int CursorLine,
    [property: JsonPropertyName("cursorCharacter")] int CursorCharacter,
    [property: JsonPropertyName("selectedText")] string SelectedText,
    [property: JsonPropertyName("totalLines")] int TotalLines,
    [property: JsonPropertyName("content")] string Content
);

public record NavigateAndSelectPayload(
    [property: JsonPropertyName("filePath")] string FilePath,
    [property: JsonPropertyName("searchAnchor")] string SearchAnchor,
    [property: JsonPropertyName("targetSymbol")] string? TargetSymbol = null,
    [property: JsonPropertyName("isFullSymbol")] bool IsFullSymbol = false,
    [property: JsonPropertyName("action")] string? Action = "ReplaceBlock"
);

/// <summary>
/// Sent to the peripheral (VS Code / Visual Studio) to focus the document,
/// compute strict bounds, and highlight the mutation's target area. <c>RefuseIfEdited</c>: a locate, too, refuses code
/// edited since the change was generated (a direct apply always does).
/// </summary>
[GenerateTypeScript]
public sealed record LocateMutationPayload(
    [property: JsonPropertyName("mutationId")] string MutationId,
    [property: JsonPropertyName("filePath")] string FilePath,
    [property: JsonPropertyName("action")] MutationAction Action,
    [property: JsonPropertyName("targetSymbol")] string? TargetSymbol = null,
    [property: JsonPropertyName("anchor")] string Anchor = "",
    [property: JsonPropertyName("expectedReplacement")] string? ExpectedReplacement = null,
    [property: JsonPropertyName("armSessionToken")] Guid? ArmSessionToken = null,
    [property: JsonPropertyName("baselineText")] string? BaselineText = null,
    [property: JsonPropertyName("refuseIfEdited")] bool RefuseIfEdited = false
);

/// <summary>
/// Returned from the peripheral when a direct mutation apply is executed, verified against the AST, or reverted.
/// </summary>
[GenerateTypeScript]
public sealed record ApplyMutationResultPayload(
    [property: JsonPropertyName("success")] bool Success,
    [property: JsonPropertyName("wasReverted")] bool WasReverted = false,
    [property: JsonPropertyName("failureStage")] string? FailureStage = null,
    [property: JsonPropertyName("reason")] string? Reason = null,
    [property: JsonPropertyName("nextBaselineText")] string? NextBaselineText = null,
    [property: JsonPropertyName("replacedText")] string? ReplacedText = null
);

/// <summary>
/// Returned from the peripheral when it located a mutation and armed it. <c>ReplacedText</c> on both answers: the code the
/// change replaces or deletes, as the editor found it (Inspection Focus's Before/After); null for an insertion, a new
/// file, or an editor that does not send it. <c>Reason</c> says why a locate failed (the editor's error, e.g. the anchor
/// is no longer in the file); the app fills it in, the editor answers a failure with an error instead.
/// </summary>
[GenerateTypeScript]
public sealed record LocateMutationResultPayload(
    [property: JsonPropertyName("success")] bool Success,
    [property: JsonPropertyName("replacedText")] string? ReplacedText = null,
    [property: JsonPropertyName("reason")] string? Reason = null
);

/// <summary>
/// Received from the peripheral when a mutation paste is detected, skipped, or conflicts.
/// </summary>
[GenerateTypeScript]
public sealed record MutationStatusEventPayload(
    [property: JsonPropertyName("mutationId")] string MutationId,
    [property: JsonPropertyName("state")] MutationState State,
    [property: JsonPropertyName("filePath")] string FilePath,
    [property: JsonPropertyName("appliedText")] string? AppliedText = null,
    [property: JsonPropertyName("reason")] string? Reason = null,
    [property: JsonPropertyName("armSessionToken")] Guid? ArmSessionToken = null,
    [property: JsonPropertyName("nextBaselineText")] string? NextBaselineText = null
);

public sealed record WorkspaceKnowledgeFile(
    [property: JsonPropertyName("relativePath")] string RelativePath,
    [property: JsonPropertyName("content")] string Content
);

public sealed record WorkspaceKnowledgePayload(
    [property: JsonPropertyName("files")] IReadOnlyList<WorkspaceKnowledgeFile> Files
);

/// <summary>Asks Hands for the usages of symbols that change (renames, signature changes) as short source excerpts.</summary>
[GenerateTypeScript]
public sealed record ReferenceExcerptsRequest(
    [property: JsonPropertyName("symbols")] IReadOnlyList<string> Symbols,
    [property: JsonPropertyName("contextLines")] int ContextLines,
    [property: JsonPropertyName("maxPerSymbol")] int MaxPerSymbol
);

/// <summary>Verbatim lines around one or more references of a symbol (1-based, inclusive), with the enclosing member.</summary>
[GenerateTypeScript]
public sealed record ReferenceExcerpt(
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("filePath")] string FilePath,
    [property: JsonPropertyName("startLine")] int StartLine,
    [property: JsonPropertyName("endLine")] int EndLine,
    [property: JsonPropertyName("enclosingSymbol")] string? EnclosingSymbol,
    [property: JsonPropertyName("text")] string Text
);

/// <summary>
/// SkippedFiles: files the editor's index still named that are gone (moved or deleted since it loaded them), so their
/// usages are not in Excerpts and their symbols are in NotCheckedSymbols. Absent from an older Hands. LanguageIndex: the editor's last
/// project-index check, sent when it found projects not loaded (their usages cannot be in Excerpts); absent otherwise.
/// NotCheckedSymbols: symbols not fully looked up (the deadline passed, or the editor's index is out of date):
/// their usages may be missing from Excerpts, which is not "no usages". Absent when every symbol was looked up.
/// MoreUsages: usages found beyond MaxPerSymbol, by file, without their code; absent when Excerpts has them all.
/// UsagesOff: lookups kept running out of time, so none is made until the editor connects again: every symbol comes back
/// in NotCheckedSymbols at once.
/// </summary>
[GenerateTypeScript]
public sealed record ReferenceExcerptsPayload(
    [property: JsonPropertyName("excerpts")] IReadOnlyList<ReferenceExcerpt> Excerpts,
    [property: JsonPropertyName("unresolvedSymbols")] IReadOnlyList<string> UnresolvedSymbols,
    [property: JsonPropertyName("skippedFiles")] IReadOnlyList<string>? SkippedFiles = null,
    [property: JsonPropertyName("languageIndex")] LanguageIndexStatusPayload? LanguageIndex = null,
    [property: JsonPropertyName("notCheckedSymbols")] IReadOnlyList<string>? NotCheckedSymbols = null,
    [property: JsonPropertyName("moreUsages")] IReadOnlyList<MoreUsages>? MoreUsages = null,
    [property: JsonPropertyName("usagesOff")] bool UsagesOff = false
);

/// <summary>A symbol's usages that have no excerpt, counted by file. AtLeast: there may be more of them in other files.</summary>
[GenerateTypeScript]
public sealed record MoreUsages(
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("files")] IReadOnlyList<UsageFile> Files,
    [property: JsonPropertyName("atLeast")] bool AtLeast = false
);

[GenerateTypeScript]
public sealed record UsageFile(
    [property: JsonPropertyName("filePath")] string FilePath,
    [property: JsonPropertyName("count")] int Count
);

/// <summary>
/// Whether the editor's language server has loaded the workspace's projects (workspace-wide symbol and reference search
/// need them; a per-file outline does not). One file per project is probed: a type it declares must be found by the
/// workspace symbol search. UnloadedProjects are workspace-relative project files. Pushed as workspace/languageIndexChanged
/// when it changes (and once per connection).
/// </summary>
[GenerateTypeScript]
public sealed record LanguageIndexStatusPayload(
    [property: JsonPropertyName("language")] string Language,
    [property: JsonPropertyName("projectCount")] int ProjectCount,
    [property: JsonPropertyName("unloadedProjects")] IReadOnlyList<string> UnloadedProjects
);

/// <summary>Asks Hands for the error diagnostics of files (workspace-relative POSIX paths) once the language server settles.</summary>
[GenerateTypeScript]
public sealed record DiagnosticsRequest(
    [property: JsonPropertyName("filePaths")] IReadOnlyList<string> FilePaths
);

/// <summary>
/// One error-level diagnostic; Line is 1-based. DependsOnGeneratedCode: a name the message quotes is declared, in the
/// error file's language, only in generated files, so the error may be stale until the next build regenerates them.
/// </summary>
[GenerateTypeScript]
public sealed record WorkspaceDiagnostic(
    [property: JsonPropertyName("filePath")] string FilePath,
    [property: JsonPropertyName("line")] int Line,
    [property: JsonPropertyName("code")] string? Code,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("dependsOnGeneratedCode")] bool DependsOnGeneratedCode = false
);

[GenerateTypeScript]
public sealed record DiagnosticsPayload(
    [property: JsonPropertyName("errors")] IReadOnlyList<WorkspaceDiagnostic> Errors
);

/// <summary>Counts of the editor's Problems list (language servers and build-task problem matchers), pushed when it changes.</summary>
/// <param name="CanRestartLanguageServer">The editor answers <c>workspace/restartLanguageServer</c>.</param>
[GenerateTypeScript]
public sealed record ProblemsSummaryPayload(
    [property: JsonPropertyName("errorCount")] int ErrorCount,
    [property: JsonPropertyName("warningCount")] int WarningCount,
    [property: JsonPropertyName("canRestartLanguageServer")] bool CanRestartLanguageServer = false
);

[GenerateTypeScript]
public sealed record ProblemsRequest(
    [property: JsonPropertyName("includeWarnings")] bool IncludeWarnings
);

/// <summary>One entry of the Problems list; Line and Column are 1-based, FilePath workspace-relative when inside the workspace.</summary>
[GenerateTypeScript]
public sealed record WorkspaceProblem(
    [property: JsonPropertyName("filePath")] string FilePath,
    [property: JsonPropertyName("line")] int Line,
    [property: JsonPropertyName("column")] int Column,
    [property: JsonPropertyName("isWarning")] bool IsWarning,
    [property: JsonPropertyName("code")] string? Code,
    [property: JsonPropertyName("message")] string Message
);

/// <summary>Problems ordered errors first, then by file, line and column; one entry per distinct problem.</summary>
[GenerateTypeScript]
public sealed record ProblemsPayload(
    [property: JsonPropertyName("problems")] IReadOnlyList<WorkspaceProblem> Problems
);

[GenerateTypeScript]
public sealed record WorkspaceInfoPayload(
    [property: JsonPropertyName("hasWorkspace")] bool HasWorkspace,
    [property: JsonPropertyName("rootPath")] string? RootPath,
    [property: JsonPropertyName("workspaceName")] string? WorkspaceName
)
{
    public static WorkspaceInfoPayload Empty => new(false, null, null);

    /// <summary>
    /// Computes a deterministic uppercase SHA-256 hash of the normalized workspace root path.
    /// Returns null if no active workspace folder is open in the IDE.
    /// </summary>
    [JsonIgnore]
    public string? WorkspaceKey => ComputeWorkspaceKey(RootPath);

    public static string? ComputeWorkspaceKey(string? rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath)) return null;

        var normalized = rootPath!.Trim().Replace('\\', '/').TrimEnd('/').ToLowerInvariant();
        using var sha = System.Security.Cryptography.SHA256.Create();
        byte[] hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(normalized));
        // Uppercase hex without separators, as Convert.ToHexString wrote it (the key names stored workspaces).
        return BitConverter.ToString(hash).Replace("-", string.Empty);
    }
}

/// <summary>Files with unsaved edits in the editor (absolute paths; untitled documents are left out).</summary>
[GenerateTypeScript]
public sealed record DirtyFilesPayload(
    [property: JsonPropertyName("files")] IReadOnlyList<string> Files
);

/// <summary>The outcome of saving every editor; <see cref="RemainingDirty"/> lists what could not be saved.</summary>
[GenerateTypeScript]
public sealed record SaveAllResultPayload(
    [property: JsonPropertyName("saved")] bool Saved,
    [property: JsonPropertyName("remainingDirty")] IReadOnlyList<string> RemainingDirty
);

/// <summary>One file of a commit; <see cref="Path"/> is relative to the repository root, with forward slashes.</summary>
[GenerateTypeScript]
public sealed record CommitFileChangePayload(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("path")] string Path
);

/// <summary>Asks Hands to show a commit's changes in the editor's diff view (docs/workspace-commits.md).</summary>
[GenerateTypeScript]
public sealed record ShowCommitChangesPayload(
    [property: JsonPropertyName("repositoryRoot")] string RepositoryRoot,
    [property: JsonPropertyName("sha")] string Sha,
    [property: JsonPropertyName("parentSha")] string? ParentSha,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("files")] IReadOnlyList<CommitFileChangePayload> Files
);

