using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Core.Prompts;

/// <summary>
/// The prompt catalog: default prompt files ship in the bin folder (<see cref="DefaultsFolder"/>), are copied to the
/// user's folder on first run and read from there. A user folder with problems is applied only on request, with the
/// default text for every faulty or missing prompt.
/// </summary>
public sealed class PromptCatalogService : IPromptCatalog
{
    private const string BackupSuffix = ".bak-";

    private static readonly Regex _placeholder = new(@"\{([a-z0-9_]+)\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly Func<DateTime> _clock;
    private IReadOnlyDictionary<string, string>? _texts;

    public PromptCatalogService(string defaultsFolder, string userFolder, Func<DateTime>? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultsFolder);
        ArgumentException.ThrowIfNullOrWhiteSpace(userFolder);
        DefaultsFolder = Path.GetFullPath(defaultsFolder);
        UserFolder = Path.GetFullPath(userFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        _clock = clock ?? (() => DateTime.Now);
    }

    /// <summary>The prompt files that ship with the app: <c>&lt;bin&gt;\Prompts</c>.</summary>
    // INVARIANT: next to this assembly, not AppContext.BaseDirectory: a Godot host's base directory is the engine's,
    // not .godot/mono/temp/bin. Single-file builds have no Location and fall back to the exe folder.
    public static string BinDefaultsFolder => Path.Combine(AssemblyFolder ?? AppContext.BaseDirectory, "Prompts");

    private static string? AssemblyFolder =>
        string.IsNullOrEmpty(typeof(PromptCatalogService).Assembly.Location)
            ? null
            : Path.GetDirectoryName(typeof(PromptCatalogService).Assembly.Location);

    /// <summary>The user's prompt folder inside an app folder (next to history.db).</summary>
    public static string UserFolderIn(string appFolder) => Path.Combine(appFolder, "prompts");

    public string UserFolder { get; }

    public string DefaultsFolder { get; }

    public bool IsLoaded => Volatile.Read(ref _texts) != null;

    public event EventHandler? Reloaded;

    /// <summary>
    /// A catalog with the bin defaults applied, for tests and composition roots without a UI. Its user folder is the
    /// app's, but it is never read or written unless asked.
    /// </summary>
    public static PromptCatalogService LoadDefaults(string? defaultsFolder = null, string? userFolder = null)
    {
        var catalog = new PromptCatalogService(
            defaultsFolder ?? BinDefaultsFolder,
            userFolder ?? UserFolderIn(UserSettingsManager.Instance.AppFolder));
        catalog.ApplyDefaults();
        return catalog;
    }

    public string Get(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        PromptDefinitions.Require(id);
        var texts = Volatile.Read(ref _texts)
            ?? throw new InvalidOperationException($"No prompts are loaded yet; prompt '{id}' cannot be read.");
        return texts[id];
    }

    public string Format(string id, params (string Name, string Value)[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var definition = PromptDefinitions.Require(id);
        string text = Get(id);

        var given = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in values)
        {
            if (!definition.Placeholders.Contains(name, StringComparer.Ordinal))
            {
                throw new ArgumentException($"Prompt '{id}' declares no placeholder '{name}'.", nameof(values));
            }

            if (!given.TryAdd(name, value ?? throw new ArgumentNullException(nameof(values), $"Placeholder '{name}' of prompt '{id}' has no value.")))
            {
                throw new ArgumentException($"Placeholder '{name}' of prompt '{id}' is given twice.", nameof(values));
            }
        }

        var missing = definition.Placeholders.Where(p => !given.ContainsKey(p)).ToList();
        if (missing.Count > 0)
        {
            throw new ArgumentException($"Prompt '{id}' needs a value for {string.Join(", ", missing.Select(m => $"'{m}'"))}.", nameof(values));
        }

        // INVARIANT: only declared names are filled in; any other brace text (code in a prompt) stays literal.
        return _placeholder.Replace(text, m => given.TryGetValue(m.Groups[1].Value, out var value) ? value : m.Value);
    }

    /// <summary>
    /// Reads the user's prompt folder. A prompt file the folder does not have (all of them on first run, or one a release
    /// added) is copied from the defaults first; files the user has are never touched, and a prompt one of them lacks uses
    /// the shipped text (a warning). Without problems the prompts are
    /// applied; with problems nothing is applied and the problems are returned.
    /// </summary>
    public PromptLoadResult LoadFromUserFolder()
    {
        var added = CopyMissingDefaultFiles();

        var result = ReadFolder(UserFolder, ReadDefaults());
        result.AddedFiles = added;
        if (!result.HasProblems) Apply(result.Texts);
        return result;
    }

    // INVARIANT: copies only files that do not exist; a file the user has may hold their edits, so it is never overwritten.
    private IReadOnlyList<string> CopyMissingDefaultFiles()
    {
        Directory.CreateDirectory(UserFolder);
        var added = new List<string>();
        foreach (string fileName in PromptDefinitions.FileNames)
        {
            string target = Path.Combine(UserFolder, fileName);
            if (File.Exists(target)) continue;

            string source = Path.Combine(DefaultsFolder, fileName);
            if (!File.Exists(source))
            {
                throw new FileNotFoundException($"The default prompt file '{source}' is missing (build defect).", source);
            }

            File.Copy(source, target, overwrite: false);
            added.Add(fileName);
        }

        return added;
    }

    /// <summary>Applies the user's valid prompts; every faulty or missing prompt gets its default text.</summary>
    public void ApplyWithDefaultsForProblems(PromptLoadResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var texts = new Dictionary<string, string>(ReadDefaults(), StringComparer.Ordinal);
        foreach (var (id, text) in result.Texts) texts[id] = text;
        Apply(texts);
    }

    /// <summary>Applies the default prompts, ignoring the user's folder.</summary>
    public void ApplyDefaults() => Apply(ReadDefaults());

    /// <summary>
    /// Copies the user's folder to a backup next to it (<c>prompts.bak-yyyyMMdd-HHmmss</c>, then <c>-2</c>, <c>-3</c>…
    /// if taken), then overwrites the prompt files in place with the defaults; other files in the folder stay. Returns
    /// the backup path, or null when the user folder did not exist (the defaults are copied there, nothing is backed
    /// up). Does not load.
    /// </summary>
    public string? ResetToDefaults()
    {
        if (!Directory.Exists(UserFolder))
        {
            CopyDefaultsToUserFolder();
            return null;
        }

        string backup = BackUpUserFolder();
        CopyDefaultsToUserFolder();
        return backup;
    }

    /// <summary>
    /// Compares the user's prompts with the shipped ones after a load (docs/prompt-catalog.md, Loading); files with
    /// problems in <paramref name="result"/> are skipped. Records the shipped base of every up-to-date prompt.
    /// </summary>
    public PromptVersionReport CheckVersions(PromptLoadResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return Versions(ReadDefaults()).Check(ProblemFiles(result));
    }

    /// <summary>
    /// Backs up the user's folder like <see cref="ResetToDefaults"/>, then writes the shipped text of every outdated
    /// prompt and inserts every added one; edited prompts are not changed. Does not load.
    /// </summary>
    public PromptUpdateResult UpdateUnedited()
    {
        var shipped = ReadDefaults();
        return Versions(shipped).UpdateUnedited(ProblemFiles(ReadFolder(UserFolder, shipped)), BackUpUserFolder);
    }

    /// <summary>Keeps the user's text of every outdated, conflicting and added prompt and stops reporting them; returns the new report.</summary>
    public PromptVersionReport KeepCurrent()
    {
        var shipped = ReadDefaults();
        return Versions(shipped).KeepCurrent(ProblemFiles(ReadFolder(UserFolder, shipped)));
    }

    private PromptVersionCheck Versions(IReadOnlyDictionary<string, string> shipped) => new(UserFolder, DefaultsFolder, shipped);

    private static IReadOnlyCollection<string> ProblemFiles(PromptLoadResult result) =>
        result.Problems.Select(p => p.FileName).ToHashSet(StringComparer.Ordinal);

    private string BackUpUserFolder()
    {
        string backup = FreeBackupPath();

        // A copy, not a move: Directory.Move fails on Windows while the folder is open in Explorer or an editor.
        CopyFolder(UserFolder, backup);
        return backup;
    }

    private string FreeBackupPath()
    {
        string parent = Path.GetDirectoryName(UserFolder)
            ?? throw new InvalidOperationException($"The prompt folder '{UserFolder}' has no parent folder for a backup.");
        string baseName = $"{Path.GetFileName(UserFolder)}{BackupSuffix}{_clock():yyyyMMdd-HHmmss}";
        string backup = Path.Combine(parent, baseName);
        for (int n = 2; Directory.Exists(backup) || File.Exists(backup); n++)
        {
            backup = Path.Combine(parent, $"{baseName}-{n}");
        }

        return backup;
    }

    private static void CopyFolder(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: false);
        }

