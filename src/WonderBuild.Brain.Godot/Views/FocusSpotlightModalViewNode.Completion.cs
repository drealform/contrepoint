using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// The completion card shown once the task's last change is handled: the title (task n/c done, plan done, or every
/// change applied), what happened to the changes, the next task, and Continue (Ctrl+Space) / Close (Esc). Inspection Focus
/// closes by itself 3 seconds later, 5 with a plan task next (the view model's AllDoneAutoClose). The plan done plays the grand Cathode Ray Sunshine.
/// </summary>
public partial class FocusSpotlightModalViewNode
{
    private Label? _allDoneTitle;
    private Label? _allDoneSummaryLabel;
    private Label? _allDoneCheckLabel;
    private Label? _allDoneNextLabel;
    private Button? _allDoneContinueBtn;
    private Button? _allDoneCloseBtn;

    /// <summary>Moves the scene's done label into a card layout built once, with the summary, next task and buttons.</summary>
    private void EnsureCompletionCard()
    {
        if (_allDoneTitle != null) return;

        _allDoneTitle = _allDoneBanner.GetNodeOrNull<Label>("AllDoneLabel") ?? new Label { Name = "AllDoneLabel" };
        _allDoneTitle.GetParent()?.RemoveChild(_allDoneTitle);
        _allDoneTitle.HorizontalAlignment = HorizontalAlignment.Center;
        _allDoneTitle.AddThemeFontOverride("font", GodotFonts.Bold);
        _allDoneTitle.SetAppFontSize(18);

        _allDoneSummaryLabel = new Label { Name = "AllDoneSummary", HorizontalAlignment = HorizontalAlignment.Center };
        _allDoneSummaryLabel.SetAppFontSize(13);
        _allDoneSummaryLabel.SetMeta("automation_id", "InspectionFocus.AllDoneSummary");

        // The done plan task's check, wrapped within the card (a long sentence must not widen it).
        _allDoneCheckLabel = new Label
        {
            Name = "AllDoneCheck", HorizontalAlignment = HorizontalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(420, 0)
        };
        _allDoneCheckLabel.SetAppFontSize(13);
        _allDoneCheckLabel.SetMeta("automation_id", "InspectionFocus.AllDoneCheck");

        _allDoneNextLabel = new Label { Name = "AllDoneNext", HorizontalAlignment = HorizontalAlignment.Center };
        _allDoneNextLabel.AddThemeFontOverride("font", GodotFonts.SemiBold);
        _allDoneNextLabel.SetAppFontSize(14);

        _allDoneContinueBtn = new Button { Name = "AllDoneContinue", FocusMode = FocusModeEnum.None };
        _allDoneContinueBtn.SetMeta("automation_id", "InspectionFocus.AllDoneContinue");
        _allDoneContinueBtn.Pressed += OnAllDoneContinuePressed;
        _allDoneCloseBtn = new Button { Name = "AllDoneClose", Text = "Close  (Esc)", FocusMode = FocusModeEnum.None };
        _allDoneCloseBtn.SetMeta("automation_id", "InspectionFocus.AllDoneClose");
        _allDoneCloseBtn.Pressed += OnClosePressed;

        var buttons = new HBoxContainer { Name = "AllDoneButtons", Alignment = BoxContainer.AlignmentMode.Center };
        buttons.AddThemeConstantOverride("separation", 10);
        buttons.AddChild(_allDoneContinueBtn);
        buttons.AddChild(_allDoneCloseBtn);

        var card = new VBoxContainer { Name = "AllDoneCard", CustomMinimumSize = new Vector2(340, 0) };
        card.AddThemeConstantOverride("separation", 8);
        card.AddChild(_allDoneTitle);
        card.AddChild(_allDoneSummaryLabel);
        card.AddChild(_allDoneCheckLabel);
        card.AddChild(_allDoneNextLabel);
        card.AddChild(new Control { CustomMinimumSize = new Vector2(0, 6), MouseFilter = MouseFilterEnum.Ignore });
        card.AddChild(buttons);
        _allDoneBanner.AddChild(card);

        RestyleCompletionCard();
    }

    private void RefreshCompletionCard(IInspectionFocusModal modal)
    {
        EnsureCompletionCard();
        _allDoneTitle!.Text = modal.AllDoneText;
        _allDoneSummaryLabel!.Text = modal.AllDoneSummary;
        _allDoneSummaryLabel.Visible = modal.AllDoneSummary.Length > 0;
        _allDoneCheckLabel!.Text = modal.AllDoneCheckText;
        _allDoneCheckLabel.Visible = modal.HasAllDoneCheck;
        _allDoneNextLabel!.Text = modal.AllDoneNextText;
        _allDoneNextLabel.Visible = modal.HasAllDoneNext;
        _allDoneContinueBtn!.Text = modal.AllDoneContinueText;
        _allDoneContinueBtn.Visible = modal.HasAllDoneNext;
        RestyleCompletionCard();
    }

    /// <summary>Colours follow the theme; the plan done takes the success colour.</summary>
    private void RestyleCompletionCard()
    {
        bool planDone = _viewModel?.FocusModal?.IsPlanDone == true;
        var accent = planDone ? WpfColors.AccentSuccess : WpfColors.AccentPrimary;
        _allDoneBanner.AddThemeStyleboxOverride("panel",
            GodotStyleFactory.CreateBox(WpfColors.SurfaceBackground, accent, 10, 28, 22, 2));
        if (_allDoneTitle == null) return;

        _allDoneTitle.AddThemeColorOverride("font_color", accent);
        _allDoneSummaryLabel!.AddThemeColorOverride("font_color", WpfColors.TextSecondary);
        _allDoneCheckLabel!.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
        _allDoneNextLabel!.AddThemeColorOverride("font_color", WpfColors.TextBright);
        GodotStyleFactory.ApplyWpfButton(_allDoneContinueBtn!, WpfButtonKind.Primary, padX: 14, fontSize: 12, font: GodotFonts.Bold);
        GodotStyleFactory.ApplyWpfButton(_allDoneCloseBtn!, WpfButtonKind.Secondary, padX: 14, fontSize: 12, font: GodotFonts.Bold);
    }

    private void OnAllDoneContinuePressed()
    {
        var command = _viewModel?.FocusModal?.FocusFirstMutationCommand;
        if (command?.CanExecute(null) == true) command.Execute(null);
    }

    /// <summary>The card appears: it pops in; the plan done fires the grand Cathode Ray Sunshine from it.</summary>
    private void PlayCompletionArrival(IInspectionFocusModal modal)
    {
        GodotVfxHelper.PlayPopIn(_allDoneBanner, 0.2);
        if (modal.IsPlanDone)
        {
            CathodeRaySunshine.Play(this, _allDoneBanner.GetGlobalTransformWithCanvas() * (_allDoneBanner.Size / 2f), grand: true);
            return;
        }
        GodotVfxHelper.SpawnParticleBurst(
            _modalCard,
            _modalCard.Size / 2.0f,
            GodotStyleFactory.ParseHex("#D4AF37"),
            WpfColors.AccentSuccess,
            48,
            1.1f);
    }
}
