using System;
using System.Collections.Generic;
using Godot;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Audio;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Godot.Common;

/// <summary>
/// Global context menu for any text element across Godot views (Labels, TextEdits, CodeEdits, Cards).
/// Provides identical parity with WPF's GlobalTextBlockCopyMenu:
/// - 📋 Copy (copies text to clipboard)
/// - 🔊 Read / ■ Stop Reading (reads text aloud via Narrator or stops active speech)
/// </summary>
public static class GodotGlobalTextContextMenu
{
    private static PopupMenu? _popupMenu;
    private static string? _activeText;
    private static string? _activeSpokenText;
    private static SceneTree? _watchedTree;
    private static readonly Dictionary<Control, BuiltInTextMenuBinding> _textMenuBindings = new();

    /// <summary>Custom id of the Read item appended to built-in TextEdit/LineEdit menus (beyond Godot's MenuItems ids).</summary>
    internal const int BuiltInMenuReadId = 7701;
    private const string ReadLabel = "Read";
    private const string StopLabel = "■ Stop Reading";
    private static readonly StringName MenuAction = "ui_menu";

    public static void Initialize(Node rootNode)
    {
        ArgumentNullException.ThrowIfNull(rootNode);

        if (_popupMenu != null && GodotObject.IsInstanceValid(_popupMenu))
        {
            return;
        }

        _popupMenu = new PopupMenu();
        _popupMenu.Name = "GlobalTextContextMenu";
        _popupMenu.IdPressed += OnMenuItemPressed;
        _popupMenu.TreeExiting += OnPopupTreeExiting;
        rootNode.AddChild(_popupMenu);

        WatchTextInputs(rootNode.GetTree());
    }

    private static void OnPopupTreeExiting()
    {
        if (_popupMenu == null)
        {
            return;
        }

        _popupMenu.IdPressed -= OnMenuItemPressed;
        _popupMenu.TreeExiting -= OnPopupTreeExiting;
        _popupMenu = null;
        _activeText = null;

        StopWatchingTextInputs();
    }

    /// <summary>
    /// Extends the built-in context menu of every TextEdit/CodeEdit/LineEdit with a Read item:
    /// those already in the tree now, and every one added later.
    /// </summary>
    private static void WatchTextInputs(SceneTree? tree)
    {
        if (tree == null || ReferenceEquals(tree, _watchedTree))
        {
            return;
        }

        StopWatchingTextInputs();
        _watchedTree = tree;
        tree.NodeAdded += OnTreeNodeAdded;
        tree.NodeRemoved += OnTreeNodeRemoved;

        foreach (Node existing in tree.Root.FindChildren("*", "TextEdit", true, false))
        {
            OnTreeNodeAdded(existing);
        }

        foreach (Node existing in tree.Root.FindChildren("*", "LineEdit", true, false))
        {
            OnTreeNodeAdded(existing);
        }
    }

    private static void StopWatchingTextInputs()
    {
        if (GodotObject.IsInstanceValid(_watchedTree))
        {
            _watchedTree!.NodeAdded -= OnTreeNodeAdded;
            _watchedTree.NodeRemoved -= OnTreeNodeRemoved;
        }
        _watchedTree = null;

        foreach (var binding in _textMenuBindings.Values)
        {
            binding.Dispose();
        }
        _textMenuBindings.Clear();
    }

    private static void OnTreeNodeAdded(Node node)
    {
        if (node is Control control && node is TextEdit or LineEdit && !_textMenuBindings.ContainsKey(control))
        {
            _textMenuBindings.Add(control, new BuiltInTextMenuBinding(control));
        }
    }

    private static void OnTreeNodeRemoved(Node node)
    {
        if (node is Control control && _textMenuBindings.Remove(control, out var binding))
        {
            binding.Dispose();
        }
    }

    private sealed class BuiltInTextMenuBinding : IDisposable
    {
        private readonly Control _control;
        private PopupMenu? _menu;

        public BuiltInTextMenuBinding(Control control)
        {
            _control = control;
            _control.GuiInput += OnGuiInput;
        }

        private void OnGuiInput(InputEvent input)
        {
            if (_menu != null || _control.IsQueuedForDeletion() ||
                (input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right }
                    && !input.IsActionPressed(MenuAction)))
            {
                return;
            }

            // GuiInput runs before the native control opens the menu. Create it only on demand.
            _menu = _control switch
            {
                TextEdit { ContextMenuEnabled: true } edit => edit.GetMenu(),
                LineEdit { ContextMenuEnabled: true, Secret: false } edit => edit.GetMenu(),
                _ => null
            };
            if (_menu == null) return;

            _menu.AboutToPopup += OnAboutToPopup;
            _menu.IdPressed += OnIdPressed;
        }

        private void OnAboutToPopup()
        {
            if (_menu is { } menu) OnBuiltInMenuAboutToPopup(_control, menu);
        }

        private void OnIdPressed(long id) => OnBuiltInMenuIdPressed(_control, id);

