using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Core.Prompts;

/// <summary>
/// The user's prompts compared with the shipped ones of this version (docs/prompt-catalog.md, Loading). Edited,
/// up-to-date and acknowledged prompts are not listed.
/// </summary>
public sealed class PromptVersionReport
{
    public static readonly PromptVersionReport Empty = new([], [], [], [], null);

    public PromptVersionReport(
        IReadOnlyList<string> outdated, IReadOnlyList<string> unrecorded, IReadOnlyList<string> conflicts, IReadOnlyList<string> added,
        string? sidecarWarning)
    {
        Outdated = outdated ?? throw new ArgumentNullException(nameof(outdated));
        Unrecorded = unrecorded ?? throw new ArgumentNullException(nameof(unrecorded));
        Conflicts = conflicts ?? throw new ArgumentNullException(nameof(conflicts));
        Added = added ?? throw new ArgumentNullException(nameof(added));
        SidecarWarning = sidecarWarning;
    }

    /// <summary>Ids whose recorded base matches the user's text and differs from the shipped text.</summary>
    public IReadOnlyList<string> Outdated { get; }

    /// <summary>Ids whose text differs from the shipped text and has no recorded base.</summary>
    public IReadOnlyList<string> Unrecorded { get; }

    /// <summary>Ids the user edited whose shipped text changed too; only the user can merge them.</summary>
    public IReadOnlyList<string> Conflicts { get; }

    /// <summary>Ids a release added that the user's file lacks (Update inserts them).</summary>
    public IReadOnlyList<string> Added { get; }

    /// <summary>Why the shipped-text record could not be used (missing, unreadable, unknown version); null when it was read.</summary>
    public string? SidecarWarning { get; }

    public int ChangedCount => Outdated.Count + Unrecorded.Count + Conflicts.Count + Added.Count;

    public bool HasChanges => ChangedCount > 0;

    /// <summary>How many prompts Update unedited would write.</summary>
    public int UpdatableCount => Outdated.Count + Added.Count;

    public bool SameAs(PromptVersionReport other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Outdated.SequenceEqual(other.Outdated, StringComparer.Ordinal)
            && Unrecorded.SequenceEqual(other.Unrecorded, StringComparer.Ordinal)
            && Conflicts.SequenceEqual(other.Conflicts, StringComparer.Ordinal)
            && Added.SequenceEqual(other.Added, StringComparer.Ordinal)
            && string.Equals(SidecarWarning, other.SidecarWarning, StringComparison.Ordinal);
    }
}

/// <summary>What Update unedited prompts did: the backup folder (null when nothing needed writing) and the counts.</summary>
public sealed record PromptUpdateResult(string? BackupPath, int ReplacedCount, int AddedCount)
{
    public int WrittenCount => ReplacedCount + AddedCount;
}
