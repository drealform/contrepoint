using Godot;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Brain.Godot.Themes;

internal sealed class GodotFontSizes : IDisposable
{
    private static readonly StringName FontSize = "font_size";
    private static readonly StringName TitleButtonSize = "title_button_font_size";
    private static readonly StringName Zoom = "app_font_zoom";
    private static readonly StringName ZoomExcluded = "zoom_excluded";
    private static readonly StringName FittedWidth = "app_fitted_label_width";
    private static readonly StringName GraphCanvas = "app_graph_canvas";
    private static readonly StringName GraphText = "app_graph_text";
    private static readonly FontSizeItem PlainFont = new(FontSize);
    private static readonly FontSizeItem[] FontSizes =
    [
        PlainFont, new(TitleButtonSize), new("normal_font_size"), new("bold_font_size"),
        new("italics_font_size"), new("bold_italics_font_size"), new("mono_font_size")
    ];
    private static readonly StringName[] FontOverrideNames =
    [
        "font", "normal_font", "bold_font", "italics_font", "bold_italics_font", "mono_font"
    ];

    private static int _offset;
    private readonly Node _root;
    private readonly SceneTree _tree;
    private readonly Window _window;
    private readonly Theme? _previousTheme;
    private readonly Theme _theme = new();
    private readonly int _defaultSize;
    private readonly (StringName Item, StringName Type, int Size)[] _defaultSizes;

    public GodotFontSizes(Node root, UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(settings);
        _root = root;
        _tree = root.GetTree();
        _window = root.GetWindow();
        _previousTheme = _window.Theme;
        var defaults = ThemeDB.GetDefaultTheme();
        _defaultSize = defaults.DefaultFontSize > 0 ? defaults.DefaultFontSize : ThemeDB.FallbackFontSize;
        _defaultSizes = (from type in defaults.GetFontSizeTypeList()
                         from item in defaults.GetFontSizeList(type)
                         select (new StringName(item), new StringName(type), defaults.GetFontSize(item, type))).ToArray();

        _offset = settings.GetGlobalFontSizeOffset();
        _theme.DefaultFont = GodotFonts.Ui;
        UpgradeSceneFonts(_root);
        UpdateTheme();
        _window.Theme = _theme;
        _tree.NodeAdded += OnNodeAdded;
    }

    /// <summary>Applies a changed global font size offset; false when it did not change.</summary>
    public bool ApplySettings(UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        int offset = settings.GetGlobalFontSizeOffset();
        if (_offset == offset) return false;

        _offset = offset;
        _theme.DefaultFont = GodotFonts.Ui;
        UpgradeSceneFonts(_root);
        UpdateTheme();
        Refresh(_root);
        return true;
    }

    public void Dispose()
    {
        _tree.NodeAdded -= OnNodeAdded;
        _window.Theme = _previousTheme;
        _offset = 0;
        _theme.Dispose();
    }

    public static int Size(int baseSize) => Math.Max(1, baseSize + _offset);

    public static void MarkGraphCanvas(Node canvas) => canvas.SetMeta(GraphCanvas, true);

    public static void ExcludeFromZoom(Node node) => node.SetMeta(ZoomExcluded, true);

    public static void ApplyZoom(Node root, double scale)
    {
        int childCount = root.GetChildCount();
        for (int i = 0; i < childCount; i++) ApplyZoomTo(root.GetChild(i), scale);
    }

    private static void ApplyZoomTo(Node node, double scale)
    {
        if (node.HasMeta(ZoomExcluded)) return;

        if (node is Control control)
        {
            control.SetMeta(Zoom, scale);
            if (control is RichTextLabel)
            {
                for (int fontIndex = 2; fontIndex < FontSizes.Length; fontIndex++)
                    ApplyZoom(control, FontSizes[fontIndex], scale);
            }
            else
            {
                ApplyZoom(control, PlainFont, scale);
            }
            RefreshFittedWidth(control);
        }
        ApplyZoom(node, scale);
    }

    /// <summary>Gives a control added after the zoom was set (a streaming answer's next part) the zoom of its parent.</summary>
    public static void ApplyZoomOf(Control parent, Node added)
    {
        if (parent.HasMeta(Zoom)) ApplyZoomTo(added, parent.GetMeta(Zoom).AsDouble());
    }

    public static void SetAppFontSize(Control control, int baseSize, StringName? item = null)
    {
        var font = ResolveItem(item);
        control.SetMeta(font.BaseSize, baseSize);
        control.AddThemeFontSizeOverride(font.Name, GetControlSize(control, baseSize));
    }

    public static void SetAppFontSize(Window window, int baseSize)
    {
        window.SetMeta(PlainFont.BaseSize, baseSize);
        window.AddThemeFontSizeOverride(FontSize, Size(baseSize));
    }

    public static void FitLabelWidth(Label label, float maxWidth, float padding)
    {
        label.SetMeta(FittedWidth, new Vector2(maxWidth, padding));
        RefreshFittedWidth(label);
    }

    private static void RefreshFittedWidth(Control control)
    {
        if (control is not Label label || !label.HasMeta(FittedWidth)) return;

        Vector2 fit = label.GetMeta(FittedWidth).AsVector2();
        var font = label.GetThemeFont("font");
        int fontSize = label.GetThemeFontSize(FontSize);
        float width = font.GetStringSize(label.Text, HorizontalAlignment.Left, -1, fontSize).X;
        label.CustomMinimumSize = new Vector2(Math.Min(width + fit.Y, fit.X), label.CustomMinimumSize.Y);
    }

