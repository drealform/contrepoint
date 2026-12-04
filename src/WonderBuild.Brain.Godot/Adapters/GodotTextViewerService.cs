using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Brain.Godot.Adapters;

internal sealed class GodotTextViewerService(IUiDispatcher dispatcher, Node host) : ITextViewerService
{
    private static readonly Vector2I ViewerSize = new(900, 700);
    private readonly IUiDispatcher _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    private readonly Node _host = host ?? throw new ArgumentNullException(nameof(host));

    public void Show(string title, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(text);
        _dispatcher.Invoke(() => ShowWindow(title, text));
    }

    private void ShowWindow(string title, string text)
    {
        if (GodotUiDispatcher.IsShuttingDown || !_host.IsInsideTree()) return;

        var window = new Window
        {
            Name = "TextViewer",
            Title = title,
            AccessibilityName = title,
            Visible = false,
            Transient = true,
            GuiSnapControlsToPixels = true,
            Oversampling = true,
            ForceNative = DisplayServer.HasFeature(DisplayServer.Feature.Subwindows)
        };
        window.SetMeta(GodotAutomation.IdKey, "TextViewer");
        var editor = CreateEditor(text);
        window.AddChild(editor);

        void Detach()
        {
            window.CloseRequested -= window.QueueFree;
            window.TreeExiting -= Detach;
        }
        window.CloseRequested += window.QueueFree;
        window.TreeExiting += Detach;

        _host.AddChild(window);
        editor.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        window.PopupCenteredClamped(ViewerSize, 0.95f);
        editor.GrabFocus();
    }

    private static CodeEdit CreateEditor(string text)
    {
        var editor = new CodeEdit
        {
            Text = text,
            Editable = false,
            SelectingEnabled = true,
            WrapMode = TextEdit.LineWrappingMode.Boundary
        }.WithAutomationId("TextViewer.Output", "Read-only output");
        editor.SetAppFontSize(12);
        editor.AddThemeFontOverride("font", GodotFonts.Mono);
        GodotStyleFactory.ApplyCodeEditTheme(editor);
        return editor;
    }
}
