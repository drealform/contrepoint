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
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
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

    private string _newExclusionText = string.Empty;
    public string NewExclusionText
    {
        get => _newExclusionText;
        set => SetProperty(ref _newExclusionText, value);
    }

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
            return;
        }

        try
        {
            var record = await _exclusionRepo.GetExclusionsAsync(CurrentWorkspaceKey, CurrentWorkspacePath);
            if (version != _loadVersion) return;

            Exclusions = new ObservableCollection<string>(record.Exclusions);
            LargeAstTokenThreshold = record.LargeAstTokenThreshold > 0 ? record.LargeAstTokenThreshold : WorkspaceExclusionRecord.DefaultLargeAstTokenThreshold;
            _selectedScopeNames = record.SelectedScopeNames != null ? new List<string>(record.SelectedScopeNames) : new List<string>();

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

            var record = new WorkspaceExclusionRecord
            {
                Id = CurrentWorkspaceKey,
                WorkspaceRoot = CurrentWorkspacePath,
                Exclusions = Exclusions.ToList(),
                Scopes = scopeDefs,
                SelectedScopeNames = retainedSelections,
                LargeAstTokenThreshold = LargeAstTokenThreshold > 0 ? LargeAstTokenThreshold : WorkspaceExclusionRecord.DefaultLargeAstTokenThreshold,
                UpdatedAtUtc = DateTime.UtcNow
            };

            await _exclusionRepo.SaveExclusionsAsync(record);
            if (_astSource != null)
            {
                _astSource.LargeAstTokenThreshold = record.LargeAstTokenThreshold;
            }
            _astSource?.Invalidate();
            ScopesChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[WorkspaceSettings] Failed to save workspace exclusions to LiteDB.");
        }
    }

    public void ResetToDefaults()
    {
        Exclusions = new ObservableCollection<string>(WorkspaceExclusionDefaults.DefaultPatterns);
        LargeAstTokenThreshold = WorkspaceExclusionRecord.DefaultLargeAstTokenThreshold;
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
