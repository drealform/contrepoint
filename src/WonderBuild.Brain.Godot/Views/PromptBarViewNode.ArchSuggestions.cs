using System;
using System.ComponentModel;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>"Pin X?" chips for architecture nodes the prompt names (B1, 0 tok), right after the scope chip.</summary>
public partial class PromptBarViewNode
{
    private PanelContainer? _archPinSuggestionsChip;
    private HBoxContainer? _archPinSuggestionsRow;
    private ArchPinSuggestionsViewModel? _archPinSuggestions;

    private void BuildArchPinSuggestions()
    {
        var panel = new PanelContainer { Name = "ArchPinSuggestions", Visible = false };
        panel.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, WpfColors.BorderMuted, 4, 2, 1));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 2);
        panel.AddChild(row);

        var anchor = (Control)_modelEffortBtn;
        anchor.GetParent().AddChild(panel);
        anchor.GetParent().MoveChild(panel, anchor.GetIndex() + 1);

        _archPinSuggestionsChip = panel;
        _archPinSuggestionsRow = row;
    }

    private void AttachArchPinSuggestions(ArchPinSuggestionsViewModel suggestions)
    {
        _archPinSuggestions = suggestions;
        suggestions.PropertyChanged += OnArchPinSuggestionsChanged;
        RefreshArchPinSuggestions();
    }

    private void DetachArchPinSuggestions()
    {
        if (_archPinSuggestions == null) return;
        _archPinSuggestions.PropertyChanged -= OnArchPinSuggestionsChanged;
        _archPinSuggestions = null;
    }

    private void OnArchPinSuggestionsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ArchPinSuggestionsViewModel.HasItems)) RefreshArchPinSuggestions();
    }

    private void RefreshArchPinSuggestions()
    {
        if (_archPinSuggestionsChip == null || _archPinSuggestionsRow == null || !GodotObject.IsInstanceValid(_archPinSuggestionsRow)) return;

        foreach (var child in _archPinSuggestionsRow.GetChildren())
        {
            _archPinSuggestionsRow.RemoveChild(child);
            child.QueueFree();
        }

        var vm = _archPinSuggestions;
        bool visible = vm is { HasItems: true };
        _archPinSuggestionsChip.Visible = visible;
        if (!visible || vm == null) return;

        foreach (var item in vm.Items)
        {
            var button = new Button
            {
                Text = item.Text,
                TooltipText = item.ToolTip,
                CustomMinimumSize = new Vector2(0, 22)
            }.WithAutomationId("Prompt.ArchPinSuggestion");
            button.SetAppFontSize(11);
            button.AddThemeColorOverride("font_color", WpfColors.AccentLight);
            var command = item.AcceptCommand;
            button.Pressed += () => command.Execute(null);
            _archPinSuggestionsRow.AddChild(button);
        }

        var dismiss = new Button
        {
            Text = "×",
            TooltipText = "Hide these suggestions until the prompt is cleared",
            CustomMinimumSize = new Vector2(20, 22)
        }.WithAutomationId("Prompt.ArchPinSuggestionDismiss");
        dismiss.SetAppFontSize(11);
        var dismissCommand = vm.DismissCommand;
        dismiss.Pressed += () => dismissCommand.Execute(null);
        _archPinSuggestionsRow.AddChild(dismiss);
    }
}
