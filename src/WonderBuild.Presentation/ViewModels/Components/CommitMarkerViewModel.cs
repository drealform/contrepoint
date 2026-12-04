using System;
using System.Linq;
using System.Text;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>A workspace commit drawn on the task timeline after the task it follows (docs/workspace-commits.md).</summary>
public sealed class CommitMarkerViewModel : ViewModelBase
{
    private const int MaxListedFiles = 12;

    public CommitMarkerViewModel(WorkspaceCommitRecord record, string? revertedByShortSha)
    {
        Record = record ?? throw new ArgumentNullException(nameof(record));
        RevertedByShortSha = revertedByShortSha;
    }

    public WorkspaceCommitRecord Record { get; }

    public Guid Id => Record.Id;

    public string ShortSha => Record.ShortSha;

    public string Subject
    {
        get
        {
            int end = Record.Message.IndexOfAny(new[] { '\r', '\n' });
            return (end < 0 ? Record.Message : Record.Message[..end]).Trim();
        }
    }

    public bool IsRevert => Record.IsRevert;

    public bool IsReverted => Record.IsReverted;

    public string? RevertedByShortSha { get; }

    public bool CanRevert => !Record.IsReverted;

    /// <summary>◆ a commit, ↺ a revert; a reverted commit keeps its glyph and is muted by the view.</summary>
    public string Glyph => IsRevert ? "↺" : "◆";

    public string AutomationName => $"Commit {ShortSha}";

    public string HoverText
    {
        get
        {
            var text = new StringBuilder();
            text.AppendLine(Subject);
            text.Append($"{ShortSha} on {Record.Branch} · {Record.CreatedAtUtc.ToLocalTime():g} · ")
                .Append(Record.Files.Count).Append(Record.Files.Count == 1 ? " file" : " files");
            if (IsReverted) text.AppendLine().Append($"Reverted by {RevertedByShortSha ?? "a later commit"}");
            foreach (var file in Record.Files.Take(MaxListedFiles)) text.AppendLine().Append(file.Status).Append("  ").Append(file.Path);
            if (Record.Files.Count > MaxListedFiles) text.AppendLine().Append($"… and {Record.Files.Count - MaxListedFiles} more");
            return text.ToString();
        }
    }
}
