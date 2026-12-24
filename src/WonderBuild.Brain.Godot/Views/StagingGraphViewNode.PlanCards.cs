using System;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Plan cards of the staging graph (docs/plan-feature.md, step 1.9): the plan root with its actions, and one card per
/// planned task. The graph scene is rebuilt whenever a card's vertex changes, so task cards open the task editor for
/// changes (inline task editing would lose focus on every rebuild); the root's approach and re-plan note are live
/// fields, since typing them rebuilds nothing.
/// </summary>
public partial class StagingGraphViewNode
{
    /// <summary>The widest a plan task's status chip text gets before it ends in "…" (WPF: MaxWidth 110).</summary>
    private const float PlanStatusMaxWidth = 110f;

    // Colours: WpfColors.Plan* (purple plan, indigo tasks). A planned task sits on a ticket-shaped plate with a thick
    // left stripe, so it never reads as a second plan root.

    private Control BuildPlanGoalCard(PlanGoalVertex vertex, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        var card = CreatePlateCard(palette, brushes, Math.Max(minWidth, 420f), brushes.SurfaceBackground, WpfColors.PlanAccent, 2.0f, 12, 12, vertex.IsRead);
        var vbox = CreateCardVBox(card);
        if (vertex.Plan is not PlanViewModel plan)
        {
            vbox.AddChild(CreateWrappedLabel("Plan", WpfColors.PlanAccent, 13, GodotFonts.Bold));
            return card;
        }

        var (cartouche, row) = CreateCartoucheRow(brushes);
        row.AddChild(StagingGraphStyleKit.CreateStatusChipLabel("⬡ PLAN", WpfColors.PlanAccentBackground, WpfColors.PlanAccent, 10));
        // Wraps like a task's title (at most 3 lines, the whole text in the tooltip) rather than ending in "…" on one line.
        row.AddChild(CreateCappedWrappedTitle(plan.StateText, brushes.TextMuted, 10, GodotFonts.SemiBold));
        if (!string.IsNullOrWhiteSpace(plan.ChallengeLevel))
        {
            row.AddChild(StagingGraphStyleKit.CreateMetaChipLabel(plan.ChallengeLevel, brushes.NodePlateDivider, brushes.AccentLight, 10, GodotFonts.SemiBold));
        }

        vbox.AddChild(cartouche);
        vbox.AddChild(CreateWrappedLabel(plan.Goal, brushes.TextBright, 13, GodotFonts.SemiBold));
        var (approachEdit, approachTeardown) = PlanApproachField.Create(plan, brushes.TextMuted, 11, "Graph.Plan.Approach");
        _cardTeardowns.Add(approachTeardown);
        vbox.AddChild(approachEdit);
        vbox.AddChild(BuildPlanLine(plan, nameof(PlanViewModel.ErrorMessage), () => plan.ErrorMessage, brushes.AccentDanger, 11));
        // Where the plan lands on the architecture map (Architecture DAG on and mapped only). The line is filled after the
        // card is built (the map projects onto the plan graph later), so a change to it rebuilds the card.
        AddArchImpactLine(vbox, vertex, brushes);
        FollowArchImpact(vertex);
        if (plan.IsRefused)
        {
            vbox.AddChild(CreateBanner(brushes, brushes.WarningBadgeBackground, brushes.AccentWarning, "⚠", brushes.AccentWarning,
                "The goal is too big for one plan (at most 8 tasks). Ask for a narrower goal.", brushes.AccentWarning, 10, false));
        }

        if (plan.Revision.CanPrepareRevision || plan.Revision.IsRevising) vbox.AddChild(BuildReplanRow(plan, brushes));
        vbox.AddChild(BuildPlanActions(plan, brushes));
        vbox.AddChild(BuildPlanLine(plan, nameof(PlanViewModel.ApproveBlockedReason), () => plan.ApproveBlockedReason, brushes.AccentWarning, 10));
        return card;
    }

