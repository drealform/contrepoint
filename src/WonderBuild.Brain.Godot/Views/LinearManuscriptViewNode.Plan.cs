using System.ComponentModel;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Manuscript;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// The plan shown in the graph, in the Linear Codex (docs/plan-feature.md, step 1.9e): the plan's goal and approach,
/// its challenges, and a section per task. A task's "Edit…" opens the task editor, as its graph node does. A settled
/// task's change count shows under it, and its changes by file while its "Show changes" toggle (shared with the graph)
/// is on. The running task's change set is the Codex's usual sections, nested right under its card.
/// </summary>
public partial class LinearManuscriptViewNode
{
    // The active theme's plan colours (WpfColors follows the theme), as the hex strings the prose cards take.
    private static string PlanAccentHex => "#" + WpfColors.PlanAccent.ToHtml(false);
    private static string PlanTaskAccentHex => "#" + WpfColors.PlanTaskAccent.ToHtml(false);

    private VBoxContainer? _secShownPlan;
    private VBoxContainer? _secShownPlanTail;
    private MarginContainer? _secChangeSetIndent;
    private PanelContainer? _secChangeSet;
    private Button? _navShownPlanBtn;

    private void BuildShownPlanSection(LinearManuscriptCoordinator vm)
    {
        EnsureShownPlanNodes();
        NestChangeSet(vm.IsChangeSetInPlan);
        _secChangeSetIndent!.Visible = vm.HasPlan || vm.HasChallenges || vm.HasAlternatives || vm.HasMutations;
        _secShownPlan!.Visible = vm.HasShownPlan;
        _secShownPlanTail!.Visible = vm.TrailingPlanTasks.Count > 0;
        _navShownPlanBtn!.Visible = vm.HasShownPlan;
        _navShownPlanBtn.Text = $"Plan ({vm.PlanTasks.Count} tasks)";
        if (vm.PlanGoal == null) return;

        var accent = GodotStyleFactory.ParseHex(PlanAccentHex);
        _secShownPlan.AddChild(CreateSectionHeader("⬡ PLAN", accent, "Goal, Approach & Tasks", accent, 12));
        if (vm.PlanGoal.Plan is PlanViewModel plan)
        {
            _secShownPlan.AddChild(WithBottomGap(CreatePlanRootCard(plan), 10));
            _secShownPlan.AddChild(CreatePlanActions(plan));
        }

        foreach (var challenge in vm.PlanChallenges) _secShownPlan.AddChild(CreateChallengeRowCard(challenge));
        foreach (var task in vm.LeadingPlanTasks) _secShownPlan.AddChild(WithBottomGap(CreatePlanTaskSection(task), 12));
        foreach (var task in vm.TrailingPlanTasks) _secShownPlanTail.AddChild(WithBottomGap(CreatePlanTaskSection(task), 12));
    }

    private Control CreatePlanRootCard(PlanViewModel plan)
    {
        var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        panel.AddThemeStyleboxOverride(
            "panel",
            GodotStyleFactory.CreateBadgeStyle(
                GodotStyleFactory.ParseHex(_palette.CardBackgroundHex),
                GodotStyleFactory.ParseHex(PlanAccentHex),
                cornerRadius: 5,
                padX: 14,
                padY: 10));

        var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 8);
        var secondaryColor = GodotStyleFactory.ParseHex(_palette.SecondaryTextHex);

        body.AddChild(CreatePlanRootHeader(plan, secondaryColor));

        var goalLabel = CreateLabel(plan.Goal, GodotStyleFactory.ParseHex(_palette.PrimaryTextHex), 13, GodotFonts.SemiBold);
        goalLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        goalLabel.EnableTextContextMenu();
        body.AddChild(goalLabel);

        var (approachEdit, approachTeardown) = PlanApproachField.Create(
            plan,
            secondaryColor,
            12,
            "LinearCodex.Plan.Approach",
            () => ReferenceEquals(_viewModel?.PlanGoal?.Plan, plan));
        _contentTeardowns.Add(approachTeardown);
        body.AddChild(approachEdit);

        if (plan.IsRefused) body.AddChild(CreatePlanRefusedBanner());

