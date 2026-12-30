using WonderBuild.Brain.Godot.Views.Components;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Manuscript;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>File-group and mutation cards of the manuscript, with their action buttons and code blocks.</summary>
public partial class LinearManuscriptViewNode
{
    private Control CreateFileGroupSection(ManuscriptFileGroup fg)
    {
        var container = new VBoxContainer();
        container.AddThemeConstantOverride("separation", 10);

        var fileHeader = new PanelContainer();
        fileHeader.AddThemeStyleboxOverride(
            "panel",
            GodotStyleFactory.CreateBadgeStyle(
                GodotStyleFactory.ParseHex(_palette.CardBackgroundHex),
                BrassDark(),
                cornerRadius: 4,
                padX: 12,
                padY: 7));

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 0);
        if (fg.Lane.IsManual) row.AddChild(CreateLabel(MutationBadgeFormatter.ManualGlyph, WpfColors.AccentWarning, 13));
        else row.AddChild(LineIconTextures.Rect(LineIcons.Folio, GodotStyleFactory.ParseHex(_palette.PrimaryTextHex), 14));
        row.AddChild(CreateLabel(" ", GodotStyleFactory.ParseHex(_palette.PrimaryTextHex), 13));

        var fileName = fg.Lane.IsManual
            ? CreateLabel(fg.FileName, WpfColors.AccentWarning, 13, GodotFonts.BoldItalic)
            : CreateLabel(fg.FileName, WpfColors.TextBright, 13, GodotFonts.MonoBold);
        fileName.EnableTextContextMenu(() => fg.FilePath);
        row.AddChild(fileName);

        if (!string.IsNullOrEmpty(fg.DirectoryPath))
        {
            var dir = CreateLabel($"  ({fg.DirectoryPath})", StagingGraphBrushSet.Get(_appliedTheme).CodeComment, 11, GodotFonts.Mono);
            dir.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            dir.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            dir.TooltipText = fg.DirectoryPath;
            row.AddChild(dir);
        }
        else
        {
            row.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        }