    private static int GetControlSize(Control control, int baseSize)
    {
        double scale = control.HasMeta(Zoom) ? control.GetMeta(Zoom).AsDouble() : 1.0;
        return Math.Max(1, (int)Math.Round(Size(baseSize) * scale));
    }

    private static FontSizeItem ResolveItem(StringName? name)
    {
        if (name == null || name == FontSize) return PlainFont;
        foreach (var item in FontSizes)
        {
            if (item.Name == name) return item;
        }
        throw new ArgumentException($"Unsupported app font size item '{name}'.", nameof(name));
    }

    private void UpdateTheme()
    {
        // Batch the native theme notifications so the control tree invalidates its font caches once.
        _theme.SetBlockSignals(true);
        try
        {
            _theme.DefaultFontSize = Size(_defaultSize);
            foreach (var entry in _defaultSizes)
                _theme.SetFontSize(entry.Item, entry.Type, Size(entry.Size));
        }
        finally
        {
            _theme.SetBlockSignals(false);
        }
        _theme.EmitChanged();
    }

    private static void OnNodeAdded(Node node)
    {
        if (node is Control addedControl)
        {
            UpgradeControlFonts(addedControl);
            if (IsGraphText(addedControl))
            {
                RegisterGraphText(addedControl);
                return;
            }
        }

        // Scene-authored overrides are present before _Ready; runtime overrides go through SetAppFontSize.
        if (node.Owner == null && string.IsNullOrEmpty(node.SceneFilePath)) return;
        if (node is Control control && control.HasThemeFontSizeOverride(FontSize) && !node.HasMeta(PlainFont.BaseSize))
            SetAppFontSize(control, control.GetThemeFontSize(FontSize));
        else if (node is Window window && window.HasThemeFontSizeOverride(FontSize) && !node.HasMeta(PlainFont.BaseSize))
            SetAppFontSize(window, window.GetThemeFontSize(FontSize));
    }

    private static bool IsGraphText(Control control)
    {
        if (control is not (Label or Button or TextEdit or LineEdit)) return false;
        for (Node parent = control.GetParent(); parent != null && parent is not Window; parent = parent.GetParent())
        {
            if (parent.HasMeta(GraphCanvas)) return true;
        }
        return false;
    }

    private static void RegisterGraphText(Control control)
    {
        if (control.HasMeta(GraphText)) return;

        int baseSize = control.GetThemeFontSize(FontSize);
        if (control.HasMeta(PlainFont.BaseSize))
            baseSize = control.GetMeta(PlainFont.BaseSize).AsInt32();
        else if (!control.HasThemeFontSizeOverride(FontSize))
            baseSize -= _offset;
        control.SetMeta(GraphText, true);
        SetAppFontSize(control, baseSize);
        RefreshFittedWidth(control);
    }

    private static void UpgradeSceneFonts(Node root)
    {
        if (root is Control control)
        {
            UpgradeControlFonts(control);
        }

        int childCount = root.GetChildCount();
        for (int i = 0; i < childCount; i++)
        {
            UpgradeSceneFonts(root.GetChild(i));
        }
    }

    private static void UpgradeControlFonts(Control control)
    {
        foreach (var item in FontOverrideNames)
        {
            if (control.HasThemeFontOverride(item) && control.GetThemeFont(item) is SystemFont systemFont)
            {
                GodotFonts.ApplyCrispDefaults(systemFont);
            }
        }
    }

    private static void Refresh(Node node)
    {
        if (node is Control control)
        {
            foreach (var item in FontSizes)
            {
                if (control.HasMeta(item.BaseSize))
                    control.AddThemeFontSizeOverride(item.Name, GetControlSize(control, control.GetMeta(item.BaseSize).AsInt32()));
            }
            RefreshFittedWidth(control);
        }
        else if (node is Window window && window.HasMeta(PlainFont.BaseSize))
        {
            window.AddThemeFontSizeOverride(FontSize, Size(window.GetMeta(PlainFont.BaseSize).AsInt32()));
        }

        foreach (Node child in node.GetChildren(includeInternal: true))
            Refresh(child);
    }

    private static void ApplyZoom(Control control, FontSizeItem item, double scale)
    {
        if (!control.HasMeta(item.BaseSize))
        {
            if (scale == 1.0 && !control.HasThemeFontSizeOverride(item.Name)) return;
            control.SetMeta(item.BaseSize, control.GetThemeFontSize(item.Name) - _offset);
        }
        control.AddThemeFontSizeOverride(item.Name, GetControlSize(control, control.GetMeta(item.BaseSize).AsInt32()));
    }

    private readonly record struct FontSizeItem(StringName Name)
    {
        public StringName BaseSize { get; } = new($"app_base_{Name}");
    }
}

internal static class GodotFontSizeExtensions
{
    public static void SetAppFontSize(this Control control, int baseSize) =>
        GodotFontSizes.SetAppFontSize(control, baseSize);

    public static void SetAppFontSize(this Window window, int baseSize) =>
        GodotFontSizes.SetAppFontSize(window, baseSize);

    public static void SetAppFontSize(this Control control, StringName item, int baseSize) =>
        GodotFontSizes.SetAppFontSize(control, baseSize, item);
}
