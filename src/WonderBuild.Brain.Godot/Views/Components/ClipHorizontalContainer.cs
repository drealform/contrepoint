using System;
using System.Collections.Generic;
using Godot;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Single-child (or overlay) container that reports zero horizontal minimum size while preserving vertical minimum size,
/// allowing wide horizontal bars to shrink and clip cleanly below their natural width without forcing the window wider.
/// </summary>
internal partial class ClipHorizontalContainer : Container
{
    public override void _Ready()
    {
        ClipContents = true;
    }

    public override Vector2 _GetMinimumSize()
    {
        float maxHeight = 0f;
        int count = GetChildCount();
        for (int i = 0; i < count; i++)
        {
            if (GetChild(i) is Control { Visible: true } child)
            {
                float h = child.GetCombinedMinimumSize().Y;
                if (h > maxHeight) maxHeight = h;
            }
        }
        return new Vector2(0f, maxHeight);
    }

    public override void _Notification(int what)
    {
        if (what != NotificationSortChildren) return;

        var rect = new Rect2(Vector2.Zero, Size);
        int count = GetChildCount();
        for (int i = 0; i < count; i++)
        {
            if (GetChild(i) is Control { Visible: true } child)
            {
                FitChildInRect(child, rect);
            }
        }
    }

    public static ClipHorizontalContainer Wrap(Control target, string name = "HorizontalClip")
    {
        ArgumentNullException.ThrowIfNull(target);
        var parent = target.GetParent() ?? throw new InvalidOperationException($"{target.Name} has no parent to wrap.");
        int index = target.GetIndex();

        var clip = new ClipHorizontalContainer
        {
            Name = name,
            ClipContents = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = target.SizeFlagsVertical,
            MouseFilter = MouseFilterEnum.Pass
        };
        parent.AddChild(clip);
        parent.MoveChild(clip, index);
        target.Reparent(clip, keepGlobalTransform: false);
        target.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return clip;
    }

    public static ClipHorizontalContainer WrapRowSlice(HBoxContainer row, int startIndex, int count, string name = "LeftClip")
    {
        ArgumentNullException.ThrowIfNull(row);
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));

        var slice = new List<Control>(count);
        for (int i = 0; i < count; i++)
        {
            if (row.GetChild(startIndex + i) is Control child)
            {
                slice.Add(child);
            }
        }

        var clip = new ClipHorizontalContainer
        {
            Name = name,
            ClipContents = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.Fill,
            MouseFilter = MouseFilterEnum.Pass
        };

        var inner = new HBoxContainer
        {
            Name = "Row",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Pass
        };
        inner.AddThemeConstantOverride("separation", row.GetThemeConstant("separation"));
        clip.AddChild(inner);

        row.AddChild(clip);
        row.MoveChild(clip, startIndex);

        for (int i = 0; i < slice.Count; i++)
        {
            slice[i].Reparent(inner, keepGlobalTransform: false);
        }

        return clip;
    }
}
