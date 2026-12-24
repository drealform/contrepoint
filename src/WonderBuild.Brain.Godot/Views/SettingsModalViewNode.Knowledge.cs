using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Workspace tab: the core knowledge files (sent in full with every request), above the exclusions; built in code once.</summary>
public partial class SettingsModalViewNode : Control
{
    private VBoxContainer? _knowledgeSection;
    private VBoxContainer? _knowledgeList;
    private Label? _knowledgeTitle;
    private Label? _knowledgeHint;
    private Label? _knowledgeTotal;
    private Button? _addKnowledgeBtn;
    private Button? _browseKnowledgeBtn;
    private readonly List<Action> _knowledgeItemTeardowns = new();

    private void PopulateKnowledgeFiles(WorkspaceSettingsSectionViewModel wsSec)
    {
        if (!EnsureKnowledgeSection()) return;

        ClearKnowledgeItemSubscriptions();
        foreach (Node child in _knowledgeList!.GetChildren()) child.QueueFree();
        foreach (var item in wsSec.KnowledgeFiles) _knowledgeList.AddChild(CreateKnowledgeRow(item));
        _knowledgeTotal!.Text = wsSec.KnowledgeTotalText;
        StyleKnowledgeSection();
    }

    private bool EnsureKnowledgeSection()
    {
        if (_knowledgeSection != null && GodotObject.IsInstanceValid(_knowledgeSection)) return true;
        if (_exclusionListStack.GetParent()?.GetParent() is not Control body) return false;

        var section = new VBoxContainer { Name = "KnowledgeSection" };
        section.AddThemeConstantOverride("separation", 6);
        _knowledgeTitle = new Label { Text = "Core Knowledge Files" };
        _knowledgeTitle.SetAppFontSize(13);
        _knowledgeHint = new Label
        {
            Text = "Sent in full with every request, so keep them short. For a document only some requests need, list it in CONTREPOINT.md with when to use it.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _knowledgeHint.SetAppFontSize(11);
        _knowledgeList = new VBoxContainer { Name = "KnowledgeList" };
        _knowledgeList.AddThemeConstantOverride("separation", 4);
        _knowledgeTotal = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _knowledgeTotal.SetAppFontSize(11);

        var inputRow = new HBoxContainer();
        inputRow.AddThemeConstantOverride("separation", 6);
        var input = new LineEdit
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            PlaceholderText = "e.g. docs/style.md",
            AccessibilityName = "Path of a core knowledge file, relative to the workspace",
        };
        input.SetAppFontSize(11);
        input.SetMeta("automation_id", "Settings.KnowledgeInput");
        _addKnowledgeBtn = new Button { Text = "+ Add File", CustomMinimumSize = new Vector2(0, 28) }.WithAutomationId("Settings.AddKnowledgeFile");
        _browseKnowledgeBtn = new Button { Text = "Browse...", CustomMinimumSize = new Vector2(0, 28) }.WithAutomationId("Settings.BrowseKnowledgeFile");
        _addKnowledgeBtn.SetAppFontSize(12);
        _browseKnowledgeBtn.SetAppFontSize(12);
        var addBtn = _addKnowledgeBtn;
        var browseBtn = _browseKnowledgeBtn;
        _uiTeardowns.Add(GodotVfxHelper.AttachButtonJuice(addBtn));
        _uiTeardowns.Add(GodotVfxHelper.AttachButtonJuice(browseBtn));

        void OnAdd()
        {
            if (_viewModel == null) return;
            _viewModel.WorkspaceSection.NewKnowledgeFileText = input.Text;
            _viewModel.WorkspaceSection.AddKnowledgeFile();
            input.Text = string.Empty;
        }
        void OnSubmitted(string _) => OnAdd();
        async void OnBrowse()
        {
            try
            {
                if (_viewModel != null) await _viewModel.WorkspaceSection.PickKnowledgeFileAsync();
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[SettingsModalViewNode] PickKnowledgeFileAsync failed: {ex.Message}");
            }
        }
        addBtn.Pressed += OnAdd;
        input.TextSubmitted += OnSubmitted;
        browseBtn.Pressed += OnBrowse;
        _uiTeardowns.Add(() =>
        {
            ClearKnowledgeItemSubscriptions();
            if (GodotObject.IsInstanceValid(addBtn)) addBtn.Pressed -= OnAdd;
            if (GodotObject.IsInstanceValid(input)) input.TextSubmitted -= OnSubmitted;
            if (GodotObject.IsInstanceValid(browseBtn)) browseBtn.Pressed -= OnBrowse;
        });

        inputRow.AddChild(input);
        inputRow.AddChild(addBtn);
        inputRow.AddChild(browseBtn);
        section.AddChild(_knowledgeTitle);
        section.AddChild(_knowledgeHint);
        section.AddChild(_knowledgeList);
        section.AddChild(_knowledgeTotal);
        section.AddChild(inputRow);
        body.AddChild(section);
        body.MoveChild(section, 0);
        _knowledgeSection = section;
        return true;
    }

    private HBoxContainer CreateKnowledgeRow(CoreKnowledgeFileItem item)
    {
        var row = new HBoxContainer { CustomMinimumSize = new Vector2(0, 26) };
        row.AddThemeConstantOverride("separation", 10);
        var path = new Label
        {
            Text = item.Path,
            TooltipText = item.Path,
            MouseFilter = MouseFilterEnum.Pass,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        };
        path.AddThemeFontOverride("font", GodotFonts.Mono);
        path.SetAppFontSize(12);
        path.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(_palette.PrimaryTextHex));
        var detail = new Label { Text = item.Detail, VerticalAlignment = VerticalAlignment.Center };
        detail.SetAppFontSize(11);
        detail.AddThemeColorOverride("font_color", item.IsProblem ? WpfColors.AccentDanger : WpfColors.TextMuted);
        row.AddChild(path);
        row.AddChild(detail);

        if (item.RemoveCommand is { } remove)
        {
            bool light = WpfColors.IsLightTheme;
            var button = CreateDynamicBtn("✕", light ? "#FEE2E2" : "#26181A", light ? "#DC2626" : AccentDangerHex, light ? "#991B1B" : "#FFB4BA", _knowledgeItemTeardowns);
            button.CustomMinimumSize = new Vector2(24, 26);
            button.TooltipText = "Remove from the list (the file stays)";
            button.AccessibilityName = $"Remove {item.Path}";
            void OnRemove() => remove.Execute(null);
            button.Pressed += OnRemove;
            _knowledgeItemTeardowns.Add(() => { if (GodotObject.IsInstanceValid(button)) button.Pressed -= OnRemove; });
            row.AddChild(button);
        }
        return row;
    }

    private void StyleKnowledgeSection()
    {
        if (_knowledgeSection == null || !GodotObject.IsInstanceValid(_knowledgeSection)) return;
        bool light = WpfColors.IsLightTheme;
        _knowledgeTitle!.AddThemeColorOverride("font_color", WpfColors.TextBright);
        _knowledgeHint!.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _knowledgeTotal!.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
        foreach (var button in new[] { _addKnowledgeBtn!, _browseKnowledgeBtn! })
        {
            ReStyleStaticButton(button, light ? "#F1F5F9" : "#252932", light ? "#94A3B8" : "#6E7681", light ? "#334155" : "#CBD5E1");
        }
    }

    private void ClearKnowledgeItemSubscriptions()
    {
        foreach (var teardown in _knowledgeItemTeardowns) teardown.Invoke();
        _knowledgeItemTeardowns.Clear();
    }
}
