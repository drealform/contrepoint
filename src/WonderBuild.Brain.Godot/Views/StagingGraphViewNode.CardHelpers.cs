using WonderBuild.Brain.Godot.Views.Components;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Shared card-building helpers: plates, panels, labels, buttons and menus.
/// </summary>
public partial class StagingGraphViewNode
{
    private Control BuildGenericCard(IStagingVertex vertex, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        var border = vertex.IsRead ? brushes.AccentSuccess : brushes.BorderMuted;
        var card = CreatePlateCard(palette, brushes, minWidth, brushes.PanelBackground, border, vertex.IsRead ? 3.5f : 1.5f, 10, 10, vertex.IsRead);
        var vbox = CreateCardVBox(card);
        var (cartouche, row) = CreateCartoucheRow(brushes);
        row.AddChild(CreateExpandingTitle(vertex.DisplayTitle, brushes.TextBright, 12, GodotFonts.SemiBold));
        vbox.AddChild(cartouche);
        return card;
    }

    // ================= SHARED PLATE / CHIP / BUTTON FACTORIES =================
    private static PanelContainer CreatePlateCard(
        CelestialThemeDescriptor palette,
        StagingGraphBrushSet brushes,
        float minWidth,
        Color background,
        Color border,
        float thickness,
        int padX,
        int padY,
        bool isRead,
        PanelContainer? into = null,
        Color? glow = null)
    {
        // A subclass may be passed in (an Architecture card's ArchTipPanel, for its structured tooltip).
        var panel = into ?? new PanelContainer();
        panel.CustomMinimumSize = new Vector2(minWidth, 0);
        panel.MouseFilter = MouseFilterEnum.Pass;
        panel.AddThemeStyleboxOverride("panel", StagingGraphStyleKit.CreatePlate(brushes, background, border, thickness, padX, padY, isRead, glow));
        panel.AddChild(new CelestialNodeCornerOverlay(palette.Theme, border, brushes.NodePlateInnerBorder, brushes.NodeInnerCornerRadius));
        return panel;
    }

    private static void ApplyPlateOpacity(PanelContainer card, float alpha)
    {
        card.SelfModulate = new Color(1f, 1f, 1f, alpha);
        foreach (Node child in card.GetChildren())
        {
            if (child is CanvasItem item)
            {
                item.Modulate = new Color(1f, 1f, 1f, alpha);
            }
        }
    }

    private static VBoxContainer CreateCardVBox(PanelContainer card)
    {
        var vbox = new VBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        vbox.AddThemeConstantOverride("separation", 8);
        card.AddChild(vbox);
        return vbox;
    }

    private static (PanelContainer Cartouche, HBoxContainer Row) CreateCartoucheRow(StagingGraphBrushSet brushes, int padX = 8, int padY = 5)
    {
        var cartouche = new PanelContainer { MouseFilter = MouseFilterEnum.Pass };
        cartouche.AddThemeStyleboxOverride("panel", StagingGraphStyleKit.CreateCartouche(brushes, padX, padY));
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        row.AddThemeConstantOverride("separation", 6);
        cartouche.AddChild(row);
        return (cartouche, row);
    }

    private static PanelContainer CreateInsetPanel(StagingGraphBrushSet brushes, Color background, Color border, int padX, int padY, int borderWidth = 1)
    {
        var panel = new PanelContainer { MouseFilter = MouseFilterEnum.Pass };
        panel.AddThemeStyleboxOverride("panel", StagingGraphStyleKit.CreateInset(brushes, background, border, padX, padY, borderWidth));
        return panel;
    }

    private static PanelContainer CreateBanner(
        StagingGraphBrushSet brushes,
        Color background,
        Color border,
        string glyph,
        Color glyphColor,
        string text,
        Color textColor,
        int fontSize,
        bool centered,
        int borderWidth = 2)
    {
        var banner = CreateInsetPanel(brushes, background, border, 8, 4, borderWidth);
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass, Alignment = centered ? BoxContainer.AlignmentMode.Center : BoxContainer.AlignmentMode.Begin };
        row.AddThemeConstantOverride("separation", 6);
        if (!string.IsNullOrEmpty(glyph))
        {
            var glyphLabel = StagingGraphStyleKit.CreateLabel(glyph, glyphColor, fontSize + 3, GodotFonts.Bold);
            glyphLabel.VerticalAlignment = VerticalAlignment.Top;
            row.AddChild(glyphLabel);
        }

