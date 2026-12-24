using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Hands.Host.Workspace;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Presentation.ViewModels.Settings;

public sealed record WorkspaceOptionItem(string Key, string DisplayName, string? Path);

public sealed class ScopeItemViewModel : ViewModelBase
{
    private string _name;
    private string _folderPatternsText;

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string FolderPatternsText
    {
        get => _folderPatternsText;
        set => SetProperty(ref _folderPatternsText, value);
    }

    public ScopeItemViewModel(string name, string folderPatternsText)
    {
        _name = name;
        _folderPatternsText = folderPatternsText;
    }

    public List<string> ParsePatterns()
    {
        if (string.IsNullOrWhiteSpace(_folderPatternsText))
            return new List<string>();

        return _folderPatternsText
            .Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim().Replace('\\', '/'))
            .Where(p => !string.IsNullOrEmpty(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

/// <summary>One core knowledge file as Settings shows it: its path, its size or why it is not sent, and where it comes from.</summary>
/// <param name="RemoveCommand">Takes it off the list; null for a file the app's list does not hold.</param>
public sealed record CoreKnowledgeFileItem(string Path, string Detail, bool IsProblem, ICommand? RemoveCommand)
{
    public bool CanRemove => RemoveCommand != null;

    /// <summary>What a screen reader says for the row.</summary>
    public override string ToString() => $"{Path}, {Detail}";
}

[GenViewModel]
public sealed partial class WorkspaceSettingsSectionViewModel : ViewModelBase, ISettingsSectionViewModel
{
    private readonly IWorkspaceExclusionRepository? _exclusionRepo;
    private readonly IPeripheralSyncCoordinator? _peripheralSync;
    private readonly IFileFolderPickerService? _fileFolderPicker;
    private readonly WorkspaceSymbolContextSource? _astSource;
    private List<string> _selectedScopeNames = new();
    private bool _exclusionsLoaded;
    private int _loadVersion;

    public event Action? ScopesChanged;

    public string SectionTitle => "Workspace";

    private string? _loadError;
    public string? LoadError
    {
        get => _loadError;
        private set => SetProperty(ref _loadError, value);
    }

    private string? _currentWorkspaceKey;
    public string? CurrentWorkspaceKey
    {
        get => _currentWorkspaceKey;
        private set => SetProperty(ref _currentWorkspaceKey, value);
    }

    private string? _currentWorkspacePath;
    public string? CurrentWorkspacePath
    {
        get => _currentWorkspacePath;
        private set => SetProperty(ref _currentWorkspacePath, value);
    }

    private ObservableCollection<WorkspaceOptionItem> _knownWorkspaces = new();
    public ObservableCollection<WorkspaceOptionItem> KnownWorkspaces
    {
        get => _knownWorkspaces;
        private set => SetProperty(ref _knownWorkspaces, value);
    }

    private WorkspaceOptionItem? _selectedWorkspace;
    public WorkspaceOptionItem? SelectedWorkspace
    {
        get => _selectedWorkspace;
        set
        {
            if (SetProperty(ref _selectedWorkspace, value) && value != null)
            {
                _ = SwitchWorkspaceAsync(value);
            }
        }
    }

    private ObservableCollection<string> _exclusions = new();
    public ObservableCollection<string> Exclusions
    {
        get => _exclusions;
        private set => SetProperty(ref _exclusions, value);
    }

    private string? _selectedExclusion;
    public string? SelectedExclusion
    {
        get => _selectedExclusion;
        set => SetProperty(ref _selectedExclusion, value);
    }

    private ObservableCollection<ScopeItemViewModel> _scopes = new();
    public ObservableCollection<ScopeItemViewModel> Scopes
    {
        get => _scopes;
        private set => SetProperty(ref _scopes, value);
    }

    private ScopeItemViewModel? _selectedScope;
    public ScopeItemViewModel? SelectedScope
    {
        get => _selectedScope;
        set
        {
            if (SetProperty(ref _selectedScope, value))
            {
                if (value != null)
                {
                    NewScopeName = value.Name;
                    NewScopePatterns = value.FolderPatternsText;
                }
                OnPropertyChanged(nameof(IsEditingScope));
                OnPropertyChanged(nameof(ScopeActionText));
            }
        }
    }

    public bool IsEditingScope => SelectedScope != null;
    public string ScopeActionText => IsEditingScope ? "Update Scope" : "Add Scope";

    private string _newScopeName = string.Empty;
    public string NewScopeName
    {
        get => _newScopeName;
        set => SetProperty(ref _newScopeName, value);
    }

    private string _newScopePatterns = string.Empty;
    public string NewScopePatterns
    {
        get => _newScopePatterns;
        set => SetProperty(ref _newScopePatterns, value);
    }

    private string _astTokenEstimateText = "AST footprint: not yet indexed";
    public string AstTokenEstimateText
    {
        get => _astTokenEstimateText;
        private set => SetProperty(ref _astTokenEstimateText, value);
    }

    private int _largeAstTokenThreshold = WorkspaceExclusionRecord.DefaultLargeAstTokenThreshold;
    public int LargeAstTokenThreshold
    {
        get => _largeAstTokenThreshold;
        set => SetProperty(ref _largeAstTokenThreshold, Math.Max(1_000, value));
    }

    // The files the user listed; KnowledgeFiles shows them with those found by themselves.
    private readonly List<string> _coreKnowledgeFiles = new();
    private int _knowledgeVersion;

    private IReadOnlyList<CoreKnowledgeFileItem> _knowledgeFiles = Array.Empty<CoreKnowledgeFileItem>();

    /// <summary>The files sent in full with every request, and those listed that cannot be sent. Saved with the rest on Save.</summary>
    public IReadOnlyList<CoreKnowledgeFileItem> KnowledgeFiles
    {
        get => _knowledgeFiles;
        private set => SetProperty(ref _knowledgeFiles, value);
    }

    private string _knowledgeTotalText = string.Empty;
    public string KnowledgeTotalText
    {
        get => _knowledgeTotalText;
        private set => SetProperty(ref _knowledgeTotalText, value);
    }

    private string _newKnowledgeFileText = string.Empty;
    public string NewKnowledgeFileText
    {
        get => _newKnowledgeFileText;
        set => SetProperty(ref _newKnowledgeFileText, value);
    }

    /// <summary>The last reading of the files' sizes (<see cref="KnowledgeFiles"/> shows it once it is done).</summary>
    internal Task KnowledgeRefresh { get; private set; } = Task.CompletedTask;

    [GenCommand(Name = "AddKnowledgeFileCommand")]
    public void AddKnowledgeFile()
    {
        string path = RelativeKnowledgePath(NewKnowledgeFileText);
        if (path.Length == 0) return;

        NewKnowledgeFileText = string.Empty;
        // Already sent (found by itself, or in package.json): listed twice it would only be harder to remove.
        if (KnowledgeFiles.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase))
            || _coreKnowledgeFiles.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        _coreKnowledgeFiles.Add(path);
        RefreshKnowledgeFiles();
    }

    [GenCommand(Name = "PickKnowledgeFileCommand")]
    public async Task PickKnowledgeFileAsync()
    {
        if (_fileFolderPicker == null) return;
        string? picked = await _fileFolderPicker.PickFileAsync(CurrentWorkspacePath, "Select a Core Knowledge File");
        if (string.IsNullOrWhiteSpace(picked)) return;
        NewKnowledgeFileText = picked;
        AddKnowledgeFile();
    }

    public void RemoveKnowledgeFile(string path)
    {
        if (_coreKnowledgeFiles.RemoveAll(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase)) > 0) RefreshKnowledgeFiles();
    }

    /// <summary>Relative to the workspace; a path outside it stays whole, so the list says it is not sent.</summary>
    private string RelativeKnowledgePath(string text)
    {
        string path = text.Trim().Trim('"').Replace('\\', '/');
        string root = (CurrentWorkspacePath ?? string.Empty).Replace('\\', '/').TrimEnd('/') + "/";
        if (root.Length > 1 && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) path = path[root.Length..];
        return path.StartsWith("./", StringComparison.Ordinal) ? path[2..] : path;
    }

    private void SetCoreKnowledgeFiles(IEnumerable<string>? files)
    {
        _coreKnowledgeFiles.Clear();
        if (files != null) _coreKnowledgeFiles.AddRange(files);
        RefreshKnowledgeFiles();
    }

    private void RefreshKnowledgeFiles() => KnowledgeRefresh = RefreshKnowledgeFilesAsync();

    private async Task RefreshKnowledgeFilesAsync()
    {
        int version = ++_knowledgeVersion;
        string? root = CurrentWorkspacePath;
        var listed = _coreKnowledgeFiles.ToList();
        try
        {
            // Off the UI thread: a WSL or network folder can be slow.
            var (items, total) = await Task.Run(() => DescribeKnowledge(root, listed));
            if (version != _knowledgeVersion) return;
            KnowledgeTotalText = items.Count == 0 ? "None yet. Add a CONTREPOINT.md at the workspace root, or a file below."
                : $"Total: about {total:N0} tokens in every request.";
            KnowledgeFiles = items;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[WorkspaceSettings] Listing the core knowledge files failed.");
        }
    }

    private (IReadOnlyList<CoreKnowledgeFileItem> Items, int Total) DescribeKnowledge(string? root, IReadOnlyList<string> listed)
    {
        int total = 0;
        var items = new List<CoreKnowledgeFileItem>();
        foreach (var entry in WorkspaceKnowledge.List(root, listed))
        {
            string? problem = entry.Problem;
            string size = string.Empty;
            if (problem == null)
            {
                try
                {
                    int tokens = TokenEstimator.EstimateTokens(WorkspaceKnowledge.ReadFile(entry.FullPath, entry.RelativePath, _ => { }).Content);
                    total += tokens;
                    size = $"{tokens:N0} tokens" + (new FileInfo(entry.FullPath).Length > WorkspaceKnowledge.MaxFileBytes ? ", only its first 64 KB" : string.Empty);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    problem = "cannot be read";
                }
            }
            string origin = entry.Origin switch
            {
                KnowledgeOrigin.Automatic => " · automatic",
                KnowledgeOrigin.PackageJson => " · from package.json",
                KnowledgeOrigin.Harness => " · stands in until there is a CONTREPOINT.md",
                _ => string.Empty,
            };
            // The list's own spelling of the path: what Remove looks for.
            string path = listed.FirstOrDefault(f => string.Equals(f.Replace('\\', '/'), entry.RelativePath, StringComparison.OrdinalIgnoreCase)) ?? entry.RelativePath;
            items.Add(new CoreKnowledgeFileItem(entry.RelativePath, (problem != null ? $"Not sent: {problem}" : size) + origin, problem != null,
                entry.Origin == KnowledgeOrigin.App ? new RelayCommand(() => RemoveKnowledgeFile(path)) : null));
        }
        return (items, total);
    }

    private int _maxListedFilesPerFolder = WorkspaceExclusionRecord.DefaultMaxListedFilesPerFolder;

    /// <summary>
    /// "Fold folders over N path-only files": kept within <see cref="WorkspaceExclusionRecord.MinMaxListedFilesPerFolder"/>
    /// and <see cref="WorkspaceExclusionRecord.MaxMaxListedFilesPerFolder"/>; 0 or less is the default.
    /// </summary>
    public int MaxListedFilesPerFolder
    {
        get => _maxListedFilesPerFolder;
        set
        {
            int kept = WorkspaceExclusionRecord.ClampMaxListedFilesPerFolder(value);
            // Clamped to the number it already was: still raised, so a box that shows the typed number shows the kept one.
            if (!SetProperty(ref _maxListedFilesPerFolder, kept) && kept != value) OnPropertyChanged();
        }
    }

    private string _newExclusionText = string.Empty;
    public string NewExclusionText
    {
        get => _newExclusionText;
        set => SetProperty(ref _newExclusionText, value);
    }

    private string? _repositoryChoiceText;

    /// <summary>
    /// What the user chose in an editor about the workspace folder being part of a larger repository (Neovim, Visual
    /// Studio: the Hands host in the app asks); null when they chose nothing. VS Code keeps its own choice
    /// (Contrepoint: Reset Repository Choice there).
    /// </summary>
    public string? RepositoryChoiceText
    {
        get => _repositoryChoiceText;
        private set
        {
            if (SetProperty(ref _repositoryChoiceText, value)) OnPropertyChanged(nameof(HasRepositoryChoice));
        }
    }

    public bool HasRepositoryChoice => RepositoryChoiceText != null;

    /// <summary>A reset is being saved: a second click meanwhile does nothing.</summary>
    private bool _resettingRepositoryChoice;

    private string? _usageGapChoiceText;

    /// <summary>"Don't ask again" on Usages Unavailable, for the selected workspace; null when it asks.</summary>
    public string? UsageGapChoiceText
    {
        get => _usageGapChoiceText;
        private set
        {
            if (SetProperty(ref _usageGapChoiceText, value)) OnPropertyChanged(nameof(HasUsageGapChoice));
        }
    }

    public bool HasUsageGapChoice => UsageGapChoiceText != null;

    internal static string? DescribeUsageGapChoice(WorkspaceExclusionRecord record) =>
        record.UsageGapSkippedProjects is { Count: > 0 } projects
            ? "Usages Unavailable is not asked while only these projects are not loaded (tasks run without their usages): "
              + string.Join(", ", projects.Select(p => System.IO.Path.GetFileNameWithoutExtension(p))) + "."
            : null;

    /// <summary>Asks Usages Unavailable again for the selected workspace, at once (not on Save).</summary>
    [GenCommand(Name = "ResetUsageGapChoiceCommand")]
    public async Task ResetUsageGapChoiceAsync()
    {
        if (_exclusionRepo == null || string.IsNullOrWhiteSpace(CurrentWorkspaceKey) || _resettingUsageGapChoice) return;
        string key = CurrentWorkspaceKey;
        _resettingUsageGapChoice = true;
        try
        {
            await _exclusionRepo.UpdateExclusionsAsync(key, CurrentWorkspacePath,
                record => record with { UsageGapSkippedProjects = null, UpdatedAtUtc = DateTime.UtcNow });
            if (string.Equals(CurrentWorkspaceKey, key, StringComparison.OrdinalIgnoreCase)) UsageGapChoiceText = null;
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[WorkspaceSettings] Failed to reset the usages choice for '{Key}'.", key);
        }
        finally
        {
            _resettingUsageGapChoice = false;
        }
    }

    private bool _resettingUsageGapChoice;

    public WorkspaceSettingsSectionViewModel(
        IWorkspaceExclusionRepository? exclusionRepo = null,
        IPeripheralSyncCoordinator? peripheralSync = null,
        IFileFolderPickerService? fileFolderPicker = null,
        WorkspaceSymbolContextSource? astSource = null)
    {
        _exclusionRepo = exclusionRepo;
        _peripheralSync = peripheralSync;
        _fileFolderPicker = fileFolderPicker;
        _astSource = astSource;
    }

    public void LoadFrom(UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _ = InitializeAsync();
    }

    private void UpdateAstEstimate()
    {
        if (_astSource != null && _astSource.LastBaseTokens > 0)
        {
            AstTokenEstimateText = $"AST footprint: ~{_astSource.LastBaseTokens:N0} tokens ({_astSource.LastBaseFileCount} files)";
        }
        else
        {
            AstTokenEstimateText = "AST footprint: waiting for first prompt index";
        }
    }

    public async Task InitializeAsync()
    {
        _exclusionsLoaded = false;
        LoadError = null;
        CurrentWorkspaceKey = _peripheralSync?.WorkspaceKey ?? "default";
        CurrentWorkspacePath = _peripheralSync?.WorkspaceRootPath ?? "Default Workspace";

        var workspaceList = new ObservableCollection<WorkspaceOptionItem>();

        if (_exclusionRepo != null)
        {
            try
            {
                var stored = await _exclusionRepo.ListWorkspaceExclusionsAsync();
                foreach (var item in stored)
                {
                    string name = !string.IsNullOrWhiteSpace(item.WorkspaceRoot)
                        ? Path.GetFileName(item.WorkspaceRoot.TrimEnd('/', '\\'))
                        : item.Id[..Math.Min(8, item.Id.Length)];

                    workspaceList.Add(new WorkspaceOptionItem(item.Id, name, item.WorkspaceRoot));
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[WorkspaceSettings] Failed to query known workspaces.");
            }
        }

        if (!string.IsNullOrWhiteSpace(CurrentWorkspaceKey) &&
            !workspaceList.Any(w => string.Equals(w.Key, CurrentWorkspaceKey, StringComparison.OrdinalIgnoreCase)))
        {
            string activeName = !string.IsNullOrWhiteSpace(CurrentWorkspacePath)
                ? Path.GetFileName(CurrentWorkspacePath.TrimEnd('/', '\\'))
                : "Active Workspace";

            workspaceList.Insert(0, new WorkspaceOptionItem(CurrentWorkspaceKey, $"{activeName} (Active)", CurrentWorkspacePath));
        }

        KnownWorkspaces = workspaceList;
        var initialSelection = workspaceList.FirstOrDefault(w => string.Equals(w.Key, CurrentWorkspaceKey, StringComparison.OrdinalIgnoreCase))
            ?? workspaceList.FirstOrDefault();
        _selectedWorkspace = initialSelection;
        OnPropertyChanged(nameof(SelectedWorkspace));
        if (initialSelection != null)
        {
            CurrentWorkspaceKey = initialSelection.Key;
            CurrentWorkspacePath = initialSelection.Path;
        }

        await LoadCurrentExclusionsAsync();
    }

    private async Task SwitchWorkspaceAsync(WorkspaceOptionItem option)
    {
        _exclusionsLoaded = false;
        LoadError = null;
        CurrentWorkspaceKey = option.Key;
        CurrentWorkspacePath = option.Path;
        await LoadCurrentExclusionsAsync();
    }

    private async Task LoadCurrentExclusionsAsync()
    {
        int version = ++_loadVersion;
        if (string.IsNullOrWhiteSpace(CurrentWorkspaceKey) || _exclusionRepo == null)
        {
            _exclusionsLoaded = false;
            LoadError = null;
            Exclusions = new ObservableCollection<string>(WorkspaceExclusionDefaults.DefaultPatterns);
            Scopes = new ObservableCollection<ScopeItemViewModel>();
            _selectedScopeNames = new List<string>();
            LargeAstTokenThreshold = WorkspaceExclusionRecord.DefaultLargeAstTokenThreshold;
            MaxListedFilesPerFolder = WorkspaceExclusionRecord.DefaultMaxListedFilesPerFolder;
            RepositoryChoiceText = null;
            UsageGapChoiceText = null;
            SetCoreKnowledgeFiles(null);
            return;
        }

        try
        {
            var record = await _exclusionRepo.GetExclusionsAsync(CurrentWorkspaceKey, CurrentWorkspacePath);
            if (version != _loadVersion) return;

            Exclusions = new ObservableCollection<string>(record.Exclusions);
            LargeAstTokenThreshold = record.LargeAstTokenThreshold > 0 ? record.LargeAstTokenThreshold : WorkspaceExclusionRecord.DefaultLargeAstTokenThreshold;
            MaxListedFilesPerFolder = record.MaxListedFilesPerFolder;
            _selectedScopeNames = record.SelectedScopeNames != null ? new List<string>(record.SelectedScopeNames) : new List<string>();
            RepositoryChoiceText = DescribeRepositoryChoice(record);
            UsageGapChoiceText = DescribeUsageGapChoice(record);
            SetCoreKnowledgeFiles(record.CoreKnowledgeFiles);

            Scopes.Clear();
            if (record.Scopes != null)
            {
                foreach (var s in record.Scopes)
                {
                    string patternsText = string.Join(", ", s.FolderPatterns ?? new List<string>());
                    Scopes.Add(new ScopeItemViewModel(s.Name, patternsText));
                }
            }

            _exclusionsLoaded = true;
            LoadError = null;
        }
        catch (Exception ex)
        {
            if (version != _loadVersion) return;

            Serilog.Log.Error(ex, "[WorkspaceSettings] Failed to load exclusions for '{Key}'.", CurrentWorkspaceKey);
            _exclusionsLoaded = false;
            LoadError = $"Failed to load workspace exclusions: {ex.Message}";
            Exclusions = new ObservableCollection<string>(WorkspaceExclusionDefaults.DefaultPatterns);
            Scopes = new ObservableCollection<ScopeItemViewModel>();
            _selectedScopeNames = new List<string>();
            LargeAstTokenThreshold = WorkspaceExclusionRecord.DefaultLargeAstTokenThreshold;
            MaxListedFilesPerFolder = WorkspaceExclusionRecord.DefaultMaxListedFilesPerFolder;
            RepositoryChoiceText = null;
            UsageGapChoiceText = null;
            SetCoreKnowledgeFiles(null);
        }
    }

    /// <summary>Nothing of UserSettings lives here (the Architecture map switch is in General); exclusions and scopes save per workspace.</summary>
    public void SaveTo(UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
    }

    public async Task SaveSecretsOrSideEffectsAsync()
    {
        if (_exclusionRepo == null || string.IsNullOrWhiteSpace(CurrentWorkspaceKey)) return;
        if (!_exclusionsLoaded)
        {
            Serilog.Log.Warning(
                "[WorkspaceSettings] Skipping save for '{Key}': exclusions were not loaded successfully ({Reason}).",
                CurrentWorkspaceKey,
                LoadError ?? "load incomplete");
            return;
        }

        try
        {
            var scopeDefs = Scopes
                .Where(s => !string.IsNullOrWhiteSpace(s.Name))
                .Select(s => new WorkspaceScopeDefinition
                {
                    Name = s.Name.Trim(),
                    FolderPatterns = s.ParsePatterns()
                })
                .ToList();

            var currentScopeNames = new HashSet<string>(scopeDefs.Select(s => s.Name), StringComparer.OrdinalIgnoreCase);
            var retainedSelections = _selectedScopeNames
                .Where(name => currentScopeNames.Contains(name))
                .ToList();
            _selectedScopeNames = retainedSelections;

            // Only what this section edits changes. The rest (the answers given in an editor, the reference rules, the
            // outline's hard limit) stays as stored, read now so an answer given while the window was open is not lost;
            // one writer of the record at a time, so an answer saved meanwhile is not overwritten either.
            string key = CurrentWorkspaceKey;
            string? root = CurrentWorkspacePath;
            var exclusions = Exclusions.ToList();
            int threshold = LargeAstTokenThreshold > 0 ? LargeAstTokenThreshold : WorkspaceExclusionRecord.DefaultLargeAstTokenThreshold;
            int maxListed = MaxListedFilesPerFolder;
            var coreKnowledge = _coreKnowledgeFiles.ToList();
            var record = (await _exclusionRepo.UpdateExclusionsAsync(key, root, stored => stored with
            {
                Id = key,
                WorkspaceRoot = root,
                Exclusions = exclusions,
                Scopes = scopeDefs,
                SelectedScopeNames = retainedSelections,
                LargeAstTokenThreshold = threshold,
                MaxListedFilesPerFolder = maxListed,
                CoreKnowledgeFiles = coreKnowledge,
                UpdatedAtUtc = DateTime.UtcNow
            }))!;
            if (_astSource != null)
            {
                _astSource.LargeAstTokenThreshold = record.LargeAstTokenThreshold;
                // A map folded at the old number is out of date: the scope picker's estimate fetches anew.
                _astSource.MaxListedFilesPerFolder = record.MaxListedFilesPerFolder;
            }
            _astSource?.Invalidate();
            ScopesChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[WorkspaceSettings] Failed to save workspace exclusions to LiteDB.");
            throw new SettingsSaveException($"this workspace's exclusions and scopes were not: {ex.Message}", ex);
        }
    }

    public void ResetToDefaults()
    {
        Exclusions = new ObservableCollection<string>(WorkspaceExclusionDefaults.DefaultPatterns);
        LargeAstTokenThreshold = WorkspaceExclusionRecord.DefaultLargeAstTokenThreshold;
        MaxListedFilesPerFolder = WorkspaceExclusionRecord.DefaultMaxListedFilesPerFolder;
    }

    internal static string? DescribeRepositoryChoice(WorkspaceExclusionRecord record) =>
        record.UseRepositoryKnowledge
            ? "This folder is part of a larger repository: its root's knowledge files are sent too."
            : record.RepositoryWarningOff
                ? "This folder is part of a larger repository: you chose not to be told again."
                : null;

    /// <summary>
    /// Forgets the repository choice of the selected workspace at once (not on Save), as VS Code's Reset Repository
    /// Choice: the root's knowledge files are no longer sent, and the editor asks again at its next connection.
    /// </summary>
    [GenCommand(Name = "ResetRepositoryChoiceCommand")]
    public async Task ResetRepositoryChoiceAsync()
    {
        if (_exclusionRepo == null || string.IsNullOrWhiteSpace(CurrentWorkspaceKey) || _resettingRepositoryChoice) return;
        // The workspace this reset is for: another one selected meanwhile keeps its own text.
        string key = CurrentWorkspaceKey;
        _resettingRepositoryChoice = true;
        try
        {
            await _exclusionRepo.UpdateExclusionsAsync(key, CurrentWorkspacePath,
                record => record with { UseRepositoryKnowledge = false, RepositoryWarningOff = false, UpdatedAtUtc = DateTime.UtcNow });
            if (string.Equals(CurrentWorkspaceKey, key, StringComparison.OrdinalIgnoreCase)) RepositoryChoiceText = null;
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[WorkspaceSettings] Failed to reset the repository choice for '{Key}'.", key);
        }
        finally
        {
            _resettingRepositoryChoice = false;
        }
    }

    [GenCommand(Name = "AddExclusionCommand")]
    public void AddExclusion()
    {
        if (string.IsNullOrWhiteSpace(NewExclusionText)) return;

        string normalized = NewExclusionText.Trim().Replace('\\', '/');
        if (!Exclusions.Contains(normalized, StringComparer.OrdinalIgnoreCase))
        {
            Exclusions.Add(normalized);
        }

        NewExclusionText = string.Empty;
    }

    public void RemoveExclusion(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return;

        var match = Exclusions.FirstOrDefault(e => string.Equals(e, pattern, StringComparison.OrdinalIgnoreCase));
        if (match != null)
        {
            Exclusions.Remove(match);
        }
    }

    [GenCommand(Name = "RemoveExclusionCommand")]
    public void RemoveExclusion()
    {
        if (string.IsNullOrWhiteSpace(SelectedExclusion)) return;

        var match = Exclusions.FirstOrDefault(e => string.Equals(e, SelectedExclusion, StringComparison.OrdinalIgnoreCase));
        if (match != null)
        {
            Exclusions.Remove(match);
        }
    }

    [GenCommand(Name = "AddScopeCommand")]
    public void AddScope()
    {
        if (string.IsNullOrWhiteSpace(NewScopeName)) return;

        string name = NewScopeName.Trim();
        string patterns = NewScopePatterns.Trim();

        if (SelectedScope != null)
        {
            SelectedScope.Name = name;
            SelectedScope.FolderPatternsText = patterns;
            SelectedScope = null;
        }
        else
        {
            var existing = Scopes.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.FolderPatternsText = patterns;
            }
            else
            {
                Scopes.Add(new ScopeItemViewModel(name, patterns));
            }
        }

        NewScopeName = string.Empty;
        NewScopePatterns = string.Empty;
        OnPropertyChanged(nameof(IsEditingScope));
        OnPropertyChanged(nameof(ScopeActionText));
    }

    [GenCommand(Name = "ClearScopeEditCommand")]
    public void ClearScopeEdit()
    {
        SelectedScope = null;
        NewScopeName = string.Empty;
        NewScopePatterns = string.Empty;
        OnPropertyChanged(nameof(IsEditingScope));
        OnPropertyChanged(nameof(ScopeActionText));
    }

    [GenCommand(Name = "RemoveScopeCommand")]
    public void RemoveScope()
    {
        if (SelectedScope == null) return;
        var toRemove = SelectedScope;
        ClearScopeEdit();
        Scopes.Remove(toRemove);
    }

    public void RemoveScope(ScopeItemViewModel scope)
    {
        if (scope == null) return;
        if (ReferenceEquals(SelectedScope, scope))
        {
            ClearScopeEdit();
        }
        Scopes.Remove(scope);
    }

    public void AppendScopePattern(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return;

        string normPattern = pattern.Trim().Replace('\\', '/');
        var existing = (NewScopePatterns ?? string.Empty)
            .Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim().Replace('\\', '/'))
            .Where(p => !string.IsNullOrEmpty(p))
            .ToList();

        if (!existing.Contains(normPattern, StringComparer.OrdinalIgnoreCase))
        {
            existing.Add(normPattern);
            NewScopePatterns = string.Join(", ", existing);
        }
    }

