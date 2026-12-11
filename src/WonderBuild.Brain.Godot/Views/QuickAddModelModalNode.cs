using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Quick add overlay: a model's name and its API key (<see cref="QuickAddModelViewModel"/>). Shown over the workspace at
/// first start and over Settings from its "Quick add…" button. Closing it any other way than Add answers "no choice".
/// </summary>
public partial class QuickAddModelModalNode : Control
{
    private const float CardWidth = 480f;

    private readonly List<Action> _uiTeardowns = new();
    private QuickAddModelViewModel? _viewModel;
    private TaskCompletionSource<QuickAddChoice?>? _answer;
    private bool _syncing;

    private PanelContainer _modalCard = null!;
    private Label _glyphLabel = null!;
    private Label _headerLabel = null!;
    private Label _introLabel = null!;
    private Label _modelCaption = null!;
    private OptionButton _modelDropdown = null!;
    private Label _keyCaption = null!;
    private LineEdit _keyInput = null!;
    private Label _detailsLabel = null!;
    private Button _cancelBtn = null!;
    private Button _addBtn = null!;

    public override void _Ready()
    {
        this.WithAutomationId("QuickAddModel", QuickAddModelViewModel.Title);
        BuildUiHierarchy();
    }

    /// <summary>Shows the dialog; one already shown is answered "no choice" first. Completes when it closes.</summary>
    public Task<QuickAddChoice?> ShowAsync(bool isFirstStart)
    {
        Finish(null);

        var viewModel = new QuickAddModelViewModel(isFirstStart);
        var answer = new TaskCompletionSource<QuickAddChoice?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _viewModel = viewModel;
        _answer = answer;
        viewModel.RequestClose += OnRequestClose;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;

        _syncing = true;
        try
        {
            _modelDropdown.Clear();
            foreach (var model in viewModel.Models) _modelDropdown.AddItem(model.Name);
            _modelDropdown.Selected = 0;
            _keyInput.Text = string.Empty;
        }
        finally
        {
            _syncing = false;
        }

        _introLabel.Text = viewModel.Intro;
        _cancelBtn.Text = viewModel.CancelText;
        ApplyPalette();
        RefreshFromViewModel();

        Visible = true;
        MoveToFront(); // above Settings, which opened it
        GodotVfxHelper.PlayPopIn(_modalCard, 0.16);
        _keyInput.GrabFocus();
        return answer.Task;
    }

    /// <summary>Closes a shown dialog with no choice (the host is going away).</summary>
    public void Unbind() => Finish(null);

    private void OnRequestClose(bool added) => Finish(added ? _viewModel?.Choice : null);

    private void Finish(QuickAddChoice? choice)
    {
        if (_viewModel is not { } viewModel) return;

        _viewModel = null;
        viewModel.RequestClose -= OnRequestClose;
        viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        var answer = _answer;
        _answer = null;
        Visible = false;
        // The key does not stay in a hidden box.
        if (GodotObject.IsInstanceValid(_keyInput)) _keyInput.Text = string.Empty;
        answer?.TrySetResult(choice);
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
    }

    public override void _ExitTree()
    {
        Finish(null);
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

        var backdrop = new ColorRect
        {
            Color = new Color(0.02f, 0.03f, 0.05f, 0.85f),
            MouseFilter = MouseFilterEnum.Ignore,
            Material = GodotVfxHelper.AreEffectsEnabled ? GodotShaderLibrary.CreateSpotlightBackdropMaterial() : null
        };
        AddChild(backdrop);
        backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var centerContainer = new CenterContainer();
        AddChild(centerContainer);
        centerContainer.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _modalCard = new PanelContainer { CustomMinimumSize = new Vector2(CardWidth, 0) };
        centerContainer.AddChild(_modalCard);

        var mainVBox = new VBoxContainer();
        mainVBox.AddThemeConstantOverride("separation", 8);
        _modalCard.AddChild(mainVBox);

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 8);
        _glyphLabel = CreateLabel("◆", 16);
        header.AddChild(_glyphLabel);
        _headerLabel = CreateLabel(QuickAddModelViewModel.Title, 16);
        _headerLabel.AddThemeFontOverride("font", GodotFonts.Bold);
        header.AddChild(_headerLabel);
        mainVBox.AddChild(header);

        _introLabel = CreateLabel(string.Empty, 12);
        _introLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _introLabel.CustomMinimumSize = new Vector2(CardWidth - 36f, 0);
        mainVBox.AddChild(_introLabel);

        _modelCaption = CreateLabel("Model", 13);
        mainVBox.AddChild(_modelCaption);

