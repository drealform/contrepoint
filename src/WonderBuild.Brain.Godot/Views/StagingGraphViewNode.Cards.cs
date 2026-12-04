using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Brain.Godot.Views.Components;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using Godot;
using QuikGraph;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Card builders for plan root, challenges, alternatives and file groups.
/// </summary>
public partial class StagingGraphViewNode
{
    private Control BuildVertexCard(IStagingVertex vertex, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        return vertex switch
        {
            AskResponseVertex ask => BuildAskCard(ask, palette, brushes, minWidth),
            PlanGoalVertex planGoal => BuildPlanGoalCard(planGoal, palette, brushes, minWidth),
            PlanTaskVertex planTask => BuildPlanTaskCard(planTask, palette, brushes, minWidth),
            ChangeSetRootVertex planRoot => BuildPlanRootCard(planRoot, palette, brushes, minWidth),
            ChallengesHubVertex chHub => BuildChallengesHubCard(chHub, palette, brushes, minWidth),
            ChallengeVertex ch => BuildChallengeCard(ch, palette, brushes, minWidth),
            AlternativesHubVertex altHub => BuildAlternativesHubCard(altHub, palette, brushes, minWidth),
            AlternativeVertex alt => BuildAlternativeCard(alt, palette, brushes, minWidth),
            FileGroupVertex fg => BuildFileGroupCard(fg, palette, brushes, minWidth),
            MutationVertex mut => BuildMutationCard(mut, palette, brushes, minWidth),
            ArchSubsystemVertex archSub => BuildArchSubsystemCard(archSub, palette, brushes, minWidth),
            ArchGroupVertex archGroup => BuildArchGroupCard(archGroup, palette, brushes, minWidth),
            ArchStepVertex archStep => BuildArchStepCard(archStep, palette, brushes, minWidth),
            ArchPortalVertex archPortal => BuildArchPortalCard(archPortal, palette, brushes, minWidth),
            ArchStructuralFileVertex archFile => BuildArchStructuralFileCard(archFile, palette, brushes, minWidth),
            ArchFolderLabelVertex archFolder => BuildArchFolderLabelCard(archFolder, brushes),
            ArchGhostVertex archGhost => BuildArchGhostCard(archGhost, palette, brushes, minWidth),
            ArchLaneTitleVertex archLane => BuildArchLaneTitleCard(archLane, brushes),
            ArchFlowCardVertex archFlow => BuildArchFlowCard(archFlow, palette, brushes),
            ArchRoomLinkVertex archRoomLink => BuildArchRoomLinkCard(archRoomLink, palette, brushes),
            _ => BuildGenericCard(vertex, palette, brushes, minWidth)
        };
    }

