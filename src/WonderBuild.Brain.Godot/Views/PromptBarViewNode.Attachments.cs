using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Attachment tray handlers, attach action and attachment chips of the prompt bar.</summary>
public partial class PromptBarViewNode
{
    private void OnAttachmentTrayPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        RefreshTrayState();
    }

    private void OnAttachmentsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebuildAttachmentChips();
        RefreshTrayState();
    }

    private void OnAttachPressed()
    {
        if (_viewModel is { CanConfigurePrompt: true } && _viewModel.AttachFilesCommand.CanExecute(null))
        {
            _viewModel.AttachFilesCommand.Execute(null);
        }
    }

    private void OnPhase0Toggled(bool isChecked)
    {
        if (_attachmentTray == null) return;
        _attachmentTray.PassAttachmentsToDiscovery = isChecked;
    }

    private void OnPhase2Toggled(bool isChecked)
    {
        if (_attachmentTray == null) return;
        _attachmentTray.PassAttachmentsToCodeGen = isChecked;
    }

    private void RebuildAttachmentChips()
    {
        RunTeardowns(_chipTeardowns);
        DetachAndFreeChildren(_attachmentChipsContainer);
        if (_attachmentTray == null) return;

        foreach (var item in _attachmentTray.Items)
        {
            _attachmentChipsContainer.AddChild(CreateAttachmentChip(item));
        }
    }

    private Control CreateAttachmentChip(PromptAttachmentItemViewModel item)
    {
        var chip = new PanelContainer
        {
            TooltipText = $"{item.FileName}\nType: {item.MimeType}\nSize: {item.FileSizeDisplay}\nEstimated Tokens: {item.EstimatedTokens}"
        };
        chip.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(ChipBg, ChipBorder, 4, 6, 3));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 5);

        row.AddChild(LineIconTextures.Rect(item.KindIconData, WpfColors.TextBright, 13f));
        var nameLabel = GodotStyleFactory.CreateLabel(item.FileName, WpfColors.TextBright, 11, GodotFonts.MonoBold);
        nameLabel.MouseFilter = MouseFilterEnum.Pass;
        nameLabel.TooltipText = item.FileName;
        GodotStyleFactory.FitLabelWidth(nameLabel, 140.0f);
        row.AddChild(nameLabel);

        var sizeBadge = new PanelContainer { TooltipText = $"Estimated tokens: {item.TokenBadge}", SizeFlagsVertical = SizeFlags.ShrinkCenter };
        sizeBadge.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(SizeBadgeBg, SizeBadgeBorder, 3, 4, 1));
        sizeBadge.AddChild(GodotStyleFactory.CreateLabel(item.FileSizeDisplay, WpfColors.AccentWarning, 10, GodotFonts.MonoBold));
        row.AddChild(sizeBadge);
        row.AddChild(CreateChipRemoveButton(item));

        chip.AddChild(row);
        return chip;
    }

    private Button CreateChipRemoveButton(PromptAttachmentItemViewModel item)
    {
        var removeBtn = new Button
        {
            Text = "✕",
            TooltipText = "Remove attachment",
            CustomMinimumSize = new Vector2(16, 16),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        GodotStyleFactory.ApplyButtonStates(
            removeBtn,
            GodotStyleFactory.CreateBox(Colors.Transparent, Colors.Transparent, 2, 0, 0, 0),
            GodotStyleFactory.CreateBox(WpfColors.AccentDanger, WpfColors.AccentDanger, 2, 0, 0, 0),
            GodotStyleFactory.CreateBox(WpfColors.AccentDanger.Darkened(0.2f), WpfColors.AccentDanger, 2, 0, 0, 0),
            GodotStyleFactory.CreateBox(Colors.Transparent, Colors.Transparent, 2, 0, 0, 0),
            WpfColors.TextMuted,
            WpfColors.TextBright,
            WpfColors.TextDisabled);
        removeBtn.SetAppFontSize(9);

        void OnRemovePressed()
        {
            if (_viewModel is { CanConfigurePrompt: true } && item.RemoveCommand.CanExecute(null))
            {
                item.RemoveCommand.Execute(null);
            }
        }

        removeBtn.Pressed += OnRemovePressed;
        _chipTeardowns.Add(() =>
        {
            if (GodotObject.IsInstanceValid(removeBtn))
            {
                removeBtn.Pressed -= OnRemovePressed;
            }
        });
        return removeBtn;
    }
}
