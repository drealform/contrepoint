using Godot;

namespace WonderBuild.Brain.Godot.Views.Components;

public partial class ShellLayoutNode : Container
{
    [Export] private Control _content = null!;
    private bool _isReady;

    public override void _Ready()
    {
        ArgumentNullException.ThrowIfNull(_content);
        _isReady = true;
        QueueSort();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationSortChildren && _isReady)
        {
            FitChildInRect(_content, new Rect2(Vector2.Zero, Size));
        }
    }
}