        // Wraps: a file with many changes has more pills than one line of the column holds.
        var pills = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 3, Alignment = FlowContainer.AlignmentMode.End };
        pills.AddThemeConstantOverride("h_separation", 0);
        pills.AddThemeConstantOverride("v_separation", 4);
        foreach (var mut in fg.Mutations)
        {
            pills.AddChild(CreateMutationPill(mut));
        }
        row.AddChild(pills);

        fileHeader.AddChild(row);
        container.AddChild(fileHeader);

        foreach (var mut in fg.Mutations)
        {
            var mutCard = CreateManuscriptMutationCard(mut);
            _mutationCards[mut] = mutCard;
            container.AddChild(mutCard);
        }

        return container;
    }

    private Control CreateManuscriptMutationCard(MutationVertex mut)
    {
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride(
            "panel",
            GodotStyleFactory.CreateBadgeStyle(
                GodotStyleFactory.ParseHex(_palette.CardBackgroundHex),
                GodotStyleFactory.ParseHex(mut.StatusBadgeBorderBrushHex),
                cornerRadius: 6,
                padX: 14,
                padY: 10));

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 6);

        var headerRow = new HBoxContainer();
        var title = CreateLabel($"{mut.SymbolScopeBadge} • {mut.DisplayTitle}", GodotStyleFactory.ParseHex("#F8FAFC"), 13, GodotFonts.Bold);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        title.EnableTextContextMenu();
        headerRow.AddChild(title);

        var statusBadge = CreateLabel(mut.StatusBadgeText, GodotStyleFactory.ParseHex(mut.StatusBadgeForegroundHex), 11, GodotFonts.Bold);
        statusBadge.MouseFilter = MouseFilterEnum.Pass; // a Label ignores the mouse by default, which would hide its tooltip
        statusBadge.TooltipText = mut.StatusBadgeToolTip;
        headerRow.AddChild(statusBadge);
        vbox.AddChild(headerRow);

        if (mut.HasDescription)
        {
            var desc = CreateLabel(mut.Description, GodotStyleFactory.ParseHex(_palette.SecondaryTextHex), 12);
            desc.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            desc.EnableTextContextMenu();
            vbox.AddChild(desc);
        }

        if (mut.ShowDiscardedPrerequisiteAlert && !string.IsNullOrWhiteSpace(mut.DiscardedPrerequisiteWarning))
        {
            var alertLabel = CreateLabel($"⚠ Prerequisite Discarded: {mut.DiscardedPrerequisiteWarning}", GodotStyleFactory.ParseHex(AccentDangerHex), 10);
            alertLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            alertLabel.EnableTextContextMenu();
            vbox.AddChild(alertLabel);
        }

        if (mut.HasApplyHint)
        {
            var need = CreateLabel(mut.ApplyHint!, WpfColors.AccentWarning, 10);
            need.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            vbox.AddChild(need);
        }

        if (mut.Steps is { } steps)
        {
            vbox.AddChild(ManualStepsList.Create(steps.Lines, 12, _contentTeardowns.Add));
        }

        if (mut.ShowsCode)
        {
            var highlighter = new GodotColorCodeHighlighter();
            highlighter.ConfigureForCode(mut.DisplayCode, mut.FilePath);

            var codeEdit = new CodeEdit
            {
                Text = mut.DisplayCode,
                Editable = false,
                CustomMinimumSize = new Vector2(0, 140),
                GuttersDrawLineNumbers = true,
                SyntaxHighlighter = highlighter
            };
            codeEdit.SetAppFontSize(11);
            GodotStyleFactory.ApplyCodeEditTheme(codeEdit);
            codeEdit.EnableTextContextMenu();
            vbox.AddChild(codeEdit);
        }

        vbox.AddChild(CreateMutationActionsRow(mut, panel));
        panel.AddChild(vbox);
        return panel;
    }

    private HBoxContainer CreateMutationActionsRow(MutationVertex mut, Control panel)
    {
        var actionsRow = new HBoxContainer();
        actionsRow.AddThemeConstantOverride("separation", 6);

        if (mut.IsLoaded && _onFocusRequested != null)
        {
            actionsRow.AddChild(CreateFocusButton(mut));
        }

        if (mut.CanRetry && mut.RetryCommand != null)
        {
            actionsRow.AddChild(CreateMutationActionBtn(mut.RetryButtonText, "#382B10", "#E5C07B", "#FFE082", mut.RetryCommand, mut));
        }

        if (mut.CanArm)
        {
            actionsRow.AddChild(GodotDirectApplyButton.Create(
                mut,
                new Vector2(110, 26),
                11,
                _contentTeardowns.Add));
        }

        if (mut.CanArm && !mut.IsArmed && mut.ApproveCommand != null)
        {
            actionsRow.AddChild(CreateMutationActionBtn(
                $"{SymbolGlyphs.Locate} {mut.LocateButtonText}", "#0E639C", "#38BDF8", "#FFFFFF", mut.ApproveCommand, mut,
                () => GodotVfxHelper.SpawnParticleBurst(
                    panel, panel.Size / 2.0f, GodotStyleFactory.ParseHex("#38BDF8"), GodotStyleFactory.ParseHex("#4EC9B0"), 22, 0.6f)));
        }

        if (mut.IsArmed)
        {
            if (mut.LocateAgainCommand != null)
            {
                actionsRow.AddChild(CreateMutationActionBtn($"{SymbolGlyphs.Locate} Locate", "#182638", "#38BDF8", "#E6EDF3", mut.LocateAgainCommand, mut));
            }

            if (mut.MarkDoneCommand != null) actionsRow.AddChild(CreateMarkDoneButton(mut, panel));

            if (mut.DisarmCommand != null)
            {
                actionsRow.AddChild(CreateMutationActionBtn("✕ Disarm", "#2D2D30", "#6E7681", "#CBD5E1", mut.DisarmCommand, mut));
            }
        }

        if (mut.IsManual && mut.CanMarkDone && mut.MarkDoneCommand != null) actionsRow.AddChild(CreateMarkDoneButton(mut, panel));

        if (mut.CanReject && mut.RejectCommand != null)
        {
            actionsRow.AddChild(CreateMutationActionBtn(
                mut.RejectButtonText, "#331D21", "#8A2525", "#FFA4A4", mut.RejectCommand, mut,
                () => GodotVfxHelper.PlayCardShake(panel, 4.0f)));
        }

        if (mut.CanReArm)
        {
            actionsRow.AddChild(CreateReArmOverflowButton(mut, panel));
        }

        return actionsRow;
    }

    private Button CreateMarkDoneButton(MutationVertex mut, Control panel)
    {
        var markDone = CreateMutationActionBtn(
            "✓ Done", "#1E4620", "#4EC9B0", "#A5D6A7", mut.MarkDoneCommand!, mut,
            () => GodotVfxHelper.SpawnParticleBurst(
                panel, panel.Size / 2.0f, GodotStyleFactory.ParseHex("#4EC9B0"), GodotStyleFactory.ParseHex("#D4AF37"), 28, 0.75f));
        markDone.TooltipText = mut.MarkDoneToolTip;
        return markDone;
    }

    private MenuButton CreateReArmOverflowButton(MutationVertex mut, Control panel)
    {
        var menuBtn = new MenuButton
        {
            Text = "⋯",
            TooltipText = "Re-arm or re-apply this already-applied change if needed",
            CustomMinimumSize = new Vector2(28, 26),
            Flat = false
        };
        menuBtn.SetAppFontSize(13);
        GodotStyleFactory.ApplyWpfButton(menuBtn, WpfButtonKind.Secondary, padX: 6, cornerRadius: 4, fontSize: 13, font: GodotFonts.Bold);

        var popup = menuBtn.GetPopup();
        popup.Clear();
        GodotStyleFactory.ApplyPopupMenuStyle(popup);
        popup.AddItem($"{SymbolGlyphs.Locate} Re-arm & Locate", 1);
        popup.SetItemTooltip(popup.GetItemIndex(1), "Re-arm & locate this already-applied change in the editor (e.g. after undoing an edit)");
        popup.AddItem("↻ Re-Apply", 2);
        popup.SetItemDisabled(popup.GetItemIndex(2), !mut.CanReDirectApply);
        popup.SetItemTooltip(popup.GetItemIndex(2), mut.ReDirectApplyToolTip);

        void OnMenuIdPressed(long id)
        {
            if (id == 1 && mut.CanReArm && mut.ApproveCommand?.CanExecute(mut) == true)
            {
                mut.ApproveCommand.Execute(mut);
                if (GodotObject.IsInstanceValid(panel))
                {
                    GodotVfxHelper.SpawnParticleBurst(
                        panel, panel.Size / 2.0f, GodotStyleFactory.ParseHex("#38BDF8"), GodotStyleFactory.ParseHex("#4EC9B0"), 22, 0.6f);
                }
            }
            else if (id == 2 && mut.CanReDirectApply && mut.DirectApplyCommand?.CanExecute(mut) == true)
            {
                mut.DirectApplyCommand.Execute(mut);
            }
        }

        popup.IdPressed += OnMenuIdPressed;
        _contentTeardowns.Add(() =>
        {
            if (GodotObject.IsInstanceValid(popup)) popup.IdPressed -= OnMenuIdPressed;
        });
        return menuBtn;
    }

    private Button CreateFocusButton(MutationVertex mut)
    {
        var focusBtn = new Button
        {
            Text = "ᛞ Focus",
            CustomMinimumSize = new Vector2(0, 26)
        };
        focusBtn.SetAppFontSize(11);
        GodotStyleFactory.ApplyButtonTheme(
            focusBtn,
            GodotStyleFactory.ParseHex(_palette.CardHeaderBackgroundHex),
            GodotStyleFactory.ParseHex(_palette.PrimaryAccentHex),
            GodotStyleFactory.ParseHex(_palette.PrimaryAccentHex),
            cornerRadius: 4,
            padX: 8,
            padY: 3);

        void OnFocus() => _onFocusRequested?.Invoke(mut);
        focusBtn.Pressed += OnFocus;
        var juice = GodotVfxHelper.AttachButtonJuice(focusBtn);
        _contentTeardowns.Add(() =>
        {
            juice.Invoke();
            if (GodotObject.IsInstanceValid(focusBtn)) focusBtn.Pressed -= OnFocus;
        });
        return focusBtn;
    }

    private Control CreateConsultationCodeBlock(ICodeResponseSegment codeSeg)
    {
        var container = new VBoxContainer();
        container.AddThemeConstantOverride("separation", 0);

        var headerBar = new PanelContainer();
        headerBar.AddThemeStyleboxOverride(
            "panel",
            GodotStyleFactory.CreateBadgeStyle(
                GodotStyleFactory.ParseHex(_palette.CardHeaderBackgroundHex),
                GodotStyleFactory.ParseHex(_palette.CardBorderColorHex),
                cornerRadius: 4,
                padX: 10,
                padY: 4));

        var headerRow = new HBoxContainer();
        var langLabel = CreateLabel($"{codeSeg.LanguageBadge} • {codeSeg.LineCountDisplay}", GodotStyleFactory.ParseHex(_palette.SecondaryAccentHex), 10, GodotFonts.MonoBold);
        langLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        headerRow.AddChild(langLabel);

        var copyBtn = new Button
        {
            Text = "Copy Code",
            CustomMinimumSize = new Vector2(0, 24)
        };
        ApplySecondaryDarkButton(copyBtn, 10);
        LineIconTextures.SetButtonIcon(copyBtn, LineIcons.Folios, 12);

        void OnCopyCode() => _ = codeSeg.CopyToClipboardAsync();
        copyBtn.Pressed += OnCopyCode;
        var juice = GodotVfxHelper.AttachButtonJuice(copyBtn);
        _contentTeardowns.Add(() =>
        {
            juice.Invoke();
            if (GodotObject.IsInstanceValid(copyBtn)) copyBtn.Pressed -= OnCopyCode;
        });
        headerRow.AddChild(copyBtn);

        headerBar.AddChild(headerRow);
        container.AddChild(headerBar);

        var highlighter = new GodotColorCodeHighlighter();
        highlighter.ConfigureForTokens(codeSeg.Tokens, codeSeg.Code, codeSeg.Language);

        var codeEdit = new CodeEdit
        {
            Text = codeSeg.Code,
            Editable = false,
            ScrollFitContentHeight = true,
            GuttersDrawLineNumbers = true,
            SyntaxHighlighter = highlighter
        };
        codeEdit.SetAppFontSize(11);
        GodotStyleFactory.ApplyCodeEditTheme(codeEdit);
        codeEdit.EnableTextContextMenu();
        container.AddChild(codeEdit);

        return container;
    }

    private Button CreateMutationActionBtn(
        string text,
        string bgHex,
        string borderHex,
        string textHex,
        ICommand command,
        object? parameter,
        Action? onExecuted = null)
    {
        var btn = new Button
        {
            Text = text,
            CustomMinimumSize = new Vector2(0, 26)
        };
        btn.SetAppFontSize(11);
        GodotStyleFactory.ApplyButtonTheme(
            btn,
            GodotStyleFactory.ParseHex(bgHex),
            GodotStyleFactory.ParseHex(borderHex),
            GodotStyleFactory.ParseHex(textHex),
            cornerRadius: 4,
            padX: 8,
            padY: 3);

        void OnPressed()
        {
            if (command.CanExecute(parameter))
            {
                command.Execute(parameter);
                onExecuted?.Invoke();
            }
        }

        btn.Pressed += OnPressed;
        var juice = GodotVfxHelper.AttachButtonJuice(btn);
        _contentTeardowns.Add(() =>
        {
            juice.Invoke();
            if (GodotObject.IsInstanceValid(btn)) btn.Pressed -= OnPressed;
        });
        return btn;
    }
}
