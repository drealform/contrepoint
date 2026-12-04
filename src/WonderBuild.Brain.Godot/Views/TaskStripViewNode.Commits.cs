using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Workspace commits on the timeline (docs/workspace-commits.md): markers before the first task and after each task,
/// and their menu. Mirrors the WPF CommitMarkerTemplate.
/// </summary>
public partial class TaskStripViewNode
{
    private const int CommitMenuIdShowChanges = 1;
    private const int CommitMenuIdCopySha = 2;
    private const int CommitMenuIdRevert = 3;
    private const float CommitMarkerWidth = 26.0f;

    private PopupMenu? _commitMenu;
    private CommitMarkerViewModel? _commitMenuTarget;

    private void CreateCommitMenu()
    {
        _commitMenu = new PopupMenu { Name = "CommitMenu" };
        _commitMenu.SetMeta(GodotAutomation.IdKey, "TaskStrip.CommitMenu");
        ApplyContextMenuStyle(_commitMenu);
        _commitMenu.AddItem("Show Changes", CommitMenuIdShowChanges);
        _commitMenu.AddItem("Copy SHA", CommitMenuIdCopySha);
        _commitMenu.AddSeparator();
        _commitMenu.AddItem("↺ Revert This Commit", CommitMenuIdRevert);
        _commitMenu.IdPressed += OnCommitMenuIdPressed;
        AddChild(_commitMenu);
    }

    private void TeardownCommitMenu()
    {
        if (_commitMenu != null && GodotObject.IsInstanceValid(_commitMenu))
        {
            _commitMenu.IdPressed -= OnCommitMenuIdPressed;
        }
    }

