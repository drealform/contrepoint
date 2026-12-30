using System;
using System.Collections.Generic;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>A Manual change in Inspection Focus: its steps in place of code, and Done in place of Arm &amp; Locate.</summary>
public partial class FocusSpotlightModalViewNode
{
    private ScrollContainer _stepsScroll = null!;
    private Label _applyHintLabel = null!;
    private Button _doneBtn = null!;
    private IReadOnlyList<ManualStepLine>? _shownSteps;
    private readonly List<Action> _stepTeardowns = new();

    private void BuildManual()
    {
        var codeColumn = _codePayloadBox.GetParent();
        _stepsScroll = new ScrollContainer
        {
            Name = "ManualSteps",
            Visible = false,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        codeColumn.AddChild(_stepsScroll);
        codeColumn.MoveChild(_stepsScroll, _codePayloadBox.GetIndex() + 1);

        // An open Manual change it needs, or a member an earlier plan task changed too: under the lock alert, nothing is locked.
        _applyHintLabel = new Label { Name = "ApplyHint", Visible = false, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _applyHintLabel.SetMeta("automation_id", "InspectionFocus.ApplyHint");
        _applyHintLabel.SetAppFontSize(11);
        var alerts = _prereqLockPanel.GetParent();
        alerts.AddChild(_applyHintLabel);
        alerts.MoveChild(_applyHintLabel, _prereqLockPanel.GetIndex() + 1);

        _doneBtn = new Button { Name = "DoneButton", Visible = false, FocusMode = FocusModeEnum.None, CustomMinimumSize = _locateAndCopyBtn.CustomMinimumSize };
        _doneBtn.SetMeta("automation_id", "InspectionFocus.Done");
        var actions = _locateAndCopyBtn.GetParent();
        actions.AddChild(_doneBtn);
        actions.MoveChild(_doneBtn, _locateAndCopyBtn.GetIndex());
        _doneBtn.Pressed += OnMarkDonePressed;
        _vfxTeardowns.Add(() =>
        {
            _doneBtn.Pressed -= OnMarkDonePressed;
            ClearSteps();
        });
        StyleManual();
    }

    private void StyleManual()
    {
        if (_applyHintLabel == null) return;
        _applyHintLabel.AddThemeColorOverride("font_color", WpfColors.AccentWarning);
        GodotStyleFactory.ApplyWpfButton(_doneBtn, WpfButtonKind.Primary, padX: 16, fontSize: 12, font: GodotFonts.Bold);
        _shownSteps = null; // the lines carry the theme's colours
    }

    /// <summary>After the code and the footer were refreshed: swaps in what a Manual change shows instead.</summary>
    private void RefreshManual(InspectionFocusViewModel mut)
    {
        _applyHintLabel.Visible = mut.HasApplyHint;
        _applyHintLabel.Text = mut.ApplyHint ?? string.Empty;

        _stepsScroll.Visible = mut.IsManual;
        if (mut.IsManual) _codePayloadBox.Visible = false;
        _filePrefixLabel.Visible = mut.HasFilePath;

        _doneBtn.Visible = mut.ShowsDone;
        _doneBtn.Text = "[M] ✓ Done";
        _doneBtn.TooltipText = mut.MarkDoneToolTip;
        _doneBtn.Disabled = _viewModel?.MarkDoneCommand.CanExecute(null) != true;

        var lines = mut.Steps?.Lines;
        if (ReferenceEquals(lines, _shownSteps)) return;
        ClearSteps();
        _shownSteps = lines;
        if (mut.Steps is not { } steps) return;
        _stepsScroll.AddChild(ManualStepsList.Create(steps.Lines, 14, _stepTeardowns.Add));
        _zoom.Apply(_stepsScroll); // new controls take the dialog's zoom
    }

    private void ClearSteps()
    {
        foreach (var teardown in _stepTeardowns) teardown();
        _stepTeardowns.Clear();
        foreach (var child in _stepsScroll.GetChildren())
        {
            if (child is not VBoxContainer) continue; // the scroll bars are internal, never listed; only the list goes
            _stepsScroll.RemoveChild(child);
            child.QueueFree();
        }
    }
}
