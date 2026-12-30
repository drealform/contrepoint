using System.ComponentModel;
using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Dynamic section property cards (prompts, bool, enum, string, number).</summary>
public partial class SettingsModalViewNode : Control
{
    private static Button CreateDynamicBtn(
        string text,
        string bgHex,
        string borderHex,
        string textHex,
        List<Action> teardowns)
    {
        var btn = new Button
        {
            Text = text,
            CustomMinimumSize = new Vector2(0, 28)
        };
        btn.SetAppFontSize(12);
        GodotStyleFactory.ApplyButtonTheme(
            btn,
            GodotStyleFactory.ParseHex(bgHex),
            GodotStyleFactory.ParseHex(borderHex),
            GodotStyleFactory.ParseHex(textHex),
            cornerRadius: 4,
            padX: 10,
            padY: 4);
        teardowns.Add(GodotVfxHelper.AttachButtonJuice(btn));
        return btn;
    }

    private void ClearDynamicSectionSubscriptions()
    {
        for (int i = 0; i < _dynamicSectionTeardowns.Count; i++)
        {
            _dynamicSectionTeardowns[i].Invoke();
        }
        _dynamicSectionTeardowns.Clear();
    }

    private void RenderDynamicSectionProperties(VBoxContainer container, string? sectionTitle, IReadOnlyList<SettingPropertyItemViewModel> properties)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(properties);

        foreach (Node child in container.GetChildren())
        {
            child.QueueFree();
        }

        container.AddThemeConstantOverride("separation", 14);
        if (!string.IsNullOrWhiteSpace(sectionTitle))
        {
            container.AddChild(CreateCardTitle(sectionTitle, _palette.PrimaryTextHex, 16));
        }

