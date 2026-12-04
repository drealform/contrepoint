using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Default host implementation of <see cref="IArchHostBridge"/> connecting <see cref="AgentConfigViewModel"/>,
/// <see cref="PromptExecutionViewModel"/>, and <see cref="PlanViewModel"/> to the staging-layer Architecture tab.
/// </summary>
public sealed class ArchHostBridge : IArchHostBridge
{
    private readonly AgentConfigViewModel _agentConfig;
    private readonly IModelProfileCatalog _modelProfiles;
    private readonly IPeripheralSyncCoordinator? _peripheralSync;
    private readonly PromptExecutionViewModel? _promptExecution;
    private readonly PlanViewModel? _planViewModel;
    private bool _disposed;

    public event Action? ScopeSelectionChanged;
    public event Action? WorkspaceChanged;

    /// <summary>
    /// The model the Architecture tab's LLM calls (Map flow, Update, Refine names) use: the prompt bar's own selection
    /// (profile and effort), so there is one model choice in the app, not a second picker on the tab.
    /// </summary>
    public IModelChoice ExtractionModelChoice => _agentConfig;
    public string? WorkspaceKey => _peripheralSync?.WorkspaceKey;
    public string? WorkspaceRootPath => _peripheralSync?.WorkspaceRootPath;
    public string ActiveFilePath => _peripheralSync?.ActiveFilePath ?? string.Empty;

    public IReadOnlyList<string> PinnedArchNodeIds => _agentConfig.ArchScope.PinnedArchNodeIds;
    public ArchNodeScopeMode PinnedArchScopeMode => _agentConfig.ArchScope.ArchNodeScopeMode;

    public ArchHostBridge(
        AgentConfigViewModel agentConfig,
        IModelProfileCatalog modelProfiles,
        IPeripheralSyncCoordinator? peripheralSync = null,
        PromptExecutionViewModel? promptExecution = null,
        PlanViewModel? planViewModel = null)
    {
        _agentConfig = agentConfig ?? throw new ArgumentNullException(nameof(agentConfig));
        _modelProfiles = modelProfiles ?? throw new ArgumentNullException(nameof(modelProfiles));
        _peripheralSync = peripheralSync;
        _promptExecution = promptExecution;
        _planViewModel = planViewModel;
        _agentConfig.PropertyChanged += OnAgentConfigPropertyChanged;
        _agentConfig.ArchScope.ScopeChanged += OnArchScopeChanged;
        if (_peripheralSync != null) _peripheralSync.PropertyChanged += OnPeripheralPropertyChanged;
    }

    private void OnPeripheralPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IPeripheralSyncCoordinator.WorkspaceKey)) WorkspaceChanged?.Invoke();
    }

    public ModelProviderConfig? ResolveProfile(string? profileName) =>
        _modelProfiles.Find(profileName) ?? _agentConfig.GetActiveProfileConfig();

    public IReadOnlyList<WorkspaceScopeDefinition> GetSelectedFolderScopes() =>
        _agentConfig.AvailableScopes
            .Where(s => s.IsSelected)
            .Select(s => new WorkspaceScopeDefinition { Name = s.Name, FolderPatterns = s.FolderPatterns.ToList() })
            .ToList();

    public void SetPinnedArchNodes(WorkspaceArchitectureRecord architecture, IEnumerable<string> nodeIds, ArchNodeScopeMode? mode = null) =>
        _agentConfig.ArchScope.SetPinnedArchNodes(architecture, nodeIds?.ToList(), mode: mode);

    public void SetActiveArchitecture(WorkspaceArchitectureRecord? architecture) =>
        _agentConfig.ArchScope.SetPinnedArchNodes(architecture, _agentConfig.ArchScope.PinnedArchNodeIds.ToList());

    public void SetArchSymbolMap(WonderBuild.Core.Ipc.WorkspaceSymbolMapPayload? symbolMap) =>
        _agentConfig.ArchScope.SetSymbolMap(symbolMap);

    public PlanRecord? GetActivePlanRecord() => _planViewModel?.CurrentPlanRecord;

    public void FocusNextRun(PromptType runType, IReadOnlyList<string> nodeIds, string? suggestedPrompt = null)
    {
        // The mode first: leaving the mode drops a pending focus, so it is set once the mode is the run's.
        _agentConfig.SelectedPromptType = runType;
        _agentConfig.ArchScope.SetPendingFocus(nodeIds, runType);
        if (_promptExecution == null) return;

        string prefill = suggestedPrompt ?? (_agentConfig.ArchScope.HasPendingFocus ? $"In {_agentConfig.ArchScope.PendingFocusLabel}: " : string.Empty);
        if (prefill.Length > 0 && string.IsNullOrWhiteSpace(_promptExecution.UserPrompt))
        {
            _promptExecution.UserPrompt = prefill;
        }
        _promptExecution.RequestPromptFocus();
    }

    private void OnAgentConfigPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AgentConfigViewModel.SelectedScopesDisplay))
        {
            ScopeSelectionChanged?.Invoke();
        }
    }

    private void OnArchScopeChanged() => ScopeSelectionChanged?.Invoke();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _agentConfig.PropertyChanged -= OnAgentConfigPropertyChanged;
        _agentConfig.ArchScope.ScopeChanged -= OnArchScopeChanged;
        if (_peripheralSync != null) _peripheralSync.PropertyChanged -= OnPeripheralPropertyChanged;
    }
}
