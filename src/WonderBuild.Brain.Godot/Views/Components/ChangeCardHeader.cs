using System;
using Godot;

namespace WonderBuild.Brain.Godot.Views.Components;

internal sealed partial class ChangeCardHeader : Container
{
    private const float Gap = 4;
    private static readonly StringName _font = "font";
    private static readonly StringName _fontSize = "font_size";

    private readonly Control _title;
    private readonly Label _symbol;
    private readonly Control _metadata;
    private readonly Control _status;
    private bool _metadataBelow;

    public ChangeCardHeader(Control title, Label symbol, Control metadata, Control status)
    {
        _title = title ?? throw new ArgumentNullException(nameof(title));
        _symbol = symbol ?? throw new ArgumentNullException(nameof(symbol));
        _metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
        _status = status ?? throw new ArgumentNullException(nameof(status));
        MouseFilter = MouseFilterEnum.Pass;
        AddChild(_title);
        AddChild(_metadata);
        AddChild(_status);
    }

    public override Vector2 _GetMinimumSize()
    {
        Vector2 title = _title.GetCombinedMinimumSize();
        Vector2 status = _status.GetCombinedMinimumSize();
        Vector2 metadata = _metadata.GetCombinedMinimumSize();
        return new Vector2(Math.Max(title.X + status.X + Gap, metadata.X), GetHeight(title, metadata, status));
    }

    public override void _Notification(int what)
    {
        if (what != NotificationSortChildren) return;
        Vector2 title = _title.GetCombinedMinimumSize();
        Vector2 metadata = _metadata.GetCombinedMinimumSize();
        Vector2 status = _status.GetCombinedMinimumSize();
        float symbolWidth = _symbol.GetThemeFont(_font).GetStringSize(_symbol.Text, fontSize: _symbol.GetThemeFontSize(_fontSize)).X;
        float naturalTitleWidth = title.X + Math.Max(0, (float)Math.Ceiling(symbolWidth) - _symbol.GetCombinedMinimumSize().X);
        bool below = naturalTitleWidth + metadata.X + status.X + 2 * Gap > Size.X;
        if (below != _metadataBelow)
        {
            _metadataBelow = below;
            UpdateMinimumSize();
        }

        float titleWidth = Math.Max(0, Size.X - status.X - Gap - (below ? 0 : metadata.X + Gap));
        float topHeight = below ? Math.Max(title.Y, status.Y) : GetHeight(title, metadata, status);
        FitChildInRect(_title, new Rect2(0, 0, titleWidth, topHeight));
        FitChildInRect(_status, new Rect2(Size.X - status.X, 0, status.X, topHeight));
        FitChildInRect(_metadata, below
            ? new Rect2(0, topHeight + Gap, metadata.X, metadata.Y)
            : new Rect2(titleWidth + Gap, 0, metadata.X, topHeight));
    }

    private float GetHeight(Vector2 title, Vector2 metadata, Vector2 status)
    {
        float height = Math.Max(title.Y, status.Y);
        return _metadataBelow ? height + Gap + metadata.Y : Math.Max(height, metadata.Y);
    }
}
