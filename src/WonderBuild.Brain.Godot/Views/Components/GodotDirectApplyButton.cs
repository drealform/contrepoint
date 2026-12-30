using System;
using System.ComponentModel;
using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Reusable Godot direct-apply hold button with progress overlay, spinner VFX, and lifecycle event symmetry.
/// </summary>
public static class GodotDirectApplyButton
{
    public static readonly string[] SpinnerFrames = { "◐", "◓", "◑", "◒" };

    private static readonly Color HoldProgressFill = GodotStyleFactory.ParseHex("#554EC9B0");

    public static Button Create(
        IDirectApplyTarget target,
        Vector2 minSize,
        int fontSize,
        Action<Action> registerTeardown,
        bool expandHorizontal = true)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(registerTeardown);

        var btn = new Button
        {
            Text = target.DirectApplyButtonText,
            TooltipText = target.DirectApplyToolTip,
            CustomMinimumSize = minSize,
            SizeFlagsHorizontal = expandHorizontal ? Control.SizeFlags.ExpandFill : Control.SizeFlags.ShrinkCenter,
            ClipContents = true
        };
        btn.SetAppFontSize(fontSize);
        btn.AddThemeFontOverride("font", GodotFonts.SemiBold);
        GodotStyleFactory.ApplyWpfButton(btn, WpfButtonKind.Secondary, padX: 10, padY: 3);
        ApplySeal(btn, target);

        var progressFill = new ColorRect
        {
            Color = HoldProgressFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Visible = false,
            Position = Vector2.Zero,
            Size = Vector2.Zero
        };
        btn.AddChild(progressFill);

        void OnButtonDown() => target.BeginDirectApply();
        void OnButtonUp() => target.CancelDirectApply();
        void OnMouseExited() => target.CancelDirectApply();

        void OnTargetPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!GodotObject.IsInstanceValid(btn)) return;

            if (e.PropertyName is nameof(IDirectApplyTarget.IsHoldingApply)
                or nameof(IDirectApplyTarget.HoldApplyProgress)
                or nameof(IDirectApplyTarget.DirectApplyButtonText)
                or nameof(IDirectApplyTarget.CanArm)
                or nameof(IDirectApplyTarget.CanDirectApply)
                or nameof(IDirectApplyTarget.CanRetry)
                or nameof(IDirectApplyTarget.DirectApplyToolTip)
                or nameof(IDirectApplyTarget.ShowsApplySeal))
            {
                UpdateState(btn, progressFill, target);
            }
        }

        btn.ButtonDown += OnButtonDown;
        btn.ButtonUp += OnButtonUp;
        btn.MouseExited += OnMouseExited;
        target.PropertyChanged += OnTargetPropertyChanged;

        var juiceTeardown = GodotVfxHelper.AttachButtonJuice(btn);
        UpdateState(btn, progressFill, target);

        registerTeardown(() =>
        {
            juiceTeardown.Invoke();
            target.PropertyChanged -= OnTargetPropertyChanged;
            if (GodotObject.IsInstanceValid(btn))
            {
                btn.ButtonDown -= OnButtonDown;
                btn.ButtonUp -= OnButtonUp;
                btn.MouseExited -= OnMouseExited;
            }
        });

        return btn;
    }

    public static void UpdateState(Button btn, ColorRect? progressFill, IDirectApplyTarget target)
    {
        if (!GodotObject.IsInstanceValid(btn)) return;

        btn.Visible = target.ShowsArmAndApply;
        btn.Disabled = !target.CanDirectApply;
        btn.TooltipText = target.DirectApplyToolTip;

        if (target.IsHoldingApply)
        {
            int frameIdx = (int)(target.HoldApplyProgress * 16) % SpinnerFrames.Length;
            int pct = (int)Math.Round(target.HoldApplyProgress * 100);
            btn.Text = $"{SpinnerFrames[frameIdx]} Hold ({pct}%)";
            btn.Icon = null;
            if (progressFill != null)
            {
                progressFill.Visible = true;
                progressFill.Size = new Vector2(btn.Size.X * (float)target.HoldApplyProgress, btn.Size.Y);
            }
        }
        else
        {
            btn.Text = target.DirectApplyButtonText;
            ApplySeal(btn, target);
            if (progressFill != null)
            {
                progressFill.Visible = false;
            }
        }
    }

    /// <summary>The wax seal before a plain Apply; no icon for hold progress, Delete File or Create File.</summary>
    internal static void ApplySeal(Button btn, IDirectApplyTarget target)
    {
        if (!target.ShowsApplySeal) btn.Icon = null;
        else if (btn.Icon == null) LineIconTextures.SetButtonIcon(btn, LineIcons.WaxSeal);
    }
}
