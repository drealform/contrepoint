using WonderBuild.Brain.Godot.Views.Components;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Card builders for mutation vertices: header, code view and footer.
/// </summary>
public partial class StagingGraphViewNode
{
    private Control BuildMutationCard(MutationVertex mut, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        var (border, thickness) = ResolveMutationBorder(mut, brushes);
        bool showsDetail = mut.ShowsDetail;
        int padX = showsDetail ? 14 : 9;
        int padY = showsDetail ? 14 : 7;
        // The card's hover summary (target, file, status, first lines of anchor and code); chips and buttons keep their own.
        var card = CreatePlateCard(palette, brushes, minWidth, brushes.SurfaceBackground, border, thickness, padX, padY, mut.IsRead,
            new MutationTipPanel { TipSource = () => mut.CardTip }, glow: ResolveMutationGlow(mut, brushes));
        card.TooltipText = mut.CardTip.ToString();
        card.AddChild(new ThreadStripeOverlay(GodotStyleFactory.ParseHex(mut.FileColorHex)));
        var vbox = CreateCardVBox(card);

        vbox.AddChild(BuildMutationHeader(mut, brushes, showsDetail));

        if (mut.ShowDiscardedPrerequisiteAlert)
        {
            string warning = string.IsNullOrWhiteSpace(mut.DiscardedPrerequisiteWarning)
                ? "Prerequisite discarded: anchor or symbol context may drift"
                : mut.DiscardedPrerequisiteWarning;
            var alert = CreateBanner(
                brushes, brushes.RejectedBadgeBackground, brushes.AccentDanger,
                "⚠", brushes.AccentDanger, warning, brushes.RejectedBadgeText, 10, false, 1);
            vbox.AddChild(alert);
        }

        // An open Manual change it needs, or a member an earlier plan task changed too: a hint, nothing is locked.
        if (mut.HasApplyHint)
        {
            vbox.AddChild(CreateWrappedLabel(mut.ApplyHint!, brushes.AccentWarning, 10)
                .WithAutomationId("Graph.Change.ApplyHint"));
        }

        if (mut.HasDescription)
        {
            var description = CreateWrappedLabel(mut.Description, brushes.TextPrimary, 11);
            description.AddThemeConstantOverride("line_spacing", 2);
            vbox.AddChild(description);
        }

        if (showsDetail)
        {
            if (mut.HasCardErrorDetails)
            {
                vbox.AddChild(CreateWrappedLabel(mut.ErrorMessage!, brushes.AccentDanger, 10));
            }

            if (mut.HasSearchAnchor)
            {
                vbox.AddChild(BuildSearchAnchorBox(mut, brushes));
            }

            if (mut.ShowsCode)
            {
                vbox.AddChild(BuildMutationCodeView(mut, palette, brushes));
            }
            else if (mut.Steps is { } steps)
            {
                var box = CreateInsetPanel(brushes, brushes.CodeEditorBackground, brushes.CodeEditorBorder, 8, 6);
                box.AddChild(ManualStepsList.Create(steps.CardLines, 12, _cardTeardowns.Add));
                vbox.AddChild(box);
                if (steps.HasHiddenOnCard && mut.InspectCommand != null)
                {
                    var hidden = CreateCommandButton(steps.HiddenOnCardText, mut.InspectCommand, mut, 22, 11).WithAutomationId("Graph.Change.HiddenSteps");
                    StagingGraphStyleKit.ApplySecondaryButton(hidden, brushes, 8, 0);
                    vbox.AddChild(hidden);
                }
            }

            vbox.AddChild(BuildMutationFooter(mut, card, brushes));
        }

        if (!mut.IsBranchActive)
        {
            ApplyPlateOpacity(card, 0.75f);
        }

        SubscribeMutationVertexEvents(mut);
        return card;
    }

    private static Color? ResolveMutationGlow(MutationVertex mut, StagingGraphBrushSet brushes)
    {
        if (!mut.IsBranchActive) return null;
        if (mut.IsArmed) return brushes.MutationArmedBorder;
        return mut.IsOffered ? brushes.PrimaryButtonBorder : null;
    }

