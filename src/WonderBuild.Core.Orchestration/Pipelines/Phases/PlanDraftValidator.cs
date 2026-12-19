using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

/// <summary>
/// A problem with a planning answer. Errors reject the answer; warnings stay on the task for the plan view (files are
/// only an estimate, so an unknown path or a long file list is flagged, never dropped or rewritten).
/// </summary>
public sealed record PlanDraftIssue(string? TaskId, string Message, bool IsError);

/// <summary>Host-side checks of a planning answer (docs/plan-feature.md, "Host-side validation").</summary>
public static class PlanDraftValidator
{
    public const int MaxTasks = 8;
    public const int MaxFilesPerTask = 5;
    internal const string MaxTasksText = "8";
    internal const string MaxFilesPerTaskText = "5";

    /// <param name="fileExists">
    /// Whether a planned (workspace-relative) path exists on disk: a file the outline does not show (a document, an
    /// excluded or cut file) is then not flagged as a wrong path. Null: the outline alone decides.
    /// </param>
    public static IReadOnlyList<PlanDraftIssue> Validate(PlanDraftSchema draft, IReadOnlyCollection<string>? knownFiles, Func<string, bool>? fileExists = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var issues = new List<PlanDraftIssue>();
        var tasks = draft.Tasks ?? Array.Empty<PlanDraftTask>();

        if (string.IsNullOrWhiteSpace(draft.Approach)) issues.Add(Error(null, "The plan has no 'notes' (approach)."));
        ValidateCount(draft, tasks, issues);

        foreach (var challenge in draft.Challenges ?? [])
        {
            if (challenge == null) issues.Add(Error(null, "A risk is null."));
            else if (string.IsNullOrWhiteSpace(challenge.Description)) issues.Add(Error(null, "A risk has no description."));
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var earlierCreates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in tasks)
        {
            if (task == null)
            {
                issues.Add(Error(null, "A task is null."));
                continue;
            }

            ValidateTask(task, seen, issues);
            if (!string.IsNullOrWhiteSpace(task.Id)) seen.Add(task.Id.Trim());
            WarnOnFiles(task, knownFiles, fileExists, earlierCreates, issues);
            foreach (string created in NewFilesOf(task)) earlierCreates.Add(created);
        }

        return issues;
    }

    public const int MaxReportedErrors = 5;

    /// <summary>
    /// Every error, so one retry can fix them all (up to <see cref="MaxReportedErrors"/>, then "And N more."); null when
    /// there is none.
    /// </summary>
    public static string? ErrorSummary(this IReadOnlyList<PlanDraftIssue> issues)
    {
        var errors = issues.Where(i => i.IsError).Select(i => i.Message).ToList();
        if (errors.Count == 0) return null;

        string listed = string.Join(" ", errors.Take(MaxReportedErrors));
        return errors.Count > MaxReportedErrors ? $"{listed} And {errors.Count - MaxReportedErrors} more." : listed;
    }

    /// <summary>
    /// Workspace-relative POSIX form: forward slashes, no leading "./" or "/". Dot names (".github/", ".editorconfig")
    /// and "../" are kept as written; a path that leaves the workspace is flagged, not rewritten.
    /// </summary>
    public static string NormalizePath(string path)
    {
        string p = path.Trim().Replace('\\', '/');
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        return p.TrimStart('/');
    }

    /// <summary>A "../" segment: the path points outside the workspace.</summary>
    public static bool LeavesWorkspace(string path) =>
        NormalizePath(path).Split('/').Any(segment => segment == "..");

    private static void ValidateCount(PlanDraftSchema draft, IReadOnlyList<PlanDraftTask> tasks, List<PlanDraftIssue> issues)
    {
        if (tasks.Count > MaxTasks)
        {
            issues.Add(Error(null, $"The plan has {tasks.Count} tasks; at most {MaxTasks} are allowed. Return no tasks and a Clarification risk for a goal this big."));
        }
        else if (tasks.Count == 0 && draft.Challenges?.Any(c => c?.Category == PlanChallengeCategory.Clarification) != true)
        {
            issues.Add(Error(null, "The plan has no tasks; an empty plan needs a Clarification risk saying why."));
        }
    }

