using System;
using System.Collections.Generic;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Context &amp; Phase 0 Hydration Files Modal Overlay for Godot 4.7.
/// Binds to <see cref="HydrationFilesViewModel"/> with per-file Copy and Copy All clipboard actions.
/// </summary>
public partial class HydrationFilesModalViewNode : Control
{
    private const string PathLabelNodePath = "HBox/PathLabel";
    private const string CopyButtonNodePath = "HBox/CopyButton";
    private const string RowIconNodePath = "HBox/Icon";
    private const string TitleIconNodePath = "Center/ModalCard/VBox/HeaderRow/TitleBox/TitleRow/IconLabel";
    private const string EmptyIconNodePath = "Center/ModalCard/VBox/ContentPanel/EmptyState/EmptyVBox/EmptyIcon";

    private readonly List<Action> _uiTeardowns = new();
    private readonly List<Action> _itemTeardowns = new();
    private HydrationFilesViewModel? _viewModel;
    private Action? _requestCloseHandler;

    [Export] private PackedScene _rowItemScene = null!;
    [Export] private ColorRect _backdrop = null!;
    [Export] private PanelContainer _modalCard = null!;
    [Export] private Label _headerTitleLabel = null!;
    [Export] private Label _headerSubtitleLabel = null!;
    [Export] private PanelContainer _fileCountBadge = null!;
    [Export] private Label _fileCountLabel = null!;
    [Export] private PanelContainer _contentPanel = null!;
    [Export] private ScrollContainer _filesScroll = null!;
    [Export] private VBoxContainer _filesStack = null!;
    [Export] private Control _emptyStateRoot = null!;
    [Export] private Label _emptyMessageLabel = null!;
    [Export] private Button _copyAllBtn = null!;
    [Export] private Button _closeBtn = null!;

    public override void _Ready()
    {
        ValidateAndWireExportedNodes();
    }

    public void OpenModal(HydrationFilesViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        Unbind();

        _viewModel = viewModel;
        _requestCloseHandler = CloseModal;
        _viewModel.RequestClose += _requestCloseHandler;

        Visible = true;
        MoveToFront(); // above a floating Quick Ask panel opened earlier (it moves itself to the front)
        ApplyPalette(CelestialThemePalette.Get(UserSettingsManager.Instance.Current.GraphTheme));
        PopulateList();
        GodotVfxHelper.PlayPopIn(_modalCard, 0.20);
        _closeBtn.GrabFocus();
    }

    public void CloseModal()
    {
        Unbind();
        Visible = false;
    }

    public void Unbind()
    {
        ClearItems();

        if (_viewModel != null)
        {
            if (_requestCloseHandler != null)
            {
                _viewModel.RequestClose -= _requestCloseHandler;
                _requestCloseHandler = null;
            }
            _viewModel = null;
        }
    }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (!Visible || _viewModel == null || @event is not InputEventKey { Pressed: true, Echo: false } keyEvent)
        {
            return;
        }

