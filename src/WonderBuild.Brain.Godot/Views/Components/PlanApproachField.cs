using System;
using System.ComponentModel;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Inline multiline editor for a draft plan's <see cref="PlanViewModel.Approach"/>, matching WPF's
/// <c>PlanInlineTextBox</c>: editable on a draft, locked during re-planning and on non-draft plans,
/// and live-synced with the view model without rebuilding the surrounding card.
/// </summary>
internal static class PlanApproachField
{
    private const string DraftPlaceholder = "Approach notes…";

    public static (TextEdit Edit, Action Teardown) Create(
        PlanViewModel plan,
        Color textColor,
        int fontSize,
        string automationId,
        Func<bool>? isCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(automationId);

        Guid? planId = plan.PlanId;
        bool IsActive() => plan.PlanId == planId && (isCurrent == null || isCurrent());

        var edit = new TextEdit
        {
            Text = plan.Approach ?? string.Empty,
            Editable = plan.IsEditable,
            PlaceholderText = plan.IsEditable ? DraftPlaceholder : string.Empty,
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            ScrollFitContentHeight = true,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ContextMenuEnabled = true,
            Visible = plan.IsEditable || !string.IsNullOrWhiteSpace(plan.Approach)
        };
        edit.WithAutomationId(automationId, "Plan approach");
        ApplyInlineStyle(edit, textColor, fontSize);

        void OnTextChanged()
        {
            if (!IsActive() || !plan.IsEditable) return;
            if (!string.Equals(plan.Approach, edit.Text, StringComparison.Ordinal))
            {
                plan.Approach = edit.Text;
            }
        }

        void OnPlanChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is not (nameof(PlanViewModel.Approach)
                or nameof(PlanViewModel.IsEditable)
                or nameof(PlanViewModel.IsReadOnly)
                or nameof(PlanViewModel.State)))
            {
                return;
            }

            if (!GodotObject.IsInstanceValid(edit) || !IsActive()) return;

            bool editable = plan.IsEditable;
            string next = plan.Approach ?? string.Empty;
            edit.Editable = editable;
            edit.PlaceholderText = editable ? DraftPlaceholder : string.Empty;
            if (!string.Equals(edit.Text, next, StringComparison.Ordinal))
            {
                edit.Text = next;
            }
            edit.Visible = editable || !string.IsNullOrWhiteSpace(next);
        }

        edit.TextChanged += OnTextChanged;
        plan.PropertyChanged += OnPlanChanged;

        void Teardown()
        {
            plan.PropertyChanged -= OnPlanChanged;
            if (GodotObject.IsInstanceValid(edit)) edit.TextChanged -= OnTextChanged;
        }

        return (edit, Teardown);
    }

    private static void ApplyInlineStyle(TextEdit edit, Color textColor, int fontSize)
    {
        edit.AddThemeStyleboxOverride("normal", CreateBottomBorderStyle(Colors.Transparent, new Color(WpfColors.BorderMuted, 0.5f), borderWidth: 1, padX: 2, padY: 2));
        edit.AddThemeStyleboxOverride("focus", CreateBottomBorderStyle(WpfColors.CanvasBackground, WpfColors.PlanAccent, borderWidth: 1, padX: 2, padY: 2));
        edit.AddThemeStyleboxOverride("read_only", CreateBottomBorderStyle(Colors.Transparent, Colors.Transparent, borderWidth: 0, padX: 0, padY: 1));
        edit.AddThemeColorOverride("font_color", textColor);
        edit.AddThemeColorOverride("font_readonly_color", textColor);
        edit.AddThemeColorOverride("font_placeholder_color", new Color(textColor, 0.55f));
        edit.AddThemeColorOverride("caret_color", WpfColors.AccentPrimary);
        edit.AddThemeColorOverride("selection_color", new Color(WpfColors.PlanTaskAccent, 0.3f));
        edit.AddThemeFontSizeOverride("font_size", fontSize);
    }

    private static StyleBoxFlat CreateBottomBorderStyle(Color bg, Color border, int borderWidth, int padX, int padY) => new()
    {
        BgColor = bg,
        BorderColor = border,
        BorderWidthBottom = borderWidth,
        ContentMarginLeft = padX,
        ContentMarginRight = padX,
        ContentMarginTop = padY,
        ContentMarginBottom = padY
    };
}
