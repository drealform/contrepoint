using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Commit dialog overlay (docs/workspace-commits.md): the files to commit, an editable message, Suggest, Commit and
/// Cancel. Binds to <see cref="CommitDialogViewModel"/>; closing it any other way resolves the dialog as cancelled.
/// </summary>
public partial class CommitDialogModalViewNode : Control
{
    private const float MessageHeight = 140.0f;

    private readonly List<Action> _uiTeardowns = new();
    private CommitDialogViewModel? _viewModel;
    private bool _syncingMessage;
    private CelestialThemeDescriptor _palette = CelestialThemePalette.Get(CelestialGraphTheme.CopernicanHeliocentric);

    private ColorRect _backdrop = null!;
    private PanelContainer _modalCard = null!;
    private Label _glyphLabel = null!;
    private Label _headerLabel = null!;
    private PanelContainer _filesPanel = null!;
    private Label _filesLabel = null!;
    private Label _messageCaption = null!;
    private Button _suggestBtn = null!;
    private TextEdit _messageEdit = null!;
    private Label _statusLabel = null!;
    private Button _cancelBtn = null!;
    private Button _commitBtn = null!;

    public override void _Ready()
    {
        this.WithAutomationId("CommitDialog", "Commit changes");
        BuildUiHierarchy();
    }

    public void OpenModal(CommitDialogViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        Unbind();

        _viewModel = viewModel;
        _viewModel.RequestClose += CloseModal;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        Visible = true;
        MoveToFront(); // above a floating Quick Ask panel opened earlier (it moves itself to the front)
        _palette = CelestialThemePalette.Get(UserSettingsManager.Instance.Current.GraphTheme);
        ApplyPalette();

        _headerLabel.Text = viewModel.HeaderText;
        _filesLabel.Text = string.Join("\n", viewModel.Files);
        _suggestBtn.TooltipText = viewModel.SuggestToolTip;
        RefreshFromViewModel();

        GodotVfxHelper.PlayPopIn(_modalCard, 0.18);
        _messageEdit.GrabFocus();
        int lastLine = Math.Max(0, _messageEdit.GetLineCount() - 1);
        _messageEdit.SetCaretLine(lastLine);
        _messageEdit.SetCaretColumn(_messageEdit.GetLine(lastLine).Length);
    }

    public void CloseModal()
    {
        Unbind();
        Visible = false;
    }

    /// <summary>Detaches the dialog; one still open resolves as cancelled (NotifyClosed is a no-op once resolved).</summary>
    public void Unbind()
    {
        if (_viewModel == null) return;

        var viewModel = _viewModel;
        _viewModel = null;
        viewModel.RequestClose -= CloseModal;
        viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        viewModel.NotifyClosed();
    }

    public override void _Input(InputEvent @event)
    {
        if (!Visible || _viewModel == null || @event is not InputEventKey { Pressed: true, Echo: false } keyEvent)
        {
            return;
        }

        if (keyEvent.Keycode == Key.Escape)
        {
            GetViewport().SetInputAsHandled();
            ExecuteIfAllowed(_viewModel.CancelCommand);
        }
        else if (keyEvent.Keycode is Key.Enter or Key.KpEnter && keyEvent.CtrlPressed)
        {
            // Ctrl+Enter commits from the message box (here first: the text box would take it as a new line).
            GetViewport().SetInputAsHandled();
            ExecuteIfAllowed(_viewModel.CommitCommand);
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

    private void BuildUiHierarchy()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;

        _backdrop = new ColorRect
        {
            Color = new Color(0.02f, 0.03f, 0.05f, 0.85f),
            MouseFilter = MouseFilterEnum.Ignore,
            Material = GodotVfxHelper.AreEffectsEnabled ? GodotShaderLibrary.CreateSpotlightBackdropMaterial() : null
        };
        AddChild(_backdrop);
        _backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var centerContainer = new CenterContainer();
        AddChild(centerContainer);
        centerContainer.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _modalCard = new PanelContainer();
        centerContainer.AddChild(_modalCard);
        var cardBody = ModalCardFit.Attach(_modalCard, new Vector2(640, 520));

        var mainVBox = new VBoxContainer();
        mainVBox.AddThemeConstantOverride("separation", 10);
        ModalCardFit.AddContent(cardBody, mainVBox);

        mainVBox.AddChild(BuildHeader());
        mainVBox.AddChild(BuildFiles());
        mainVBox.AddChild(BuildMessageCaption());
        mainVBox.AddChild(BuildMessage());

        _statusLabel = CreateLabel(string.Empty, 11);
        _statusLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        mainVBox.AddChild(_statusLabel);

        mainVBox.AddChild(BuildFooter());
    }

    private Control BuildHeader()
    {
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 8);
        _glyphLabel = CreateLabel("◆", 16);
        header.AddChild(_glyphLabel);
        _headerLabel = CreateLabel(string.Empty, 16);
        _headerLabel.AddThemeFontOverride("font", GodotFonts.Bold);
        _headerLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _headerLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        header.AddChild(_headerLabel);
        return header;
    }