        if (keyEvent.Keycode is Key.Escape or Key.Enter or Key.KpEnter)
        {
            OnClosePressed();
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _ExitTree()
    {
        Unbind();
        for (int i = 0; i < _uiTeardowns.Count; i++)
        {
            _uiTeardowns[i].Invoke();
        }
        _uiTeardowns.Clear();

        base._ExitTree();
    }

    private void ValidateAndWireExportedNodes()
    {
        ArgumentNullException.ThrowIfNull(_rowItemScene);
        ArgumentNullException.ThrowIfNull(_backdrop);
        ArgumentNullException.ThrowIfNull(_modalCard);
        ArgumentNullException.ThrowIfNull(_headerTitleLabel);
        ArgumentNullException.ThrowIfNull(_headerSubtitleLabel);
        ArgumentNullException.ThrowIfNull(_fileCountBadge);
        ArgumentNullException.ThrowIfNull(_fileCountLabel);
        ArgumentNullException.ThrowIfNull(_contentPanel);
        ArgumentNullException.ThrowIfNull(_filesScroll);
        ArgumentNullException.ThrowIfNull(_filesStack);
        ArgumentNullException.ThrowIfNull(_emptyStateRoot);
        ArgumentNullException.ThrowIfNull(_emptyMessageLabel);
        ArgumentNullException.ThrowIfNull(_copyAllBtn);
        ArgumentNullException.ThrowIfNull(_closeBtn);

        GodotVfxHelper.ApplySpotlightBackdrop(_backdrop);
        if (GetNodeOrNull<TextureRect>(EmptyIconNodePath) is { } emptyIcon) emptyIcon.Texture = LineIconTextures.Get(LineIcons.ScrollCase);

        _copyAllBtn.Pressed += OnCopyAllPressed;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_copyAllBtn)) _copyAllBtn.Pressed -= OnCopyAllPressed; });
        _uiTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_copyAllBtn));

        _closeBtn.Pressed += OnClosePressed;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_closeBtn)) _closeBtn.Pressed -= OnClosePressed; });
        _uiTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_closeBtn));
    }

    private void ApplyPalette(CelestialThemeDescriptor palette)
    {
        var cardBg = GodotStyleFactory.ParseHex(palette.CardBackgroundHex);
        var headerBg = GodotStyleFactory.ParseHex(palette.CardHeaderBackgroundHex);
        var border = GodotStyleFactory.ParseHex(palette.CardBorderColorHex);
        var textPrimary = GodotStyleFactory.ParseHex(palette.PrimaryTextHex);
        var textMuted = GodotStyleFactory.ParseHex(palette.MutedTextHex);

        _modalCard.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateCardStyle(
            palette,
            borderOverride: GodotStyleFactory.ParseHex(palette.SecondaryAccentHex),
            bgOverride: GodotStyleFactory.ParseHex(palette.CanvasBackgroundHex),
            cornerRadius: 8,
            padX: 18,
            padY: 16));
        _contentPanel.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(cardBg, border, cornerRadius: 6, padX: 6, padY: 6));
        _fileCountBadge.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(cardBg, border, cornerRadius: 12, padX: 10, padY: 4));

        _headerTitleLabel.AddThemeColorOverride("font_color", textPrimary);
        _headerSubtitleLabel.AddThemeColorOverride("font_color", textMuted);
        _fileCountLabel.AddThemeColorOverride("font_color", textPrimary);
        _emptyMessageLabel.AddThemeColorOverride("font_color", textMuted);
        GetNodeOrNull<Label>(TitleIconNodePath)?.AddThemeColorOverride("font_color", textPrimary);
        if (GetNodeOrNull<TextureRect>(EmptyIconNodePath) is { } emptyIcon) emptyIcon.SelfModulate = textMuted;
        _headerSubtitleLabel.EnableTextContextMenu();
        _emptyMessageLabel.EnableTextContextMenu();

        GodotStyleFactory.ApplyButtonTheme(_copyAllBtn, headerBg, border, textPrimary, cornerRadius: 3, padX: 12, padY: 4);
        LineIconTextures.SetButtonIcon(_copyAllBtn, LineIcons.Folios);
        // The app's primary button: its text colour is chosen for the accent fill, so it reads on light themes too
        // (a darkened accent with the theme's text colour was dark on dark on Tabula Rasa).
        GodotStyleFactory.ApplyWpfButton(_closeBtn, WpfButtonKind.Primary, padX: 16, padY: 4, cornerRadius: 3, fontSize: 12);
    }

    private void PopulateList()
    {
        if (_viewModel == null || !IsInsideTree()) return;

        ClearItems();

        bool hasFiles = _viewModel.HasFiles;
        _headerTitleLabel.Text = _viewModel.HeaderTitle;
        _headerSubtitleLabel.Text = _viewModel.HeaderSubtitle;
        _fileCountLabel.Text = $"{_viewModel.FileCount} files";
        _fileCountBadge.Visible = hasFiles; // with no files the empty-state message says so; no "0 files" badge
        _emptyMessageLabel.Text = _viewModel.EmptyStateMessage;
        _emptyStateRoot.Visible = !hasFiles;
        _filesScroll.Visible = hasFiles;
        _copyAllBtn.Disabled = !hasFiles;

        var palette = CelestialThemePalette.Get(UserSettingsManager.Instance.Current.GraphTheme);
        for (int i = 0; i < _viewModel.Files.Count; i++)
        {
            _filesStack.AddChild(CreateFileRow(_viewModel.Files[i], palette));
        }
    }

    private Control CreateFileRow(string filePath, CelestialThemeDescriptor palette)
    {
        var row = _rowItemScene.Instantiate<PanelContainer>();
        var pathLabel = row.GetNode<Label>(PathLabelNodePath);
        var copyBtn = row.GetNode<Button>(CopyButtonNodePath);
        var icon = row.GetNode<TextureRect>(RowIconNodePath);

        var headerBg = GodotStyleFactory.ParseHex(palette.CardHeaderBackgroundHex);
        var border = GodotStyleFactory.ParseHex(palette.CardBorderColorHex);
        var textPrimary = GodotStyleFactory.ParseHex(palette.PrimaryTextHex);
        row.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(headerBg, border, cornerRadius: 4, padX: 8, padY: 6));

        icon.Texture = LineIconTextures.Get(LineIcons.Folio);
        icon.SelfModulate = textPrimary;
        pathLabel.Text = filePath;
        pathLabel.TooltipText = filePath;
        pathLabel.AddThemeColorOverride("font_color", textPrimary);
        pathLabel.AddThemeFontOverride("font", GodotFonts.Mono);
        pathLabel.EnableTextContextMenu();

        GodotStyleFactory.ApplyButtonTheme(copyBtn, headerBg.Lightened(0.05f), border, textPrimary, cornerRadius: 3, padX: 6, padY: 1);

        void OnCopyPressed()
        {
            if (_viewModel?.CopyFileCommand.CanExecute(filePath) == true)
            {
                _viewModel.CopyFileCommand.Execute(filePath);
            }
        }

        copyBtn.Pressed += OnCopyPressed;
        var juiceTeardown = GodotVfxHelper.AttachButtonJuice(copyBtn);
        _itemTeardowns.Add(() =>
        {
            juiceTeardown.Invoke();
            if (GodotObject.IsInstanceValid(copyBtn))
            {
                copyBtn.Pressed -= OnCopyPressed;
            }
        });

        return row;
    }

    private void OnCopyAllPressed()
    {
        if (_viewModel?.CopyAllCommand.CanExecute(null) == true)
        {
            _viewModel.CopyAllCommand.Execute(null);
        }
    }

    private void OnClosePressed()
    {
        if (_viewModel?.CloseCommand.CanExecute(null) == true)
        {
            _viewModel.CloseCommand.Execute(null);
        }
        else
        {
            CloseModal();
        }
    }

    private void ClearItems()
    {
        for (int i = 0; i < _itemTeardowns.Count; i++)
        {
            _itemTeardowns[i].Invoke();
        }
        _itemTeardowns.Clear();

        if (_filesStack == null) return;
        foreach (Node child in _filesStack.GetChildren())
        {
            child.QueueFree();
        }
    }
}