    [GenCommand(Name = "PickScopeFolderCommand")]
    public async Task PickScopeFolderAsync()
    {
        if (_fileFolderPicker == null) return;

        string? picked = await _fileFolderPicker.PickFolderAsync(CurrentWorkspacePath, "Select Directory for Scope");
        if (!string.IsNullOrWhiteSpace(picked))
        {
            string rel = FormatRelativeToWorkspace(picked);
            string pattern = string.IsNullOrEmpty(rel) ? "**" : $"{rel}/**";

            if (string.IsNullOrWhiteSpace(NewScopeName))
            {
                string folderName = Path.GetFileName(picked.TrimEnd('/', '\\'));
                NewScopeName = CleanScopeName(folderName, CurrentWorkspacePath);
            }

            AppendScopePattern(pattern);
        }
    }

    [GenCommand(Name = "AutoDetectScopesCommand")]
    public void AutoDetectScopes()
    {
        if (string.IsNullOrWhiteSpace(CurrentWorkspacePath) || !Directory.Exists(CurrentWorkspacePath))
            return;

        try
        {
            var detected = DetectProjectScopes(CurrentWorkspacePath);
            foreach (var item in detected)
            {
                if (!Scopes.Any(s => string.Equals(s.Name, item.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    Scopes.Add(item);
                }
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[WorkspaceSettings] Auto-detect scopes failed.");
        }
    }

    private static List<ScopeItemViewModel> DetectProjectScopes(string rootPath)
    {
        var result = new List<ScopeItemViewModel>();
        var rootDir = new DirectoryInfo(rootPath);
        if (!rootDir.Exists) return result;

        var visitedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddProject(string dirPath, string defaultName)
        {
            if (visitedDirs.Contains(dirPath)) return;
            visitedDirs.Add(dirPath);

            string normDir = dirPath.Replace('\\', '/').TrimEnd('/');
            string normRoot = rootPath.Replace('\\', '/').TrimEnd('/');
            string rel = normDir.Length > normRoot.Length
                ? normDir.Substring(normRoot.Length).TrimStart('/')
                : string.Empty;

            string pattern = string.IsNullOrEmpty(rel) ? "**" : $"{rel}/**";
            string name = CleanScopeName(defaultName, rootPath);
            result.Add(new ScopeItemViewModel(name, pattern));
        }

        ScanDirectory(rootDir, 0, 3, TryAddProject);
        return result;
    }

    private static void ScanDirectory(DirectoryInfo dir, int currentDepth, int maxDepth, Action<string, string> onProjectFound)
    {
        if (currentDepth > maxDepth) return;

        string name = dir.Name;
        if (name.StartsWith('.') || 
            string.Equals(name, "bin", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "obj", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "node_modules", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "packages", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        bool foundProject = false;
        try
        {
            foreach (var f in dir.GetFiles())
            {
                if (f.Extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    onProjectFound(dir.FullName, Path.GetFileNameWithoutExtension(f.Name));
                    foundProject = true;
                    break;
                }
                if (f.Name.Equals("package.json", StringComparison.OrdinalIgnoreCase))
                {
                    onProjectFound(dir.FullName, dir.Name);
                    foundProject = true;
                    break;
                }
                if (f.Name.Equals("project.godot", StringComparison.OrdinalIgnoreCase))
                {
                    onProjectFound(dir.FullName, "Godot");
                    foundProject = true;
                    break;
                }
                if (f.Name.Equals("Cargo.toml", StringComparison.OrdinalIgnoreCase))
                {
                    onProjectFound(dir.FullName, dir.Name);
                    foundProject = true;
                    break;
                }
            }

            if (!foundProject)
            {
                foreach (var subDir in dir.GetDirectories())
                {
                    ScanDirectory(subDir, currentDepth + 1, maxDepth, onProjectFound);
                }
            }
        }
        catch
        {
            // Directory traversal permission fallback
        }
    }

    private static string CleanScopeName(string rawName, string? workspaceRootPath = null)
    {
        if (!string.IsNullOrWhiteSpace(workspaceRootPath))
        {
            var rootDirName = Path.GetFileName(workspaceRootPath.TrimEnd('/', '\\'));
            if (!string.IsNullOrEmpty(rootDirName) && rawName.StartsWith(rootDirName + ".", StringComparison.OrdinalIgnoreCase))
            {
                return rawName.Substring(rootDirName.Length + 1);
            }
        }

        if (rawName.StartsWith("WonderBuild.", StringComparison.OrdinalIgnoreCase))
        {
            return rawName.Substring("WonderBuild.".Length);
        }
        return rawName;
    }

    [GenCommand(Name = "ResetDefaultsCommand")]
    public void ResetDefaults()
    {
        ResetToDefaults();
    }

    [GenCommand(Name = "PickFileCommand")]
    public async Task PickFileAndAddAsync()
    {
        if (_fileFolderPicker == null) return;

        string? picked = await _fileFolderPicker.PickFileAsync(CurrentWorkspacePath, "Select File to Exclude from AST");
        if (!string.IsNullOrWhiteSpace(picked))
        {
            string rel = FormatRelativeToWorkspace(picked);
            if (!Exclusions.Contains(rel, StringComparer.OrdinalIgnoreCase))
            {
                Exclusions.Add(rel);
            }
        }
    }

    [GenCommand(Name = "PickFolderCommand")]
    public async Task PickFolderAndAddAsync()
    {
        if (_fileFolderPicker == null) return;

        string? picked = await _fileFolderPicker.PickFolderAsync(CurrentWorkspacePath, "Select Directory to Exclude from AST");
        if (!string.IsNullOrWhiteSpace(picked))
        {
            string rel = FormatRelativeToWorkspace(picked);
            string pattern = rel.StartsWith("**/") ? rel : $"**/{rel}/**";
            if (!Exclusions.Contains(pattern, StringComparer.OrdinalIgnoreCase))
            {
                Exclusions.Add(pattern);
            }
        }
    }

    private string FormatRelativeToWorkspace(string absolutePath)
    {
        string normAbs = absolutePath.Trim().Replace('\\', '/').TrimEnd('/');
        string wsRoot = CurrentWorkspacePath?.Trim().Replace('\\', '/').TrimEnd('/') ?? string.Empty;

        if (!string.IsNullOrEmpty(wsRoot))
        {
            if (string.Equals(normAbs, wsRoot, StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            string prefix = wsRoot + "/";
            if (normAbs.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return normAbs.Substring(prefix.Length);
            }
        }

        return Path.GetFileName(normAbs);
    }
}