        _modelDropdown = new OptionButton { CustomMinimumSize = new Vector2(0, 30) }.WithAutomationId("QuickAddModel.Model", "Model");
        _modelDropdown.SetAppFontSize(13);
        _modelDropdown.ItemSelected += OnModelSelected;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_modelDropdown)) _modelDropdown.ItemSelected -= OnModelSelected; });
        mainVBox.AddChild(_modelDropdown);

        _keyCaption = CreateLabel("API Key", 13);
        mainVBox.AddChild(_keyCaption);

        _keyInput = new LineEdit { Secret = true, CustomMinimumSize = new Vector2(0, 30) }.WithAutomationId("QuickAddModel.ApiKey", "API key");
        _keyInput.SetAppFontSize(13);
        _keyInput.TextChanged += OnKeyChanged;
        _keyInput.TextSubmitted += OnKeySubmitted;
        _uiTeardowns.Add(() =>
        {
            if (!GodotObject.IsInstanceValid(_keyInput)) return;
            _keyInput.TextChanged -= OnKeyChanged;
            _keyInput.TextSubmitted -= OnKeySubmitted;
        });
        mainVBox.AddChild(_keyInput);

        _detailsLabel = CreateLabel(string.Empty, 11).WithAutomationId("QuickAddModel.Details");
        _detailsLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _detailsLabel.CustomMinimumSize = new Vector2(CardWidth - 36f, 0);
        mainVBox.AddChild(_detailsLabel);

        var footer = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        footer.AddThemeConstantOverride("separation", 8);
        _cancelBtn = CreateWiredButton("Cancel", OnCancelPressed).WithAutomationId("QuickAddModel.Cancel");
        _cancelBtn.TooltipText = "Cancel (Esc)";
        footer.AddChild(_cancelBtn);
        _addBtn = CreateWiredButton("Add", OnAddPressed).WithAutomationId("QuickAddModel.Add");
        footer.AddChild(_addBtn);
        mainVBox.AddChild(footer);
    }

    private void ApplyPalette()
    {
        var palette = CelestialThemePalette.Get(UserSettingsManager.Instance.Current.GraphTheme);
        var border = GodotStyleFactory.ParseHex(palette.CardBorderColorHex);
        var panelBg = GodotStyleFactory.ParseHex(palette.CardBackgroundHex);
        var textBright = GodotStyleFactory.ParseHex(palette.PrimaryTextHex);
        var textSecondary = GodotStyleFactory.ParseHex(palette.SecondaryTextHex);
        var textMuted = GodotStyleFactory.ParseHex(palette.MutedTextHex);
        var accent = GodotStyleFactory.ParseHex(palette.PrimaryAccentHex);

        _modalCard.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateCardStyle(
            palette,
            bgOverride: GodotStyleFactory.ParseHex(palette.CanvasBackgroundHex),
            cornerRadius: 6,
            padX: 18,
            padY: 18));

        var editStyle = GodotStyleFactory.CreateBadgeStyle(panelBg, border, cornerRadius: 4, padX: 6, padY: 4);
        _keyInput.AddThemeStyleboxOverride("normal", editStyle);
        _keyInput.AddThemeStyleboxOverride("read_only", editStyle);
        _keyInput.AddThemeStyleboxOverride("focus", GodotStyleFactory.CreateBadgeStyle(panelBg, accent, cornerRadius: 4, padX: 6, padY: 4));
        _keyInput.AddThemeColorOverride("font_color", textBright);
        _keyInput.AddThemeColorOverride("caret_color", textBright);
        _keyInput.AddThemeColorOverride("font_uneditable_color", textMuted);

        _glyphLabel.AddThemeColorOverride("font_color", accent);
        _headerLabel.AddThemeColorOverride("font_color", textBright);
        _introLabel.AddThemeColorOverride("font_color", textSecondary);
        _modelCaption.AddThemeColorOverride("font_color", textSecondary);
        _keyCaption.AddThemeColorOverride("font_color", textSecondary);
        _detailsLabel.AddThemeColorOverride("font_color", textMuted);

        var secondaryBg = GodotStyleFactory.ParseHex(palette.CardHeaderBackgroundHex);
        GodotStyleFactory.ApplyButtonTheme(_modelDropdown, panelBg, border, textBright, cornerRadius: 4, padX: 8, padY: 4);
        GodotStyleFactory.ApplyButtonTheme(_cancelBtn, secondaryBg, border, textSecondary, cornerRadius: 3, padX: 14, padY: 4);
        GodotStyleFactory.ApplyButtonTheme(_addBtn, WpfColors.PrimaryButtonBackground, WpfColors.PrimaryButtonBorder,
            WpfColors.PrimaryButtonForeground, cornerRadius: 3, padX: 14, padY: 4);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e) => RefreshFromViewModel();

    private void RefreshFromViewModel()
    {
        if (!GodotObject.IsInstanceValid(this) || _viewModel == null) return;

        _keyInput.Editable = _viewModel.NeedsApiKey;
        _keyInput.PlaceholderText = _viewModel.NeedsApiKey ? string.Empty : "Not needed";
        _detailsLabel.Text = _viewModel.Details;
        _addBtn.Disabled = !_viewModel.CanAdd;
    }

    private void OnModelSelected(long index)
    {
        if (_syncing || _viewModel == null) return;
        if (index >= 0 && index < _viewModel.Models.Count) _viewModel.SelectedModel = _viewModel.Models[(int)index];
    }

    private void OnKeyChanged(string text)
    {
        if (_syncing || _viewModel == null) return;
        _viewModel.ApiKey = text;
    }

    private void OnKeySubmitted(string text) => ExecuteIfAllowed(_viewModel?.AddCommand);

    private void OnCancelPressed() => ExecuteIfAllowed(_viewModel?.CancelCommand);

    private void OnAddPressed() => ExecuteIfAllowed(_viewModel?.AddCommand);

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