        public void Dispose()
        {
            if (GodotObject.IsInstanceValid(_control)) _control.GuiInput -= OnGuiInput;
            if (_menu is { } menu && GodotObject.IsInstanceValid(menu))
            {
                menu.AboutToPopup -= OnAboutToPopup;
                menu.IdPressed -= OnIdPressed;
            }
            _menu = null;
        }
    }

    private static void EnsureReadItem(PopupMenu menu)
    {
        if (menu.GetItemIndex(BuiltInMenuReadId) >= 0)
        {
            return;
        }

        menu.AddSeparator();
        menu.AddItem(ReadLabel, BuiltInMenuReadId);
        SetLineIcon(menu, menu.GetItemIndex(BuiltInMenuReadId), LineIcons.Lyre);
    }

    /// <summary>A line icon on a menu item, tinted like the menu text (null path clears it).</summary>
    private static void SetLineIcon(PopupMenu menu, int index, string? pathData)
    {
        if (pathData == null)
        {
            menu.SetItemIcon(index, null);
            return;
        }

        menu.SetItemIcon(index, LineIconTextures.Get(pathData));
        menu.SetItemIconMaxWidth(index, 14);
        menu.SetItemIconModulate(index, WpfColors.TextPrimary);
    }

    private static void OnBuiltInMenuAboutToPopup(Control control, PopupMenu menu)
    {
        if (!GodotObject.IsInstanceValid(control) || !GodotObject.IsInstanceValid(menu))
        {
            return;
        }

        // Godot may rebuild the menu before showing it; re-append the item if it was cleared.
        EnsureReadItem(menu);

        int index = menu.GetItemIndex(BuiltInMenuReadId);
        bool speaking = Narrator.Instance.IsSpeaking;
        menu.SetItemText(index, speaking ? StopLabel : ReadLabel);
        SetLineIcon(menu, index, speaking ? null : LineIcons.Lyre);
        menu.SetItemDisabled(index, !speaking && string.IsNullOrWhiteSpace(ResolveBuiltInMenuText(control)));
    }

    private static void OnBuiltInMenuIdPressed(Control control, long id)
    {
        if (id != BuiltInMenuReadId || !GodotObject.IsInstanceValid(control))
        {
            return;
        }

        if (Narrator.Instance.IsSpeaking)
        {
            Narrator.Instance.Stop();
            return;
        }

        string? text = ResolveBuiltInMenuText(control);
        if (!string.IsNullOrWhiteSpace(text))
        {
            _ = Narrator.Instance.SpeakAsync(text);
        }
    }

    private static string? ResolveBuiltInMenuText(Control control)
    {
        // Never read masked input (passwords, API keys) aloud.
        if (control is LineEdit { Secret: true })
        {
            return null;
        }

        return ResolveText(control, null);
    }

    public static void Open(Control target, string text, Vector2 screenPos, string? spokenText = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (string.IsNullOrWhiteSpace(text)) return;

        if (_popupMenu == null || !GodotObject.IsInstanceValid(_popupMenu))
        {
            var root = target.GetTree()?.Root;
            if (root != null)
            {
                Initialize(root);
            }
        }

        if (_popupMenu == null) return;

        _activeText = text;
        _activeSpokenText = spokenText ?? text;
        _popupMenu.Clear();

        _popupMenu.AddItem("Copy", 1);
        SetLineIcon(_popupMenu, _popupMenu.GetItemIndex(1), LineIcons.Folios);
        _popupMenu.AddSeparator();

        if (Narrator.Instance.IsSpeaking)
        {
            _popupMenu.AddItem("■ Stop Reading", 2);
        }
        else
        {
            _popupMenu.AddItem(ReadLabel, 2);
            SetLineIcon(_popupMenu, _popupMenu.GetItemIndex(2), LineIcons.Lyre);
        }

        Themes.GodotStyleFactory.ApplyPopupMenuStyle(_popupMenu);
        _popupMenu.Position = (Vector2I)screenPos;
        _popupMenu.Popup();
    }

    private static void OnMenuItemPressed(long id)
    {
        if (string.IsNullOrEmpty(_activeText)) return;

        switch (id)
        {
            case 1:
                try
                {
                    DisplayServer.ClipboardSet(_activeText);
                }
                catch (Exception ex)
                {
                    Serilog.Log.Debug(ex, "[GlobalTextContextMenu] Failed to set clipboard.");
                }
                break;

            case 2:
                if (Narrator.Instance.IsSpeaking)
                {
                    Narrator.Instance.Stop();
                }
                else
                {
                    _ = Narrator.Instance.SpeakAsync(_activeSpokenText ?? _activeText);
                }
                break;
        }
    }

    /// <summary>
    /// Attaches the global Copy &amp; Read context menu to any Godot Control on right-click.
    /// The subscription is owned by a child binder node and torn down when the control leaves the tree.
    /// Calling again on the same control replaces the text accessor instead of stacking handlers.
    /// </summary>
    public static T EnableTextContextMenu<T>(this T control, Func<string?>? textAccessor = null, Func<string?>? spokenTextAccessor = null) where T : Control
    {
        ArgumentNullException.ThrowIfNull(control);

        control.MouseFilter = Control.MouseFilterEnum.Stop;

        foreach (Node child in control.GetChildren(true))
        {
            if (child is TextContextMenuBinder existing)
            {
                existing.TextAccessor = textAccessor;
                existing.SpokenTextAccessor = spokenTextAccessor;
                return control;
            }
        }

        var binder = new TextContextMenuBinder { TextAccessor = textAccessor, SpokenTextAccessor = spokenTextAccessor };
        control.AddChild(binder, false, Node.InternalMode.Back);
        return control;
    }

    internal static string? ResolveText(Control control, Func<string?>? textAccessor)
    {
        if (textAccessor != null)
        {
            return textAccessor();
        }

        return control switch
        {
            Label label => label.Text,
            CodeEdit codeEdit => codeEdit.HasSelection() ? codeEdit.GetSelectedText() : codeEdit.Text,
            TextEdit textEdit => textEdit.HasSelection() ? textEdit.GetSelectedText() : textEdit.Text,
            LineEdit lineEdit => lineEdit.HasSelection() ? lineEdit.GetSelectedText() : lineEdit.Text,
            _ => string.IsNullOrWhiteSpace(control.TooltipText) ? null : control.TooltipText
        };
    }
}