        // INVARIANT: a wrapping label always fills its row (centred text, not a centred label): ShrinkCenter gives it its
        // minimum width, which for a wrapping label is about one character, so the text stacks one letter per line.
        var label = CreateWrappedLabel(text, textColor, fontSize, GodotFonts.Bold);
        if (centered) label.HorizontalAlignment = HorizontalAlignment.Center;
        row.AddChild(label);
        banner.AddChild(row);
        return banner;
    }

    private static PanelContainer CreateBorderedBadge(
        StagingGraphBrushSet brushes,
        string text,
        Color background,
        Color border,
        Color foreground,
        int padX,
        int padY,
        int borderWidth = 1)
    {
        var badge = CreateInsetPanel(brushes, background, border, padX, padY, borderWidth);
        badge.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        badge.AddChild(StagingGraphStyleKit.CreateLabel(text, foreground, 9, GodotFonts.Bold));
        return badge;
    }

    private static Label CreateExpandingTitle(string text, Color color, int fontSize, Font font)
    {
        var label = StagingGraphStyleKit.CreateLabel(text, color, fontSize, font);
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        label.CustomMinimumSize = new Vector2(48, 0);
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        label.ClipText = true;
        label.EnableTextContextMenu();
        label.MouseFilter = MouseFilterEnum.Pass;
        return label;
    }

    /// <summary>
    /// A card title that wraps, at most <paramref name="maxLines"/> lines, the last one ending in "…" when the text is
    /// longer; the whole text is in the tooltip. Top-aligned, so it lines up with a badge beside it.
    /// </summary>
    private static Label CreateCappedWrappedTitle(string text, Color color, int fontSize, Font font, int maxLines = 3)
    {
        var label = CreateWrappedLabel(text, color, fontSize, font);
        label.CustomMinimumSize = new Vector2(48, 0);
        label.MaxLinesVisible = maxLines;
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        label.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        label.TooltipText = text;
        return label;
    }

    /// <summary>
    /// A row of chips and short texts that wraps whole items onto the next line. Its texts never wrap inside the row: a
    /// wrapping label takes whatever width is left on a line (one letter per line at worst), and the line then grows to
    /// its height. Items go in with <see cref="AddToChipRow{T}"/>, which keeps each at its own height.
    /// </summary>
    private static HFlowContainer CreateChipRow(int hSeparation, int vSeparation)
    {
        var row = new HFlowContainer { MouseFilter = MouseFilterEnum.Pass };
        row.AddThemeConstantOverride("h_separation", hSeparation);
        row.AddThemeConstantOverride("v_separation", vSeparation);
        return row;
    }

    /// <summary>Adds an item to a chip row at its own height, centred on its line, instead of stretched to the line's tallest item.</summary>
    private static T AddToChipRow<T>(HFlowContainer row, T item) where T : Control
    {
        item.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        row.AddChild(item);
        return item;
    }

    /// <summary>A short text for a chip row: one line, never wrapped (longer text goes in as several short items).</summary>
    private static Label CreateChipRowLabel(string text, Color color, int fontSize, Font? font = null)
    {
        var label = StagingGraphStyleKit.CreateLabel(text, color, fontSize, font);
        label.AutowrapMode = TextServer.AutowrapMode.Off;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.EnableTextContextMenu();
        label.MouseFilter = MouseFilterEnum.Pass;
        return label;
    }

    private static Label CreateWrappedLabel(string text, Color color, int fontSize, Font? font = null)
    {
        var label = StagingGraphStyleKit.CreateLabel(text, color, fontSize, font);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.VerticalAlignment = VerticalAlignment.Top;
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        label.EnableTextContextMenu();
        label.MouseFilter = MouseFilterEnum.Pass;
        return label;
    }

    /// <summary>The graph cards' description font: the "Graph description font" setting, Segoe UI when it is empty.</summary>
    private Font ResolveDescriptionFont(int weight = 400, bool italic = false)
    {
        string family = WonderBuild.Core.Configuration.UserSettingsManager.Instance.Current.GraphDescriptionFontFamily;
        if (string.IsNullOrWhiteSpace(family)) family = "Segoe UI";
        if (_descriptionFonts.TryGetValue((family, weight, italic), out var cached)) return cached;

        var font = GodotFonts.CreateGraphFont(new[] { family }, weight, italic);
        _descriptionFonts[(family, weight, italic)] = font;
        return font;
    }

    private static void ApplyPrimaryAccentButton(Button button, StagingGraphBrushSet brushes)
    {
        // A light theme takes its own primary button (blue fill, white text): the fixed colours below are a dark
        // canvas's, with pale text that is faint on the blue there.
        if (WpfColors.IsLightTheme)
        {
            StagingGraphStyleKit.ApplyPrimaryButton(button, brushes, 8, 1);
            button.AddThemeFontOverride("font", GodotFonts.Bold);
            return;
        }

        StagingGraphStyleKit.ApplyButtonStates(
            button, brushes,
            GodotStyleFactory.ParseHex("#0E639C"), GodotStyleFactory.ParseHex("#1177BB"),
            GodotStyleFactory.ParseHex("#1177BB"), GodotStyleFactory.ParseHex("#388A34"),
            GodotStyleFactory.ParseHex("#094771"), GodotStyleFactory.ParseHex("#E6AEAE"), GodotStyleFactory.ParseHex("#E6AEAE"),
            GodotStyleFactory.ParseHex("#3E3E3E"), 8, 1);
        button.AddThemeFontOverride("font", GodotFonts.Bold);
    }

    private Button CreateCommandButton(
        string text,
        System.Windows.Input.ICommand command,
        object? parameter,
        int height,
        int fontSize,
        Action? onExecuted = null)
    {
        ArgumentNullException.ThrowIfNull(command);

        var btn = new Button
        {
            Text = text,
            CustomMinimumSize = new Vector2(0, height),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        btn.SetAppFontSize(fontSize);

        void OnPressed()
        {
            if (command.CanExecute(parameter))
            {
                command.Execute(parameter);
                onExecuted?.Invoke();
            }
        }

        WirePressed(btn, OnPressed);
        return btn;
    }

    private void WirePressed(Button button, Action rawHandler)
    {
        var handler = GuardedFromDive(rawHandler);
        button.Pressed += handler;
        var juiceTeardown = GodotVfxHelper.AttachButtonJuice(button);
        _cardTeardowns.Add(() =>
        {
            juiceTeardown.Invoke();
            if (GodotObject.IsInstanceValid(button))
            {
                button.Pressed -= handler;
            }
        });
    }

    private MenuButton CreateMoreActionsMenuButton(MutationVertex mut, Control card, StagingGraphBrushSet brushes)
    {
        var menuBtn = new MenuButton
        {
            Text = "⋯",
            TooltipText = "More actions (Inspect, Ask about this, Bookmark, Mark Done, Reject)",
            CustomMinimumSize = new Vector2(FooterButtonHeight, FooterButtonHeight),
            Flat = false
        };
        menuBtn.SetAppFontSize(15);
        StagingGraphStyleKit.ApplyButtonStates(
            menuBtn, brushes,
            brushes.ControlDarkBackground, brushes.BorderMuted,
            brushes.SecondaryButtonHover, brushes.AccentPrimary,
            brushes.SecondaryButtonPressed, brushes.TextBright, brushes.TextBright, brushes.BorderDark, 6, 0);
        menuBtn.AddThemeFontOverride("font", GodotFonts.Bold);

        var popup = menuBtn.GetPopup();
        popup.Clear();
        GodotStyleFactory.ApplyPopupMenuStyle(popup);

        popup.AddItem("ᛞ Inspect", 5);
        popup.SetItemDisabled(popup.GetItemIndex(5), !mut.IsLoaded);
        popup.SetItemTooltip(popup.GetItemIndex(5), "Open Focus Spotlight Modal (Double-click card)");

        if (mut.AskCommand != null)
        {
            popup.AddItem("? Ask about this", 3);
            popup.SetItemTooltip(popup.GetItemIndex(3), "Quick Ask about this change: a question on the side, not saved");
        }

        if (mut.ToggleBookmarkCommand != null)
        {
            popup.AddItem(mut.BookmarkMenuText, 4);
            popup.SetItemTooltip(popup.GetItemIndex(4), "Bookmark this change; it moves the bookmark from any other change");
        }

        if (mut.IsManual && mut.CopyStepsCommand != null)
        {
            popup.AddItem("⧉ Copy steps", 9);
            popup.SetItemMetadata(popup.GetItemIndex(9), "Graph.Change.CopySteps");
            popup.SetItemDisabled(popup.GetItemIndex(9), !mut.IsLoaded);
            popup.SetItemTooltip(popup.GetItemIndex(9), "Copy the steps, with the names and commands in them");
        }

        bool canShowInEditor = mut.IsApplied && !mut.IsDeleteFile && mut.ShowInEditorCommand != null;
        if (canShowInEditor)
        {
            popup.AddItem("◎ Show in editor", 8);
            popup.SetItemMetadata(popup.GetItemIndex(8), "Graph.Change.ShowInEditor");
            popup.SetItemTooltip(popup.GetItemIndex(8), "Bring the editor forward with this change's applied code selected (Ctrl+Shift+L: the last Apply)");
        }

        if (mut.CanReArm)
        {
            popup.AddItem($"{SymbolGlyphs.Locate} Re-arm & Locate", 6);
            popup.SetItemMetadata(popup.GetItemIndex(6), "Graph.Change.ReArm");
            popup.SetItemTooltip(popup.GetItemIndex(6), "Re-arm & locate this already-applied change in the editor (e.g. after undoing an edit)");

            popup.AddItem("↻ Re-Apply", 7);
            popup.SetItemMetadata(popup.GetItemIndex(7), "Graph.Change.ReDirectApply");
            popup.SetItemDisabled(popup.GetItemIndex(7), !mut.CanReDirectApply);
            popup.SetItemTooltip(popup.GetItemIndex(7), mut.ReDirectApplyToolTip);
        }

        if (!mut.IsReadOnly)
        {
            popup.AddItem("✓ Mark Done", 1);
            popup.SetItemDisabled(popup.GetItemIndex(1), !mut.CanMarkDone);
            popup.SetItemTooltip(popup.GetItemIndex(1), mut.MarkDoneToolTip);

            popup.AddItem($"✕ {mut.RejectButtonText}", 2);
            popup.SetItemDisabled(popup.GetItemIndex(2), !mut.CanReject);
            popup.SetItemTooltip(popup.GetItemIndex(2), "Discard and reject this mutation");
        }

        void OnMenuIdPressed(long id)
        {
            if (id == 5 && mut.IsLoaded)
            {
                if (mut.InspectCommand?.CanExecute(null) == true) mut.InspectCommand.Execute(null);
                else _viewModel?.ActivateVertex(mut);
            }
            else if (id == 3 && mut.AskCommand?.CanExecute(null) == true)
            {
                mut.AskCommand.Execute(null);
            }
            else if (id == 4 && mut.ToggleBookmarkCommand?.CanExecute(null) == true)
            {
                mut.ToggleBookmarkCommand.Execute(null);
            }
            else if (id == 6 && mut.CanReArm && mut.ApproveCommand?.CanExecute(mut) == true)
            {
                mut.ApproveCommand.Execute(mut);
                if (GodotObject.IsInstanceValid(card))
                {
                    GodotVfxHelper.SpawnParticleBurst(card, card.Size / 2.0f, brushes.AccentLight, brushes.AccentSuccess, 24, 0.65f);
                }
            }
            else if (id == 7 && mut.CanReDirectApply && mut.DirectApplyCommand?.CanExecute(mut) == true)
            {
                mut.DirectApplyCommand.Execute(mut);
            }
            else if (id == 8 && canShowInEditor && mut.ShowInEditorCommand?.CanExecute(mut) == true)
            {
                mut.ShowInEditorCommand.Execute(mut);
            }
            else if (id == 9 && mut.IsLoaded && mut.CopyStepsCommand?.CanExecute(null) == true)
            {
                mut.CopyStepsCommand.Execute(null);
            }
            else if (id == 1 && mut.CanMarkDone && mut.MarkDoneCommand?.CanExecute(mut) == true)
            {
                mut.MarkDoneCommand.Execute(mut);
            }
            else if (id == 2 && mut.CanReject && mut.RejectCommand?.CanExecute(mut) == true)
            {
                mut.RejectCommand.Execute(mut);
                if (GodotObject.IsInstanceValid(card))
                {
                    GodotVfxHelper.PlayCardShake(card, 4.5f);
                }
            }
        }

        popup.IdPressed += OnMenuIdPressed;
        _cardTeardowns.Add(() =>
        {
            if (GodotObject.IsInstanceValid(popup))
            {
                popup.IdPressed -= OnMenuIdPressed;
            }
        });

        return menuBtn;
    }
}