        panel.AddChild(body);
        return panel;
    }

    private Control CreatePlanRootHeader(PlanViewModel plan, Color secondaryColor)
    {
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 8);
        header.AddChild(StagingGraphStyleKit.CreateStatusChipLabel("⬡ PLAN", WpfColors.PlanAccentBackground, WpfColors.PlanAccent, 10));

        var stateLabel = CreateLabel(plan.StateText, secondaryColor, 11);
        stateLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        stateLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        stateLabel.EnableTextContextMenu();
        header.AddChild(stateLabel);

        void OnPlanChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PlanViewModel.StateText) && GodotObject.IsInstanceValid(stateLabel))
            {
                stateLabel.Text = plan.StateText;
            }
        }

        plan.PropertyChanged += OnPlanChanged;
        _contentTeardowns.Add(() => plan.PropertyChanged -= OnPlanChanged);

        if (!string.IsNullOrWhiteSpace(plan.ChallengeLevel))
        {
            header.AddChild(StagingGraphStyleKit.CreateMetaChipLabel(
                plan.ChallengeLevel, WpfColors.BorderSubtle, WpfColors.AccentLight, 10, GodotFonts.SemiBold));
        }

        return header;
    }

    private static PanelContainer CreatePlanRefusedBanner()
    {
        var banner = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        banner.AddThemeStyleboxOverride(
            "panel",
            GodotStyleFactory.CreateBadgeStyle(new Color(WpfColors.AccentWarning, 0.14f), WpfColors.AccentWarning, 4, 10, 6));
        var label = BoundControls.Label(
            "The goal is too big for one plan (at most 8 tasks). See the Clarification challenge and ask for a narrower goal.",
            WpfColors.AccentWarning,
            11);
        label.EnableTextContextMenu();
        banner.AddChild(label);
        return banner;
    }

    /// <summary>Inside a plan, the change set's sections get the running task's stripe and indent, as under its card.</summary>
    private void NestChangeSet(bool nested)
    {
        _secChangeSetIndent!.AddThemeConstantOverride("margin_left", nested ? 14 : 0);
        if (!nested)
        {
            _secChangeSet!.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
            return;
        }

        var stripe = new StyleBoxFlat
        {
            BgColor = Colors.Transparent,
            BorderColor = GodotStyleFactory.ParseHex(PlanTaskAccentHex),
            BorderWidthLeft = 2,
            ContentMarginLeft = 12
        };
        _secChangeSet!.AddThemeStyleboxOverride("panel", stripe);
    }

    private Control CreatePlanTaskSection(ManuscriptPlanTask section)
    {
        var block = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        block.AddThemeConstantOverride("separation", 6);

        var item = section.Vertex.Task as PlanTaskItemViewModel;
        var (head, title) = CreatePlanTaskHeader(section, item);
        block.AddChild(head);

        if (item != null)
        {
            block.AddChild(CreatePlanTaskMetaRow(item, out var profileLabel, out var needsLabel, out var craftCheck));
            var promptPanel = CreatePlanTaskPromptCard(item.Prompt, out var promptLabel);
            promptPanel.Visible = !string.IsNullOrWhiteSpace(item.Prompt);
            block.AddChild(promptPanel);

            // What to try once the task is applied (edited in the task's editor), as the graph card shows it.
            var checkLabel = CreateLabel(item.CheckText, GodotStyleFactory.ParseHex(_palette.SecondaryTextHex), 11, GodotFonts.Italic).WithAutomationId("LinearCodex.PlanTask.Check");
            checkLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            checkLabel.EnableTextContextMenu();
            checkLabel.Visible = item.HasCheck;
            block.AddChild(checkLabel);

            if (item.IsStale) block.AddChild(CreatePlanTaskStaleBanner(item.StaleCauses));
            if (item.HasWarnings)
            {
                foreach (string warning in item.Warnings)
                {
                    block.AddChild(BoundControls.Label($"⚠ {warning}", WpfColors.AccentWarning, 11).EnableTextContextMenu());
                }
            }

            var keptLabel = BoundControls.Label($"{SymbolGlyphs.Kept} Kept as is by a re-plan", MutedText(), 10);
            keptLabel.Visible = item.IsKeptByUser;
            keptLabel.MouseFilter = MouseFilterEnum.Pass;
            keptLabel.TooltipText = "A re-plan restores this task exactly; change it in the task's editor";
            block.AddChild(keptLabel);

            SubscribePlanTaskLiveFields(section.Vertex, item, title, profileLabel, needsLabel, craftCheck, promptPanel, promptLabel, keptLabel, checkLabel);
        }

        if (section.HasSavedChanges)
        {
            block.AddChild(CreateLabel(section.SavedChangesText, GodotStyleFactory.ParseHex(_palette.SecondaryTextHex), 11).EnableTextContextMenu());
        }

        if (section.ShowsSavedChanges)
        {
            foreach (var group in section.SavedChanges) block.AddChild(CreateFileGroupSection(group));
        }

        return WrapWithPlanTaskStripe(block, item);
    }

    private (HBoxContainer Header, Label Title) CreatePlanTaskHeader(ManuscriptPlanTask section, PlanTaskItemViewModel? item)
    {
        var head = new HBoxContainer();
        head.AddThemeConstantOverride("separation", 8);
        var title = CreateLabel(section.Vertex.DisplayTitle, GodotStyleFactory.ParseHex(PlanTaskAccentHex), 13, GodotFonts.SemiBold);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        title.EnableTextContextMenu();
        head.AddChild(title);

        if (item != null)
        {
            var statusLabel = CreateLabel(item.StatusText, GodotStyleFactory.ParseHex(item.StatusColorHexFor(WpfColors.IsLightTheme)), 11, GodotFonts.SemiBold);
            statusLabel.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            head.AddChild(statusLabel);
        }

        var openBtn = CreatePlanTaskButton(item?.IsEditable == false ? "Open…" : "Edit…", () => _onFocusRequested?.Invoke(section.Vertex))
            .WithAutomationId("LinearCodex.PlanTask.Open");
        openBtn.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        head.AddChild(openBtn);

        if (item != null && item.RunActions.Count > 0)
        {
            var menu = CreatePlanActionsMenu("Actions", "LinearCodex.PlanTask.Actions",
                () => item.RunActions.Select(action => (action.Label, action.Command, action.Hint)),
                () => _viewModel?.PlanTasks.Any(task => ReferenceEquals(task.Vertex.Task, item)) == true);
            menu.AccessibilityName = $"Actions for {section.Vertex.DisplayTitle}";
            menu.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            head.AddChild(menu);
        }

        if (section.Vertex.HasChanges && section.Vertex.ToggleChangesCommand is { } toggle)
        {
            var toggleBtn = CreatePlanTaskButton(section.Vertex.ToggleChangesText, () =>
            {
                if (toggle.CanExecute(null)) toggle.Execute(null);
            }).WithAutomationId("LinearCodex.PlanTask.ToggleChanges");
            toggleBtn.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            head.AddChild(toggleBtn);
        }

        return (head, title);
    }

    private HFlowContainer CreatePlanTaskMetaRow(PlanTaskItemViewModel item, out Label profileLabel, out Label needsLabel, out CheckBox? craftCheck)
    {
        var meta = new HFlowContainer();
        meta.AddThemeConstantOverride("h_separation", 10);
        meta.AddThemeConstantOverride("v_separation", 2);

        if (item.ShowCraftBadge)
        {
            var craftChip = StagingGraphStyleKit.CreateMetaChipLabel("[Craft]", new Color(WpfColors.AccentWarning, 0.14f), WpfColors.AccentWarning, 9, GodotFonts.SemiBold);
            craftChip.TooltipText = "Craft radar: self-contained algorithm candidate";
            craftChip.MouseFilter = MouseFilterEnum.Pass;
            meta.AddChild(craftChip);
        }

        if (!string.IsNullOrWhiteSpace(item.ChallengeLevel))
        {
            meta.AddChild(CreateLabel(item.ChallengeLevel, MutedText(), 10));
        }

        profileLabel = CreateLabel($"Profile: {item.ProfileLabel}", MutedText(), 10);
        meta.AddChild(profileLabel);

        needsLabel = CreateLabel(item.NeedsSummary, WpfColors.PlanTaskAccent, 10, GodotFonts.SemiBold);
        needsLabel.Visible = item.HasSelectedNeeds;
        meta.AddChild(needsLabel);

        if (item.SuggestsStrongerProfile)
        {
            meta.AddChild(CreateLabel("⚠ consider a stronger profile", WpfColors.AccentWarning, 10));
        }

        craftCheck = null;
        if (item.ShowCraftStubToggle)
        {
            var check = new CheckBox
            {
                Text = "Craft stub",
                ButtonPressed = item.UseCraftStub,
                Disabled = !item.CanToggleCraftStub,
                TooltipText = "Craftsman's Stub: scaffolds surrounding types and wiring while leaving the core algorithmic method body stubbed for you to write.",
                FocusMode = FocusModeEnum.None
            };
            check.WithAutomationId("LinearCodex.PlanTask.CraftStub", "Craft stub");
            check.SetAppFontSize(10);
            BaseButton.ToggledEventHandler onToggled = pressed =>
            {
                if (item.CanToggleCraftStub) item.UseCraftStub = pressed;
            };
            check.Toggled += onToggled;
            _contentTeardowns.Add(() =>
            {
                if (GodotObject.IsInstanceValid(check)) check.Toggled -= onToggled;
            });
            meta.AddChild(check);
            craftCheck = check;
        }

        return meta;
    }

    private PanelContainer CreatePlanTaskPromptCard(string prompt, out Label promptLabel)
    {
        var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        panel.AddThemeStyleboxOverride(
            "panel",
            GodotStyleFactory.CreateBadgeStyle(
                GodotStyleFactory.ParseHex(_palette.CardBackgroundHex),
                GodotStyleFactory.ParseHex(PlanTaskAccentHex),
                cornerRadius: 5,
                padX: 14,
                padY: 10));

        promptLabel = CreateLabel(prompt, GodotStyleFactory.ParseHex(_palette.PrimaryTextHex), 12);
        promptLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        promptLabel.EnableTextContextMenu();
        panel.AddChild(promptLabel);
        return panel;
    }

    private static PanelContainer CreatePlanTaskStaleBanner(IReadOnlyList<string> causes)
    {
        var banner = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        banner.AddThemeStyleboxOverride(
            "panel",
            GodotStyleFactory.CreateBadgeStyle(new Color(WpfColors.AccentDanger, 0.14f), WpfColors.AccentDanger, 4, 10, 6));
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 2);
        foreach (string cause in causes)
        {
            box.AddChild(BoundControls.Label($"{SymbolGlyphs.Stale} {cause}", WpfColors.AccentDanger, 11, GodotFonts.SemiBold).EnableTextContextMenu());
        }

        banner.AddChild(box);
        return banner;
    }

    private void SubscribePlanTaskLiveFields(
        PlanTaskVertex vertex,
        PlanTaskItemViewModel item,
        Label title,
        Label profileLabel,
        Label needsLabel,
        CheckBox? craftCheck,
        PanelContainer promptPanel,
        Label promptLabel,
        Label keptLabel,
        Label checkLabel)
    {
        void OnTaskChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(PlanTaskItemViewModel.Title) or nameof(PlanTaskItemViewModel.Number)
                && GodotObject.IsInstanceValid(title))
            {
                title.Text = vertex.DisplayTitle;
            }
            else if (e.PropertyName == nameof(PlanTaskItemViewModel.Prompt))
            {
                if (GodotObject.IsInstanceValid(promptLabel)) promptLabel.Text = item.Prompt;
                if (GodotObject.IsInstanceValid(promptPanel)) promptPanel.Visible = !string.IsNullOrWhiteSpace(item.Prompt);
            }
            else if (e.PropertyName == nameof(PlanTaskItemViewModel.ProfileLabel)
                     && GodotObject.IsInstanceValid(profileLabel))
            {
                profileLabel.Text = $"Profile: {item.ProfileLabel}";
            }
            else if (e.PropertyName is nameof(PlanTaskItemViewModel.HasSelectedNeeds) or nameof(PlanTaskItemViewModel.NeedsSummary)
                     && GodotObject.IsInstanceValid(needsLabel))
            {
                needsLabel.Text = item.NeedsSummary;
                needsLabel.Visible = item.HasSelectedNeeds;
            }
            else if (e.PropertyName is nameof(PlanTaskItemViewModel.CheckText) or nameof(PlanTaskItemViewModel.HasCheck)
                     && GodotObject.IsInstanceValid(checkLabel))
            {
                checkLabel.Text = item.CheckText;
                checkLabel.Visible = item.HasCheck;
            }
            else if (e.PropertyName == nameof(PlanTaskItemViewModel.IsKeptByUser)
                     && GodotObject.IsInstanceValid(keptLabel))
            {
                keptLabel.Visible = item.IsKeptByUser;
            }
            else if (e.PropertyName is nameof(PlanTaskItemViewModel.UseCraftStub) or nameof(PlanTaskItemViewModel.CanToggleCraftStub) or nameof(PlanTaskItemViewModel.ShowCraftStubToggle)
                     && craftCheck != null && GodotObject.IsInstanceValid(craftCheck))
            {
                craftCheck.SetPressedNoSignal(item.UseCraftStub);
                craftCheck.Disabled = !item.CanToggleCraftStub;
                craftCheck.Visible = item.ShowCraftStubToggle;
            }
        }

        item.PropertyChanged += OnTaskChanged;
        _contentTeardowns.Add(() => item.PropertyChanged -= OnTaskChanged);
    }

    private static PanelContainer WrapWithPlanTaskStripe(Control block, PlanTaskItemViewModel? item)
    {
        var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = Colors.Transparent,
            BorderColor = ResolvePlanTaskBorderColor(item),
            BorderWidthLeft = item?.IsActive == true ? 3 : 2,
            ContentMarginLeft = 12
        });
        panel.AddChild(block);
        return panel;
    }

    private static Color ResolvePlanTaskBorderColor(PlanTaskItemViewModel? item) => item == null ? WpfColors.PlanTaskAccent
        : item.IsStale ? WpfColors.AccentDanger
        : item.HoldsPlan || item.RanWithoutChanges ? WpfColors.AccentWarning
        : item.Status == PlanTaskStatus.Applied ? WpfColors.AccentSuccess
        : item.Status == PlanTaskStatus.Failed ? WpfColors.AccentDanger
        : WpfColors.PlanTaskAccent;

    private Control CreatePlanActions(PlanViewModel plan)
    {
        var actions = new VBoxContainer();
        actions.AddThemeConstantOverride("separation", 6);
        var planId = plan.PlanId;
        bool IsCurrent() => plan.PlanId == planId && ReferenceEquals(_viewModel?.PlanGoal?.Plan, plan);

        var replanRow = CreatePlanReplanRow(plan.Revision, IsCurrent, out var note);
        var openReplan = new RelayCommand(() =>
        {
            replanRow.Show();
            note.CallDeferred(Control.MethodName.GrabFocus);
        }, () => plan.Revision.CanPrepareRevision);

        var menu = CreatePlanActionsMenu("Plan actions", "LinearCodex.Plan.Actions", () =>
            GetPlanActions(plan, openReplan), IsCurrent);
        void SyncMenuVisibility(object? sender, PropertyChangedEventArgs e)
        {
            if (GodotObject.IsInstanceValid(menu) && IsCurrent()) menu.Visible = GetPlanActions(plan, openReplan).Any();
        }

        menu.Visible = GetPlanActions(plan, openReplan).Any();
        plan.PropertyChanged += SyncMenuVisibility;
        plan.Revision.PropertyChanged += SyncMenuVisibility;
        _contentTeardowns.Add(() =>
        {
            plan.PropertyChanged -= SyncMenuVisibility;
            plan.Revision.PropertyChanged -= SyncMenuVisibility;
        });

        actions.AddChild(menu);
        actions.AddChild(replanRow);
        actions.AddChild(CreatePlanRevisingLabel(plan.Revision));
        actions.AddChild(CreatePlanLine(plan, nameof(PlanViewModel.ApproveBlockedReason), () => plan.ApproveBlockedReason, WpfColors.AccentWarning, 11));
        actions.AddChild(CreatePlanLine(plan, nameof(PlanViewModel.ErrorMessage), () => plan.ErrorMessage, WpfColors.AccentDanger, 11));
        return actions;
    }

    private static IEnumerable<(string Label, ICommand Command, string? Hint)> GetPlanActions(PlanViewModel plan, ICommand openReplan)
    {
        if (plan.IsDraft) yield return ("Approve and run", plan.ApproveCommand, plan.ApproveBlockedReason);
        if (openReplan.CanExecute(null)) yield return ("Re-plan…", openReplan, null);
        if (plan.CanResume) yield return ("Continue", plan.ResumeCommand, null);
        if (plan.CanCancelPlan) yield return ("Cancel plan", plan.CancelPlanCommand, null);
        if (plan.IsDraft)
        {
            yield return ("Add task", plan.AddTaskCommand, null);
            yield return ("Discard draft", plan.DiscardDraftCommand, null);
        }
    }

    private MenuButton CreatePlanActionsMenu(
        string text, string automationId, Func<IEnumerable<(string Label, ICommand Command, string? Hint)>> readActions,
        Func<bool> isCurrent)
    {
        var menu = new MenuButton { Text = $"{text} ▾", SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        ApplySecondaryDarkButton(menu, 10);
        var popup = menu.GetPopup();
        GodotStyleFactory.ApplyPopupMenuStyle(popup);
        var commands = new List<ICommand>();

        void Populate()
        {
            popup.Clear();
            commands.Clear();
            if (!isCurrent()) return;
            foreach (var (label, command, hint) in readActions())
            {
                int index = commands.Count;
                commands.Add(command);
                popup.AddItem(label, index);
                popup.SetItemDisabled(index, !command.CanExecute(null));
                if (hint != null) popup.SetItemTooltip(index, hint);
            }
        }

        void Execute(long id)
        {
            if (id < 0 || id >= commands.Count || !isCurrent()) return;
            var command = commands[(int)id];
            if (command.CanExecute(null)) command.Execute(null);
        }

        menu.AboutToPopup += Populate;
        popup.IdPressed += Execute;
        _contentTeardowns.Add(() =>
        {
            if (GodotObject.IsInstanceValid(menu)) menu.AboutToPopup -= Populate;
            if (GodotObject.IsInstanceValid(popup)) popup.IdPressed -= Execute;
        });
        return menu.WithAutomationId(automationId, text);
    }

    private HBoxContainer CreatePlanReplanRow(PlanRevisionPanelViewModel revision, Func<bool> isCurrent, out LineEdit note)
    {
        var row = new HBoxContainer { Visible = !string.IsNullOrWhiteSpace(revision.Note) && revision.CanPrepareRevision };
        row.AddThemeConstantOverride("separation", 6);
        var input = new LineEdit
        {
            Text = revision.Note,
            PlaceholderText = "What should change in the plan?",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        }.WithAutomationId("LinearCodex.Plan.ReplanNote", "Re-plan note");
        note = input;
        row.AddChild(input);
        var command = revision.ReviseCommand;
        var submit = CreatePlanTaskButton("Re-plan", () =>
        {
            if (!isCurrent() || !command.CanExecute(null)) return;
            row.Hide();
            command.Execute(null);
        }).WithAutomationId("LinearCodex.Plan.Replan");
        row.AddChild(submit);
        row.AddChild(CreatePlanTaskButton("Close", row.Hide).WithAutomationId("LinearCodex.Plan.CloseReplan"));
        _contentTeardowns.Add(new HealthCommandBinding(submit, command, null).Dispose);

        void OnTextChanged(string text)
        {
            if (isCurrent() && !revision.IsRevising) revision.Note = text;
        }

        void OnRevisionChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!GodotObject.IsInstanceValid(row) || !GodotObject.IsInstanceValid(input)) return;
            if (e.PropertyName == nameof(PlanRevisionPanelViewModel.Note) && input.Text != revision.Note)
            {
                input.Text = revision.Note;
                input.CaretColumn = input.Text.Length;
                if (isCurrent() && !string.IsNullOrWhiteSpace(revision.Note) && revision.CanPrepareRevision)
                {
                    row.Show();
                    if (IsVisibleInTree()) input.CallDeferred(Control.MethodName.GrabFocus);
                }
            }
            else if (e.PropertyName is nameof(PlanRevisionPanelViewModel.CanPrepareRevision) or nameof(PlanRevisionPanelViewModel.IsRevising)
                     && !revision.CanPrepareRevision)
            {
                row.Hide();
            }
        }

        input.TextChanged += OnTextChanged;
        revision.PropertyChanged += OnRevisionChanged;
        _contentTeardowns.Add(() =>
        {
            revision.PropertyChanged -= OnRevisionChanged;
            if (GodotObject.IsInstanceValid(input)) input.TextChanged -= OnTextChanged;
        });
        return row;
    }

    private Label CreatePlanRevisingLabel(PlanRevisionPanelViewModel revision)
    {
        var label = BoundControls.Label("Re-planning…", MutedText(), 11);
        label.Visible = revision.IsRevising;
        void OnRevisionChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PlanRevisionPanelViewModel.IsRevising) && GodotObject.IsInstanceValid(label))
            {
                label.Visible = revision.IsRevising;
            }
        }

        revision.PropertyChanged += OnRevisionChanged;
        _contentTeardowns.Add(() => revision.PropertyChanged -= OnRevisionChanged);
        return label;
    }

    private Label CreatePlanLine(PlanViewModel plan, string property, Func<string?> readText, Color color, int fontSize)
    {
        string text = readText() ?? string.Empty;
        var label = BoundControls.Label(text, color, fontSize).EnableTextContextMenu();
        label.Visible = !string.IsNullOrWhiteSpace(text);
        void OnPlanChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != property || !GodotObject.IsInstanceValid(label)) return;
            string next = readText() ?? string.Empty;
            label.Text = next;
            label.Visible = !string.IsNullOrWhiteSpace(next);
        }

        plan.PropertyChanged += OnPlanChanged;
        _contentTeardowns.Add(() => plan.PropertyChanged -= OnPlanChanged);
        return label;
    }

    private Button CreatePlanTaskButton(string text, System.Action onPressed)
    {
        var button = new Button { Text = text, FocusMode = FocusModeEnum.None, CustomMinimumSize = new Vector2(0, 22) };
        ApplyPrimaryDarkButton(button, 10);
        button.Pressed += onPressed;
        _contentTeardowns.Add(() =>
        {
            if (GodotObject.IsInstanceValid(button)) button.Pressed -= onPressed;
        });
        return button;
    }

    /// <summary>
    /// The plan's sections and its jump button are made here; the scene has the Codex's usual sections only. Those
    /// (plan root to mutations) move into one container, so that inside a plan they can nest under the running task:
    /// plan (tasks up to the running one), the change set, then the plan's later tasks.
    /// </summary>
    private void EnsureShownPlanNodes()
    {
        if (_secShownPlan == null)
        {
            _secShownPlan = new VBoxContainer { Name = "SecShownPlan", SizeFlagsHorizontal = SizeFlags.ExpandFill };
            _secShownPlan.AddThemeConstantOverride("separation", SectionChildSpacing);
            _codexBody.AddChild(_secShownPlan);
            _codexBody.MoveChild(_secShownPlan, _secPlanRoot.GetIndex());
        }

        if (_secChangeSet == null)
        {
            int at = _secPlanRoot.GetIndex();
            _secChangeSetIndent = new MarginContainer { Name = "SecChangeSetIndent", SizeFlagsHorizontal = SizeFlags.ExpandFill };
            _secChangeSet = new PanelContainer { Name = "SecChangeSet", SizeFlagsHorizontal = SizeFlags.ExpandFill };
            var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            body.AddThemeConstantOverride("separation", _codexBody.GetThemeConstant("separation"));
            _secChangeSet.AddChild(body);
            _secChangeSetIndent.AddChild(_secChangeSet);
            _codexBody.AddChild(_secChangeSetIndent);
            _codexBody.MoveChild(_secChangeSetIndent, at);
            foreach (var section in new Control[] { _secPlanRoot, _secDefense, _secAlternatives, _secMutations })
            {
                _codexBody.RemoveChild(section);
                body.AddChild(section);
            }

            _secShownPlanTail = new VBoxContainer { Name = "SecShownPlanTail", SizeFlagsHorizontal = SizeFlags.ExpandFill };
            _secShownPlanTail.AddThemeConstantOverride("separation", SectionChildSpacing);
            _codexBody.AddChild(_secShownPlanTail);
            _codexBody.MoveChild(_secShownPlanTail, _secChangeSetIndent.GetIndex() + 1);
        }

        if (_navShownPlanBtn == null)
        {
            _navShownPlanBtn = new Button { Name = "NavShownPlanBtn", FocusMode = FocusModeEnum.None };
            var bar = _navPlanRootBtn.GetParent();
            bar.AddChild(_navShownPlanBtn);
            bar.MoveChild(_navShownPlanBtn, _navPlanRootBtn.GetIndex());
            ApplyPlanNavButton(_navShownPlanBtn);
            WireButton(_navShownPlanBtn, () => SmoothScrollToControl(_secShownPlan));
        }
    }
}