    // ================= PLAN ROOT (SOL / CENTRAL LUMINARY) =================
    private Control BuildPlanRootCard(ChangeSetRootVertex root, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        var border = root.IsRead || root.IsDone ? brushes.AccentSuccess : brushes.TaskRootBorder;
        float thickness = root.IsRead ? 3.5f : (root.IsDone ? 2.5f : 2.0f);
        var card = CreatePlateCard(palette, brushes, minWidth, brushes.SurfaceBackground, border, thickness, 12, 12, root.IsRead);
        var vbox = CreateCardVBox(card);

        if (root.IsDraft)
        {
            vbox.AddChild(CreateBanner(
                brushes, brushes.WarningBadgeBackground, brushes.AccentWarning,
                "⚗", brushes.AccentWarning, "ARCHITECTURAL STRATEGY STREAMED — Compiling Mutation DAG...", brushes.AccentWarning, 10, false));
        }

        if (root.HasIncompleteContext)
        {
            vbox.AddChild(CreateBanner(
                brushes, brushes.WarningBadgeBackground, brushes.WarningBadgeBorder,
                "⚠", brushes.WarningBadgeIcon, root.WarningBadgeText, brushes.WarningBadgeText, 11, false));
        }

        if (root.IsDone)
        {
            vbox.AddChild(CreateBanner(
                brushes, brushes.RecommendedBadgeBackground, brushes.AccentSuccess,
                string.Empty, brushes.AccentSuccess, "✓ PLAN COMPLETED — ALL MUTATIONS APPLIED", brushes.AccentSuccess, 11, true));
        }

        var (cartouche, row) = CreateCartoucheRow(brushes);
        row.AddChild(StagingGraphStyleKit.CreateLabel("☉", brushes.GoldSolar, 14, GodotFonts.Bold));
        row.AddChild(CreateExpandingTitle(root.DisplayTitle, brushes.GoldSolar, 13, GodotFonts.Bold));

        // Quick Ask about the change set as a whole: a discreet icon (none on a saved change set)
        if (root.AskCommand != null)
        {
            var ask = CreateCommandButton("?", root.AskCommand, null, HeaderButtonHeight, 11).WithAutomationId("Graph.ChangeSet.QuickAsk");
            StagingGraphStyleKit.ApplySecondaryButton(ask, brushes, 7, 0);
            ask.AddThemeFontOverride("font", GodotFonts.Bold);
            ask.TooltipText = "Quick Ask about this change set: a question on the side, not saved";
            row.AddChild(ask);
        }

        if (root.HasHydratedFiles && root.ShowHydrationFilesCommand != null)
        {
            var hydrationButton = CreateCommandButton(root.HydratedFilesBadgeText, root.ShowHydrationFilesCommand, null, HeaderButtonHeight, 10).WithAutomationId("Graph.ChangeSet.HydratedFiles");
            StagingGraphStyleKit.ApplySecondaryButton(hydrationButton, brushes, 8, 1);
            hydrationButton.AddThemeFontOverride("font", GodotFonts.Bold);
            hydrationButton.TooltipText = "View workspace files hydrated into LLM context";
            row.AddChild(hydrationButton);
        }

        if (root.CanLoadUnloaded && root.LoadUnloadedMutationsCommand != null)
        {
            var loadButton = CreateCommandButton(root.UnloadedMutationsButtonText, root.LoadUnloadedMutationsCommand, null, HeaderButtonHeight, 10).WithAutomationId("Graph.ChangeSet.LoadChanges");
            ApplyPrimaryAccentButton(loadButton, brushes);
            loadButton.TooltipText = "Load and synthesize all currently unloaded mutations in the active alternative.";
            row.AddChild(loadButton);
        }

        if (root.IsDone)
        {
            row.AddChild(StagingGraphStyleKit.CreateStatusChipLabel("✓ DONE", brushes.RecommendedBadgeBackground, brushes.AccentSuccess, 11));
        }

        row.AddChild(StagingGraphStyleKit.CreateMetaChipLabel(
            root.GlobalChallengeLevel, brushes.NodePlateDivider, brushes.AccentLight, 11, GodotFonts.SemiBold));
        vbox.AddChild(cartouche);

        if (!string.IsNullOrWhiteSpace(root.ArchitecturalNotes))
        {
            var notes = CreateWrappedLabel(root.ArchitecturalNotes, brushes.TextPrimary, UserSettings.DefaultGraphDescriptionFontSize, ResolveDescriptionFont(root.DescriptionFontFamily));
            notes.AddThemeConstantOverride("line_spacing", 3);
            vbox.AddChild(notes);
        }

        // Where this change set lands on the architecture map (redrawn with the card: any root change rebuilds it).
        AddArchImpactLine(vbox, root, brushes);

        if (root.OffersRevision) vbox.AddChild(BuildRevisionRow(root.Revision!, brushes));

        SubscribeVertexRefresh(root);
        return card;
    }

