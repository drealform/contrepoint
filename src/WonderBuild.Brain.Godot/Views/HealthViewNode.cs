using System.Collections.Specialized;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// System Health &amp; Telemetry Rack Control for Godot 4.7.
/// Displays IPC bridge, LiteDB storage, LLM dispatch telemetry, CRT speed readouts, and recent tasks ledger.
/// </summary>
public partial class HealthViewNode : VBoxContainer
{
    private const string DangerHex = "#F14C4C";
    private const string RackPanelHex = "#0E121A";
    private const string RackBorderHex = "#3A3222";
    private const string ModeTasks = "Tasks";
    private const string ModeRetries = "Retries";
    private const string ModeMissing = "MissingFiles";
    private const string ModeLatency = "LatencyAnomalies";
    private const int MenuCopyTitleId = 0;
    private const int MenuCopyErrorId = 1;

    private static readonly LedgerColumn[] TaskColumns =
    {
        new("Started", 145, false, HorizontalAlignment.Left),
        new("Task", 140, true, HorizontalAlignment.Left),
        new("Status", 92, false, HorizontalAlignment.Left),
        new("Duration", 85, false, HorizontalAlignment.Right),
        new("Issue", 110, true, HorizontalAlignment.Left)
    };

    private static readonly LedgerColumn[] RetryColumns =
    {
        new("Timestamp", 110, false, HorizontalAlignment.Left),
        new("Phase", 160, false, HorizontalAlignment.Left),
        new("Profile", 120, false, HorizontalAlignment.Left),
        new("Model", 130, false, HorizontalAlignment.Left),
        new("Attempt", 80, false, HorizontalAlignment.Center),
        new("Error / Retry Reason", 250, true, HorizontalAlignment.Left)
    };

    private static readonly LedgerColumn[] MissingFileColumns =
    {
        new("Timestamp", 110, false, HorizontalAlignment.Left),
        new("Outcome", 190, false, HorizontalAlignment.Left),
        new("Requested file", 160, true, HorizontalAlignment.Left),
        new("Workspace path", 180, true, HorizontalAlignment.Left)
    };

    private static readonly LedgerColumn[] LatencyColumns =
    {
        new("Timestamp", 90, false, HorizontalAlignment.Left),
        new("Phase", 160, true, HorizontalAlignment.Left),
        new("Model", 140, false, HorizontalAlignment.Left),
        new("Duration", 100, false, HorizontalAlignment.Right),
        new("Threshold reached", 165, false, HorizontalAlignment.Left)
    };

    private readonly List<Action> _uiTeardowns = new();
    private readonly List<CommandButtonSpec> _commandButtons = new();
    private readonly List<HealthCommandBinding> _commandBindings = new();
    private readonly List<HealthTaskItemViewModel> _sortedTasks = new();
    private readonly List<PromptRetryItemViewModel> _sortedRetries = new();
    private readonly List<Phase1MissingFileItemViewModel> _sortedMissingFiles = new();
    private readonly List<LlmDispatchTelemetryViewModel> _sortedAnomalies = new();
    private readonly Comparison<HealthTaskItemViewModel> _taskComparison;
    private readonly Comparison<PromptRetryItemViewModel> _retryComparison;
    private readonly Comparison<Phase1MissingFileItemViewModel> _missingFileComparison;
    private readonly Comparison<LlmDispatchTelemetryViewModel> _anomalyComparison;
    private readonly NotifyCollectionChangedEventHandler _ledgerCollectionChangedHandler;
    private readonly NotifyCollectionChangedEventHandler _dispatchCollectionChangedHandler;
    private readonly Action<UserSettings> _settingsChangedHandler;
    private readonly Callable _refreshCallable;
    private readonly Callable _themeRebuildCallable;

    private SystemHealthViewModel? _viewModel;
    private CelestialThemeDescriptor _palette = CelestialThemePalette.Get(CelestialGraphTheme.CopernicanHeliocentric);
    private bool _isSettingsSubscribed;
    private bool _refreshQueued;
    private bool _ledgerDirty = true;
    private bool _dispatchesDirty = true;
    private bool _suppressTreeSelection;
    private string _ledgerMode = ModeTasks;
    private int _sortColumn = -1;
    private bool _sortAscending = true;

    // Palette-derived tokens (WPF DynamicResource brushes)
    private Color _textPrimary;
    private Color _textMuted;
    private Color _brass;
    private Color _controlBg;
    private Color _panelBg;
    private Color _inputBg;
    private Color _borderMuted;
    private Color _danger;
    private Color _altRowOverlay;
    private Color _chassisBackground;
    private Color ActionBackground => _palette.Theme == CelestialGraphTheme.TabulaRasa ? _controlBg : _chassisBackground;


    // IPC Controls
    private HealthPilotLamp _ipcLamp = null!;
    private Label _ipcStatusLabel = null!;
    private Label _ipcDetailLabel = null!;