        foreach (string folder in Directory.EnumerateDirectories(source))
        {
            CopyFolder(folder, Path.Combine(target, Path.GetFileName(folder)));
        }
    }

    private void Apply(IReadOnlyDictionary<string, string> texts)
    {
        var missing = PromptDefinitions.All.Where(d => !texts.ContainsKey(d.Id)).Select(d => d.Id).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"Cannot apply prompts without {string.Join(", ", missing)}.");
        }

        Volatile.Write(ref _texts, new Dictionary<string, string>(texts, StringComparer.Ordinal));

        Reloaded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The shipped defaults; they must always be valid, so a problem in them is a build defect.</summary>
    private IReadOnlyDictionary<string, string> ReadDefaults()
    {
        var result = ReadFolder(DefaultsFolder);
        if (result.HasProblems || result.Warnings.Count > 0)
        {
            throw new InvalidOperationException(
                $"The default prompts in '{DefaultsFolder}' are invalid (build defect):\n" +
                string.Join("\n", result.Problems.Concat(result.Warnings).Select(p => $"{p.FileName} {p.Id}: {p.Message}")));
        }

        return result.Texts;
    }

    private void CopyDefaultsToUserFolder()
    {
        Directory.CreateDirectory(UserFolder);
        foreach (string fileName in PromptDefinitions.FileNames)
        {
            string source = Path.Combine(DefaultsFolder, fileName);
            if (!File.Exists(source))
            {
                throw new FileNotFoundException($"The default prompt file '{source}' is missing (build defect).", source);
            }

            File.Copy(source, Path.Combine(UserFolder, fileName), overwrite: true);
        }
    }

    /// <param name="shipped">The shipped texts a prompt missing from a file falls back to; null (the defaults themselves) reports it.</param>
    internal static PromptLoadResult ReadFolder(string folder, IReadOnlyDictionary<string, string>? shipped = null)
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        var problems = new List<PromptProblem>();
        var warnings = new List<PromptProblem>();

        foreach (string fileName in PromptDefinitions.FileNames)
        {
            string path = Path.Combine(folder, fileName);
            if (!File.Exists(path))
            {
                problems.Add(new PromptProblem(string.Empty, fileName, $"The file {fileName} is missing from {folder}."));
                continue;
            }

            ReadFile(fileName, PromptFileParser.Parse(File.ReadAllText(path)), texts, problems, warnings, shipped);
        }

        return new PromptLoadResult(folder, texts, problems, warnings);
    }

    internal static void ReadFile(
        string fileName, ParsedPromptFile file, Dictionary<string, string> texts, List<PromptProblem> problems, List<PromptProblem> warnings,
        IReadOnlyDictionary<string, string>? shipped = null)
    {
        foreach (var (line, text) in file.MalformedSeparators)
        {
            problems.Add(new PromptProblem(string.Empty, fileName,
                $"Line {line} looks like a separator but is not one: '{text.Trim()}'. A separator is '[----- id -----]' with a lowercase dotted id, alone on its line."));
        }

        foreach (var group in file.Prompts.GroupBy(p => p.Id, StringComparer.Ordinal))
        {
            string id = group.Key;
            var definition = PromptDefinitions.Find(id);
            if (definition == null)
            {
                // INVARIANT: an id the app does not use changes nothing that is sent, so it never blocks loading (e.g. one a release removed).
                warnings.Add(new PromptProblem(id, fileName, $"'{id}' (line {group.First().Line}) is not used by this version of the app; it is ignored."));
                continue;
            }

            if (!string.Equals(definition.FileName, fileName, StringComparison.Ordinal))
            {
                problems.Add(new PromptProblem(id, fileName, $"'{id}' (line {group.First().Line}) belongs in {definition.FileName}, not in {fileName}."));
                continue;
            }

            if (group.Count() > 1)
            {
                problems.Add(new PromptProblem(id, fileName, $"'{id}' appears {group.Count()} times (lines {string.Join(", ", group.Select(p => p.Line))}); keep one."));
                continue;
            }

            var prompt = group.Single();
            if (prompt.Text.Length == 0)
            {
                problems.Add(new PromptProblem(id, fileName, $"'{id}' (line {prompt.Line}) is empty."));
                continue;
            }

            var absent = definition.Placeholders.Where(p => !prompt.Text.Contains("{" + p + "}", StringComparison.Ordinal)).ToList();
            if (absent.Count > 0)
            {
                problems.Add(new PromptProblem(id, fileName,
                    $"'{id}' (line {prompt.Line}) must contain {string.Join(", ", absent.Select(p => "{" + p + "}"))}; the app fills it in."));
                continue;
            }

            texts[id] = prompt.Text;
        }

        foreach (var definition in PromptDefinitions.All.Where(d => d.FileName == fileName && !file.Prompts.Any(p => p.Id == d.Id)))
        {
            // INVARIANT: a prompt the user's file lacks (one a release added) uses the shipped text; the file is not changed.
            if (shipped != null && shipped.TryGetValue(definition.Id, out var shippedText))
            {
                texts[definition.Id] = shippedText;
                warnings.Add(new PromptProblem(definition.Id, fileName,
                    $"'{definition.Id}' is missing from {fileName}; the shipped text is used. Add it under a '[----- {definition.Id} -----]' line to edit it."));
                continue;
            }

            problems.Add(new PromptProblem(definition.Id, fileName,
                $"'{definition.Id}' is missing from {fileName}. Add it under a '[----- {definition.Id} -----]' line."));
        }
    }
}