    private static void ValidateTask(PlanDraftTask task, HashSet<string> earlierIds, List<PlanDraftIssue> issues)
    {
        string id = task.Id?.Trim() ?? string.Empty;
        if (id.Length == 0)
        {
            issues.Add(Error(null, $"Task '{task.Title}' has no id."));
            return;
        }

        if (earlierIds.Contains(id)) issues.Add(Error(id, $"Task id '{id}' is used twice."));
        if (string.IsNullOrWhiteSpace(task.Title)) issues.Add(Error(id, $"Task '{id}' has no title."));
        if (string.IsNullOrWhiteSpace(task.Prompt)) issues.Add(Error(id, $"Task '{id}' has no prompt."));

        foreach (string need in task.Needs ?? Array.Empty<string>())
        {
            string needId = need?.Trim() ?? string.Empty;
            if (string.Equals(needId, id, StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(Error(id, $"Task '{id}' needs itself."));
            }
            else if (!earlierIds.Contains(needId))
            {
                issues.Add(Error(id, $"Task '{id}' needs '{needId}', which is not an earlier task."));
            }
        }
    }

    /// <summary>
    /// A task's files: the ones it lists plus any it only names under <c>creates</c>, each once, as written. A file the
    /// task says it creates is expected to be missing from the workspace, so it is not flagged for that.
    /// </summary>
    public static IReadOnlyList<string> FilesOf(PlanDraftTask task) =>
        (task.Files ?? Array.Empty<string>()).Concat(task.Creates ?? Array.Empty<string>())
        .Where(f => !string.IsNullOrWhiteSpace(f))
        .GroupBy(NormalizePath, StringComparer.OrdinalIgnoreCase)
        .Select(g => g.First())
        .ToList();

    /// <summary>The files the task says it creates, normalised, each once.</summary>
    public static IReadOnlyList<string> NewFilesOf(PlanDraftTask task) =>
        (task.Creates ?? Array.Empty<string>())
        .Where(f => !string.IsNullOrWhiteSpace(f))
        .Select(NormalizePath)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    private static void WarnOnFiles(PlanDraftTask task, IReadOnlyCollection<string>? knownFiles, Func<string, bool>? fileExists, HashSet<string> earlierCreates, List<PlanDraftIssue> issues)
    {
        var files = FilesOf(task);
        if (files.Count > MaxFilesPerTask)
        {
            issues.Add(Warning(task.Id, $"Lists {files.Count} files; a task should touch at most {MaxFilesPerTask}. Consider splitting it."));
        }

        foreach (string file in files.Where(LeavesWorkspace))
        {
            issues.Add(Warning(task.Id, $"'{file}' is outside the workspace."));
        }

        if (knownFiles == null || knownFiles.Count == 0) return;

        var created = new HashSet<string>(NewFilesOf(task), StringComparer.OrdinalIgnoreCase);
        foreach (string file in files.Where(f => !LeavesWorkspace(f)))
        {
            bool exists = knownFiles.Any(k => SamePath(k, file)) || ExistsOnDisk(file, fileExists);
            bool isNew = created.Contains(NormalizePath(file));
            if (!exists && !isNew && !earlierCreates.Contains(NormalizePath(file)))
            {
                issues.Add(Warning(task.Id, $"'{file}' is not in the workspace outline and is not listed as a new file (a wrong path?)."));
            }
            else if (exists && isNew)
            {
                issues.Add(Warning(task.Id, $"'{file}' is listed as a new file but already exists in the workspace."));
            }
        }
    }

    /// <summary>The disk check, which never throws: a path it cannot answer for is not known to exist.</summary>
    private static bool ExistsOnDisk(string file, Func<string, bool>? fileExists)
    {
        if (fileExists == null) return false;
        try
        {
            return fileExists(NormalizePath(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Known files may be absolute; the model's paths are workspace-relative, so a suffix match counts.</summary>
    private static bool SamePath(string known, string planned)
    {
        string k = NormalizePath(known);
        string p = NormalizePath(planned);
        return p.Length > 0 && (string.Equals(k, p, StringComparison.OrdinalIgnoreCase) || k.EndsWith("/" + p, StringComparison.OrdinalIgnoreCase));
    }

    private static PlanDraftIssue Error(string? taskId, string message) => new(taskId, message, IsError: true);
    private static PlanDraftIssue Warning(string? taskId, string message) => new(taskId?.Trim(), message, IsError: false);
}