    // LiteDB Controls
    private HealthPilotLamp _dbLamp = null!;
    private Label _dbStatusLabel = null!;
    private Label _dbDetailLabel = null!;

    // LLM Controls
    private HealthPilotLamp _llmLamp = null!;
    private Label _llmStatusLabel = null!;
    private Label _llmStatusNote = null!;
    private Label _llmLastCallMetrics = null!;
    private OptionButton _dispatchPicker = null!;
    private PanelContainer _latencyBadge = null!;
    private StyleBoxFlat _latencyBadgeStyle = null!;
    private Label _latencyBadgeLabel = null!;
    private Label _crtTtfsLabel = null!;
    private Label _crtIngestLabel = null!;
    private Label _crtGenLabel = null!;
    private Label _crtCacheLabel = null!;

    // Ledger Controls
    private Button _modeTasksBtn = null!;
    private Button _modeRetriesBtn = null!;
    private Button _modeMissingBtn = null!;
    private Button _modeLatencyBtn = null!;
    private Label _ledgerScopeLabel = null!;
    private HBoxContainer _taskControlsBox = null!;
    private LineEdit _taskSearchEdit = null!;
    private Button _filterAllBtn = null!;
    private Button _filterCompletedBtn = null!;
    private Button _filterErrorsBtn = null!;
    private Tree _tasksTree = null!;
    private PopupMenu _taskContextMenu = null!;
    private PanelContainer _taskDetails = null!;
    private Label _taskDetailLabel = null!;
    private RichTextLabel _taskCallsLabel = null!;
    private HBoxContainer _taskErrorRow = null!;
    private Label _taskErrorMessageLabel = null!;

    public HealthViewNode()
    {
        _taskComparison = CompareTasks;
        _retryComparison = CompareRetries;
        _missingFileComparison = CompareMissingFiles;
        _anomalyComparison = CompareAnomalies;
        _ledgerCollectionChangedHandler = OnLedgerCollectionChanged;
        _dispatchCollectionChangedHandler = OnDispatchCollectionChanged;
        _settingsChangedHandler = OnSettingsChanged;
        _refreshCallable = Callable.From(FlushRefresh);
        _themeRebuildCallable = Callable.From(RebuildForTheme);
    }

    public override void _Ready()
    {
        this.WithAutomationId("Health", "Health");
        ResolvePalette(UserSettingsManager.Instance.Current.GraphTheme);
        BuildUiHierarchy();
    }

    public override void _EnterTree()
    {
        if (!_isSettingsSubscribed)
        {
            UserSettingsManager.Instance.SettingsChanged += _settingsChangedHandler;
            _isSettingsSubscribed = true;
        }
        VisibilityChanged += OnVisibilityChanged;
    }

    public override void _ExitTree()
    {
        if (_isSettingsSubscribed)
        {
            UserSettingsManager.Instance.SettingsChanged -= _settingsChangedHandler;
            _isSettingsSubscribed = false;
        }

        VisibilityChanged -= OnVisibilityChanged;
        Unbind();
        RunUiTeardowns();
        base._ExitTree();
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), _chassisBackground);
    }

    public void Bind(SystemHealthViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        Unbind();

        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.RecentTasks.CollectionChanged += _ledgerCollectionChangedHandler;
        _viewModel.RecentRetries.CollectionChanged += _ledgerCollectionChangedHandler;
        _viewModel.RecentMissingFiles.CollectionChanged += _ledgerCollectionChangedHandler;
        _viewModel.LatencyAnomalies.CollectionChanged += _ledgerCollectionChangedHandler;
        _viewModel.RecentDispatches.CollectionChanged += _dispatchCollectionChangedHandler;

        for (int i = 0; i < _commandButtons.Count; i++)
        {
            var spec = _commandButtons[i];
            ICommand command = spec.Selector(_viewModel) ?? throw new InvalidOperationException($"Health command for '{spec.Button.Text}' is not available.");
            _commandBindings.Add(new HealthCommandBinding(spec.Button, command, spec.Parameter));
        }

        _ledgerDirty = true;
        _dispatchesDirty = true;
        FlushRefresh();
    }

    public void Unbind()
    {
        for (int i = 0; i < _commandBindings.Count; i++)
        {
            _commandBindings[i].Dispose();
        }
        _commandBindings.Clear();

        if (_viewModel == null) return;

        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.RecentTasks.CollectionChanged -= _ledgerCollectionChangedHandler;
        _viewModel.RecentRetries.CollectionChanged -= _ledgerCollectionChangedHandler;
        _viewModel.RecentMissingFiles.CollectionChanged -= _ledgerCollectionChangedHandler;
        _viewModel.LatencyAnomalies.CollectionChanged -= _ledgerCollectionChangedHandler;
        _viewModel.RecentDispatches.CollectionChanged -= _dispatchCollectionChangedHandler;
        _viewModel = null;
    }
}