    private static (Color Border, float Thickness) ResolveMutationBorder(MutationVertex mut, StagingGraphBrushSet brushes)
    {
        // Ready (code loaded, not applied yet) takes the theme's ready colour; green is kept for applied.
        var border = mut.IsLoaded ? brushes.MutationReadyBorder : brushes.BorderMuted;
        float thickness = 2.0f;

        switch (mut.State)
        {
            case MutationState.Applied:
                border = brushes.AccentSuccess;
                thickness = 2.0f;
                break;
            case MutationState.Conflict:
                border = brushes.MutationConflictBorder;
                thickness = 3.0f;
                break;
            case MutationState.Error:
                border = brushes.AccentDanger;
                thickness = 2.5f;
                break;
        }

        if (mut.IsRead)
        {
            border = brushes.AccentSuccess;
            thickness = 3.5f;
        }

        // Offered by the strip after an apply, not armed yet: the colour of the NEXT chip and the Arm button.
        if (mut.IsOffered)
        {
            border = brushes.PrimaryButtonBorder;
            thickness = 3.0f;
        }

        // Armed (Active or Copied) wins over Read (selected): the theme's armed colour, apart from Ready and Next.
        if (mut.IsArmed)
        {
            border = brushes.MutationArmedBorder;
            thickness = 3.0f;
        }

        if (!mut.IsBranchActive)
        {
            border = brushes.BorderMuted;
            thickness = 1.5f;
        }

        return (border, thickness);
    }

    private PanelContainer BuildMutationHeader(MutationVertex mut, StagingGraphBrushSet brushes, bool showsDetail)
    {
        var cartouche = new PanelContainer { MouseFilter = MouseFilterEnum.Pass };
        cartouche.AddThemeStyleboxOverride("panel", StagingGraphStyleKit.CreateCartouche(brushes, 6, 4));
        var row = CreateMutationHeaderRow();
        var chipRow = CreateMutationHeaderRow();
        var statusRow = CreateMutationHeaderRow();
        // Place in the change queue (the order Dagaz walks and the changes are applied in); the glyph when it has none
        if (mut.HasQueuePosition)
        {
            var order = StagingGraphStyleKit.CreateStatusChipLabel(mut.QueuePosition.ToString(), brushes.BrassBright, GodotStyleFactory.ParseHex("#0B0D1F"), 11, padX: 6, padY: 1);
            order.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(brushes.BrassBright, brushes.BrassBright, 10, 6, 1, 0));
            order.TooltipText = $"Apply order: {mut.QueuePosition}";
            row.AddChild(order);
        }
        else
        {
            row.AddChild(StagingGraphStyleKit.CreateLabel("✧", brushes.BrassBright, 12, GodotFonts.Bold));
        }

        // The user's bookmark (one per task, or per plan while a plan is shown)
        if (mut.IsBookmarked)
        {
            row.AddChild(new BookmarkGlyph(brushes.AccentWarning).WithAutomationId("Graph.Change.BookmarkSign"));
        }

        // No tooltip of its own: the card's summary tooltip names the full symbol.
        var symbol = CreateExpandingTitle(mut.TargetSymbol, brushes.TextBright, 13, GodotFonts.SemiBold);
        row.AddChild(symbol);

        if (mut.HasAdjustment)
        {
            chipRow.AddChild(CreateAdjustedBadge(mut, brushes));
        }

        AddMutationHeaderChips(mut, brushes, chipRow);
        AddMutationStatus(mut, brushes, statusRow);
        if (mut.ShowsCompactArm && mut.ApproveCommand != null)
        {
            var arm = CreateCommandButton($"{SymbolGlyphs.Locate} Arm", mut.ApproveCommand, mut, HeaderButtonHeight, 10)
                .WithAutomationId("Graph.Change.CompactArm");
            arm.Disabled = !mut.CanArm;
            arm.TooltipText = $"{mut.ArmToolTip} ({WonderBuild.Presentation.ViewModels.Components.ActiveArmingHudViewModel.ArmNextShortcutText})";
            StagingGraphStyleKit.ApplyPrimaryButton(arm, brushes, padX: 8, padY: 0);
            statusRow.AddChild(arm);
        }
        // No toggle while the state forces the detail open (armed, conflict, error): there is nothing to collapse.
        if (mut.IsDetailExpanded || !showsDetail)
        {
            statusRow.AddChild(CreateDetailToggleButton(mut, brushes));
        }