        for (int p = 0; p < properties.Count; p++)
        {
            if (properties[p].Heading is { } heading) container.AddChild(CreateCardTitle(heading, _palette.PrimaryTextHex, 14));
            var card = CreatePropertyCard(properties[p]);
            container.AddChild(card);
            FollowVisibility(card, properties[p]);
        }
    }

    /// <summary>The Prompts group: folder path and open/reload/reset buttons that act at once (not tied to Save/Cancel).</summary>
    private PanelContainer CreatePromptsCard(PromptsSettingsSectionViewModel prompts)
    {
        var card = CreateCardShell(out var body);
        body.AddChild(CreateCardTitle(prompts.SectionTitle, _palette.PrimaryAccentHex));
        AddCardDescription(body, prompts.Description, 0, 6);

        var folder = new LineEdit { Text = prompts.PromptsFolder, Editable = false, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        folder.AddThemeFontOverride("font", GodotFonts.Mono);
        folder.SetAppFontSize(11);
        body.AddChild(folder);

        var notice = CreatePromptsVersionNotice(prompts, out var noticeText);
        body.AddChild(notice);

        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 8);
        bool light = WpfColors.IsLightTheme;
        var openBtn = CreateDynamicBtn("Open prompts folder", light ? "#F0FDFA" : "#141A24", light ? "#0F766E" : "#4EC9B0", light ? "#0F766E" : "#E6EDF3", _dynamicSectionTeardowns);
        var reloadBtn = CreateDynamicBtn("Reload prompts", light ? "#E0F2FE" : "#1B2434", light ? "#0284C7" : "#38BDF8", light ? "#0369A1" : "#E6EDF3", _dynamicSectionTeardowns);
        var resetBtn = CreateDynamicBtn("Reset prompts", light ? "#F1F5F9" : "#252932", light ? "#94A3B8" : "#6E7681", light ? "#334155" : "#CBD5E1", _dynamicSectionTeardowns);
        buttons.AddChild(openBtn);
        buttons.AddChild(reloadBtn);
        buttons.AddChild(resetBtn);
        body.AddChild(buttons);

        var status = new Label
        {
            Text = prompts.StatusText,
            Visible = prompts.StatusText.Length > 0,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        status.SetAppFontSize(11);
        status.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(_palette.SecondaryTextHex));
        status.EnableTextContextMenu();
        body.AddChild(status);

        void OnOpen() => prompts.OpenPromptsFolderCommand.Execute(null);
        void OnReload() => prompts.ReloadPromptsCommand.Execute(null);
        void OnReset() => prompts.ResetPromptsCommand.Execute(null);
        void OnPropChanged(object? s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PromptsSettingsSectionViewModel.VersionNotice))
            {
                if (!GodotObject.IsInstanceValid(notice) || !GodotObject.IsInstanceValid(noticeText)) return;
                noticeText.Text = prompts.VersionNotice;
                notice.Visible = prompts.HasVersionNotice;
                return;
            }

            if (e.PropertyName != nameof(PromptsSettingsSectionViewModel.StatusText) || !GodotObject.IsInstanceValid(status)) return;
            status.Text = prompts.StatusText;
            status.Visible = prompts.StatusText.Length > 0;
        }

        openBtn.Pressed += OnOpen;
        reloadBtn.Pressed += OnReload;
        resetBtn.Pressed += OnReset;
        prompts.PropertyChanged += OnPropChanged;
        _dynamicSectionTeardowns.Add(() =>
        {
            if (GodotObject.IsInstanceValid(openBtn)) openBtn.Pressed -= OnOpen;
            if (GodotObject.IsInstanceValid(reloadBtn)) reloadBtn.Pressed -= OnReload;
            if (GodotObject.IsInstanceValid(resetBtn)) resetBtn.Pressed -= OnReset;
        });
        _dynamicSectionTeardowns.Add(() => prompts.PropertyChanged -= OnPropChanged);
        return card;
    }

    /// <summary>The History backups group: what there is, and buttons that act at once (not tied to Save/Cancel).</summary>
    private PanelContainer CreateHistoryCard(HistorySettingsSectionViewModel history)
    {
        var card = CreateCardShell(out var body);
        body.AddChild(CreateCardTitle(history.SectionTitle, _palette.PrimaryAccentHex));
        AddCardDescription(body, history.Description, 0, 6);

        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 8);
        bool light = WpfColors.IsLightTheme;
        var openBtn = CreateDynamicBtn("Open backups folder", light ? "#F0FDFA" : "#141A24", light ? "#0F766E" : "#4EC9B0", light ? "#0F766E" : "#E6EDF3", _dynamicSectionTeardowns);
        var deleteBtn = CreateDynamicBtn("Delete old backups", light ? "#F1F5F9" : "#252932", light ? "#94A3B8" : "#6E7681", light ? "#334155" : "#CBD5E1", _dynamicSectionTeardowns);
        buttons.AddChild(openBtn);
        buttons.AddChild(deleteBtn);
        body.AddChild(buttons);

        var status = new Label
        {
            Text = history.StatusText,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        status.SetAppFontSize(11);
        status.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(_palette.SecondaryTextHex));
        status.EnableTextContextMenu();
        body.AddChild(status);

        void OnOpen() => history.OpenBackupsFolderCommand.Execute(null);
        void OnDelete() => history.DeleteOldBackupsCommand.Execute(null);
        void OnPropChanged(object? s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(HistorySettingsSectionViewModel.StatusText) && GodotObject.IsInstanceValid(status)) status.Text = history.StatusText;
        }

        openBtn.Pressed += OnOpen;
        deleteBtn.Pressed += OnDelete;
        history.PropertyChanged += OnPropChanged;
        _dynamicSectionTeardowns.Add(() =>
        {
            if (GodotObject.IsInstanceValid(openBtn)) openBtn.Pressed -= OnOpen;
            if (GodotObject.IsInstanceValid(deleteBtn)) deleteBtn.Pressed -= OnDelete;
            history.PropertyChanged -= OnPropChanged;
        });
        return card;
    }

    /// <summary>The notice that shipped prompts changed, with Update unedited prompts and Keep my versions; hidden when nothing changed.</summary>
    private PanelContainer CreatePromptsVersionNotice(PromptsSettingsSectionViewModel prompts, out Label text)
    {
        bool light = WpfColors.IsLightTheme;
        string backgroundHex = light ? "#FEF3C7" : "#5C3B00";
        string borderHex = light ? "#D97706" : "#FFB800";
        string textHex = light ? "#92400E" : "#FFE082";

        var notice = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Visible = prompts.HasVersionNotice };
        notice.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(
            GodotStyleFactory.ParseHex(backgroundHex), GodotStyleFactory.ParseHex(borderHex), cornerRadius: 4, padX: 10, padY: 8));

        var body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", 8);
        notice.AddChild(body);

        text = new Label
        {
            Text = prompts.VersionNotice,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        text.SetAppFontSize(11);
        text.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(textHex));
        text.EnableTextContextMenu();
        body.AddChild(text);

        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 8);
        var updateBtn = CreateDynamicBtn("Update unedited prompts", light ? "#E0F2FE" : "#1B2434", light ? "#0284C7" : "#38BDF8", light ? "#0369A1" : "#E6EDF3", _dynamicSectionTeardowns);
        var keepBtn = CreateDynamicBtn("Keep my versions", light ? "#F1F5F9" : "#252932", light ? "#94A3B8" : "#6E7681", light ? "#334155" : "#CBD5E1", _dynamicSectionTeardowns);
        buttons.AddChild(updateBtn);
        buttons.AddChild(keepBtn);
        body.AddChild(buttons);

        void OnUpdate() => prompts.UpdatePromptsCommand.Execute(null);
        void OnKeep() => prompts.KeepPromptsCommand.Execute(null);
        updateBtn.Pressed += OnUpdate;
        keepBtn.Pressed += OnKeep;
        _dynamicSectionTeardowns.Add(() =>
        {
            if (GodotObject.IsInstanceValid(updateBtn)) updateBtn.Pressed -= OnUpdate;
            if (GodotObject.IsInstanceValid(keepBtn)) keepBtn.Pressed -= OnKeep;
        });
        return notice;
    }

    /// <summary>Shows the card only while its setting applies (e.g. the speech API's, only for that narrator).</summary>
    private void FollowVisibility(Control card, SettingPropertyItemViewModel prop)
    {
        if (prop.VisibleSourceName == null) return;
        card.Visible = prop.IsVisible;

        void OnPropChanged(object? s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SettingPropertyItemViewModel.IsVisible) && GodotObject.IsInstanceValid(card)) card.Visible = prop.IsVisible;
        }
        prop.PropertyChanged += OnPropChanged;
        _dynamicSectionTeardowns.Add(() => prop.PropertyChanged -= OnPropChanged);
    }

    private PanelContainer CreatePropertyCard(SettingPropertyItemViewModel prop)
    {
        return prop switch
        {
            BoolSettingPropertyViewModel boolProp => CreateBoolCard(boolProp),
            EnumSettingPropertyViewModel enumProp => CreateEnumCard(enumProp),
            StringSettingPropertyViewModel stringProp => CreateStringCard(stringProp),
            NumberSettingPropertyViewModel numProp => CreateNumberCard(numProp),
            ActionSettingPropertyViewModel action => CreateActionCard(action),
            _ => throw new InvalidOperationException($"Unsupported settings property type '{prop.GetType().Name}' for '{prop.PropertyName}'.")
        };
    }

    private PanelContainer CreateCardShell(out VBoxContainer body)
    {
        var card = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        card.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(
            GodotStyleFactory.ParseHex(_palette.CardBackgroundHex),
            GodotStyleFactory.ParseHex(_palette.CardBorderColorHex),
            cornerRadius: 4,
            padX: 14,
            padY: 14));

        body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", 4);
        card.AddChild(body);
        return card;
    }

    private static Label CreateCardTitle(string text, string colorHex, int fontSize = 13)
    {
        var label = new Label { Text = text };
        label.SetAppFontSize(fontSize);
        label.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(colorHex));
        return label;
    }

    private void AddCardDescription(VBoxContainer body, string? description, int indent, int bottomGap)
    {
        if (string.IsNullOrWhiteSpace(description)) return;

        var margin = new MarginContainer();
        margin.AddThemeConstantOverride("margin_left", indent);
        margin.AddThemeConstantOverride("margin_bottom", bottomGap);
        var label = new Label
        {
            Text = description,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        label.SetAppFontSize(11);
        label.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(_palette.MutedTextHex));
        label.EnableTextContextMenu();
        margin.AddChild(label);
        body.AddChild(margin);
    }

    /// <summary>A note about the chosen value (e.g. the Edge neural narrator), shown under the control only while it has text.</summary>
    private void AddCardNote(VBoxContainer body, SettingPropertyItemViewModel prop, Color? color = null)
    {
        if (prop.NoteSourceName == null) return;

        var label = new Label
        {
            Text = prop.Note ?? string.Empty,
            Visible = prop.HasNote,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        label.SetAppFontSize(11);
        label.AddThemeColorOverride("font_color", color ?? WpfColors.AccentWarning);
        label.EnableTextContextMenu();
        body.AddChild(label.WithAutomationId($"Settings.Property.{prop.PropertyName}.Note", prop.DisplayName));

        void OnPropChanged(object? s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(SettingPropertyItemViewModel.Note) || !GodotObject.IsInstanceValid(label)) return;
            label.Text = prop.Note ?? string.Empty;
            label.Visible = prop.HasNote;
        }
        prop.PropertyChanged += OnPropChanged;
        _dynamicSectionTeardowns.Add(() => prop.PropertyChanged -= OnPropChanged);
    }

    private PanelContainer CreateBoolCard(BoolSettingPropertyViewModel boolProp)
    {
        var card = CreateCardShell(out var body);
        var check = new CheckBox { Text = boolProp.DisplayName, TooltipText = boolProp.Description ?? string.Empty };
        var bright = GodotStyleFactory.ParseHex(_palette.PrimaryTextHex);
        check.SetAppFontSize(13);
        check.AddThemeColorOverride("font_color", bright);
        check.AddThemeColorOverride("font_hover_color", bright);
        check.AddThemeColorOverride("font_pressed_color", bright);
        check.AddThemeColorOverride("font_hover_pressed_color", bright);
        check.SetPressedNoSignal(boolProp.Value);
        body.AddChild(check.WithAutomationId($"Settings.Property.{boolProp.PropertyName}", boolProp.DisplayName));
        AddCardDescription(body, boolProp.Description, 24, 0);
        AddCardNote(body, boolProp);

        void OnToggled(bool val)
        {
            if (!_suppressCallbacks) boolProp.Value = val;
        }
        void OnPropChanged(object? s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(BoolSettingPropertyViewModel.Value) && GodotObject.IsInstanceValid(check))
            {
                check.SetPressedNoSignal(boolProp.Value);
            }
        }
        check.Toggled += OnToggled;
        boolProp.PropertyChanged += OnPropChanged;
        _dynamicSectionTeardowns.Add(() => { if (GodotObject.IsInstanceValid(check)) check.Toggled -= OnToggled; });
        _dynamicSectionTeardowns.Add(() => boolProp.PropertyChanged -= OnPropChanged);
        return card;
    }

    private PanelContainer CreateEnumCard(EnumSettingPropertyViewModel enumProp)
    {
        var card = CreateCardShell(out var body);
        body.AddChild(CreateCardTitle(enumProp.DisplayName, _palette.PrimaryAccentHex));
        AddCardDescription(body, enumProp.Description, 0, 6);

        var dropdown = CreatePropertyDropdown();
        for (int i = 0; i < enumProp.AvailableOptions.Count; i++)
        {
            var opt = enumProp.AvailableOptions[i];
            dropdown.AddItem(opt.DisplayName, i);
            if (opt == enumProp.SelectedOption) dropdown.Select(i);
        }
        body.AddChild(dropdown.WithAutomationId($"Settings.Property.{enumProp.PropertyName}", enumProp.DisplayName));
        AddCardNote(body, enumProp);

        void OnSelected(long idx)
        {
            if (!_suppressCallbacks && idx >= 0 && idx < enumProp.AvailableOptions.Count)
            {
                enumProp.SelectedOption = enumProp.AvailableOptions[(int)idx];
            }
        }
        void OnPropChanged(object? s, PropertyChangedEventArgs e)
        {
            if (!GodotObject.IsInstanceValid(dropdown) || enumProp.SelectedOption == null) return;
            for (int i = 0; i < enumProp.AvailableOptions.Count; i++)
            {
                if (enumProp.AvailableOptions[i] == enumProp.SelectedOption)
                {
                    dropdown.Select(i);
                    break;
                }
            }
        }
        dropdown.ItemSelected += OnSelected;
        enumProp.PropertyChanged += OnPropChanged;
        _dynamicSectionTeardowns.Add(() => { if (GodotObject.IsInstanceValid(dropdown)) dropdown.ItemSelected -= OnSelected; });
        _dynamicSectionTeardowns.Add(() => enumProp.PropertyChanged -= OnPropChanged);
        return card;
    }

    private PanelContainer CreateActionCard(ActionSettingPropertyViewModel action)
    {
        var card = CreateCardShell(out var body);
        body.AddChild(CreateCardTitle(action.DisplayName, _palette.PrimaryAccentHex));
        AddCardDescription(body, action.Description, 0, 6);

        bool light = WpfColors.IsLightTheme;
        var button = CreateDynamicBtn(
            action.ButtonText, light ? "#F1F5F9" : "#252932", light ? "#94A3B8" : "#6E7681", light ? "#334155" : "#CBD5E1", _dynamicSectionTeardowns);
        button.Disabled = !action.IsEnabled;
        button.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        body.AddChild(button.WithAutomationId($"Settings.Property.{action.PropertyName}", action.DisplayName));
        AddCardNote(body, action, WpfColors.TextPrimary);

        void OnPressed() => action.PressCommand.Execute(null);
        void OnPropChanged(object? s, PropertyChangedEventArgs e)
        {
            if (!GodotObject.IsInstanceValid(button)) return;
            button.Text = action.ButtonText;
            button.Disabled = !action.IsEnabled;
        }
        button.Pressed += OnPressed;
        action.PropertyChanged += OnPropChanged;
        _dynamicSectionTeardowns.Add(() => { if (GodotObject.IsInstanceValid(button)) button.Pressed -= OnPressed; });
        _dynamicSectionTeardowns.Add(() => action.PropertyChanged -= OnPropChanged);
        return card;
    }

    private static OptionButton CreatePropertyDropdown()
    {
        return new OptionButton
        {
            CustomMinimumSize = new Vector2(PropertyInputMinWidth, 28),
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin
        };
    }

    private PanelContainer CreateStringCard(StringSettingPropertyViewModel stringProp)
    {
        var card = CreateCardShell(out var body);
        body.AddChild(CreateCardTitle(stringProp.DisplayName, "#" + WpfColors.AccentLight.ToHtml(false)));
        AddCardDescription(body, stringProp.Description, 0, 6);

        Control input = stringProp.HasOptions && stringProp.Options != null
            ? CreateStringDropdown(stringProp, stringProp.Options)
            : CreateStringInput(stringProp);
        body.AddChild(input.WithAutomationId($"Settings.Property.{stringProp.PropertyName}", stringProp.DisplayName));
        AddCardNote(body, stringProp, WpfColors.TextMuted);
        return card;
    }

    private OptionButton CreateStringDropdown(StringSettingPropertyViewModel stringProp, IReadOnlyList<string> options)
    {
        var dropdown = CreatePropertyDropdown();
        for (int i = 0; i < options.Count; i++)
        {
            dropdown.AddItem(options[i], i);
            if (string.Equals(options[i], stringProp.Value, StringComparison.OrdinalIgnoreCase)) dropdown.Select(i);
        }

        void OnSelected(long idx)
        {
            if (!_suppressCallbacks && idx >= 0 && idx < options.Count) stringProp.Value = options[(int)idx];
        }
        void OnPropChanged(object? s, PropertyChangedEventArgs e)
        {
            if (!GodotObject.IsInstanceValid(dropdown)) return;
            for (int i = 0; i < options.Count; i++)
            {
                if (string.Equals(options[i], stringProp.Value, StringComparison.OrdinalIgnoreCase))
                {
                    dropdown.Select(i);
                    break;
                }
            }
        }
        dropdown.ItemSelected += OnSelected;
        stringProp.PropertyChanged += OnPropChanged;
        _dynamicSectionTeardowns.Add(() => { if (GodotObject.IsInstanceValid(dropdown)) dropdown.ItemSelected -= OnSelected; });
        _dynamicSectionTeardowns.Add(() => stringProp.PropertyChanged -= OnPropChanged);
        return dropdown;
    }

    private LineEdit CreateStringInput(StringSettingPropertyViewModel stringProp)
    {
        var input = new LineEdit
        {
            Text = stringProp.Value,
            Secret = stringProp.IsSecret,
            CustomMinimumSize = new Vector2(PropertyInputMinWidth, 28),
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            TooltipText = stringProp.Description ?? string.Empty
        };

        void OnTextChanged(string val)
        {
            if (!_suppressCallbacks) stringProp.Value = val;
        }
        void OnPropChanged(object? s, PropertyChangedEventArgs e)
        {
            if (GodotObject.IsInstanceValid(input)) SetTextIfChanged(input, stringProp.Value);
        }
        input.TextChanged += OnTextChanged;
        stringProp.PropertyChanged += OnPropChanged;
        _dynamicSectionTeardowns.Add(() => { if (GodotObject.IsInstanceValid(input)) input.TextChanged -= OnTextChanged; });
        _dynamicSectionTeardowns.Add(() => stringProp.PropertyChanged -= OnPropChanged);
        return input;
    }

    private PanelContainer CreateNumberCard(NumberSettingPropertyViewModel numProp)
    {
        var card = CreateCardShell(out var body);
        var header = new HBoxContainer();
        var title = CreateCardTitle(numProp.DisplayName, "#" + WpfColors.AccentWarning.ToHtml(false));
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(title);
        var valLabel = CreateCardTitle(numProp.FormattedValue, _palette.SecondaryAccentHex, 12);
        header.AddChild(valLabel);
        body.AddChild(header);
        AddCardDescription(body, numProp.Description, 0, 6);

        var spin = new SpinBox
        {
            MinValue = numProp.HasRange ? numProp.Min : (numProp.Min < 0 ? numProp.Min : 0),
            MaxValue = numProp.HasRange ? numProp.Max : (numProp.Max > 0 ? numProp.Max : 999999),
            Step = numProp.Step > 0 ? numProp.Step : (numProp.IsInteger ? 1 : 0.05),
            Value = numProp.Value,
            CustomMinimumSize = new Vector2(140, 28),
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin
        };
        body.AddChild(spin.WithAutomationId($"Settings.Property.{numProp.PropertyName}", numProp.DisplayName));

        HSlider? slider = numProp.HasRange ? CreateNumberSlider(numProp) : null;
        if (slider != null)
        {
            body.AddChild(slider.WithAutomationId($"Settings.Property.{numProp.PropertyName}.Slider", numProp.DisplayName));
        }

        void OnValChanged(double val)
        {
            if (!_suppressCallbacks) numProp.Value = val;
        }
        void OnPropChanged(object? s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(NumberSettingPropertyViewModel.Value) || !GodotObject.IsInstanceValid(spin)) return;
            spin.SetValueNoSignal(numProp.Value);
            slider?.SetValueNoSignal(numProp.Value);
            valLabel.Text = numProp.FormattedValue;
        }
        spin.ValueChanged += OnValChanged;
        if (slider != null) slider.ValueChanged += OnValChanged;
        numProp.PropertyChanged += OnPropChanged;
        _dynamicSectionTeardowns.Add(() =>
        {
            if (GodotObject.IsInstanceValid(spin)) spin.ValueChanged -= OnValChanged;
            if (slider != null && GodotObject.IsInstanceValid(slider)) slider.ValueChanged -= OnValChanged;
            numProp.PropertyChanged -= OnPropChanged;
        });
        return card;
    }

    private static HSlider CreateNumberSlider(NumberSettingPropertyViewModel numProp)
    {
        return new HSlider
        {
            MinValue = numProp.Min,
            MaxValue = numProp.Max,
            Step = numProp.Step > 0 ? numProp.Step : (numProp.IsInteger ? 1 : 0.05),
            Value = numProp.Value,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 20),
            Scrollable = false // the wheel scrolls the page; over a slider it would change the setting unnoticed
        };
    }
}
