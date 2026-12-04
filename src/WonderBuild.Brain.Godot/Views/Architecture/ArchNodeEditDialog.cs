using Godot;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// The editor behind <see cref="ArchTabViewModel.EditRequested"/> ("Rename / edit note…", "Edit label…", the focus
/// texts): it shows what the request names (a title field, editable or not; a note field or none) and saves once on OK
/// through the request's commit. It knows nothing of the map.
/// </summary>
internal sealed partial class ArchNodeEditDialog : ConfirmationDialog
{
    private readonly LineEdit _title;
    private readonly Label _titleReadOnly;
    private readonly TextEdit _note;
    private readonly Label _titleCaption;
    private readonly Label _noteCaption;
    private ArchEditRequest? _request;

    public ArchNodeEditDialog()
    {
        Title = "Edit node";
        OkButtonText = "Save";
        Exclusive = true;

        // Fills the dialog's content area, so resizing the window grows the note field.
        var box = new VBoxContainer { CustomMinimumSize = new Vector2(500, 0), SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        box.AddThemeConstantOverride("separation", 6);
        _titleCaption = Caption("TITLE");
        box.AddChild(_titleCaption);
        _title = new LineEdit { PlaceholderText = "Title" };
        box.AddChild(_title);
        _titleReadOnly = ArchUi.WrappedLabel(string.Empty, WpfColors.TextBright, 13, GodotFonts.SemiBold);
        box.AddChild(_titleReadOnly);
        box.AddChild(Spacer(4));
        _noteCaption = Caption("INVARIANT NOTE");
        box.AddChild(_noteCaption);
        // Notes are sentences: a wrapping multi-line field.
        _note = new TextEdit
        {
            PlaceholderText = "What must stay true here (optional); it goes into code generation for pinned nodes",
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            CustomMinimumSize = new Vector2(0, 96),
            ScrollFitContentHeight = false,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        box.AddChild(_note);
        AddChild(box);

        Confirmed += OnConfirmed;
        RegisterTextEnter(_title);
    }

    private const int FrameRadius = 8;

    private static Control Spacer(int height) => new Control { CustomMinimumSize = new Vector2(0, height), MouseFilter = Control.MouseFilterEnum.Ignore };

    /// <summary>The app's dark dialog look (panel, title bar, inputs, primary/secondary buttons), from the current theme.</summary>
    private void ApplyStyle()
    {
        // The panel sits inside the frame's 1 px border: its bottom corners follow the frame's rounding, or they show square.
        var panel = GodotStyleFactory.CreateBox(WpfColors.SurfaceBackground, WpfColors.SurfaceBackground, 0, 18, 14, 0);
        panel.CornerRadiusBottomLeft = panel.CornerRadiusBottomRight = FrameRadius - 1;
        AddThemeStyleboxOverride("panel", panel);

        // The embedded window frame also draws the title bar: its top expand margin is the bar's height.
        StyleBoxFlat Frame(Color border)
        {
            var frame = GodotStyleFactory.CreateBox(WpfColors.PanelBackground, border, FrameRadius, 0, 0, 1);
            frame.ExpandMarginLeft = frame.ExpandMarginRight = frame.ExpandMarginBottom = 1;
            frame.ExpandMarginTop = 34;
            frame.ShadowColor = new Color(0, 0, 0, 0.45f);
            frame.ShadowSize = 18;
            return frame;
        }
        AddThemeStyleboxOverride("embedded_border", Frame(WpfColors.AccentPrimary));
        AddThemeStyleboxOverride("embedded_unfocused_border", Frame(WpfColors.BorderMuted));
        AddThemeColorOverride("title_color", WpfColors.TextBright);
        AddThemeFontOverride("title_font", GodotFonts.SemiBold);
        AddThemeFontSizeOverride("title_font_size", GodotFontSizes.Size(13));
        // The close button's distance from the right edge (Godot's default puts it nearly on the border).
        AddThemeConstantOverride("close_h_offset", 30);

        foreach (Control input in new Control[] { _title, _note })
        {
            var normal = GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, WpfColors.BorderMuted, 5, 10, 7, 1);
            var focus = GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, WpfColors.AccentPrimary, 5, 10, 7, 1);
            input.AddThemeStyleboxOverride("normal", normal);
            input.AddThemeStyleboxOverride("focus", focus);
            input.AddThemeStyleboxOverride("read_only", normal);
            input.AddThemeColorOverride("font_color", WpfColors.TextBright);
            input.AddThemeColorOverride("font_placeholder_color", WpfColors.TextMuted);
            input.AddThemeColorOverride("caret_color", WpfColors.AccentLight);
            input.AddThemeColorOverride("selection_color", new Color(WpfColors.AccentPrimary, 0.35f));
            input.AddThemeFontOverride("font", GodotFonts.Ui);
            input.AddThemeFontSizeOverride("font_size", GodotFontSizes.Size(12));
        }

        GodotStyleFactory.ApplyWpfButton(GetOkButton(), WpfButtonKind.Primary, 18, 5, 5, 12);
        GodotStyleFactory.ApplyWpfButton(GetCancelButton(), WpfButtonKind.Secondary, 18, 5, 5, 12);
        GetOkButton().CustomMinimumSize = new Vector2(96, 30);
        GetCancelButton().CustomMinimumSize = new Vector2(96, 30);
    }

    public override void _ExitTree()
    {
        Confirmed -= OnConfirmed;
        base._ExitTree();
    }

    private static Label Caption(string text) => ArchUi.Label(text, WpfColors.TextMuted, 10, GodotFonts.Bold);

    /// <summary>Opens the editor <paramref name="request"/> describes.</summary>
    public void Open(ArchEditRequest request)
    {
        _request = request;
        Title = request.Heading;
        var title = request.Title;
        _titleCaption.Text = title.Caption.ToUpperInvariant();
        _title.Text = title.Text;
        _title.PlaceholderText = title.Placeholder;
        _title.Visible = !title.ReadOnly;
        _titleReadOnly.Text = title.Text;
        _titleReadOnly.Visible = title.ReadOnly;
        bool hasNote = request.Note != null;
        _noteCaption.Visible = hasNote;
        _note.Visible = hasNote;
        if (request.Note is { } note)
        {
            _noteCaption.Text = note.Caption.ToUpperInvariant();
            _note.Text = note.Text;
            _note.PlaceholderText = note.Placeholder;
            _note.TooltipText = note.ToolTip ?? string.Empty;
        }

        Theme = (GetParent() as Control)?.GetWindow()?.Theme;
        ApplyStyle();
        PopupCentered(new Vector2I(540, 0));
        if (!title.ReadOnly)
        {
            _title.GrabFocus();
            _title.SelectAll();
        }
        else if (hasNote)
        {
            _note.GrabFocus();
        }
    }

    private void OnConfirmed()
    {
        var request = _request;
        _request = null;
        request?.Commit(request.Title.ReadOnly ? null : _title.Text, request.Note != null ? _note.Text : null);
    }
}
