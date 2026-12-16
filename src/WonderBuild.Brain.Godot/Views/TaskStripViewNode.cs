using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Sci-Fi Alternating Horizontal Task Timeline Strip for Godot.
/// Matches the WPF TaskStripView topology:
/// - Expanded mode (172px): central horizontal axis track with intersection dots, alternating top/bottom
///   54x54 task circles (with centered sequence digits, sacred geometry decorators, and telemetry coronas)
///   or 56x42 consultation rounded-rects, opposite split status/progress badge &amp; telemetry title.
/// - Collapsed mode (58px): single-line compact pill [01 • ✓ —] + title + short stem + bottom axis dot (no big circles).
/// </summary>
[GlobalClass]
public partial class TaskStripViewNode : PanelContainer
{
    private const float ExpandedViewportHeight = 172.0f;
    private const float CollapsedViewportHeight = 58.0f;
    private const float ScrollbarReserveHeight = 10.0f;
    private const float ExpandedAxisY = 86.0f;
    private const float CollapsedAxisY = 52.0f;
    private const float EnsureVisibleMargin = 24.0f;

    private const int MenuIdSelect = 1;
    private const int MenuIdDeleteTask = 2;
    private const int MenuIdDeleteAll = 3;
    private const int MenuIdOpenPlan = 4;
    private const int MenuIdRead = 5;
    private const int MenuIdCommitAll = 6;


    private readonly Vector2[] _chevronUp = { new(-4f, 2f), new(0f, -2f), new(4f, 2f) };
    private readonly Vector2[] _chevronDown = { new(-4f, -2f), new(0f, 2f), new(4f, -2f) };
    private readonly Vector2[] _chevronPoints = new Vector2[3];

    private SessionHistoryViewModel? _viewModel;
    private TaskTabViewModel? _contextMenuTarget;
    private bool _settingsSubscribed;

    [Export] private Control _overlayHost = null!;
    [Export] private ScrollContainer _timelineScroll = null!;
    [Export] private TimelineTrackRow _timelineRow = null!;
    [Export] private Button _collapseOverlayButton = null!;
    [Export] private PopupMenu _contextMenu = null!;

    private enum ScrollIntent
    {
        None,
        End,
        Selected
    }

    public override void _Ready()
    {
        ValidateAndWireExportedNodes();
        _shownLook = StripLook.Of(UserSettingsManager.Instance.Current);
        UserSettingsManager.Instance.SettingsChanged += OnSettingsChanged;
        _settingsSubscribed = true;
    }

    public void ApplyTheme()
    {
        ApplyContainerStyle(_viewModel?.IsTimelineCollapsed == true);
        ApplyCollapseButtonStyle();
        _timelineRow?.QueueRedraw();
        _collapseOverlayButton?.QueueRedraw();
        RefreshAllItemVisuals();
    }

    public void Bind(SessionHistoryViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        Unbind();

        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.TaskTabs.CollectionChanged += OnTaskTabsCollectionChanged;
        _viewModel.LeadingCommits.CollectionChanged += OnCommitMarkersCollectionChanged;

        UpdateCollapseState();
        QueueTimelineRebuild();
        QueueScroll(ResolveHistoricalIntent());
    }

    public void Unbind() => Unbind(releaseViews: true);

    private void Unbind(bool releaseViews)
    {
        ResetTimeline(releaseViews);
        _pendingScroll = ScrollIntent.None;

        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.TaskTabs.CollectionChanged -= OnTaskTabsCollectionChanged;
            _viewModel.LeadingCommits.CollectionChanged -= OnCommitMarkersCollectionChanged;
            _viewModel = null;
        }

