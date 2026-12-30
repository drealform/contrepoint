using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Before/After (B): the anchor beside the new code, as a diff. A code view cannot colour behind single words, so both
/// sides are rich text: changed rows are tinted (red Before, green After) and changed words set in bold italics, struck
/// through on the Before side so they read as deleted.
/// </summary>
public partial class FocusSpotlightModalViewNode : Control
{
    private static readonly ICodeHighlightingService DiffTokenizer = new CodeHighlightingService();

    private HBoxContainer _diffRow = null!;
    private ScrollContainer _beforeDiffScroll = null!;
    private ScrollContainer _afterDiffScroll = null!;
    private RichTextLabel _beforeDiffLabel = null!;
    private RichTextLabel _afterDiffLabel = null!;
    private Button _beforeAfterBtn = null!;
    private Button _copyCodeBtn = null!;
    private Label _copyCodeHintLabel = null!;
    private SideBySideDiff? _shownDiff;
    private bool _syncingDiffScroll;

    private void BuildBeforeAfter()
    {
        var codeColumn = _codePayloadBox.GetParent();
        _diffRow = new HBoxContainer
        {
            Name = "BeforeAfterRow",
            Visible = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        _diffRow.AddThemeConstantOverride("separation", 6);
        codeColumn.AddChild(_diffRow);
        codeColumn.MoveChild(_diffRow, _codePayloadBox.GetIndex() + 1);

        (_beforeDiffScroll, _beforeDiffLabel) = BuildDiffColumn("BEFORE · anchor", "InspectionFocus.BeforeCode");
        (_afterDiffScroll, _afterDiffLabel) = BuildDiffColumn("AFTER · new code", "InspectionFocus.AfterCode");

        // Both sides scroll together, so a row stays beside its counterpart.
        void SyncFrom(ScrollContainer source, ScrollContainer other)
        {
            if (_syncingDiffScroll) return;
            _syncingDiffScroll = true;
            other.ScrollVertical = source.ScrollVertical;
            other.ScrollHorizontal = source.ScrollHorizontal;
            _syncingDiffScroll = false;
        }
        void OnBeforeScrolled(double _) => SyncFrom(_beforeDiffScroll, _afterDiffScroll);
        void OnAfterScrolled(double _) => SyncFrom(_afterDiffScroll, _beforeDiffScroll);
        _beforeDiffScroll.GetVScrollBar().ValueChanged += OnBeforeScrolled;
        _beforeDiffScroll.GetHScrollBar().ValueChanged += OnBeforeScrolled;
        _afterDiffScroll.GetVScrollBar().ValueChanged += OnAfterScrolled;
        _afterDiffScroll.GetHScrollBar().ValueChanged += OnAfterScrolled;
        _vfxTeardowns.Add(() =>
        {
            _beforeDiffScroll.GetVScrollBar().ValueChanged -= OnBeforeScrolled;
            _beforeDiffScroll.GetHScrollBar().ValueChanged -= OnBeforeScrolled;
            _afterDiffScroll.GetVScrollBar().ValueChanged -= OnAfterScrolled;
            _afterDiffScroll.GetHScrollBar().ValueChanged -= OnAfterScrolled;
        });

        // What [C] Copy code did, then the button: the new code to paste by hand where the editor could not place it.
        _copyCodeHintLabel = new Label { Name = "CopyCodeHint", Visible = false, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        _copyCodeHintLabel.SetMeta("automation_id", "InspectionFocus.CopyCodeHint");
        _copyCodeHintLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _copyCodeHintLabel.SetAppFontSize(11);
        _filePathLabel.GetParent().AddChild(_copyCodeHintLabel);
        _copyCodeBtn = new Button
        {
            Name = "CopyCodeButton",
            Text = "[C] ⧉ Copy code",
            TooltipText = "Copy the change's new code, to paste it yourself where it goes; then Mark Done (M) (C)",
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            FocusMode = FocusModeEnum.None
        };
        _copyCodeBtn.SetMeta("automation_id", "InspectionFocus.CopyCode");
        _filePathLabel.GetParent().AddChild(_copyCodeBtn);
        GodotStyleFactory.ApplyWpfButton(_copyCodeBtn, WpfButtonKind.Secondary, padX: 8, fontSize: 11, font: GodotFonts.Bold);
        _copyCodeBtn.Pressed += OnCopyCodePressed;
        _vfxTeardowns.Add(() => _copyCodeBtn.Pressed -= OnCopyCodePressed);

        // [B] Before/After at the end of the file bar
        _beforeAfterBtn = new Button
        {
            Name = "BeforeAfterButton",
            TooltipText = "Show the old code beside the new, with what changed marked as in a diff tool (B)",
            Visible = false,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            FocusMode = FocusModeEnum.None
        };
        _beforeAfterBtn.SetMeta("automation_id", "InspectionFocus.BeforeAfter");
        _filePathLabel.GetParent().AddChild(_beforeAfterBtn);
        GodotStyleFactory.ApplyWpfButton(_beforeAfterBtn, WpfButtonKind.Secondary, padX: 8, fontSize: 11, font: GodotFonts.Bold);
        _beforeAfterBtn.Pressed += OnBeforeAfterPressed;
        _vfxTeardowns.Add(() => _beforeAfterBtn.Pressed -= OnBeforeAfterPressed);
    }

    private (ScrollContainer Scroll, RichTextLabel Label) BuildDiffColumn(string header, string automationId)
    {
        var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        column.AddThemeConstantOverride("separation", 4);
        var title = new Label { Text = header };
        title.AddThemeFontOverride("font", GodotFonts.Bold);
        title.SetAppFontSize(10);
        title.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        column.AddChild(title);

        var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        panel.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WpfColors.CanvasBackground, WpfColors.BorderControl, cornerRadius: 3, padX: 6, padY: 6));
        var scroll = new ScrollContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        var label = new RichTextLabel
        {
            BbcodeEnabled = true,
            FitContent = true,
            ScrollActive = false,
            AutowrapMode = TextServer.AutowrapMode.Off,
            SelectionEnabled = true,
            ContextMenuEnabled = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        label.SetMeta("automation_id", automationId);
        StyleDiffLabel(label);
        scroll.AddChild(label);
        panel.AddChild(scroll);
        column.AddChild(panel);
        _diffRow.AddChild(column);
        return (scroll, label);
    }

    private static void StyleDiffLabel(RichTextLabel label)
    {
        label.AddThemeFontOverride("normal_font", GodotFonts.Mono);
        label.AddThemeFontOverride("bold_font", GodotFonts.MonoBold);
        label.AddThemeFontOverride("italics_font", GodotFonts.MonoItalic);
        label.AddThemeFontOverride("bold_italics_font", GodotFonts.MonoBoldItalic);
        foreach (var size in new[] { "normal_font_size", "bold_font_size", "italics_font_size", "bold_italics_font_size" })
        {
            label.SetAppFontSize(size, 13);
        }
        label.AddThemeColorOverride("default_color", WpfColors.TextPrimary);
    }

    private void OnCopyCodePressed()
    {
        var copy = _viewModel?.FocusModal?.CopyCodeCommand;
        if (copy?.CanExecute(null) == true) copy.Execute(null);
    }

    private void OnBeforeAfterPressed()
    {
        var toggle = _viewModel?.FocusModal?.ToggleBeforeCommand;
        if (toggle?.CanExecute(null) == true) toggle.Execute(null);
    }

    private void RefreshBeforeAfter(InspectionFocusViewModel mut)
    {
        _copyCodeBtn.Text = $"[C] {mut.CopyButtonText}";
        _copyCodeBtn.TooltipText = mut.CopyToolTip;
        _copyCodeBtn.Visible = _viewModel?.FocusModal?.CanCopyCode == true;
        string? hint = _viewModel?.FocusModal?.CopyCodeHint;
        _copyCodeHintLabel.Visible = !string.IsNullOrEmpty(hint);
        _copyCodeHintLabel.Text = hint ?? string.Empty;

        bool offered = mut.OffersBeforeAfter;
        bool shown = offered && _viewModel?.FocusModal?.IsBeforeShown == true;
        _beforeAfterBtn.Visible = offered;
        _beforeAfterBtn.Text = shown ? "[B] ⇆ New code only" : "[B] ⇆ Before/After";
        _codePayloadBox.Visible = !shown;
        _diffRow.Visible = shown;
        if (!shown) return;

        var diff = mut.BeforeAfterDiff;
        if (ReferenceEquals(diff, _shownDiff)) return;
        _shownDiff = diff;
        int widestRow = diff.Before.Concat(diff.After).Select(l => l.Text.Length).DefaultIfEmpty(0).Max();
        _beforeDiffLabel.Text = ToBbcode(diff.Before, isBefore: true, mut.FilePath, widestRow);
        _afterDiffLabel.Text = ToBbcode(diff.After, isBefore: false, mut.FilePath, widestRow);
        _beforeDiffScroll.ScrollVertical = 0;
        _afterDiffScroll.ScrollVertical = 0;
    }

    /// <summary>Re-renders on a theme change: the colours are written into the text.</summary>
    private void RestyleBeforeAfter()
    {
        if (_beforeDiffLabel == null) return;
        StyleDiffLabel(_beforeDiffLabel);
        StyleDiffLabel(_afterDiffLabel);
        // The file bar's buttons and hint, built in code: restyled with the theme like the rest of the view.
        _copyCodeHintLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        GodotStyleFactory.ApplyWpfButton(_copyCodeBtn, WpfButtonKind.Secondary, padX: 8, fontSize: 11, font: GodotFonts.Bold);
        GodotStyleFactory.ApplyWpfButton(_beforeAfterBtn, WpfButtonKind.Secondary, padX: 8, fontSize: 11, font: GodotFonts.Bold);
        _shownDiff = null;
    }

    /// <summary>
    /// One side as BBCode: syntax colours per token; a changed, removed or added row tinted, padded to the longest row so
    /// the tints line up (<paramref name="widestRow"/>: the longest row of both sides, so both end at the same place); a
    /// filler row faintly; changed words in bold italics, struck through on the Before side.
    /// </summary>
    private static string ToBbcode(IReadOnlyList<DiffLine> lines, bool isBefore, string? filePath, int widestRow)
    {
        string text = SideBySideDiff.TextOf(lines);
        string language = string.IsNullOrWhiteSpace(filePath) ? "cs" : Path.GetExtension(filePath).TrimStart('.');
        IReadOnlyList<HighlightedToken> tokens = DiffTokenizer.Tokenize(text, language);
        if (tokens.Sum(t => t.Text?.Length ?? 0) != text.Length) tokens = new[] { new HighlightedToken(text, "PlainText") };

        var theme = UserSettingsManager.Instance.Current.GraphTheme;
        string plain = "#" + WpfColors.TextPrimary.ToHtml(false);
        var colours = new List<string>(text.Length);
        foreach (var token in tokens)
        {
            if (string.IsNullOrEmpty(token.Text)) continue;
            bool isPlain = string.IsNullOrWhiteSpace(token.ScopeName) ||
                           token.ScopeName.Equals("PlainText", StringComparison.OrdinalIgnoreCase) ||
                           token.ScopeName.Equals("Plain Text", StringComparison.OrdinalIgnoreCase);
            string colour = isPlain ? plain : CelestialThemePalette.ResolveSyntaxScopeColorHex(token.ScopeName, theme);
            for (int k = 0; k < token.Text.Length; k++) colours.Add(colour);
        }

        var accent = isBefore ? WpfColors.AccentDanger : WpfColors.AccentSuccess;
        string rowTint = "#" + new Color(accent, 0.2f).ToHtml(true);
        string fillerTint = "#" + new Color(WpfColors.TextMuted, 0.08f).ToHtml(true);
        int width = widestRow + 2;

        var bbcode = new StringBuilder();
        int offset = 0;
        for (int row = 0; row < lines.Count; row++)
        {
            var line = lines[row];
            string? tint = line.Kind switch
            {
                DiffLineKind.Removed or DiffLineKind.Added or DiffLineKind.Changed => rowTint,
                DiffLineKind.Filler => fillerTint,
                _ => null
            };
            if (tint != null) bbcode.Append("[bgcolor=").Append(tint).Append(']');

            int start = 0;
            while (start < line.Text.Length)
            {
                string colour = ColourAt(offset + start);
                bool changed = InChange(line, start);
                int end = start + 1;
                while (end < line.Text.Length && ColourAt(offset + end) == colour && InChange(line, end) == changed) end++;
                bbcode.Append("[color=").Append(colour).Append(']');
                if (changed) bbcode.Append(isBefore ? "[b][i][s]" : "[b][i]");
                bbcode.Append(Escape(line.Text[start..end]));
                if (changed) bbcode.Append(isBefore ? "[/s][/i][/b]" : "[/i][/b]");
                bbcode.Append("[/color]");
                start = end;
            }

            if (tint != null)
            {
                bbcode.Append(' ', Math.Max(1, width - line.Text.Length));
                bbcode.Append("[/bgcolor]");
            }
            if (row < lines.Count - 1) bbcode.Append('\n');
            offset += line.Text.Length + 1;
        }
        return bbcode.ToString();

        string ColourAt(int index) => index < colours.Count ? colours[index] : plain;
    }

    private static bool InChange(DiffLine line, int column)
    {
        foreach (var span in line.Changes)
        {
            if (column >= span.Start && column < span.Start + span.Length) return true;
        }
        return false;
    }

    /// <summary>Code shows its brackets as they are: "[" would open a BBCode tag.</summary>
    private static string Escape(string text) => text.Replace("[", "[lb]");
}
