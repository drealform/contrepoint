using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Presentation.Staging.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// The parts built in code next to the scene's nodes, as in WPF: Before/After (FocusSpotlightModalViewNode.BeforeAfter),
/// the change after this one in the footer, the bookmark sign, and the plan task under Context.
/// </summary>
public partial class FocusSpotlightModalViewNode : Control
{
    private Label _nextUpLabel = null!;
    private BookmarkGlyph? _bookmarkGlyph;
    private Label _planTaskLabel = null!;
    private Button _copyNotesBtn = null!;

    private void BuildExtras()
    {
        BuildBeforeAfter();
        BuildManual();
        BuildNextUp();
        BuildBookmarkAndPlanTask();
    }

    private void BuildNextUp()
    {
        _nextUpLabel = new Label
        {
            Name = "NextUpLabel",
            TooltipText = "The change after this one: the Arm Chain arms it once this one is applied",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseFilter = MouseFilterEnum.Pass
        };
        _nextUpLabel.SetMeta("automation_id", "InspectionFocus.NextUp");
        _nextUpLabel.AddThemeFontOverride("font", GodotFonts.Mono);
        _nextUpLabel.SetAppFontSize(11);
        _nextUpLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        var footer = _peekBtn.GetParent();
        footer.AddChild(_nextUpLabel);
        footer.MoveChild(_nextUpLabel, _peekBtn.GetIndex() + 1);
    }

    private void BuildBookmarkAndPlanTask()
    {
        if (_targetSymbolLabel.GetParent() is global::Godot.Container identityFlow)
        {
            _bookmarkGlyph = new BookmarkGlyph(WpfColors.AccentWarning) { Name = "BookmarkSign", Visible = false };
            _bookmarkGlyph.SetMeta("automation_id", "InspectionFocus.BookmarkSign");
            identityFlow.AddChild(_bookmarkGlyph);
            // After the position pill (index 0), before the symbol's glyph.
            identityFlow.MoveChild(_bookmarkGlyph, _positionPanel != null ? 1 : 0);
        }

        _planTaskLabel = new Label
        {
            Name = "PlanTaskLabel",
            Visible = false,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _planTaskLabel.SetMeta("automation_id", "InspectionFocus.PlanTask");
        _planTaskLabel.AddThemeFontOverride("font", GodotFonts.SemiBold);
        _planTaskLabel.AddThemeColorOverride("font_color", WpfColors.TextBright);
        _planTaskLabel.EnableTextContextMenu();
        var contextVBox = _archOverviewLabel.GetParent();
        contextVBox.AddChild(_planTaskLabel);
        contextVBox.MoveChild(_planTaskLabel, 0);

        // The notes show at most 15 lines: Copy all has the rest.
        _copyNotesBtn = new Button
        {
            Name = "CopyNotesButton",
            Text = WonderBuild.Presentation.Common.TextClamp.CopyAllLabel,
            TooltipText = WonderBuild.Presentation.Common.TextClamp.CopyAllToolTip,
            Visible = false,
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            FocusMode = FocusModeEnum.None
        };
        _copyNotesBtn.SetMeta("automation_id", "InspectionFocus.CopyNotes");
        GodotStyleFactory.ApplyWpfButton(_copyNotesBtn, WpfButtonKind.Secondary, padX: 8, fontSize: 10, font: GodotFonts.Bold);
        LineIconTextures.SetButtonIcon(_copyNotesBtn, WonderBuild.Presentation.Common.LineIcons.Folios, 11);
        contextVBox.AddChild(_copyNotesBtn);
        contextVBox.MoveChild(_copyNotesBtn, _archOverviewLabel.GetIndex() + 1);
        _copyNotesBtn.Pressed += OnCopyNotesPressed;
        _vfxTeardowns.Add(() => _copyNotesBtn.Pressed -= OnCopyNotesPressed);
    }

    private void OnCopyNotesPressed()
    {
        var copy = _viewModel?.FocusModal?.CopyArchitectureDescriptionCommand;
        if (copy?.CanExecute(null) == true) copy.Execute(null);
    }

    private void RefreshExtras(InspectionFocusViewModel mut)
    {
        _copyNotesBtn.Visible = mut.IsArchitectureDescriptionClamped;
        RefreshBeforeAfter(mut);
        RefreshManual(mut);

        _nextUpLabel.Visible = mut.HasNextUp;
        _nextUpLabel.Text = mut.NextUpText;

        if (_bookmarkGlyph != null) _bookmarkGlyph.Visible = mut.IsBookmarked;

        _planTaskLabel.Visible = mut.HasPlanTask;
        _planTaskLabel.Text = mut.HasPlanTask ? $"Task: {mut.PlanTaskTitle}" : string.Empty;
    }
}
