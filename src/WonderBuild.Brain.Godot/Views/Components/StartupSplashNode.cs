using Godot;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Godot's boot splash, drawn again over the app until its main view model is bound, then faded out. Godot drops its own
/// splash when the main scene starts, and startup (lock, services, prompts, binding) takes up to a second after that:
/// without this the window showed only the clear colour meanwhile. Colour and image are the project's boot splash
/// settings, so the two cannot drift apart.
/// </summary>
public sealed partial class StartupSplashNode : CanvasLayer
{
    private const string ColorSetting = "application/boot_splash/bg_color";
    private const string ImageSetting = "application/boot_splash/image";
    private const float FadeSeconds = 0.2f;

    private readonly float _displayScale;
    private Control? _cover;
    private bool _dismissed;

    public StartupSplashNode() : this(1f) { }

    /// <param name="displayScale">The UI's display scale: the boot splash shows its image at its own pixel size
    /// (stretch mode Disabled), so the copy is that size in screen pixels too.</param>
    public StartupSplashNode(float displayScale)
    {
        _displayScale = displayScale > 0f ? displayScale : 1f;
        Name = "StartupSplash";
        Layer = 128; // over every view and the effects' layers; a startup dialog dismisses it (BrainGodotRoot)
    }

    public override void _Ready()
    {
        _cover = new Control { Name = "Cover", MouseFilter = Control.MouseFilterEnum.Stop };
        _cover.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(_cover);

        var background = new ColorRect
        {
            Color = ProjectSettings.GetSetting(ColorSetting, new Color(0.035f, 0.047f, 0.071f)).AsColor(),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        background.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _cover.AddChild(background);

        string imagePath = ProjectSettings.GetSetting(ImageSetting, "").AsString();
        if (!string.IsNullOrEmpty(imagePath) && ResourceLoader.Exists(imagePath) && GD.Load<Texture2D>(imagePath) is { } image)
        {
            var centre = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            centre.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            centre.AddChild(new TextureRect
            {
                Texture = image,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                CustomMinimumSize = image.GetSize() / _displayScale,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            });
            _cover.AddChild(centre);
        }
    }

    /// <summary>Takes the splash away: faded when <paramref name="fade"/> (the app is drawn under it), at once otherwise.</summary>
    public void Dismiss(bool fade)
    {
        if (_dismissed || !IsInstanceValid(this)) return;
        _dismissed = true;
        if (!fade || _cover == null || !IsInsideTree())
        {
            QueueFree();
            return;
        }

        _cover.MouseFilter = Control.MouseFilterEnum.Ignore;
        var tween = CreateTween();
        tween.TweenProperty(_cover, "modulate:a", 0f, FadeSeconds);
        tween.TweenCallback(Callable.From(QueueFree));
    }
}