    private Control BuildFiles()
    {
        _filesPanel = new PanelContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        var scroll = new ScrollContainer();
        _filesPanel.AddChild(scroll);

        _filesLabel = CreateLabel(string.Empty, 12).WithAutomationId("CommitDialog.Files");
        _filesLabel.AddThemeFontOverride("font", GodotFonts.Mono);
        _filesLabel.AddThemeConstantOverride("line_spacing", 2);
        scroll.AddChild(_filesLabel);
        return _filesPanel;
    }

    private Control BuildMessageCaption()
    {
        var row = new HBoxContainer();
        _messageCaption = CreateLabel("Commit message", 12);
        _messageCaption.AddThemeFontOverride("font", GodotFonts.SemiBold);
        _messageCaption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _messageCaption.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        row.AddChild(_messageCaption);

        // A disabled Suggest still shows its tooltip, which says why it is unavailable.
        _suggestBtn = CreateWiredButton(SymbolGlyphs.Scribe + " Suggest", OnSuggestPressed).WithAutomationId("CommitDialog.Suggest");
        row.AddChild(_suggestBtn);
        return row;
    }

    private Control BuildMessage()
    {
        _messageEdit = new TextEdit
        {
            CustomMinimumSize = new Vector2(0, MessageHeight),
            WrapMode = TextEdit.LineWrappingMode.Boundary
        }.WithAutomationId("CommitDialog.Message", "Commit message");
        _messageEdit.AddThemeFontOverride("font", GodotFonts.Mono);
        _messageEdit.SetAppFontSize(13);
        _messageEdit.TextChanged += OnMessageTextChanged;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_messageEdit)) _messageEdit.TextChanged -= OnMessageTextChanged; });
        return _messageEdit;
    }

    private Control BuildFooter()
    {
        var footer = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        footer.AddThemeConstantOverride("separation", 8);

        _cancelBtn = CreateWiredButton("Cancel", OnCancelPressed).WithAutomationId("CommitDialog.Cancel");
        _cancelBtn.TooltipText = "Cancel (Esc)";
        footer.AddChild(_cancelBtn);

        _commitBtn = CreateWiredButton("Commit", OnCommitPressed).WithAutomationId("CommitDialog.Commit");
        footer.AddChild(_commitBtn);
        return footer;
    }

    private void ApplyPalette()
    {
        var border = GodotStyleFactory.ParseHex(_palette.CardBorderColorHex);
        var panelBg = GodotStyleFactory.ParseHex(_palette.CardBackgroundHex);
        var textBright = GodotStyleFactory.ParseHex(_palette.PrimaryTextHex);
        var textSecondary = GodotStyleFactory.ParseHex(_palette.SecondaryTextHex);
        var textMuted = GodotStyleFactory.ParseHex(_palette.MutedTextHex);
        var accent = GodotStyleFactory.ParseHex(_palette.PrimaryAccentHex);

        _modalCard.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateCardStyle(
            _palette,
            bgOverride: GodotStyleFactory.ParseHex(_palette.CanvasBackgroundHex),
            cornerRadius: 6,
            padX: 18,
            padY: 18));
        _filesPanel.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(panelBg, border, cornerRadius: 4, padX: 8, padY: 6));

        var editStyle = GodotStyleFactory.CreateBadgeStyle(panelBg, border, cornerRadius: 4, padX: 6, padY: 6);
        _messageEdit.AddThemeStyleboxOverride("normal", editStyle);
        _messageEdit.AddThemeStyleboxOverride("focus", GodotStyleFactory.CreateBadgeStyle(panelBg, accent, cornerRadius: 4, padX: 6, padY: 6));
        _messageEdit.AddThemeStyleboxOverride("read_only", editStyle);
        _messageEdit.AddThemeColorOverride("font_color", textBright);
        _messageEdit.AddThemeColorOverride("caret_color", textBright);

        _glyphLabel.AddThemeColorOverride("font_color", accent);
        _headerLabel.AddThemeColorOverride("font_color", textBright);
        _filesLabel.AddThemeColorOverride("font_color", textSecondary);
        _messageCaption.AddThemeColorOverride("font_color", textBright);
        _statusLabel.AddThemeColorOverride("font_color", textMuted);

        var secondaryBg = GodotStyleFactory.ParseHex(_palette.CardHeaderBackgroundHex);
        GodotStyleFactory.ApplyButtonTheme(_suggestBtn, secondaryBg, border, textSecondary, cornerRadius: 3, padX: 10, padY: 3);
        GodotStyleFactory.ApplyButtonTheme(_cancelBtn, secondaryBg, border, textSecondary, cornerRadius: 3, padX: 14, padY: 4);
        GodotStyleFactory.ApplyButtonTheme(_commitBtn, WpfColors.PrimaryButtonBackground, WpfColors.PrimaryButtonBorder,
            WpfColors.PrimaryButtonForeground, cornerRadius: 3, padX: 14, padY: 4);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Suggest completes after an await: apply the change on the main thread.
        Callable.From(RefreshFromViewModel).CallDeferred();
    }

    private void RefreshFromViewModel()
    {
        if (!GodotObject.IsInstanceValid(this) || _viewModel == null) return;

        if (!string.Equals(_messageEdit.Text, _viewModel.Message, StringComparison.Ordinal))
        {
            _syncingMessage = true;
            try
            {
                _messageEdit.Text = _viewModel.Message;
            }
            finally
            {
                _syncingMessage = false;
            }
        }

        _suggestBtn.Disabled = !_viewModel.CanSuggestNow;
        _commitBtn.Disabled = !_viewModel.CanCommitNow;
        _statusLabel.Text = _viewModel.StatusText;
        _statusLabel.Visible = !string.IsNullOrEmpty(_viewModel.StatusText);
    }

    private void OnMessageTextChanged()
    {
        if (_syncingMessage || _viewModel == null) return;
        _viewModel.Message = _messageEdit.Text;
    }

    private void OnSuggestPressed() => ExecuteIfAllowed(_viewModel?.SuggestCommand);

    private void OnCancelPressed() => ExecuteIfAllowed(_viewModel?.CancelCommand);

    private void OnCommitPressed() => ExecuteIfAllowed(_viewModel?.CommitCommand);

    private static void ExecuteIfAllowed(ICommand? command)
    {
        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
        }
    }

    private Button CreateWiredButton(string text, Action onPressed)
    {
        var btn = new Button { Text = text, FocusMode = FocusModeEnum.None };
        btn.SetAppFontSize(12);
        btn.Pressed += onPressed;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(btn)) btn.Pressed -= onPressed; });
        _uiTeardowns.Add(GodotVfxHelper.AttachButtonJuice(btn));
        return btn;
    }

    private static Label CreateLabel(string text, int fontSize)
    {
        var label = new Label { Text = text };
        label.SetAppFontSize(fontSize);
        return label;
    }
}
