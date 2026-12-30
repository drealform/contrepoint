using System;
using System.IO;

namespace WonderBuild.Core.Models;

/// <summary>
/// What changes are grouped under: the file they edit, or the Manual lane for work the user does by hand. A type of its
/// own rather than a path that says "Manual", so a file of that name is never mistaken for the lane.
/// </summary>
public readonly record struct ChangeLane
{
    public const string ManualName = "Manual";

    private readonly string? _filePath;

    private ChangeLane(bool isManual, string? filePath)
    {
        IsManual = isManual;
        _filePath = filePath;
    }

    public static ChangeLane Manual { get; } = new(isManual: true, filePath: null);

    /// <summary>A Manual change is in the Manual lane whatever file it concerns.</summary>
    public static ChangeLane Of(MutationAction action, string? filePath) =>
        action.IsManual() ? Manual : OfFile(filePath);

    /// <summary>The lane of the edits of one file; a blank path is the lane of the changes that name none.</summary>
    public static ChangeLane OfFile(string? filePath) => new(isManual: false, string.IsNullOrWhiteSpace(filePath) ? null : filePath);

    public bool IsManual { get; }

    /// <summary>The lane's file; empty for the Manual lane.</summary>
    public string FilePath => _filePath ?? string.Empty;

    /// <summary>What a card or line shows for the lane: "Manual", or the file's name.</summary>
    public string Name => IsManual ? ManualName : Path.GetFileName(FilePath);

    /// <summary>Paths compare ignoring case, as everywhere changes are grouped by file.</summary>
    public bool Equals(ChangeLane other) =>
        IsManual == other.IsManual && string.Equals(FilePath, other.FilePath, StringComparison.OrdinalIgnoreCase);

    public override int GetHashCode() =>
        HashCode.Combine(IsManual, StringComparer.OrdinalIgnoreCase.GetHashCode(FilePath));

    public override string ToString() => IsManual ? ManualName : FilePath;
}
