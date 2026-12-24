using System.ComponentModel;
using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>View-model change handlers and population of the Profiles and About tabs.</summary>
public partial class SettingsModalViewNode : Control
{
    /// <summary>Shows what Save could not store (an API key, exclusions and scopes: SettingsViewModel.SaveError); the modal stays open.</summary>
    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SettingsViewModel.SaveError)) return;
        Callable.From(ShowSaveError).CallDeferred();
    }

    private void ShowSaveError()
    {
        if (_viewModel == null || GetNodeOrNull<Label>(SaveErrorPath) is not { } label) return;
        label.Text = _viewModel.SaveError;
        label.Visible = _viewModel.HasSaveError;
        label.AddThemeColorOverride("font_color", WpfColors.AccentDanger);
    }

    private void OnWorkspaceSectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(WorkspaceSettingsSectionViewModel.Exclusions):
            case nameof(WorkspaceSettingsSectionViewModel.SelectedWorkspace):
            case nameof(WorkspaceSettingsSectionViewModel.CurrentWorkspacePath):
            case nameof(WorkspaceSettingsSectionViewModel.LargeAstTokenThreshold):
            case nameof(WorkspaceSettingsSectionViewModel.MaxListedFilesPerFolder):
                PopulateWorkspaceTab();
                break;
            case nameof(WorkspaceSettingsSectionViewModel.Scopes):
            case nameof(WorkspaceSettingsSectionViewModel.SelectedScope):
                PopulateScopeList();
                break;
            case nameof(WorkspaceSettingsSectionViewModel.NewScopeName):
            case nameof(WorkspaceSettingsSectionViewModel.NewScopePatterns):
            case nameof(WorkspaceSettingsSectionViewModel.ScopeActionText):
                RefreshScopeInputs();
                break;
            // Set after the other fields when a workspace loads (and by Reset Repository Choice): its row follows it.
            case nameof(WorkspaceSettingsSectionViewModel.RepositoryChoiceText):
            case nameof(WorkspaceSettingsSectionViewModel.HasRepositoryChoice):
            case nameof(WorkspaceSettingsSectionViewModel.UsageGapChoiceText):
            case nameof(WorkspaceSettingsSectionViewModel.HasUsageGapChoice):
                if (_viewModel != null && IsInsideTree()) PopulateRepositoryChoice(_viewModel.WorkspaceSection);
                break;
            case nameof(WorkspaceSettingsSectionViewModel.KnowledgeFiles):
                if (_viewModel != null && IsInsideTree()) PopulateKnowledgeFiles(_viewModel.WorkspaceSection);
                break;
            case nameof(WorkspaceSettingsSectionViewModel.AstTokenEstimateText):
                if (_viewModel != null) _astTokenEstimateLabel.Text = _viewModel.WorkspaceSection.AstTokenEstimateText;
                break;
        }
    }

    private void OnProfilesSectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AgentProfilesSettingsSectionViewModel.SelectedProfile))
        {
            PopulateSelectedProfileFields();
        }
    }

    private void PopulateFromViewModel()
    {
        if (_viewModel == null || !IsInsideTree()) return;

        _suppressCallbacks = true;
        try
        {
            ClearDynamicSectionSubscriptions();
            RenderDynamicSectionProperties(_generalStack, _viewModel.GeneralSection.SectionTitle, _viewModel.GeneralSection.PropertyItems);
            _generalStack.AddChild(CreatePropertyCard(_viewModel.GeneralSection.GlobalFontSizeSetting));
            if (_viewModel.HistorySection is { } history) _generalStack.AddChild(CreateHistoryCard(history));
            RenderDynamicSectionProperties(_pipelineStack, null, _viewModel.PipelineSection.PropertyItems);
            _pipelineStack.AddChild(CreatePromptsCard(_viewModel.PromptsSection));
            RenderDynamicSectionProperties(_audioStack, null, _viewModel.AudioSection.PropertyItems);
            RenderDynamicSectionProperties(_appearanceStack, _viewModel.AppearanceSection.SectionTitle, _viewModel.AppearanceSection.PropertyItems);
        }
        finally
        {
            _suppressCallbacks = false;
        }

        PopulateProfilesTab();
        PopulateWorkspaceTab();
        PopulateLicenceTab();
        PopulateAboutTab();
    }

    private void PopulateProfilesTab()
    {
        if (_viewModel == null || !IsInsideTree()) return;

        ClearProfileItemSubscriptions();
        foreach (Node child in _profileListStack.GetChildren())
        {
            child.QueueFree();
        }

        var profSec = _viewModel.ProfilesSection;
        for (int i = 0; i < profSec.Profiles.Count; i++)
        {
            var item = profSec.Profiles[i];
            bool isSelected = ReferenceEquals(item, profSec.SelectedProfile);
            bool isActive = string.Equals(item.ProfileName, profSec.ActiveProfileName, StringComparison.OrdinalIgnoreCase);
            string activePrefix = isActive ? "★ " : string.Empty;
            bool light = WpfColors.IsLightTheme;
            var btn = CreateDynamicBtn(
                $"{activePrefix}{item.ProfileName} ({item.ProviderId})",
                light ? (isSelected ? "#DBEAFE" : "#F8FAFC") : (isSelected ? "#1E293B" : "#141A24"),
                light ? (isSelected ? "#007ACC" : (isActive ? "#0F766E" : "#CBD5E1")) : (isSelected ? "#D4AF37" : (isActive ? "#4EC9B0" : "#2A384C")),
                light ? (isActive ? "#B45309" : "#0F172A") : (isActive ? "#FFE082" : "#E6EDF3"),
                _profileItemTeardowns);
            btn.Alignment = HorizontalAlignment.Left;

            void OnItemClicked()
            {
                profSec.SelectedProfile = item;
                PopulateProfilesTab();
            }

            btn.Pressed += OnItemClicked;
            _profileItemTeardowns.Add(() =>
            {
                if (GodotObject.IsInstanceValid(btn))
                {
                    btn.Pressed -= OnItemClicked;
                }
            });
            _profileListStack.AddChild(btn);
        }

        PopulateSelectedProfileFields();
    }

    private const string ApiKeyNotePath = "OuterMargin/ModalCard/RootVBox/Tabs/Agent Profiles/RightScroll/RightCol/ApiKeyNoteLabel";

    /// <summary>Where the key is kept or which environment variable supplies it (AgentProfileItemViewModel.ApiKeyNote).</summary>
    private void ShowApiKeyNote(AgentProfileItemViewModel? profile)
    {
        if (GetNodeOrNull<Label>(ApiKeyNotePath) is not { } note) return;
        note.Text = profile?.ApiKeyNote ?? string.Empty;
        note.Visible = profile != null;
    }

    /// <summary>Fills the phase thinking dropdowns again (a profile's levels or a phase's profile changed).</summary>
    private void RefillThinkingLevelDropdowns()
    {
        var sel = _viewModel?.ProfilesSection.SelectedProfile;
        if (sel == null) return;
        bool wasSuppressed = _suppressCallbacks;
        _suppressCallbacks = true;
        try
        {
            FillThinkingLevelDropdowns(sel);
        }
        finally
        {
            _suppressCallbacks = wasSuppressed;
        }
    }

    /// <summary>The phase thinking dropdowns, each with the levels of the profile its phase runs on.</summary>
    private void FillThinkingLevelDropdowns(AgentProfileItemViewModel sel)
    {
        FillThinkingLevelDropdown(_hydrationReasoningDropdown, sel.DiscoveryThinkingLevels, sel.DiscoveryReasoningEffort);
        FillThinkingLevelDropdown(_codeGenReasoningDropdown, sel.SynthesisThinkingLevels, sel.SynthesisReasoningEffort);
        FillThinkingLevelDropdown(_planReasoningDropdown, sel.PlanThinkingLevels, sel.PlanReasoningEffort);
    }

    private static void FillThinkingLevelDropdown(OptionButton dropdown, IReadOnlyList<string> levels, string? selected)
    {
        string target = selected ?? AgentProfilesSettingsSectionViewModel.UseSelectedOption;
        dropdown.Clear();
        for (int i = 0; i < levels.Count; i++)
        {
            dropdown.AddItem(levels[i], i);
            if (string.Equals(levels[i], target, StringComparison.OrdinalIgnoreCase)) dropdown.Select(i);
        }
    }

    private void PopulateSelectedProfileFields()
    {
        if (_viewModel == null || !IsInsideTree()) return;
        var sel = _viewModel.ProfilesSection.SelectedProfile;
        if (sel == null) return;

        _suppressCallbacks = true;
        try
        {
            _profileNameInput.Text = sel.ProfileName;

            _providerDropdown.Clear();
            var provs = _viewModel.ProfilesSection.SupportedProviders;
            for (int i = 0; i < provs.Count; i++)
            {
                _providerDropdown.AddItem(provs[i], i);
                if (string.Equals(provs[i], sel.ProviderId, StringComparison.OrdinalIgnoreCase))
                {
                    _providerDropdown.Select(i);
                }
            }

            _modelNameInput.Text = sel.ModelName;
            _apiKeyInput.Text = sel.ApiKey ?? string.Empty;
            ShowApiKeyNote(sel);
            _baseUrlInput.Text = sel.BaseUrl ?? string.Empty;
            _contextWindowSpin.Value = sel.ContextWindow;
            _maxOutputTokensSpin.Value = sel.MaxOutputTokens ?? 0;
            _temperatureSpin.Value = sel.Temperature;

            var fallbacks = _viewModel.ProfilesSection.AvailableFallbackProfiles;
            _fallbackProfileDropdown.Clear();
            _hydrationProfileDropdown.Clear();
            _codeGenProfileDropdown.Clear();

            string targetFallback = sel.FallbackProfileName ?? AgentProfilesSettingsSectionViewModel.NoneOption;
            string targetHydration = sel.DiscoveryProfileName ?? AgentProfilesSettingsSectionViewModel.NoneOption;
            string targetCodeGen = sel.SynthesisProfileName ?? AgentProfilesSettingsSectionViewModel.NoneOption;

            for (int i = 0; i < fallbacks.Count; i++)
            {
                string opt = fallbacks[i];
                _fallbackProfileDropdown.AddItem(opt, i);
                _hydrationProfileDropdown.AddItem(opt, i);
                _codeGenProfileDropdown.AddItem(opt, i);

                if (string.Equals(opt, targetFallback, StringComparison.OrdinalIgnoreCase))
                {
                    _fallbackProfileDropdown.Select(i);
                }

                if (string.Equals(opt, targetHydration, StringComparison.OrdinalIgnoreCase))
                {
                    _hydrationProfileDropdown.Select(i);
                }

                if (string.Equals(opt, targetCodeGen, StringComparison.OrdinalIgnoreCase))
                {
                    _codeGenProfileDropdown.Select(i);
                }
            }

            FillThinkingLevelDropdowns(sel);

            _streamingCheck.SetPressedNoSignal(sel.UseStreaming);
            _passReasoningEffortCheck.SetPressedNoSignal(sel.PassReasoningEffort);
            _hasNoneCheck.SetPressedNoSignal(sel.HasNone);
            _hasMinimalCheck.SetPressedNoSignal(sel.HasMinimal);
            RefreshRequestControls(sel);
            foreach (var (spin, read) in _profileNumberRows)
            {
                spin.SetValueNoSignal(read(sel));
            }
        }
        finally
        {
            _suppressCallbacks = false;
        }
    }

    private void PopulateAboutTab()
    {
        if (_viewModel == null || !IsInsideTree()) return;

        ClearAboutItemSubscriptions();
        foreach (Node child in _aboutLibrariesStack.GetChildren())
        {
            child.QueueFree();
        }

        var about = _viewModel.AboutSection;
        if (GetNodeOrNull<Label>("OuterMargin/ModalCard/RootVBox/Tabs/About/AboutRoot/TaglineLabel") is { } taglineLabel)
        {
            taglineLabel.Text = about.Tagline;
        }
        if (GetNodeOrNull<Label>("OuterMargin/ModalCard/RootVBox/Tabs/About/AboutRoot/Body") is { } bodyLabel)
        {
            bodyLabel.Text = $"Godot {GetGodotVersionNumber()} Edition — the cross-platform app.";
        }
        if (GetNodeOrNull<Label>("OuterMargin/ModalCard/RootVBox/Tabs/About/AboutRoot/DisclaimerLabel") is { } disclaimerLabel)
        {
            disclaimerLabel.Text = about.Disclaimer;
        }
        if (GetNodeOrNull<Label>("OuterMargin/ModalCard/RootVBox/Tabs/About/AboutRoot/LicenceLabel") is { } licenceLabel)
        {
            licenceLabel.Text = about.LicenceText;
        }
        _aboutVersionLabel.Text = about.FullVersionDisplay;
        _aboutVersionLabel.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(_palette.MutedTextHex));

        _aboutManifestoSummaryLabel.Text = about.ManifestoSummary;
        BindAboutDocumentLink(_aboutManifestoLink, about.OpenManifesto);
        BindAboutDocumentLink(_aboutManualLink, about.OpenManual);
        BindAboutDocumentLink(_aboutReferenceLink, about.OpenReference);

        _tabs.SetTabHidden(_whatsNewPage.GetIndex(), !about.HasWhatsNew);
        _whatsNewTitle.Text = about.WhatsNewTitle;
        _whatsNewText.Text = about.WhatsNewText;
        BindAboutDocumentLink(_changelogLink, about.OpenChangelog);

        _aboutLibrariesStack.AddChild(CreateLibraryCard(GodotEngineLibrary(), about));
        for (int i = 0; i < about.Libraries.Count; i++)
        {
            _aboutLibrariesStack.AddChild(CreateLibraryCard(about.Libraries[i], about));
        }
    }

    /// <summary>A link to a document shipped in Docs\ (manifesto, manual, reference, changelog); unbound again with the library cards.</summary>
    private void BindAboutDocumentLink(LinkButton link, Action open)
    {
        Color accent = GodotStyleFactory.ParseHex(_palette.PrimaryAccentHex);
        link.AddThemeColorOverride("font_color", accent);
        link.AddThemeColorOverride("font_hover_color", accent.Lightened(0.2f));
        link.Pressed += open;
        _aboutItemTeardowns.Add(() =>
        {
            if (GodotObject.IsInstanceValid(link)) link.Pressed -= open;
        });
    }

    private static string GetGodotVersionNumber()
    {
        var info = Engine.GetVersionInfo();
        int patch = info["patch"].AsInt32();
        return $"{info["major"].AsInt32()}.{info["minor"].AsInt32()}{(patch > 0 ? $".{patch}" : "")}";
    }

    /// <summary>The engine this Brain runs on: listed here only, since the shared list is also the WPF Brain's.</summary>
    private static ThirdPartyLibraryInfo GodotEngineLibrary()
    {
        return new ThirdPartyLibraryInfo("Godot Engine", $"{GetGodotVersionNumber()} .NET", "MIT",
            "Open-source 2D/3D game engine that renders and runs this app's UI.", "https://godotengine.org/");
    }

    private PanelContainer CreateLibraryCard(ThirdPartyLibraryInfo lib, AboutSettingsSectionViewModel about)
    {
        var card = _aboutLibraryItemScene.Instantiate<PanelContainer>();
        var nameLbl = card.GetNode<Label>("VBox/TopRow/NameLabel");
        var versionLbl = card.GetNode<Label>("VBox/TopRow/VersionBadge/VersionLabel");
        var licenseLbl = card.GetNode<Label>("VBox/TopRow/LicenseBadge/LicenseLabel");
        var visitBtn = card.GetNode<Button>("VBox/TopRow/OpenRepoButton");
        var descLbl = card.GetNode<Label>("VBox/DescLabel");
        var urlLink = card.GetNode<LinkButton>("VBox/UrlLinkButton");

        card.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(
            GodotStyleFactory.ParseHex(_palette.CardBackgroundHex),
            GodotStyleFactory.ParseHex(_palette.CardBorderColorHex),
            cornerRadius: 4,
            padX: 14,
            padY: 12));

        nameLbl.Text = lib.Name;
        nameLbl.AddThemeColorOverride("font_color", WpfColors.TextBright);
        versionLbl.Text = lib.Version;
        versionLbl.AddThemeColorOverride("font_color", WpfColors.TextSecondary);
        licenseLbl.Text = lib.License;
        licenseLbl.AddThemeColorOverride("font_color", WpfColors.AccentSuccess);
        descLbl.Text = lib.Description;
        descLbl.AddThemeColorOverride("font_color", WpfColors.TextSecondary);
        descLbl.EnableTextContextMenu();

        if (card.GetNodeOrNull<PanelContainer>("VBox/TopRow/VersionBadge") is { } versionBadge)
        {
            versionBadge.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(Colors.Transparent, WpfColors.BorderMuted, 9, 7, 2));
        }

        if (card.GetNodeOrNull<PanelContainer>("VBox/TopRow/LicenseBadge") is { } licenseBadge)
        {
            licenseBadge.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(Colors.Transparent, WpfColors.AccentSuccess, 9, 7, 2));
        }

        bool hasUrl = !string.IsNullOrWhiteSpace(lib.Url);
        visitBtn.Visible = hasUrl;
        urlLink.Visible = hasUrl;
        if (!hasUrl) return card;

        string url = lib.Url!;
        visitBtn.TooltipText = url;
        urlLink.Text = url;
        urlLink.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(_palette.PrimaryAccentHex));
        urlLink.AddThemeColorOverride("font_hover_color", GodotStyleFactory.ParseHex(_palette.PrimaryAccentHex).Lightened(0.2f));
        GodotStyleFactory.ApplyButtonTheme(
            visitBtn,
            GodotStyleFactory.ParseHex(_palette.CardHeaderBackgroundHex),
            GodotStyleFactory.ParseHex(_palette.CardBorderColorHex),
            GodotStyleFactory.ParseHex(_palette.PrimaryTextHex),
            cornerRadius: 3,
            padX: 10,
            padY: 2);

        void OnOpenUrl() => about.OpenUrl(url);
        visitBtn.Pressed += OnOpenUrl;
        urlLink.Pressed += OnOpenUrl;
        var juice = GodotVfxHelper.AttachButtonJuice(visitBtn);
        _aboutItemTeardowns.Add(() =>
        {
            juice.Invoke();
            if (GodotObject.IsInstanceValid(visitBtn)) visitBtn.Pressed -= OnOpenUrl;
            if (GodotObject.IsInstanceValid(urlLink)) urlLink.Pressed -= OnOpenUrl;
        });

        return card;
    }
}