    /// <summary>
    /// A line of the root card that follows one text of the plan (its error, why Approve is disabled) and hides while
    /// that text is empty. It follows the plan itself, since such a change rebuilds no card.
    /// </summary>
    private Label BuildPlanLine(PlanViewModel plan, string property, Func<string?> text, Color color, int fontSize)
    {
        var label = CreateWrappedLabel(text() ?? string.Empty, color, fontSize);
        label.Visible = !string.IsNullOrWhiteSpace(text());

        void OnPlanChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != property || !IsInstanceValid(label)) return;
            label.Text = text() ?? string.Empty;
            label.Visible = !string.IsNullOrWhiteSpace(text());
        }

        plan.PropertyChanged += OnPlanChanged;
        _cardTeardowns.Add(() => plan.PropertyChanged -= OnPlanChanged);
        return label;
    }

    /// <summary>The button is disabled while its command cannot run, so it never looks pressable and does nothing.</summary>
    private void FollowCanExecute(Button button, System.Windows.Input.ICommand command)
    {
        var binding = new HealthCommandBinding(button, command, null);
        _cardTeardowns.Add(binding.Dispose);
    }

    /// <summary>The re-plan note and its button; the note is typed here, nothing rebuilds while it changes.</summary>
    private HBoxContainer BuildReplanRow(PlanViewModel plan, StagingGraphBrushSet brushes)
    {
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        var note = new LineEdit
        {
            Text = plan.Revision.Note,
            PlaceholderText = "Note for a re-plan: what should change",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        LineEdit.TextChangedEventHandler onNote = text => plan.Revision.Note = text;
        note.TextChanged += onNote;
        note.TreeExiting += () => note.TextChanged -= onNote;
        row.AddChild(note);

        // A note set from elsewhere ("Push back" on a challenge) shows here; the user's own typing already matches.
        void OnRevisionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(PlanRevisionPanelViewModel.Note) || !IsInstanceValid(note) || note.Text == plan.Revision.Note) return;
            note.Text = plan.Revision.Note;
            note.CaretColumn = note.Text.Length;
            if (IsVisibleInTree()) note.GrabFocus();
        }

        plan.Revision.PropertyChanged += OnRevisionChanged;
        _cardTeardowns.Add(() => plan.Revision.PropertyChanged -= OnRevisionChanged);

        var replan = CreateCommandButton(plan.Revision.IsRevising ? "Re-planning…" : "Re-plan", plan.Revision.ReviseCommand, null, HeaderButtonHeight, 10);
        ApplyPlanButton(replan, brushes, primary: true);
        FollowCanExecute(replan, plan.Revision.ReviseCommand);
        row.AddChild(replan.WithAutomationId("Graph.Plan.Replan"));
        return row;
    }

    private HBoxContainer BuildPlanActions(PlanViewModel plan, StagingGraphBrushSet brushes)
    {
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        void Add(string id, string text, System.Windows.Input.ICommand command, bool primary)
        {
            var button = CreateCommandButton(text, command, null, HeaderButtonHeight, 10);
            ApplyPlanButton(button, brushes, primary);
            FollowCanExecute(button, command);
            row.AddChild(button.WithAutomationId(id));
        }

        if (plan.IsDraft)
        {
            Add("Graph.Plan.Approve", "Approve and run", plan.ApproveCommand, primary: true);
            Add("Graph.Plan.AddTask", "+ Add task", plan.AddTaskCommand, primary: false);
        }

        if (plan.CanResume) Add("Graph.Plan.Resume", "Continue", plan.ResumeCommand, primary: true);
        if (plan.CanCancelPlan) Add("Graph.Plan.Cancel", "Cancel plan", plan.CancelPlanCommand, primary: false);
        if (plan.IsDraft) Add("Graph.Plan.DiscardDraft", "Discard draft", plan.DiscardDraftCommand, primary: false);
        return row;
    }

    private Control BuildPlanTaskCard(PlanTaskVertex vertex, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        var task = vertex.Task as PlanTaskItemViewModel;
        var border = task?.IsStale == true ? brushes.AccentDanger
            : task?.HoldsPlan == true || task?.RanWithoutChanges == true ? brushes.AccentWarning
            : task?.Status == Core.History.PlanTaskStatus.Applied ? brushes.AccentSuccess
            : task?.Status == Core.History.PlanTaskStatus.Failed ? brushes.AccentDanger
            : WpfColors.PlanTaskAccent;
        var card = CreatePlanTaskPlate(Math.Max(minWidth, 320f), border, vertex.Task.IsActive ? 3 : 2, vertex.IsRead);
        var vbox = CreateCardVBox(card);

        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        row.AddThemeConstantOverride("separation", 8);
        row.AddChild(CreatePlanTaskNumber(vertex.Task.Number));
        // The title wraps (at most 3 lines, then "…", the whole title in the tooltip), top-aligned with the number.
        row.AddChild(CreateCappedWrappedTitle(vertex.Task.Title, brushes.TextBright, 12, GodotFonts.SemiBold));
        if (task != null)
        {
            var status = StagingGraphStyleKit.CreateStatusChipLabel(task.StatusText, WpfColors.PlanTaskBackground, GodotStyleFactory.ParseHex(task.StatusColorHexFor(WpfColors.IsLightTheme)), 9);
            status.SizeFlagsVertical = SizeFlags.ShrinkBegin; // stays at the top right beside a wrapped title
            // As WPF (MaxWidth 110, ellipsis): a long status ("Done: no changes. …") must not widen the card or squeeze
            // the title; the whole text is in the tooltip.
            if (status.GetChild(0) is Label statusLabel) GodotStyleFactory.FitLabelWidth(statusLabel, PlanStatusMaxWidth);
            status.TooltipText = task.StatusText;
            row.AddChild(status);
        }
        vbox.AddChild(row);
        if (task == null) return card;

        // The card is built once, so an edit in the task's editor (prompt, profile, "Keep as is") redraws it, as Title and Check do.
        void OnTaskEdited(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(PlanTaskItemViewModel.Prompt) or nameof(PlanTaskItemViewModel.ProfileLabel) or nameof(PlanTaskItemViewModel.IsKeptByUser))
            {
                QueueRebuild();
            }
        }
        task.PropertyChanged += OnTaskEdited;
        _cardTeardowns.Add(() => task.PropertyChanged -= OnTaskEdited);

        vbox.AddChild(CreateWrappedLabel(task.Prompt, brushes.TextMuted, 11));
        // What to try once the task is applied (edited in the task's editor).
        if (task.HasCheck) vbox.AddChild(CreateWrappedLabel(task.CheckText, brushes.TextSecondary, 10, GodotFonts.Italic).WithAutomationId("Graph.PlannedTask.Check"));
        var metaRow = CreateChipRow(8, 2);
        if (task.ShowCraftBadge)
        {
            var craftChip = StagingGraphStyleKit.CreateMetaChipLabel("[Craft]", brushes.WarningBadgeBackground, brushes.AccentWarning, 9, GodotFonts.SemiBold);
            craftChip.TooltipText = "Craft radar: self-contained algorithm candidate";
            craftChip.MouseFilter = MouseFilterEnum.Pass;
            AddToChipRow(metaRow, craftChip);
        }
        // Each part on its own, so a narrow card moves a whole part to the next line instead of wrapping inside one.
        var metaColor = task.SuggestsStrongerProfile ? brushes.AccentWarning : brushes.TextMuted;
        AddToChipRow(metaRow, CreateChipRowLabel($"{task.ChallengeLevel}", metaColor, 10));
        AddToChipRow(metaRow, CreateChipRowLabel($"Profile: {task.ProfileLabel}", metaColor, 10));
        if (task.SuggestsStrongerProfile) AddToChipRow(metaRow, CreateChipRowLabel("⚠ consider a stronger profile", metaColor, 10));
        // Need lines folded away (more than three into the card): pointing at the card shows them.
        if (vertex.HasFoldedNeeds)
        {
            var foldedChip = StagingGraphStyleKit.CreateMetaChipLabel(vertex.FoldedNeedsText!, brushes.BorderMuted, brushes.TextMuted, 9, GodotFonts.SemiBold)
                .WithAutomationId("Graph.PlannedTask.FoldedNeedsChip");
            foldedChip.TooltipText = vertex.FoldedNeedsToolTip;
            AddToChipRow(metaRow, foldedChip);
        }
        vbox.AddChild(metaRow);
        if (task.ShowCraftStubToggle)
        {
            var craftCheck = new CheckBox
            {
                Text = "Craft stub",
                ButtonPressed = task.UseCraftStub,
                Disabled = !task.CanToggleCraftStub,
                TooltipText = "Craftsman's Stub: scaffolds surrounding types and wiring while leaving the core algorithmic method body stubbed for you to write.",
                FocusMode = FocusModeEnum.None,
                MouseFilter = MouseFilterEnum.Stop
            };
            craftCheck.WithAutomationId("Graph.PlannedTask.CraftStub", "Craft stub");
            craftCheck.SetAppFontSize(10);
            craftCheck.AddThemeColorOverride("font_color", brushes.TextBright);
            craftCheck.AddThemeColorOverride("font_hover_color", brushes.TextBright);
            craftCheck.AddThemeColorOverride("font_pressed_color", brushes.TextBright);
            craftCheck.AddThemeColorOverride("font_hover_pressed_color", brushes.TextBright);
            BaseButton.ToggledEventHandler onToggled = pressed =>
            {
                if (task.CanToggleCraftStub) task.UseCraftStub = pressed;
            };
            void OnCraftPropChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (!GodotObject.IsInstanceValid(craftCheck)) return;
                if (e.PropertyName is nameof(PlanTaskItemViewModel.UseCraftStub) or nameof(PlanTaskItemViewModel.CanToggleCraftStub) or nameof(PlanTaskItemViewModel.ShowCraftStubToggle))
                {
                    craftCheck.SetPressedNoSignal(task.UseCraftStub);
                    craftCheck.Disabled = !task.CanToggleCraftStub;
                    craftCheck.Visible = task.ShowCraftStubToggle;
                }
            }
            craftCheck.Toggled += onToggled;
            task.PropertyChanged += OnCraftPropChanged;
            _cardTeardowns.Add(() =>
            {
                if (GodotObject.IsInstanceValid(craftCheck)) craftCheck.Toggled -= onToggled;
                task.PropertyChanged -= OnCraftPropChanged;
            });
            vbox.AddChild(craftCheck);
        }
        foreach (string cause in task.StaleCauses) vbox.AddChild(CreateWrappedLabel($"{SymbolGlyphs.Stale} {cause}", brushes.AccentDanger, 10));
        foreach (string warning in task.Warnings) vbox.AddChild(CreateWrappedLabel($"⚠ {warning}", brushes.AccentWarning, 10));
        if (task.IsKeptByUser) vbox.AddChild(CreateWrappedLabel($"{SymbolGlyphs.Kept} Kept as is by a re-plan", brushes.TextMuted, 10));
        AddArchContextChips(vbox, vertex.ArchContextChips, brushes);
        // Plan-time architecture hint (outside the pinned scope, or both sides of an avoid rule): muted, never a stopper.
        if (vertex.HasArchCheck)
        {
            vbox.AddChild(CreateWrappedLabel(vertex.ArchCheckText!, brushes.TextMuted, 10));
        }
        // Invariant notes of the parts of the map this task touches (all of them in the tooltip).
        if (vertex.HasArchInvariants)
        {
            var keeps = CreateWrappedLabel(vertex.ArchInvariantsText!, brushes.TextMuted, 10);
            keeps.TooltipText = vertex.ArchInvariantsToolTip ?? string.Empty;
            keeps.MouseFilter = MouseFilterEnum.Pass;
            vbox.AddChild(keeps);
        }

        vbox.AddChild(BuildPlanTaskActions(vertex, task, brushes));
        SubscribeVertexRefresh(vertex); // a title edited in the task editor shows here
        FollowArchDimming(vertex, card);
        return card;
    }

    /// <summary>The ticket plate: round top-left and bottom-right corners, a thick stripe on the left in the border colour.</summary>
    private static PanelContainer CreatePlanTaskPlate(float minWidth, Color border, int thickness, bool isRead)
    {
        var plate = new StyleBoxFlat
        {
            BgColor = WpfColors.PlanTaskBackground,
            BorderColor = border,
            BorderWidthLeft = 6,
            BorderWidthTop = thickness,
            BorderWidthRight = thickness,
            BorderWidthBottom = thickness,
            CornerRadiusTopLeft = 18,
            CornerRadiusTopRight = 4,
            CornerRadiusBottomRight = 18,
            CornerRadiusBottomLeft = 4,
            ContentMarginLeft = 16,
            ContentMarginRight = 10,
            ContentMarginTop = 10,
            ContentMarginBottom = 10,
            AntiAliasing = true
        };
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(minWidth, 0), MouseFilter = MouseFilterEnum.Pass };
        panel.AddThemeStyleboxOverride("panel", plate);
        if (isRead) panel.SelfModulate = new Color(1f, 1f, 1f, 0.85f);
        return panel;
    }

    /// <summary>The task's number in a round badge.</summary>
    private static Control CreatePlanTaskNumber(int number)
    {
        var badge = new PanelContainer { CustomMinimumSize = new Vector2(22, 22), MouseFilter = MouseFilterEnum.Pass, SizeFlagsVertical = SizeFlags.ShrinkBegin };
        badge.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = WpfColors.PlanTaskAccent,
            CornerRadiusTopLeft = 11,
            CornerRadiusTopRight = 11,
            CornerRadiusBottomRight = 11,
            CornerRadiusBottomLeft = 11,
            AntiAliasing = true
        });
        var label = StagingGraphStyleKit.CreateLabel(number.ToString(), WpfColors.PlanTaskNumberText, 11, GodotFonts.Bold);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        badge.AddChild(label);
        return badge;
    }

    private HBoxContainer BuildPlanTaskActions(PlanTaskVertex vertex, PlanTaskItemViewModel task, StagingGraphBrushSet brushes)
    {
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        Button Add(string text, System.Windows.Input.ICommand command, string? hint = null)
        {
            var button = CreateCommandButton(text, command, null, HeaderButtonHeight, 10);
            button.TooltipText = hint ?? string.Empty;
            ApplyPlanButton(button, brushes, primary: false);
            FollowCanExecute(button, command);
            row.AddChild(button);
            return button;
        }

        var edit = new Button { Text = task.IsEditable ? "Edit…" : "Open…", CustomMinimumSize = new Vector2(0, HeaderButtonHeight) };
        ApplyPlanButton(edit, brushes, primary: task.IsEditable);
        Action onEdit = GuardedFromDive(() => _viewModel?.ActivateVertex(vertex));
        edit.Pressed += onEdit;
        edit.TreeExiting += () => edit.Pressed -= onEdit;
        row.AddChild(edit.WithAutomationId("Graph.PlannedTask.Open"));

        if (vertex.HasChanges && vertex.ToggleChangesCommand != null)
        {
            Add(vertex.ToggleChangesText, vertex.ToggleChangesCommand).WithAutomationId("Graph.PlannedTask.ToggleChanges");
        }
        // The action the task's state leads to as a button; the others behind "⋯".
        if (task.PrimaryRunAction is { } primary) Add(primary.Label, primary.Command, primary.Hint);
        if (task.HasMoreRunActions) row.AddChild(BuildPlanTaskMoreMenu(task.MoreRunActions, brushes));
        return row;
    }

    /// <summary>The card's "⋯" menu: the task's run actions after the first (Mark applied, Regenerate, Reject task…).</summary>
    private MenuButton BuildPlanTaskMoreMenu(System.Collections.Generic.IReadOnlyList<PlanTaskAction> actions, StagingGraphBrushSet brushes)
    {
        var menu = new MenuButton { Text = "⋯", TooltipText = "More actions for this task" };
        ApplyPlanButton(menu, brushes, primary: false);
        menu.CustomMinimumSize = new Vector2(0, HeaderButtonHeight);
        var popup = menu.GetPopup();
        GodotStyleFactory.ApplyPopupMenuStyle(popup);

        void Populate()
        {
            popup.Clear();
            for (int i = 0; i < actions.Count; i++)
            {
                popup.AddItem(actions[i].Label, i);
                popup.SetItemDisabled(i, !actions[i].Command.CanExecute(null));
                if (actions[i].Hint is { } hint) popup.SetItemTooltip(i, hint);
            }
        }

        void Execute(long id)
        {
            if (id < 0 || id >= actions.Count || !actions[(int)id].Command.CanExecute(null)) return;
            actions[(int)id].Command.Execute(null);
        }

        menu.AboutToPopup += Populate;
        popup.IdPressed += Execute;
        _cardTeardowns.Add(() =>
        {
            if (IsInstanceValid(menu)) menu.AboutToPopup -= Populate;
            if (IsInstanceValid(popup)) popup.IdPressed -= Execute;
        });
        return menu.WithAutomationId("Graph.PlannedTask.MoreActions", "More actions for this task");
    }

    private static void ApplyPlanButton(Button button, StagingGraphBrushSet brushes, bool primary)
    {
        if (!primary)
        {
            StagingGraphStyleKit.ApplySecondaryButton(button, brushes, 8, 2);
            return;
        }

        var style = GodotStyleFactory.CreateBox(WpfColors.PlanAccentBackground, WpfColors.PlanAccent, 4, 8, 2);
        var disabled = GodotStyleFactory.CreateBox(WpfColors.PlanAccentBackground, brushes.BorderMuted, 4, 8, 2);
        // The plan's fill is dark on a dark theme (white text) and pale lilac on a light one, where white text vanishes:
        // there the text takes the plan's accent.
        var text = WpfColors.IsLightTheme ? WpfColors.PlanAccent : Colors.White;
        GodotStyleFactory.ApplyButtonStates(button, style, style, style, disabled, text, text, brushes.TextMuted);
    }
}