    private void OnCommitMarkersCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        QueueTimelineRebuild();
        QueueScroll(ResolveHistoricalIntent());
    }

    private RealizedTimelineItem CreateCommitMarker(CommitMarkerViewModel marker, bool collapsed, bool bridgesPlanGroup)
    {
        var node = new CommitMarkerNode(marker, collapsed, bridgesPlanGroup)
            .WithAutomationId($"TaskStrip.Commit.{marker.ShortSha}", marker.AutomationName);

        void OnGuiInput(InputEvent @event)
        {
            if (@event is not InputEventMouseButton { Pressed: true } mb) return;

            if (mb.ButtonIndex == MouseButton.Left)
            {
                node.AcceptEvent();
                ExecuteIfAllowed(_viewModel?.ShowCommitChangesCommand, marker);
            }
            else if (mb.ButtonIndex == MouseButton.Right)
            {
                node.AcceptEvent();
                OpenCommitMenu(marker);
            }
        }

        node.GuiInput += OnGuiInput;
        return new RealizedTimelineItem(node, () => node.GuiInput -= OnGuiInput);
    }

    private void OpenCommitMenu(CommitMarkerViewModel marker)
    {
        if (_viewModel == null || _commitMenu == null) return;

        _commitMenuTarget = marker;
        int revertIndex = _commitMenu.GetItemIndex(CommitMenuIdRevert);
        _commitMenu.SetItemDisabled(revertIndex, !marker.CanRevert || !_viewModel.RevertCommitCommand.CanExecute(marker));

        _commitMenu.Position = (Vector2I)GetViewport().GetMousePosition();
        _commitMenu.ResetSize();
        _commitMenu.Popup();
    }

    private void OnCommitMenuIdPressed(long id)
    {
        var target = _commitMenuTarget;
        _commitMenuTarget = null;
        if (_viewModel == null || target == null) return;

        switch (id)
        {
            case CommitMenuIdShowChanges:
                ExecuteIfAllowed(_viewModel.ShowCommitChangesCommand, target);
                break;
            case CommitMenuIdCopySha:
                ExecuteIfAllowed(_viewModel.CopyCommitShaCommand, target);
                break;
            case CommitMenuIdRevert:
                if (target.CanRevert) ExecuteIfAllowed(_viewModel.RevertCommitCommand, target);
                break;
        }
    }

    private static void ExecuteIfAllowed(ICommand? command, object? parameter)
    {
        if (command?.CanExecute(parameter) == true)
        {
            command.Execute(parameter);
        }
    }

    /// <summary>
    /// One workspace commit on the axis: ◆ for a commit, ↺ (warning colour) for a revert, muted once reverted; the
    /// short SHA reads upward above the axis on the expanded timeline. Tooltip is the marker's HoverText.
    /// </summary>
    private sealed partial class CommitMarkerNode : Control
    {
        private const int GlyphFontSize = 13;
        private const int ShaFontSize = 9;
        private const float ShaCenterAboveAxis = 30.0f;

        private readonly CommitMarkerViewModel _marker;
        private readonly bool _isCollapsed;
        private readonly bool _bridgesPlanGroup;
        private readonly int _glyphFontSize;
        private readonly int _shaFontSize;
        private readonly Vector2 _glyphSize;
        private readonly float _glyphAscent;
        private readonly float _glyphDescent;
        private readonly float _shaWidth;
        private readonly float _shaAscent;
        private readonly float _shaDescent;
        private bool _isHovered;

        public CommitMarkerNode(CommitMarkerViewModel marker, bool isCollapsed, bool bridgesPlanGroup)
        {
            _marker = marker ?? throw new ArgumentNullException(nameof(marker));
            _isCollapsed = isCollapsed;
            _bridgesPlanGroup = bridgesPlanGroup;

            float height = isCollapsed ? CollapsedViewportHeight : ExpandedViewportHeight;
            CustomMinimumSize = new Vector2(CommitMarkerWidth, height);
            MouseDefaultCursorShape = CursorShape.PointingHand;
            TooltipText = marker.HoverText;

            _glyphFontSize = GodotFontSizes.Size(GlyphFontSize);
            _glyphSize = TaskStripFonts.Ui.GetStringSize(marker.Glyph, HorizontalAlignment.Left, -1, _glyphFontSize);
            _glyphAscent = TaskStripFonts.Ui.GetAscent(_glyphFontSize);
            _glyphDescent = TaskStripFonts.Ui.GetDescent(_glyphFontSize);

            _shaFontSize = GodotFontSizes.Size(ShaFontSize);
            _shaWidth = GodotFonts.Mono.GetStringSize(marker.ShortSha, HorizontalAlignment.Left, -1, _shaFontSize).X;
            _shaAscent = GodotFonts.Mono.GetAscent(_shaFontSize);
            _shaDescent = GodotFonts.Mono.GetDescent(_shaFontSize);

            MouseEntered += OnMouseEntered;
            MouseExited += OnMouseExited;
        }

        public override void _ExitTree()
        {
            MouseEntered -= OnMouseEntered;
            MouseExited -= OnMouseExited;
            base._ExitTree();
        }

        private void OnMouseEntered()
        {
            _isHovered = true;
            QueueRedraw();
        }

        private void OnMouseExited()
        {
            _isHovered = false;
            QueueRedraw();
        }

        private Color GlyphColor =>
            _isHovered ? WpfColors.TextBright
            : _marker.IsReverted ? WpfColors.TextMuted
            : _marker.IsRevert ? WpfColors.AccentWarning
            : WpfColors.AccentPrimary;

        public override void _Draw()
        {
            float axisY = _isCollapsed ? CollapsedAxisY : ExpandedAxisY;
            float cx = Size.X * 0.5f;
            float glyphHeight = _glyphAscent + _glyphDescent;

            if (_bridgesPlanGroup)
            {
                DrawRect(new Rect2(0f, Size.Y - 3f, Size.X + PlanGroupGap, 3f), new Color(WpfColors.PlanAccent, 0.85f));
            }

            DrawRect(new Rect2(cx - _glyphSize.X * 0.5f - 1f, axisY - glyphHeight * 0.5f, _glyphSize.X + 2f, glyphHeight), WpfColors.SurfaceBackground);
            DrawString(TaskStripFonts.Ui, new Vector2(cx - _glyphSize.X * 0.5f, axisY + (_glyphAscent - _glyphDescent) * 0.5f),
                _marker.Glyph, HorizontalAlignment.Left, -1, _glyphFontSize, GlyphColor);

            if (!_isCollapsed)
            {
                DrawShortSha(cx, axisY - ShaCenterAboveAxis);
            }
        }

        private void DrawShortSha(float cx, float centerY)
        {
            float halfWidth = _shaWidth * 0.5f;
            DrawSetTransform(new Vector2(cx, centerY), -(float)(Math.PI * 0.5), Vector2.One);
            DrawString(GodotFonts.Mono, new Vector2(-halfWidth, (_shaAscent - _shaDescent) * 0.5f),
                _marker.ShortSha, HorizontalAlignment.Left, -1, _shaFontSize, WpfColors.TextMuted);
            if (_marker.IsReverted)
            {
                DrawLine(new Vector2(-halfWidth, 0f), new Vector2(halfWidth, 0f), WpfColors.TextMuted, 1.0f);
            }
            DrawSetTransform(Vector2.Zero, 0f, Vector2.One);
        }
    }
}