    /// <summary>
    /// The change set's revision note and Revise, offered while the change set has changes left to apply. Closed behind
    /// "Revise…"; Push back on a challenge opens it with the challenge in the note. The note is typed here and lives on
    /// its own object, so typing never rebuilds the card; opening or closing it does (the card changes size).
    /// </summary>
    private Control BuildRevisionRow(ChangeSetRevisionNote revision, StagingGraphBrushSet brushes)
    {
        void OnRevisionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ChangeSetRevisionNote.IsOpen))
            {
                _focusRevisionNote = revision.IsOpen;
                QueueRebuild();
            }
        }

        revision.PropertyChanged += OnRevisionChanged;
        _cardTeardowns.Add(() => revision.PropertyChanged -= OnRevisionChanged);

        if (!revision.IsOpen)
        {
            var open = CreateCommandButton("Revise…", revision.OpenCommand, null, HeaderButtonHeight, 10).WithAutomationId("Graph.ChangeSet.OpenRevision");
            StagingGraphStyleKit.ApplySecondaryButton(open, brushes, 8, 1);
            open.TooltipText = "Run this task again with a note on what should change";
            open.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
            return open;
        }

        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        var note = new LineEdit
        {
            Text = revision.Note,
            PlaceholderText = "Note for a revision: what should change in this change set",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        LineEdit.TextChangedEventHandler onNote = text => revision.Note = text;
        note.TextChanged += onNote;
        note.TreeExiting += () => note.TextChanged -= onNote;
        row.AddChild(note);

        // A note filled from elsewhere (Push back on a challenge) shows here; the user's own typing already matches.
        void OnNoteChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(ChangeSetRevisionNote.Note) || !IsInstanceValid(note) || note.Text == revision.Note) return;
            note.Text = revision.Note;
            note.CaretColumn = note.Text.Length;
            if (IsVisibleInTree()) note.GrabFocus();
        }

        revision.PropertyChanged += OnNoteChanged;
        _cardTeardowns.Add(() => revision.PropertyChanged -= OnNoteChanged);

        if (_focusRevisionNote)
        {
            _focusRevisionNote = false;
            note.CaretColumn = note.Text.Length;
            note.CallDeferred(Control.MethodName.GrabFocus);
        }

        var revise = CreateCommandButton("Revise", revision.ReviseCommand, null, HeaderButtonHeight, 10).WithAutomationId("Graph.ChangeSet.Revise");
        ApplyPrimaryAccentButton(revise, brushes);
        revise.TooltipText = "Run this task again with the note. Its changes not applied yet are replaced by the new ones.";
        FollowCanExecute(revise, revision.ReviseCommand);
        row.AddChild(revise);

        var close = CreateCommandButton("✕", revision.CloseCommand, null, HeaderButtonHeight, 10).WithAutomationId("Graph.ChangeSet.CloseRevision");
        StagingGraphStyleKit.ApplySecondaryButton(close, brushes, 6, 1);
        close.TooltipText = "Close (the note is kept)";
        row.AddChild(close);
        return row;
    }

    // ================= PROACTIVE DEFENSE HUB =================
    private Control BuildChallengesHubCard(ChallengesHubVertex hub, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        var border = hub.IsRead ? brushes.AccentSuccess : brushes.DefenseHubBorder;
        var card = CreatePlateCard(palette, brushes, minWidth, brushes.DefenseHubBackground, border, hub.IsRead ? 3.5f : 2.0f, 12, 10, hub.IsRead);
        var vbox = CreateCardVBox(card);

        var (cartouche, row) = CreateCartoucheRow(brushes);
        row.Alignment = BoxContainer.AlignmentMode.Center;
        row.AddChild(LineIconTextures.Rect(LineIcons.Shield, brushes.DefenseHubHeader));
        row.AddChild(StagingGraphStyleKit.CreateLabel("PROACTIVE DEFENSE HUB", brushes.DefenseHubHeader, 12, GodotFonts.Bold));
        row.AddChild(StagingGraphStyleKit.CreateMetaChipLabel(
            hub.TotalChallengesCount.ToString(), brushes.DefenseHubBorder, brushes.TextBright, 11, GodotFonts.Bold));
        vbox.AddChild(cartouche);

        var severityRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = MouseFilterEnum.Pass };
        severityRow.AddThemeConstantOverride("separation", 4);
        severityRow.AddChild(StagingGraphStyleKit.CreateMetaChipLabel($"Crit: {hub.CriticalCount}", brushes.BadgeComplex, brushes.TextBright, 10, GodotFonts.SemiBold));
        severityRow.AddChild(StagingGraphStyleKit.CreateMetaChipLabel($"Maj: {hub.MajorCount}", brushes.BadgeHigh, brushes.TextBright, 10, GodotFonts.SemiBold));
        severityRow.AddChild(StagingGraphStyleKit.CreateMetaChipLabel($"Min: {hub.MinorCount}", brushes.BorderMuted, brushes.TextPrimary, 10, GodotFonts.SemiBold));
        vbox.AddChild(severityRow);

        if (hub.HasCollapsedChallenges && hub.ToggleCollapsedCommand != null)
        {
            var toggle = CreateCommandButton(hub.ToggleCollapsedButtonText, hub.ToggleCollapsedCommand, null, HeaderButtonHeight, 10).WithAutomationId("Graph.Challenges.ToggleResolved");
            StagingGraphStyleKit.ApplyPrimaryButton(toggle, brushes, 10, 1);
            toggle.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
            vbox.AddChild(toggle);
        }

        SubscribeVertexRefresh(hub);
        return card;
    }

    // ================= CHALLENGE / SPARRING LEAF =================
    private Control BuildChallengeCard(ChallengeVertex challenge, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        var border = challenge.IsRead ? brushes.AccentSuccess : brushes.SparringNodeBorder;
        var card = CreatePlateCard(palette, brushes, minWidth, brushes.SparringNodeBackground, border, challenge.IsRead ? 3.5f : 1.5f, 12, 12, challenge.IsRead);
        var vbox = CreateCardVBox(card);

        var (cartouche, row) = CreateCartoucheRow(brushes);
        row.AddChild(StagingGraphStyleKit.CreateLabel("⚔", brushes.TextPrimary, 12));
        row.AddChild(StagingGraphStyleKit.CreateMetaChipLabel(
            challenge.Category, brushes.ResolveSparringCategoryBorder(challenge.Category), brushes.TextBright, 10, GodotFonts.Bold));
        row.AddChild(StagingGraphStyleKit.CreateMetaChipLabel(
            challenge.Severity.ToString(), brushes.CodeFunction, brushes.CodeFunction, 10, GodotFonts.SemiBold));
        row.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Pass });

        if (challenge.ShowsPassToTasks && challenge.TogglePassToTasksCommand != null)
        {
            row.AddChild(CreatePassToTasksPill(challenge, brushes));
        }

        if (challenge.SparCommand != null)
        {
            var spar = CreateCommandButton(challenge.SparLabel, challenge.SparCommand, null, HeaderButtonHeight, 10).WithAutomationId("Graph.Challenge.PushBack");
            StagingGraphStyleKit.ApplyPrimaryButton(spar, brushes, 8, 1);
            row.AddChild(spar);
        }

        vbox.AddChild(cartouche);

        var descriptionBox = CreateInsetPanel(brushes, brushes.CanvasBackground, brushes.BorderDark, 8, 8);
        var description = CreateWrappedLabel(
            challenge.Description, brushes.AccentWarning, UserSettings.DefaultGraphDescriptionFontSize, ResolveDescriptionFont(challenge.DescriptionFontFamily));
        description.AddThemeConstantOverride("line_spacing", 2);
        descriptionBox.AddChild(description);
        vbox.AddChild(descriptionBox);

        SubscribeVertexRefresh(challenge);
        return card;
    }

    /// <summary>
    /// A plan challenge passed to the tasks: a pill that fills when on (not a checkbox). The card is rebuilt when the
    /// choice changes (SubscribeVertexRefresh), so the pill is styled for the current state only.
    /// </summary>
    private Button CreatePassToTasksPill(ChallengeVertex challenge, StagingGraphBrushSet brushes)
    {
        var pill = CreateCommandButton(challenge.PassToTasksLabel, challenge.TogglePassToTasksCommand!, null, HeaderButtonHeight, 10).WithAutomationId("Graph.Challenge.PassToTasks");
        pill.TooltipText = challenge.PassToTasksTooltip;
        pill.FocusMode = FocusModeEnum.None;
        pill.MouseDefaultCursorShape = CursorShape.PointingHand;
        pill.Disabled = !challenge.CanChangePassToTasks;

        const int radius = 11;
        bool on = challenge.IsPassedToTasks;
        var background = on ? brushes.AccentSuccess : new Color(0, 0, 0, 0);
        var border = on ? brushes.AccentSuccess : brushes.BorderMuted;
        var foreground = on ? brushes.CanvasBackground : brushes.TextPrimary;
        GodotStyleFactory.ApplyButtonStates(
            pill,
            GodotStyleFactory.CreateBox(background, border, radius, 10, 1, 1),
            GodotStyleFactory.CreateBox(on ? background.Lightened(0.08f) : background, brushes.AccentSuccess, radius, 10, 1, 1),
            GodotStyleFactory.CreateBox(on ? background.Darkened(0.12f) : brushes.AccentSuccess.Darkened(0.6f), brushes.AccentSuccess, radius, 10, 1, 1),
            GodotStyleFactory.CreateBox(background, border, radius, 10, 1, 1),
            foreground,
            on ? foreground : brushes.TextBright,
            foreground,
            on ? GodotFonts.Bold : GodotFonts.SemiBold);
        return pill;
    }

    // ================= ALTERNATIVES HUB =================
    private Control BuildAlternativesHubCard(AlternativesHubVertex hub, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        var border = hub.IsRead || hub.IsDone ? brushes.AccentSuccess : brushes.AlternativesHubBorder;
        float thickness = hub.IsRead ? 3.5f : (hub.IsDone ? 2.5f : 2.0f);
        var card = CreatePlateCard(palette, brushes, minWidth, brushes.AlternativesHubBackground, border, thickness, 12, 10, hub.IsRead);
        var vbox = CreateCardVBox(card);

        var (cartouche, row) = CreateCartoucheRow(brushes);
        row.Alignment = BoxContainer.AlignmentMode.Center;
        row.AddChild(StagingGraphStyleKit.CreateLabel("☿", brushes.AlternativesHubHeader, 14));
        row.AddChild(StagingGraphStyleKit.CreateLabel("STRATEGY & ALTERNATIVES", brushes.AlternativesHubHeader, 12, GodotFonts.Bold));
        row.AddChild(StagingGraphStyleKit.CreateMetaChipLabel(
            hub.TotalAlternativesCount.ToString(), brushes.AlternativesHubBorder, brushes.TextBright, 11, GodotFonts.Bold));
        vbox.AddChild(cartouche);

        if (!string.IsNullOrWhiteSpace(hub.RecommendedTitle))
        {
            var recommended = StagingGraphStyleKit.CreateLabel($"Recommended: {hub.RecommendedTitle}", brushes.AccentLight, 11, GodotFonts.SemiBold);
            recommended.HorizontalAlignment = HorizontalAlignment.Center;
            recommended.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            recommended.ClipText = true;
            vbox.AddChild(recommended);
        }

        if (hub.IsDone)
        {
            var done = StagingGraphStyleKit.CreateStatusChipLabel("✓ DONE — STRATEGY APPLIED", brushes.RecommendedBadgeBackground, brushes.AccentSuccess, 11, 12, 4);
            done.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
            vbox.AddChild(done);
        }

        if (hub.ToggleCommand != null)
        {
            var toggle = CreateCommandButton(hub.ToggleButtonText, hub.ToggleCommand, null, HeaderButtonHeight, 10).WithAutomationId("Graph.Alternatives.Toggle");
            StagingGraphStyleKit.ApplyPrimaryButton(toggle, brushes, 10, 1);
            toggle.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
            vbox.AddChild(toggle);
        }

        SubscribeVertexRefresh(hub);
        return card;
    }

    // ================= ALTERNATIVE BRANCH NODE =================
    private Control BuildAlternativeCard(AlternativeVertex alt, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        bool emphasized = alt.IsSelected || alt.IsDone;
        var border = alt.IsRead || emphasized ? brushes.AccentSuccess : brushes.BorderMuted;
        float thickness = alt.IsRead ? 3.5f : (emphasized ? 2.5f : 1.5f);
        var card = CreatePlateCard(palette, brushes, minWidth, brushes.PanelBackground, border, thickness, 10, 10, alt.IsRead);
        var vbox = CreateCardVBox(card);

        var (cartouche, row) = CreateCartoucheRow(brushes, 6, 4);
        row.AddChild(StagingGraphStyleKit.CreateLabel("☿", brushes.BrassBright, 11, GodotFonts.Bold));
        row.AddChild(CreateExpandingTitle(alt.Title, brushes.TextBright, 12, GodotFonts.SemiBold));

        if (alt.IsRecommended)
        {
            row.AddChild(CreateBorderedBadge(brushes, "RECOMMENDED", brushes.RecommendedBadgeBackground, brushes.AccentSuccess, brushes.AccentSuccess, 4, 1));
        }

        row.AddChild(alt.IsSelected
            ? CreateBorderedBadge(brushes, "● ACTIVE BRANCH", brushes.RecommendedBadgeBackground, brushes.AccentSuccess, brushes.AccentSuccess, 6, 2, 2)
            : CreateBorderedBadge(brushes, "○ INACTIVE BRANCH", brushes.ControlDarkBackground, brushes.BorderMuted, brushes.TextMuted, 6, 2));
        vbox.AddChild(cartouche);

        if (!string.IsNullOrWhiteSpace(alt.Description))
        {
            var description = CreateWrappedLabel(alt.Description, brushes.TextSecondary, UserSettings.DefaultGraphDescriptionFontSize, ResolveDescriptionFont(alt.DescriptionFontFamily));
            description.HorizontalAlignment = HorizontalAlignment.Fill;
            vbox.AddChild(description);
        }

        if (!string.IsNullOrWhiteSpace(alt.Tradeoffs))
        {
            vbox.AddChild(CreateWrappedLabel($"⚖ Tradeoffs: {alt.Tradeoffs}", brushes.TextMuted, 11));
        }

        vbox.AddChild(BuildAlternativeActionRow(alt, brushes));
        SubscribeVertexRefresh(alt);
        return card;
    }

    private HBoxContainer BuildAlternativeActionRow(AlternativeVertex alt, StagingGraphBrushSet brushes)
    {
        var actionRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        actionRow.AddThemeConstantOverride("separation", 4);

        if (alt.ToggleSubTreeCommand != null)
        {
            var toggle = CreateCommandButton(alt.ToggleSubTreeButtonText, alt.ToggleSubTreeCommand, null, 24, 11).WithAutomationId("Graph.Alternative.ToggleChanges");
            StagingGraphStyleKit.ApplySecondaryButton(toggle, brushes, 8, 0);
            actionRow.AddChild(toggle);
        }

        actionRow.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Pass });

        if (alt.IsLoading)
        {
            actionRow.AddChild(new StagingGraphSpinnerArc(brushes.AccentWarning, Mathf.Pi * 0.5f, 12.0f));
            actionRow.AddChild(StagingGraphStyleKit.CreateLabel("Synthesizing...", brushes.AccentWarning, 11, GodotFonts.SemiBold));
        }
        else if (alt.IsDone)
        {
            actionRow.AddChild(StagingGraphStyleKit.CreateStatusChipLabel("✓ DONE", brushes.RecommendedBadgeBackground, brushes.AccentSuccess, 11, 10, 3));
        }
        else if (alt.IsSelected)
        {
            actionRow.AddChild(StagingGraphStyleKit.CreateStatusChipLabel("✓ Active", brushes.SelectedBadgeBackground, brushes.AccentSuccess, 11, 8, 3));
        }
        else if (alt.LoadCommand != null)
        {
            var load = alt.IsLoaded
                ? CreateCommandButton("Switch to this Branch", alt.LoadCommand, null, 24, 11)
                : CreateCommandButton("Load", alt.LoadCommand, null, 24, 12);
            load.TooltipText = alt.IsLoaded
                ? "Switch visual focus to this already synthesized alternative."
                : "Load and synthesize this architectural alternative.";
            StagingGraphStyleKit.ApplyPrimaryButton(load, brushes, 10, 0);
            actionRow.AddChild(load.WithAutomationId("Graph.Alternative.Load"));
        }

        return actionRow;
    }

    // ================= FILE GROUP (PLANETARY SPHERE) =================
    private Control BuildFileGroupCard(FileGroupVertex fg, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        var border = fg.IsRead ? brushes.AccentSuccess : (fg.IsBranchActive ? brushes.FileNodeBorder : brushes.BorderMuted);
        float thickness = fg.IsRead ? 3.5f : (fg.IsBranchActive ? 2.0f : 1.5f);
        var card = CreatePlateCard(palette, brushes, minWidth, brushes.PanelBackground, border, thickness, 8, 6, fg.IsRead);
        card.AddChild(new ThreadStripeOverlay(GodotStyleFactory.ParseHex(fg.ThreadColorHex)));
        var vbox = CreateCardVBox(card);

        var (cartouche, row) = CreateCartoucheRow(brushes);
        row.AddChild(StagingGraphStyleKit.CreateLabel("♁", brushes.FileNodeTitle, 13, GodotFonts.Bold));
        var title = CreateExpandingTitle(fg.DisplayTitle, brushes.FileNodeTitle, 13, GodotFonts.Bold);
        title.TooltipText = fg.DisplayTitle;
        row.AddChild(title);

        if (fg.HasRejectedMutations && fg.ToggleRejectedCommand != null)
        {
            var toggle = CreateCommandButton(fg.ToggleRejectedButtonText, fg.ToggleRejectedCommand, null, 20, 10).WithAutomationId("Graph.File.ToggleRejectedChanges");
            StagingGraphStyleKit.ApplyPrimaryButton(toggle, brushes, 6, 1);
            row.AddChild(toggle);
        }

        if (!fg.IsBranchActive)
        {
            row.AddChild(StagingGraphStyleKit.CreateMetaChipLabel("INACTIVE PROPOSAL FILE", brushes.BorderMuted, brushes.TextMuted, 9, GodotFonts.Bold));
        }

        vbox.AddChild(cartouche);

        if (!string.IsNullOrWhiteSpace(fg.FilePath))
        {
            var path = StagingGraphStyleKit.CreateLabel(fg.FilePath, brushes.CodeComment, 11, GodotFonts.Mono);
            path.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            path.ClipText = true;
            path.TooltipText = fg.FilePath;
            path.EnableTextContextMenu();
            path.MouseFilter = MouseFilterEnum.Pass;
            vbox.AddChild(path);
        }

        // Outside the scope the run was given: a muted hint, never a block (the user decides at Apply).
        if (fg.IsOutsideScope)
        {
            var outside = CreateWrappedLabel($"◇ {fg.OutsideScopeText}", brushes.TextMuted, 10, GodotFonts.Italic);
            outside.MouseFilter = MouseFilterEnum.Pass;
            vbox.AddChild(outside);
        }

        AddArchContextChips(vbox, fg.ArchContextChips, brushes);

        ApplyPlateOpacity(card, fg.IsBranchActive ? 1.0f : 0.75f);
        SubscribeVertexRefresh(fg);
        FollowArchDimming(fg, card);
        FollowArchLocated(fg, card, brushes);
        return card;
    }

    // ================= MUTATION VERTEX =================
}