        cartouche.AddChild(new ChangeCardHeader(row, symbol, chipRow, statusRow));
        return cartouche;
    }

    private Button CreateAdjustedBadge(MutationVertex mutation, StagingGraphBrushSet brushes)
    {
        var command = mutation.ViewRawOutputCommand
            ?? throw new InvalidOperationException("An adjusted change must have a raw output command.");
        var badge = CreateCommandButton("≈", command, null, HeaderButtonHeight, 13)
            .WithAutomationId("Graph.Change.ViewRawOutput", "Adjusted by the tool: view raw model output");
        badge.TooltipText = mutation.AdjustmentToolTip;
        badge.AddThemeFontOverride("font", GodotFonts.Bold);
        StagingGraphStyleKit.ApplySecondaryButton(badge, brushes, padX: 4, padY: 0, foreground: brushes.TextMuted);
        return badge;
    }

    private static HBoxContainer CreateMutationHeaderRow()
    {
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        row.AddThemeConstantOverride("separation", 4);
        return row;
    }

    private static void AddMutationHeaderChips(MutationVertex mut, StagingGraphBrushSet brushes, HBoxContainer row)
    {
        var (scopeBorder, scopeText) = ResolveScopeBadgeColors(mut, brushes);
        row.AddChild(StagingGraphStyleKit.CreateMetaChipLabel(mut.SymbolScopeBadge, scopeBorder, scopeText, 9, GodotFonts.Bold));

        // The state in words, not by colour alone.
        if (mut.IsArmed)
        {
            var armedChip = StagingGraphStyleKit.CreateMetaChipLabel("◉ ARMED", brushes.MutationArmedBorder, brushes.MutationArmedBorder, 9, GodotFonts.Bold)
                .WithAutomationId("Graph.Change.ArmedChip");
            armedChip.TooltipText =
                $"Armed: copy or edit it in the editor and save, or Mark Done; Space goes to it, D disarms, M marks it done, X rejects it";
            row.AddChild(armedChip);
        }

        if (mut.IsNextToApply)
        {
            var nextChip = StagingGraphStyleKit.CreateMetaChipLabel("NEXT", brushes.PrimaryButtonBorder, brushes.TextBright, 9, GodotFonts.Bold)
                .WithAutomationId("Graph.Change.NextChip");
            nextChip.TooltipText = mut.NextChipToolTip;
            row.AddChild(nextChip);
        }

        // Where the user stopped in a Manual change ("step 3 of 5"), readable on the collapsed card.
        if (mut.Steps is { HasProgress: true } marked)
        {
            var progress = StagingGraphStyleKit.CreateMetaChipLabel(marked.ProgressText, brushes.AccentWarning, brushes.AccentWarning, 9, GodotFonts.Bold)
                .WithAutomationId("Graph.Change.ResumeStepChip");
            progress.TooltipText = "You marked this step to continue from";
            row.AddChild(progress);
        }

        if (mut.IsRejected)
        {
            row.AddChild(StagingGraphStyleKit.CreateMetaChipLabel("REJECTED", brushes.RejectedBadgeBorder, brushes.RejectedBadgeText, 9, GodotFonts.Bold));
        }

        if (!mut.IsBranchActive)
        {
            row.AddChild(StagingGraphStyleKit.CreateMetaChipLabel("○ INACTIVE PROPOSAL", brushes.BorderMuted, brushes.TextMuted, 9, GodotFonts.Bold));
        }

        if (mut.HasKind)
        {
            var kindColor = GodotStyleFactory.ParseHex(mut.KindColorHex, brushes.TextMuted);
            var kindChip = StagingGraphStyleKit.CreateMetaChipLabel(mut.KindBadgeText, kindColor, kindColor, 9, GodotFonts.Bold);
            kindChip.TooltipText = mut.KindToolTip;
            row.AddChild(kindChip);
        }
        var challenge = StagingGraphStyleKit.CreateMetaChipLabel(
            mut.CardChallengeBadge, brushes.ResolveChallengeLevelBorder(mut.ChallengeLevel), brushes.TextPrimary, 9, GodotFonts.Bold);
        challenge.TooltipText = mut.ChallengeLevel;
        challenge.AccessibilityName = mut.ChallengeLevel;
        row.AddChild(challenge);

        // Need lines folded away (more than three into the card): pointing at the card shows them.
        if (mut.HasFoldedNeeds)
        {
            var folded = StagingGraphStyleKit.CreateMetaChipLabel(mut.FoldedNeedsText!, brushes.BorderMuted, brushes.TextMuted, 9, GodotFonts.Bold)
                .WithAutomationId("Graph.Change.FoldedNeedsChip");
            folded.TooltipText = mut.FoldedNeedsToolTip;
            row.AddChild(folded);
        }
    }

    private static void AddMutationStatus(MutationVertex mut, StagingGraphBrushSet brushes, HBoxContainer row)
    {
        if (mut.IsSynthesizing)
        {
            row.AddChild(new StagingGraphSpinnerArc(brushes.AccentWarning, Mathf.Pi * 0.5f, 12.0f));
        }

        // READY takes the theme's ready colour (the card border's); other states keep their own.
        var statusChip = StagingGraphStyleKit.CreateStatusChipLabel(
            mut.CardStatusBadge,
            // A light theme draws the other states as a pale tint with dark text, not their dark-canvas blocks (StatusChipColors).
            mut.IsReadyStatus ? brushes.MutationReadyChipBackground : GodotStyleFactory.ParseHex(WpfColors.IsLightTheme ? mut.StatusBadgeLightBrushHex : mut.StatusBadgeBrushHex),
            mut.IsReadyStatus ? brushes.MutationReadyBorder : GodotStyleFactory.ParseHex(WpfColors.IsLightTheme ? mut.StatusBadgeLightForegroundHex : mut.StatusBadgeForegroundHex),
            10);
        statusChip.TooltipText = mut.StatusBadgeToolTip;
        row.AddChild(statusChip);
    }

    private Button CreateDetailToggleButton(MutationVertex mut, StagingGraphBrushSet brushes)
    {
        var toggle = CreateCommandButton(mut.ToggleDetailText, mut.ToggleDetailCommand, null, HeaderButtonHeight, 11).WithAutomationId("Graph.Change.ToggleDetails");
        toggle.TooltipText = mut.IsDetailExpanded ? "Hide code and actions" : "Show code and actions";
        toggle.CustomMinimumSize = new Vector2(HeaderButtonHeight, HeaderButtonHeight);
        toggle.MouseFilter = MouseFilterEnum.Stop;
        StagingGraphStyleKit.ApplySecondaryButton(toggle, brushes, 4, 0);
        return toggle;
    }

    private static (Color Border, Color Text) ResolveScopeBadgeColors(MutationVertex mut, StagingGraphBrushSet brushes)
    {
        if (mut.IsDeleteAction) return (brushes.ScopeBadgeDeleteBorder, brushes.ScopeBadgeDeleteText);
        if (mut.IsCreateFile) return (brushes.ScopeBadgeCreateBorder, brushes.ScopeBadgeCreateText);
        if (!mut.ReplacesEntireSymbol) return (brushes.ScopeBadgeSurgicalBorder, brushes.ScopeBadgeSurgicalBorder);
        return (brushes.ScopeBadgeFullSymbolBorder, brushes.ScopeBadgeFullSymbolText);
    }

    private static PanelContainer BuildSearchAnchorBox(MutationVertex mut, StagingGraphBrushSet brushes)
    {
        var box = CreateInsetPanel(brushes, brushes.MutationAnchorBackground, brushes.BorderDark, 8, 5);
        box.TooltipText = mut.SearchAnchor;

        var stack = new VBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        stack.AddThemeConstantOverride("separation", 2);
        stack.AddChild(StagingGraphStyleKit.CreateLabel("TARGET ANCHOR / METHOD SIGNATURE:", brushes.TextSubtleLabel, 9, GodotFonts.Bold));

        var anchor = StagingGraphStyleKit.CreateLabel(mut.SearchAnchorDisplay, brushes.CodeComment, 11, GodotFonts.Mono);
        anchor.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        anchor.ClipText = true;
        anchor.TooltipText = mut.SearchAnchor;
        anchor.EnableTextContextMenu(() => mut.SearchAnchor);
        anchor.MouseFilter = MouseFilterEnum.Pass;
        stack.AddChild(anchor);

        box.AddChild(stack);
        return box;
    }

    private static CodeEdit BuildMutationCodeView(MutationVertex mut, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes)
    {
        var highlighter = new GodotColorCodeHighlighter();
        highlighter.ConfigureForCode(mut.DisplayCode, mut.FilePath, palette.Theme);

        var codePreview = new CodeEdit
        {
            Text = mut.DisplayCode,
            Editable = false,
            CustomMinimumSize = new Vector2(0, 130),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            GuttersDrawLineNumbers = true,
            SyntaxHighlighter = highlighter
        };
        codePreview.SetAppFontSize(11);
        GodotStyleFactory.ApplyCodeEditTheme(codePreview);

        var editorBox = StagingGraphStyleKit.CreateInset(brushes, brushes.CodeEditorBackground, brushes.CodeEditorBorder, 6, 6);
        codePreview.AddThemeStyleboxOverride("normal", editorBox);
        codePreview.AddThemeStyleboxOverride("read_only", editorBox);
        codePreview.AddThemeColorOverride("background_color", brushes.CodeEditorBackground);
        codePreview.AddThemeFontOverride("font", GodotFonts.Mono);
        codePreview.EnableTextContextMenu();
        return codePreview;
    }

    private Control BuildMutationFooter(MutationVertex mut, Control card, StagingGraphBrushSet brushes)
    {
        if (!mut.IsBranchActive)
        {
            var notice = CreateInsetPanel(brushes, brushes.ControlDarkBackground, brushes.BorderMuted, 8, 6);
            var text = StagingGraphStyleKit.CreateLabel(
                "Alternative proposal — switch to this branch above to arm and apply changes",
                brushes.TextMuted, 11, GodotFonts.Italic);
            text.HorizontalAlignment = HorizontalAlignment.Center;
            text.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            text.ClipText = true;
            notice.AddChild(text);
            return notice;
        }

        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        row.AddThemeConstantOverride("separation", 6);

        if (mut.CanRetry)
        {
            if (mut.RetryCommand != null)
            {
                var retry = CreateCommandButton(mut.RetryButtonText, mut.RetryCommand, mut, FooterButtonHeight, 12).WithAutomationId("Graph.Change.Retry");
                StagingGraphStyleKit.ApplyRetryButton(retry, brushes);
                retry.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                row.AddChild(retry);
            }

            AddFooterRejectButton(row, mut, card, brushes);
            return row;
        }

        if (mut.IsLockedByPrerequisite)
        {
            var lockBadge = CreateInsetPanel(brushes, brushes.PrerequisiteLockBackground, brushes.AccentWarning, 10, 0);
            lockBadge.CustomMinimumSize = new Vector2(0, FooterButtonHeight);
            lockBadge.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            string message = string.IsNullOrWhiteSpace(mut.PrerequisiteLockMessage) ? $"{SymbolGlyphs.Locked} Locked: Awaiting Prerequisite" : mut.PrerequisiteLockMessage;
            lockBadge.AddChild(StagingGraphStyleKit.CreateLabel(message, brushes.AccentWarning, 11, GodotFonts.SemiBold));
            row.AddChild(lockBadge);

            AddFooterRejectButton(row, mut, card, brushes);
            return row;
        }

        if (mut.IsManual)
        {
            if (mut.MarkDoneCommand != null) row.AddChild(CreateDoneButton(mut, card, brushes));
            row.AddChild(CreateMoreActionsMenuButton(mut, card, brushes));
            return row;
        }

        row.AddChild(CreatePrimaryLocateButton(mut, card, brushes));

        if (mut.IsArmed && mut.DisarmCommand != null)
        {
            var disarm = CreateCommandButton("Disarm", mut.DisarmCommand, mut, FooterButtonHeight, 11).WithAutomationId("Graph.Change.Disarm");
            StagingGraphStyleKit.ApplySecondaryButton(disarm, brushes, 10, 0, brushes.AccentWarning);
            disarm.TooltipText = "Cancel active arming state and remove decorations";
            row.AddChild(disarm);
        }

        var apply = GodotDirectApplyButton.Create(mut, new Vector2(0, FooterButtonHeight), 11, _cardTeardowns.Add, expandHorizontal: false);
        StagingGraphStyleKit.ApplySecondaryButton(apply, brushes, 10, 0);
        // The style kit replaced the font colours; re-copy them onto the seal icon.
        if (apply.Icon != null) LineIconTextures.SetButtonIcon(apply, LineIcons.WaxSeal);
        row.AddChild(apply);

        row.AddChild(CreateMoreActionsMenuButton(mut, card, brushes));

        return row;
    }

    private Button CreateDoneButton(MutationVertex mut, Control card, StagingGraphBrushSet brushes)
    {
        var done = CreateCommandButton(
            "✓ Done", mut.MarkDoneCommand!, mut, FooterButtonHeight, 12,
            onExecuted: () => GodotVfxHelper.SpawnParticleBurst(card, card.Size / 2.0f, brushes.AccentLight, brushes.AccentSuccess, 24, 0.65f));
        done.TooltipText = mut.MarkDoneToolTip;
        done.Disabled = !mut.CanMarkDone;
        done.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        StagingGraphStyleKit.ApplyPrimaryButton(done, brushes);
        return done.WithAutomationId("Graph.Change.Done");
    }

    private Button CreatePrimaryLocateButton(MutationVertex mut, Control card, StagingGraphBrushSet brushes)
    {
        Button primary;
        if (mut.IsArmed)
        {
            primary = new Button { Text = $"{SymbolGlyphs.Locate} Locate Again", TooltipText = "Re-focus target anchor and copy snippet to clipboard" };
            void OnLocateAgain()
            {
                if (mut.LocateAgainCommand?.CanExecute(mut) == true) mut.LocateAgainCommand.Execute(mut);
            }

            WirePressed(primary, OnLocateAgain);
        }
        else
        {
            primary = new Button
            {
                Text = $"{SymbolGlyphs.Locate} {mut.LocateButtonText}",
                TooltipText = mut.ArmToolTip,
                Disabled = !mut.CanArm
            };
            void OnArm()
            {
                if (mut.ApproveCommand?.CanExecute(mut) != true) return;
                mut.ApproveCommand.Execute(mut);
                if (GodotObject.IsInstanceValid(card))
                {
                    GodotVfxHelper.SpawnParticleBurst(card, card.Size / 2.0f, brushes.AccentLight, brushes.AccentSuccess, 24, 0.65f);
                }
            }

            WirePressed(primary, OnArm);
        }

        primary.CustomMinimumSize = new Vector2(0, FooterButtonHeight);
        primary.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        primary.SetAppFontSize(12);
        StagingGraphStyleKit.ApplyPrimaryButton(primary, brushes);
        return primary.WithAutomationId(mut.IsArmed ? "Graph.Change.LocateAgain" : "Graph.Change.LocateAndCopy");
    }

    private void AddFooterRejectButton(HBoxContainer row, MutationVertex mut, Control card, StagingGraphBrushSet brushes)
    {
        if (mut.RejectCommand == null) return;
        var reject = CreateCommandButton(
            mut.RejectButtonText, mut.RejectCommand, mut, FooterButtonHeight, 12,
            onExecuted: () => GodotVfxHelper.PlayCardShake(card, 4.5f));
        reject.CustomMinimumSize = new Vector2(75, FooterButtonHeight);
        StagingGraphStyleKit.ApplyDangerButton(reject, brushes, 8, 0);
        row.AddChild(reject.WithAutomationId("Graph.Change.Reject"));
    }

    // ================= ASK / CONSULTATION RESPONSE =================
}
