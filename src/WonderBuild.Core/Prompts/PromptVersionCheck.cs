using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WonderBuild.Core.Prompts;

internal enum PromptVersionState
{
    UpToDate,
    Edited,
    Acknowledged,
    Outdated,
    Unrecorded,
    Conflict,
    Added,
}

internal sealed record PromptVersionEntry(string Id, string FileName, PromptVersionState State);

/// <summary>
/// Compares the user's prompts with the shipped ones through the base hashes in <see cref="ShippedPromptRecord"/>
/// (docs/prompt-catalog.md, Loading). A file with any load problem is skipped: never classified, never rewritten.
/// </summary>
internal sealed class PromptVersionCheck
{
    private readonly string _userFolder;
    private readonly string _defaultsFolder;
    private readonly IReadOnlyDictionary<string, string> _shipped;

    public PromptVersionCheck(string userFolder, string defaultsFolder, IReadOnlyDictionary<string, string> shipped)
    {
        _userFolder = userFolder ?? throw new ArgumentNullException(nameof(userFolder));
        _defaultsFolder = defaultsFolder ?? throw new ArgumentNullException(nameof(defaultsFolder));
        _shipped = shipped ?? throw new ArgumentNullException(nameof(shipped));
    }

    /// <summary>Classifies every prompt and records the base of each up-to-date one (self-heal).</summary>
    public PromptVersionReport Check(IEnumerable<string> problemFiles)
    {
        var record = ShippedPromptRecord.Read(_userFolder);
        var entries = Classify(problemFiles, record);
        RecordShipped(record, entries.Where(e => e.State == PromptVersionState.UpToDate));
        record.Save();
        return Report(entries, record.Warning);
    }

    /// <summary>
    /// Backs up the folder, replaces confirmed outdated prompts with the shipped text and inserts added prompts.
    /// </summary>
    public PromptUpdateResult UpdateUnedited(IEnumerable<string> problemFiles, Func<string> backUp)
    {
        ArgumentNullException.ThrowIfNull(backUp);
        var record = ShippedPromptRecord.Read(_userFolder);
        var written = Classify(problemFiles, record)
            .Where(e => e.State is PromptVersionState.Outdated or PromptVersionState.Added)
            .ToList();
        if (written.Count == 0) return new PromptUpdateResult(null, 0, 0);

        string backup = backUp();
        foreach (var file in written.GroupBy(e => e.FileName, StringComparer.Ordinal))
        {
            PromptFileUpdater.Update(
                Path.Combine(_userFolder, file.Key),
                Path.Combine(_defaultsFolder, file.Key),
                file.Where(e => e.State == PromptVersionState.Outdated).Select(e => e.Id).ToHashSet(StringComparer.Ordinal),
                file.Where(e => e.State == PromptVersionState.Added).Select(e => e.Id).ToHashSet(StringComparer.Ordinal),
                _shipped);
        }

        // INVARIANT: the record is written after the files; if this write fails, the next load self-heals (user text == shipped).
        RecordShipped(record, written);
        record.Save();
        return new PromptUpdateResult(
            backup,
            written.Count(e => e.State == PromptVersionState.Outdated),
            written.Count(e => e.State == PromptVersionState.Added));
    }

    /// <summary>Records the shipped text as the base of every pending prompt while keeping the user's text.</summary>
    public PromptVersionReport KeepCurrent(IReadOnlyCollection<string> problemFiles)
    {
        var record = ShippedPromptRecord.Read(_userFolder);
        RecordShipped(record, Classify(problemFiles, record).Where(e => e.State is not (PromptVersionState.Edited or PromptVersionState.Acknowledged)));
        record.Save();
        return Check(problemFiles);
    }

    internal IReadOnlyList<PromptVersionEntry> Classify(IEnumerable<string> problemFiles, ShippedPromptRecord record)
    {
        ArgumentNullException.ThrowIfNull(problemFiles);
        var skipped = problemFiles.ToHashSet(StringComparer.Ordinal);
        var entries = new List<PromptVersionEntry>();
        foreach (string fileName in PromptDefinitions.FileNames)
        {
            string path = Path.Combine(_userFolder, fileName);
            if (skipped.Contains(fileName) || !File.Exists(path)) continue;

            var user = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var prompt in PromptFileParser.Parse(File.ReadAllText(path)).Prompts) user.TryAdd(prompt.Id, prompt.Text);

            foreach (var definition in PromptDefinitions.All.Where(d => d.FileName == fileName))
            {
                string? baseHash = record.Get(definition.Id);
                var state = Classify(user.GetValueOrDefault(definition.Id), _shipped[definition.Id], baseHash);
                entries.Add(new PromptVersionEntry(definition.Id, fileName, state));
            }
        }

        return entries;
    }

    internal static PromptVersionState Classify(string? userText, string shippedText, string? baseHash)
    {
        string shipped = ShippedPromptRecord.Hash(shippedText);
        if (userText == null) return baseHash == shipped ? PromptVersionState.Acknowledged : PromptVersionState.Added;

        string user = ShippedPromptRecord.Hash(userText);
        if (user == shipped) return PromptVersionState.UpToDate;
        if (baseHash == null) return PromptVersionState.Unrecorded;
        if (baseHash == user) return PromptVersionState.Outdated;
        return baseHash == shipped ? PromptVersionState.Edited : PromptVersionState.Conflict;
    }

    private void RecordShipped(ShippedPromptRecord record, IEnumerable<PromptVersionEntry> entries)
    {
        foreach (var entry in entries) record.Set(entry.Id, ShippedPromptRecord.Hash(_shipped[entry.Id]));
    }

    private static PromptVersionReport Report(IReadOnlyList<PromptVersionEntry> entries, string? sidecarWarning)
    {
        List<string> Ids(Func<PromptVersionEntry, bool> match) => entries.Where(match).Select(e => e.Id).ToList();

        return new PromptVersionReport(
            Ids(e => e.State == PromptVersionState.Outdated),
            Ids(e => e.State == PromptVersionState.Unrecorded),
            Ids(e => e.State == PromptVersionState.Conflict),
            Ids(e => e.State == PromptVersionState.Added),
            sidecarWarning);
    }
}