        _contextMenuTarget = null;
        _commitMenuTarget = null;
    }

    public override void _ExitTree()
    {
        Unbind(releaseViews: false);
        _timelineScroll.GetHScrollBar().ValueChanged -= OnTimelineScrolled;
        _timelineScroll.GetHScrollBar().Changed -= OnTimelineRangeChanged;
        _timelineScroll.Resized -= QueueRealization;
        if (_settingsSubscribed)
        {
            UserSettingsManager.Instance.SettingsChanged -= OnSettingsChanged;
            _settingsSubscribed = false;
        }

        if (_collapseOverlayButton != null)
        {
            _collapseOverlayButton.Pressed -= OnCollapseTogglePressed;
            _collapseOverlayButton.Draw -= OnCollapseButtonDraw;
        }

        if (_contextMenu != null)
        {
            _contextMenu.IdPressed -= OnContextMenuIdPressed;
        }

        TeardownCommitMenu();
        base._ExitTree();
    }

    private void ValidateAndWireExportedNodes()
    {
        ArgumentNullException.ThrowIfNull(_overlayHost);
        ArgumentNullException.ThrowIfNull(_timelineScroll);
        ArgumentNullException.ThrowIfNull(_timelineRow);
        ArgumentNullException.ThrowIfNull(_collapseOverlayButton);
        ArgumentNullException.ThrowIfNull(_contextMenu);

        ApplyContainerStyle(collapsed: false);
        ApplyCollapseButtonStyle();
        ApplyContextMenuStyle(_contextMenu);

        _collapseOverlayButton.Pressed += OnCollapseTogglePressed;
        _collapseOverlayButton.Draw += OnCollapseButtonDraw;
        _contextMenu.IdPressed += OnContextMenuIdPressed;
        _contextMenu.AddItem("⬢ Open Its Plan", MenuIdOpenPlan);
        _contextMenu.AddItem("◆ Commit All Changes…", MenuIdCommitAll);
        _contextMenu.AddSeparator();
        _contextMenu.AddItem("Read", MenuIdRead);
        SetReadItemIcon(true);
        CreateCommitMenu();
        _realizeVisibleItems = Callable.From(RealizeVisibleItems);
        _timelineScroll.GetHScrollBar().ValueChanged += OnTimelineScrolled;
        _timelineScroll.GetHScrollBar().Changed += OnTimelineRangeChanged;
        _timelineScroll.Resized += QueueRealization;
    }

    private void ApplyContainerStyle(bool collapsed)
    {
        var style = new StyleBoxFlat
        {
            BgColor = WpfColors.SurfaceBackground,
            BorderColor = WpfColors.BorderMuted,
            BorderWidthBottom = 1,
            ContentMarginLeft = 8,
            ContentMarginRight = 8,
            ContentMarginTop = collapsed ? 4 : 6,
            ContentMarginBottom = collapsed ? 4 : 6
        };
        AddThemeStyleboxOverride("panel", style);
    }

    private void ApplyCollapseButtonStyle()
    {
        _collapseOverlayButton.Text = string.Empty;
        var pressed = GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonPressed, WpfColors.AccentPrimary, 3, 0, 0, 1);
        _collapseOverlayButton.AddThemeStyleboxOverride("normal", GodotStyleFactory.CreateBox(WpfColors.PanelBackground, WpfColors.BorderMuted, 3, 0, 0, 1));
        _collapseOverlayButton.AddThemeStyleboxOverride("hover", GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonHover, WpfColors.AccentPrimary, 3, 0, 0, 1));
        _collapseOverlayButton.AddThemeStyleboxOverride("pressed", pressed);
        _collapseOverlayButton.AddThemeStyleboxOverride("hover_pressed", pressed);
        _collapseOverlayButton.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
    }

    /// <summary>The lyre line icon on the Read item, tinted like the menu text; Stop Reading keeps its own glyph.</summary>
    private void SetReadItemIcon(bool show)
    {
        int index = _contextMenu.GetItemIndex(MenuIdRead);
        if (!show)
        {
            _contextMenu.SetItemIcon(index, null);
            return;
        }

        _contextMenu.SetItemIcon(index, LineIconTextures.Get(LineIcons.Lyre));
        _contextMenu.SetItemIconMaxWidth(index, 14);
        _contextMenu.SetItemIconModulate(index, GodotStyleFactory.ParseHex("#CBD5E1"));
    }

    private static void ApplyContextMenuStyle(PopupMenu menu)
    {
        var panel = CreateBoxStyle("#0C1017", "#1E2838", 1, 4);
        panel.ContentMarginLeft = 3;
        panel.ContentMarginRight = 3;
        panel.ContentMarginTop = 3;
        panel.ContentMarginBottom = 3;
        panel.ShadowColor = new Color(0f, 0f, 0f, 0.7f);
        panel.ShadowSize = 8;
        panel.ShadowOffset = new Vector2(0f, 2f);

        var hover = CreateBoxStyle("#1A2438", "#2D4160", 1, 3);
        hover.ContentMarginLeft = 6;
        hover.ContentMarginRight = 6;

        var separator = new StyleBoxLine
        {
            Color = GodotStyleFactory.ParseHex("#1E2838"),
            Thickness = 1,
            GrowBegin = -4,
            GrowEnd = -4
        };

        menu.GuiSnapControlsToPixels = true;
        menu.Oversampling = true;
        menu.AddThemeStyleboxOverride("panel", panel);
        menu.AddThemeStyleboxOverride("hover", hover);
        menu.AddThemeStyleboxOverride("separator", separator);
        menu.AddThemeFontOverride("font", GodotFonts.MonoSemiBold);
        menu.SetAppFontSize(12);
        menu.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex("#CBD5E1"));
        menu.AddThemeColorOverride("font_hover_color", Colors.White);
        menu.AddThemeColorOverride("font_disabled_color", GodotStyleFactory.WithAlpha("#CBD5E1", 0.45f));
        menu.AddThemeConstantOverride("v_separation", 8);
        menu.AddThemeConstantOverride("item_start_padding", 8);
        menu.AddThemeConstantOverride("item_end_padding", 12);
        menu.MinSize = new Vector2I(115, 0);
    }

    private static StyleBoxFlat CreateBoxStyle(string bgHex, string borderHex, int borderWidth, int radius)
    {
        return new StyleBoxFlat
        {
            BgColor = GodotStyleFactory.ParseHex(bgHex),
            BorderColor = GodotStyleFactory.ParseHex(borderHex),
            BorderWidthLeft = borderWidth,
            BorderWidthTop = borderWidth,
            BorderWidthRight = borderWidth,
            BorderWidthBottom = borderWidth,
            CornerRadiusTopLeft = radius,
            CornerRadiusTopRight = radius,
            CornerRadiusBottomLeft = radius,
            CornerRadiusBottomRight = radius
        };
    }

    private void OnCollapseButtonDraw()
    {
        bool collapsed = _viewModel?.IsTimelineCollapsed == true;
        var source = collapsed ? _chevronDown : _chevronUp;
        var center = _collapseOverlayButton.Size * 0.5f;
        for (int i = 0; i < source.Length; i++)
        {
            _chevronPoints[i] = center + source[i];
        }

        Color stroke = _collapseOverlayButton.GetDrawMode() switch
        {
            BaseButton.DrawMode.Pressed or BaseButton.DrawMode.HoverPressed => WpfColors.AccentLight,
            BaseButton.DrawMode.Hover => WpfColors.TextBright,
            _ => WpfColors.TextMuted
        };

        _collapseOverlayButton.DrawPolyline(_chevronPoints, stroke, 1.5f, true);
    }

    // What the strip is drawn with. Settings are saved on every workspace tab switch; only a change here rebuilds the
    // strip, so a save of anything else no longer scrolls it back to the selected task.
    private readonly record struct StripLook(
        TaskCircleDecoratorStyle Decorator, bool Corona, CelestialGraphTheme Theme, int FontSizeOffset)
    {
        public static StripLook Of(UserSettings s) =>
            new(s.TaskCircleDecorator, s.EnableTelemetryCorona, s.GraphTheme, s.GlobalFontSizeOffset);
    }

    private StripLook? _shownLook;

    private void OnSettingsChanged(UserSettings settings)
    {
        var look = StripLook.Of(settings);
        if (_shownLook == look) return;
        _shownLook = look;
        Callable.From(OnSettingsChangedDeferred).CallDeferred();
    }

    private void OnSettingsChangedDeferred()
    {
        if (!IsInsideTree() || _viewModel == null) return;
        QueueTimelineRebuild();
        QueueScroll(_viewModel.SelectedTaskTab != null ? ScrollIntent.Selected : ScrollIntent.None);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel == null) return;

        switch (e.PropertyName)
        {
            case nameof(SessionHistoryViewModel.IsTimelineCollapsed):
                UpdateCollapseState();
                QueueTimelineRebuild();
                QueueScroll(_viewModel.SelectedTaskTab != null ? ScrollIntent.Selected : ScrollIntent.None);
                break;

            case nameof(SessionHistoryViewModel.SelectedTaskTab):
            case nameof(SessionHistoryViewModel.IsViewingHistoricalTask):
                RefreshAllItemVisuals();
                QueueScroll(ResolveSelectionIntent());
                break;
        }
    }

    private void OnTaskTabsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        QueueTimelineRebuild();
        QueueScroll(e.Action == NotifyCollectionChangedAction.Add ? ScrollIntent.End : ResolveHistoricalIntent());
    }

    private ScrollIntent ResolveHistoricalIntent()
    {
        if (_viewModel == null) return ScrollIntent.None;
        return _viewModel.IsViewingHistoricalTask && _viewModel.SelectedTaskTab != null
            ? ScrollIntent.Selected
            : ScrollIntent.End;
    }

    private ScrollIntent ResolveSelectionIntent()
    {
        if (_viewModel?.SelectedTaskTab == null) return ScrollIntent.None;

        var tabs = _viewModel.TaskTabs;
        bool isEarlierTask = _viewModel.IsViewingHistoricalTask ||
                             (tabs.Count > 0 && !ReferenceEquals(_viewModel.SelectedTaskTab, tabs[^1]));
        return isEarlierTask ? ScrollIntent.Selected : ScrollIntent.End;
    }

    private void RefreshAllItemVisuals()
    {
        foreach (var item in _realizedItems.Values)
        {
            if (item.Node is TaskTimelineItemNode task) task.RefreshVisuals();
            else item.Node.QueueRedraw();
        }
    }

    internal void RefreshFontSizes() => RefreshAllItemVisuals();

    private void UpdateCollapseState()
    {
        if (!IsInsideTree()) return;
        bool collapsed = _viewModel?.IsTimelineCollapsed == true;

        ApplyContainerStyle(collapsed);

        float targetHeight = collapsed ? CollapsedViewportHeight : ExpandedViewportHeight;
        _overlayHost.CustomMinimumSize = new Vector2(0, targetHeight + ScrollbarReserveHeight);

        _timelineRow.IsCollapsed = collapsed;
        _timelineRow.CustomMinimumSize = new Vector2(_timelineRow.CustomMinimumSize.X, targetHeight);
        _timelineRow.QueueRedraw();

        _collapseOverlayButton.TooltipText = collapsed
            ? "Expand Timeline (Detailed View)"
            : "Collapse Timeline (Compact View)";
        _collapseOverlayButton.QueueRedraw();
    }

    private RealizedTimelineItem CreateTaskItem(TaskTabViewModel tab, bool collapsed)
    {
        var itemNode = new TaskTimelineItemNode(tab, collapsed)
            .WithAutomationId($"TaskStrip.Task.{tab.Id}", tab.Title);

        void OnGuiInput(InputEvent @event)
        {
            if (@event is not InputEventMouseButton { Pressed: true } mb) return;

            if (mb.ButtonIndex == MouseButton.Left)
            {
                itemNode.AcceptEvent();
                if (itemNode.IsOnPlanLink(mb.Position))
                {
                    ExecuteIfAllowed(_viewModel?.OpenPlanOfTabCommand, tab);
                    return;
                }

                OnTaskItemLeftClicked(tab, itemNode);
            }
            else if (mb.ButtonIndex == MouseButton.Right)
            {
                itemNode.AcceptEvent();
                OpenContextMenu(tab);
            }
        }

        void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (GodotObject.IsInstanceValid(itemNode))
            {
                itemNode.RefreshVisuals();
            }
        }

        itemNode.GuiInput += OnGuiInput;
        tab.PropertyChanged += OnTabPropertyChanged;

        return new RealizedTimelineItem(itemNode, () =>
        {
            tab.PropertyChanged -= OnTabPropertyChanged;
            itemNode.GuiInput -= OnGuiInput;
        });
    }

    private void OnTaskItemLeftClicked(TaskTabViewModel tab, TaskTimelineItemNode itemNode)
    {
        if (_viewModel == null) return;
        if (_viewModel.SelectedTaskTab?.Id == tab.Id) return;
        if (!_viewModel.SelectTaskTabCommand.CanExecute(tab)) return;

        _viewModel.SelectTaskTabCommand.Execute(tab);
        GodotVfxHelper.PlayPopIn(itemNode, 0.16);

        var tabs = _viewModel.TaskTabs;
        bool isEarlierTask = tabs.Count > 0 && !ReferenceEquals(tab, tabs[^1]);
        QueueScroll(isEarlierTask ? ScrollIntent.Selected : ScrollIntent.End);
    }

    private void OpenContextMenu(TaskTabViewModel tab)
    {
        if (_viewModel == null) return;

        _contextMenuTarget = tab;
        SetMenuItemEnabled(MenuIdSelect, _viewModel.SelectTaskTabCommand.CanExecute(tab));
        SetMenuItemEnabled(MenuIdDeleteTask, _viewModel.DeleteTaskCommand.CanExecute(tab));
        SetMenuItemEnabled(MenuIdDeleteAll, _viewModel.DeleteAllTasksCommand.CanExecute(null));
        SetMenuItemEnabled(MenuIdOpenPlan, tab.IsPlanMember);
        SetMenuItemEnabled(MenuIdCommitAll, _viewModel.CommitAllChangesCommand.CanExecute(null));

        // Read speaks the task's text; while the narrator speaks, the same item stops it.
        bool speaking = Narrator.Instance.IsSpeaking;
        _contextMenu.SetItemText(_contextMenu.GetItemIndex(MenuIdRead), speaking ? "■ Stop Reading" : "Read");
        SetReadItemIcon(!speaking);
        SetMenuItemEnabled(MenuIdRead, speaking || !string.IsNullOrWhiteSpace(tab.Title));

        _contextMenu.Position = (Vector2I)GetViewport().GetMousePosition();
        _contextMenu.ResetSize();
        _contextMenu.Popup();
    }

    private void SetMenuItemEnabled(int id, bool enabled)
    {
        int index = _contextMenu.GetItemIndex(id);
        if (index < 0)
        {
            throw new InvalidOperationException($"TaskStrip context menu is missing item id {id}.");
        }

        _contextMenu.SetItemDisabled(index, !enabled);
    }

    private void OnCollapseTogglePressed()
    {
        if (_viewModel?.ToggleTimelineCollapseCommand.CanExecute(null) == true)
        {
            _viewModel.ToggleTimelineCollapseCommand.Execute(null);
        }
    }

    private void OnContextMenuIdPressed(long id)
    {
        if (_viewModel == null || _contextMenuTarget == null) return;

        switch (id)
        {
            case MenuIdSelect:
                if (_viewModel.SelectTaskTabCommand.CanExecute(_contextMenuTarget))
                {
                    _viewModel.SelectTaskTabCommand.Execute(_contextMenuTarget);
                }
                break;
            case MenuIdDeleteTask:
                if (_viewModel.DeleteTaskCommand.CanExecute(_contextMenuTarget))
                {
                    _viewModel.DeleteTaskCommand.Execute(_contextMenuTarget);
                }
                break;
            case MenuIdOpenPlan:
                _viewModel.OpenPlanOfTabCommand.Execute(_contextMenuTarget);
                break;
            case MenuIdCommitAll:
                if (_viewModel.CommitAllChangesCommand.CanExecute(null))
                {
                    _viewModel.CommitAllChangesCommand.Execute(null);
                }
                break;
            case MenuIdRead:
                if (Narrator.Instance.IsSpeaking)
                {
                    Narrator.Instance.Stop();
                }
                else if (!string.IsNullOrWhiteSpace(_contextMenuTarget.Title))
                {
                    _ = Narrator.Instance.SpeakAsync(_contextMenuTarget.Title);
                }
                break;
            case MenuIdDeleteAll:
                if (_viewModel.DeleteAllTasksCommand.CanExecute(null))
                {
                    _viewModel.DeleteAllTasksCommand.Execute(null);
                }
                break;
        }

        _contextMenuTarget = null;
    }
}
