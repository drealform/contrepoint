using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Agent Profiles tab event wiring.</summary>
public partial class SettingsModalViewNode : Control
{
    private Button? _benchmarkProfileBtn;
    private Button? _quickAddProfileBtn;

    private void WireProfilesTabEvents()
    {
        void OnSetActiveProfile()
        {
            if (_viewModel?.ProfilesSection.SelectedProfile != null)
            {
                _viewModel.ProfilesSection.ActiveProfileName = _viewModel.ProfilesSection.SelectedProfile.ProfileName;
                PopulateProfilesTab();
            }
        }
        _setActiveProfileBtn.Pressed += OnSetActiveProfile;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_setActiveProfileBtn)) _setActiveProfileBtn.Pressed -= OnSetActiveProfile; });

        void OnAddProfile()
        {
            _viewModel?.ProfilesSection.AddProfileCommand.Execute(null);
            PopulateProfilesTab();
        }
        _addProfileBtn.Pressed += OnAddProfile;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_addProfileBtn)) _addProfileBtn.Pressed -= OnAddProfile; });

        void OnDeleteProfile()
        {
            _viewModel?.ProfilesSection.DeleteProfileCommand.Execute(null);
            PopulateProfilesTab();
        }
        _deleteProfileBtn.Pressed += OnDeleteProfile;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_deleteProfileBtn)) _deleteProfileBtn.Pressed -= OnDeleteProfile; });

        var profileActionsParent = _deleteProfileBtn.GetParent();
        if (profileActionsParent != null && profileActionsParent.GetNodeOrNull<Button>("BenchmarkProfileBtn") == null)
        {
            var benchmarkBtn = new Button
            {
                Name = "BenchmarkProfileBtn",
                Text = "Benchmark…",
                TooltipText = "Run the 8-case Hydration / Plan / Coding model benchmark against this profile."
            };
            profileActionsParent.AddChild(benchmarkBtn.WithAutomationId("Settings.BenchmarkProfile", "Benchmark profile"));
            // Made in code, so it is styled here like its scene siblings (and re-styled on theme change).
            _benchmarkProfileBtn = benchmarkBtn;
            StyleStaticButton(benchmarkBtn, "#141A24", "#4EC9B0", "#E6EDF3");
            void OnBenchmarkProfile() => _viewModel?.ProfilesSection.BenchmarkProfileCommand.Execute(null);
            benchmarkBtn.Pressed += OnBenchmarkProfile;
            _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(benchmarkBtn)) benchmarkBtn.Pressed -= OnBenchmarkProfile; });
        }

        // Its own row under Add / Delete: a fourth button in that row would widen the list column.
        var profileListColumn = profileActionsParent?.GetParent();
        if (profileActionsParent != null && profileListColumn != null && profileListColumn.GetNodeOrNull<Button>("QuickAddProfileBtn") == null)
        {
            var quickAddBtn = new Button
            {
                Name = "QuickAddProfileBtn",
                Text = "Quick add…",
                CustomMinimumSize = new Vector2(0, 28),
                TooltipText = "Add Gemini, ChatGPT, Claude, Muse or Qwen with its endpoint, default model and request preset: pick the model and enter its API key."
            };
            profileListColumn.AddChild(quickAddBtn.WithAutomationId("Settings.QuickAddProfile", "Quick add a model"));
            profileListColumn.MoveChild(quickAddBtn, profileActionsParent.GetIndex() + 1);
            _quickAddProfileBtn = quickAddBtn;
            StyleStaticButton(quickAddBtn, "#1B2434", "#38BDF8", "#E6EDF3");

            // The dialog is an overlay: the list is filled again once it closed with a model.
            async void OnQuickAddProfile()
            {
                if (_viewModel?.ProfilesSection is not { } section) return;
                try
                {
                    if (await section.QuickAddProfileAsync() && GodotObject.IsInstanceValid(this) && ReferenceEquals(_viewModel?.ProfilesSection, section))
                    {
                        PopulateProfilesTab();
                    }
                }
                catch (System.Exception ex)
                {
                    Serilog.Log.Error(ex, "[Settings] Quick add failed.");
                }
            }
            quickAddBtn.Pressed += OnQuickAddProfile;
            _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(quickAddBtn)) quickAddBtn.Pressed -= OnQuickAddProfile; });
        }

        void OnNameChanged(string val)
        {
            if (!_suppressCallbacks && _viewModel?.ProfilesSection.SelectedProfile != null)
            {
                _viewModel.ProfilesSection.SelectedProfile.ProfileName = val;
                ShowApiKeyNote(_viewModel.ProfilesSection.SelectedProfile);
            }
        }
        _profileNameInput.TextChanged += OnNameChanged;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_profileNameInput)) _profileNameInput.TextChanged -= OnNameChanged; });

        void OnProvSelected(long idx)
        {
            if (_suppressCallbacks || _viewModel?.ProfilesSection.SelectedProfile == null) return;
            var provs = _viewModel.ProfilesSection.SupportedProviders;
            if (idx >= 0 && idx < provs.Count)
            {
                _viewModel.ProfilesSection.SelectedProfile.ProviderId = provs[(int)idx];
                RefreshRequestControls(_viewModel.ProfilesSection.SelectedProfile); // the detected preset may have changed the flags
            }
        }
        _providerDropdown.ItemSelected += OnProvSelected;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_providerDropdown)) _providerDropdown.ItemSelected -= OnProvSelected; });

        void OnModelChanged(string val)
        {
            if (!_suppressCallbacks && _viewModel?.ProfilesSection.SelectedProfile != null)
            {
                _viewModel.ProfilesSection.SelectedProfile.ModelName = val;
            }
        }
        _modelNameInput.TextChanged += OnModelChanged;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_modelNameInput)) _modelNameInput.TextChanged -= OnModelChanged; });

        void OnKeyChanged(string val)
        {
            if (!_suppressCallbacks && _viewModel?.ProfilesSection.SelectedProfile != null)
            {
                _viewModel.ProfilesSection.SelectedProfile.ApiKey = val;
                ShowApiKeyNote(_viewModel.ProfilesSection.SelectedProfile);
            }
        }
        _apiKeyInput.TextChanged += OnKeyChanged;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_apiKeyInput)) _apiKeyInput.TextChanged -= OnKeyChanged; });

        void OnUrlChanged(string val)
        {
            if (!_suppressCallbacks && _viewModel?.ProfilesSection.SelectedProfile != null)
            {
                _viewModel.ProfilesSection.SelectedProfile.BaseUrl = string.IsNullOrWhiteSpace(val) ? null : val;
                RefreshRequestControls(_viewModel.ProfilesSection.SelectedProfile); // the detected preset may have changed the flags
            }
        }
        _baseUrlInput.TextChanged += OnUrlChanged;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_baseUrlInput)) _baseUrlInput.TextChanged -= OnUrlChanged; });

        void OnCtxChanged(double val)
        {
            if (!_suppressCallbacks && _viewModel?.ProfilesSection.SelectedProfile != null)
            {
                _viewModel.ProfilesSection.SelectedProfile.ContextWindow = (int)val;
            }
        }
        _contextWindowSpin.ValueChanged += OnCtxChanged;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_contextWindowSpin)) _contextWindowSpin.ValueChanged -= OnCtxChanged; });

        void OnMaxTokensChanged(double val)
        {
            if (!_suppressCallbacks && _viewModel?.ProfilesSection.SelectedProfile != null)
            {
                int intVal = (int)val;
                _viewModel.ProfilesSection.SelectedProfile.MaxOutputTokens = intVal <= 0 ? null : intVal;
            }
        }
        _maxOutputTokensSpin.ValueChanged += OnMaxTokensChanged;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_maxOutputTokensSpin)) _maxOutputTokensSpin.ValueChanged -= OnMaxTokensChanged; });

        void OnTempChanged(double val)
        {
            if (!_suppressCallbacks && _viewModel?.ProfilesSection.SelectedProfile != null)
            {
                _viewModel.ProfilesSection.SelectedProfile.Temperature = val;
            }
        }
        _temperatureSpin.ValueChanged += OnTempChanged;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_temperatureSpin)) _temperatureSpin.ValueChanged -= OnTempChanged; });

        void OnFallbackSelected(long idx)
        {
            if (_suppressCallbacks || _viewModel?.ProfilesSection.SelectedProfile == null) return;
            var fallbacks = _viewModel.ProfilesSection.AvailableFallbackProfiles;
            if (idx >= 0 && idx < fallbacks.Count)
            {
                _viewModel.ProfilesSection.SelectedProfile.FallbackProfileName = fallbacks[(int)idx];
            }
        }
        _fallbackProfileDropdown.ItemSelected += OnFallbackSelected;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_fallbackProfileDropdown)) _fallbackProfileDropdown.ItemSelected -= OnFallbackSelected; });

        void OnHydrationSelected(long idx)
        {
            if (_suppressCallbacks || _viewModel?.ProfilesSection.SelectedProfile == null) return;
            var fallbacks = _viewModel.ProfilesSection.AvailableFallbackProfiles;
            if (idx >= 0 && idx < fallbacks.Count)
            {
                _viewModel.ProfilesSection.SelectedProfile.DiscoveryProfileName = fallbacks[(int)idx];
                UpdateCacheShapeNote(_viewModel.ProfilesSection.SelectedProfile);
                RefillThinkingLevelDropdowns();
            }
        }
        _hydrationProfileDropdown.ItemSelected += OnHydrationSelected;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_hydrationProfileDropdown)) _hydrationProfileDropdown.ItemSelected -= OnHydrationSelected; });

        void OnHydrationReasoningSelected(long idx)
        {
            if (_suppressCallbacks || _viewModel?.ProfilesSection.SelectedProfile == null) return;
            var levels = _viewModel.ProfilesSection.SelectedProfile.DiscoveryThinkingLevels;
            if (idx >= 0 && idx < levels.Count)
            {
                _viewModel.ProfilesSection.SelectedProfile.DiscoveryReasoningEffort = levels[(int)idx];
            }
        }
        _hydrationReasoningDropdown.ItemSelected += OnHydrationReasoningSelected;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_hydrationReasoningDropdown)) _hydrationReasoningDropdown.ItemSelected -= OnHydrationReasoningSelected; });

        void OnCodeGenSelected(long idx)
        {
            if (_suppressCallbacks || _viewModel?.ProfilesSection.SelectedProfile == null) return;
            var fallbacks = _viewModel.ProfilesSection.AvailableFallbackProfiles;
            if (idx >= 0 && idx < fallbacks.Count)
            {
                _viewModel.ProfilesSection.SelectedProfile.SynthesisProfileName = fallbacks[(int)idx];
                UpdateCacheShapeNote(_viewModel.ProfilesSection.SelectedProfile);
                RefillThinkingLevelDropdowns();
            }
        }
        _codeGenProfileDropdown.ItemSelected += OnCodeGenSelected;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_codeGenProfileDropdown)) _codeGenProfileDropdown.ItemSelected -= OnCodeGenSelected; });

        void OnCodeGenReasoningSelected(long idx)
        {
            if (_suppressCallbacks || _viewModel?.ProfilesSection.SelectedProfile == null) return;
            var levels = _viewModel.ProfilesSection.SelectedProfile.SynthesisThinkingLevels;
            if (idx >= 0 && idx < levels.Count)
            {
                _viewModel.ProfilesSection.SelectedProfile.SynthesisReasoningEffort = levels[(int)idx];
                UpdateCacheShapeNote(_viewModel.ProfilesSection.SelectedProfile);
            }
        }
        _codeGenReasoningDropdown.ItemSelected += OnCodeGenReasoningSelected;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_codeGenReasoningDropdown)) _codeGenReasoningDropdown.ItemSelected -= OnCodeGenReasoningSelected; });

        void OnPlanReasoningSelected(long idx)
        {
            if (_suppressCallbacks || _viewModel?.ProfilesSection.SelectedProfile == null) return;
            var levels = _viewModel.ProfilesSection.SelectedProfile.PlanThinkingLevels;
            if (idx >= 0 && idx < levels.Count)
            {
                _viewModel.ProfilesSection.SelectedProfile.PlanReasoningEffort = levels[(int)idx];
            }
        }
        _planReasoningDropdown.ItemSelected += OnPlanReasoningSelected;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_planReasoningDropdown)) _planReasoningDropdown.ItemSelected -= OnPlanReasoningSelected; });

        void OnStreamToggled(bool val)
        {
            if (!_suppressCallbacks && _viewModel?.ProfilesSection.SelectedProfile != null)
            {
                _viewModel.ProfilesSection.SelectedProfile.UseStreaming = val;
                RefreshRequestControls(_viewModel.ProfilesSection.SelectedProfile); // the preset name follows every flag
            }
        }
        _streamingCheck.Toggled += OnStreamToggled;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_streamingCheck)) _streamingCheck.Toggled -= OnStreamToggled; });

        // A provider preset writes every request flag; Custom keeps them and unfolds the advanced options.
        void OnRequestPresetSelected(long idx)
        {
            var sel = _viewModel?.ProfilesSection.SelectedProfile;
            if (_suppressCallbacks || sel == null) return;
            var names = _viewModel!.ProfilesSection.AvailableProviderPresets;
            if (idx >= 0 && idx < names.Count)
            {
                sel.ProviderPresetName = names[(int)idx];
            }
            RefreshRequestControls(sel);
        }
        _requestPresetDropdown.ItemSelected += OnRequestPresetSelected;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_requestPresetDropdown)) _requestPresetDropdown.ItemSelected -= OnRequestPresetSelected; });

        void OnAdvancedRequestFoldingChanged(bool isFolded)
        {
            if (!_suppressCallbacks && _viewModel?.ProfilesSection.SelectedProfile != null)
            {
                _viewModel.ProfilesSection.SelectedProfile.ShowAdvancedRequestOptions = !isFolded;
            }
        }
        _advancedRequestFold.FoldingChanged += OnAdvancedRequestFoldingChanged;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_advancedRequestFold)) _advancedRequestFold.FoldingChanged -= OnAdvancedRequestFoldingChanged; });

        // The flags a preset sets; changing one can change the preset shown, so the request controls refresh after it.
        void WireRequestFlagCheck(CheckBox check, Action<AgentProfileItemViewModel, bool> write)
        {
            void OnToggled(bool val)
            {
                var sel = _viewModel?.ProfilesSection.SelectedProfile;
                if (_suppressCallbacks || sel == null) return;
                write(sel, val);
                RefreshRequestControls(sel);
            }
            check.Toggled += OnToggled;
            _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(check)) check.Toggled -= OnToggled; });
        }
        WireRequestFlagCheck(_supportsForcedToolChoiceCheck, (p, v) => p.SupportsForcedToolChoice = v);
        WireRequestFlagCheck(_toolsOnlyWithoutReasoningCheck, (p, v) => p.ForcedToolChoiceOnlyWithoutReasoning = v);
        WireRequestFlagCheck(_strictJsonCheck, (p, v) => p.UseStrictJsonSchema = v);
        WireRequestFlagCheck(_sendJsonSchemaInPromptCheck, (p, v) => p.SendJsonSchemaInPrompt = v);

        void OnPassReasoningEffortToggled(bool val)
        {
            if (!_suppressCallbacks && _viewModel?.ProfilesSection.SelectedProfile != null)
            {
                _viewModel.ProfilesSection.SelectedProfile.PassReasoningEffort = val;
                RefreshRequestControls(_viewModel.ProfilesSection.SelectedProfile);
            }
        }
        _passReasoningEffortCheck.Toggled += OnPassReasoningEffortToggled;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_passReasoningEffortCheck)) _passReasoningEffortCheck.Toggled -= OnPassReasoningEffortToggled; });

        // The phase thinking dropdowns offer the profile's levels, so they are filled again after either flag changes.
        void OnHasNoneToggled(bool val)
        {
            if (_suppressCallbacks || _viewModel?.ProfilesSection.SelectedProfile == null) return;
            _viewModel.ProfilesSection.SelectedProfile.HasNone = val;
            RefreshRequestControls(_viewModel.ProfilesSection.SelectedProfile); // also refills the thinking dropdowns
        }
        _hasNoneCheck.Toggled += OnHasNoneToggled;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_hasNoneCheck)) _hasNoneCheck.Toggled -= OnHasNoneToggled; });

        void OnHasMinimalToggled(bool val)
        {
            if (_suppressCallbacks || _viewModel?.ProfilesSection.SelectedProfile == null) return;
            _viewModel.ProfilesSection.SelectedProfile.HasMinimal = val;
            RefreshRequestControls(_viewModel.ProfilesSection.SelectedProfile);
        }
        _hasMinimalCheck.Toggled += OnHasMinimalToggled;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_hasMinimalCheck)) _hasMinimalCheck.Toggled -= OnHasMinimalToggled; });

        void OnKeepProxyChatsToggled(bool val)
        {
            if (!_suppressCallbacks && _viewModel?.ProfilesSection.SelectedProfile != null)
            {
                _viewModel.ProfilesSection.SelectedProfile.KeepProxyChats = val;
                RefreshRequestControls(_viewModel.ProfilesSection.SelectedProfile);
            }
        }
        _keepProxyChatsCheck.Toggled += OnKeepProxyChatsToggled;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_keepProxyChatsCheck)) _keepProxyChatsCheck.Toggled -= OnKeepProxyChatsToggled; });

        BuildCacheChecks();
        BuildProfileNumberRows();
    }

    private void BuildCacheChecks()
    {
        var column = _keepProxyChatsCheck.GetParent<VBoxContainer>()
            ?? throw new InvalidOperationException("The profile form column was not found.");
        const string label = "Reuse the run context in Phase 2";
        _cacheRunContextCheck = new CheckBox
        {
            Text = label,
            TooltipText = AgentProfileItemViewModel.CacheRunContextToolTip
        };
        column.AddChild(_cacheRunContextCheck.WithAutomationId("Settings.CacheRunContext", label));
        column.MoveChild(_cacheRunContextCheck, _keepProxyChatsCheck.GetIndex() + 1);

        const string outlineLabel = "Cache the Phase 0 outline across tasks";
        _cacheDiscoveryOutlineCheck = new CheckBox
        {
            Text = outlineLabel,
            TooltipText = AgentProfileItemViewModel.CacheDiscoveryOutlineToolTip
        };
        column.AddChild(_cacheDiscoveryOutlineCheck.WithAutomationId("Settings.CacheDiscoveryOutline", outlineLabel));
        column.MoveChild(_cacheDiscoveryOutlineCheck, _cacheRunContextCheck.GetIndex() + 1);

        const string warmLabel = "Warm the prompt cache before Design (Phase 1)";
        _warmRunContextCacheCheck = new CheckBox
        {
            Text = warmLabel,
            TooltipText = AgentProfileItemViewModel.WarmRunContextCacheToolTip
        };
        column.AddChild(_warmRunContextCacheCheck.WithAutomationId("Settings.WarmRunContextCache", warmLabel));
        column.MoveChild(_warmRunContextCacheCheck, _cacheDiscoveryOutlineCheck.GetIndex() + 1);

        _cacheShapeNote = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(1, 0),
            Visible = false
        };
        _cacheShapeNote.AddThemeColorOverride("font_color", WpfColors.AccentWarning);
        _cacheShapeNote.AddThemeFontSizeOverride("font_size", 11);
        column.AddChild(_cacheShapeNote.WithAutomationId("Settings.CacheShapeNote", "Prompt cache note"));
        column.MoveChild(_cacheShapeNote, _warmRunContextCacheCheck.GetIndex() + 1);

        void OnWarmRunContextCacheToggled(bool val)
        {
            if (!_suppressCallbacks && _viewModel?.ProfilesSection.SelectedProfile != null)
            {
                _viewModel.ProfilesSection.SelectedProfile.WarmRunContextCache = val;
                RefreshRequestControls(_viewModel.ProfilesSection.SelectedProfile);
            }
        }
        _warmRunContextCacheCheck.Toggled += OnWarmRunContextCacheToggled;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_warmRunContextCacheCheck)) _warmRunContextCacheCheck.Toggled -= OnWarmRunContextCacheToggled; });

        void OnCacheDiscoveryOutlineToggled(bool val)
        {
            if (!_suppressCallbacks && _viewModel?.ProfilesSection.SelectedProfile != null)
            {
                _viewModel.ProfilesSection.SelectedProfile.CacheDiscoveryOutline = val;
                RefreshRequestControls(_viewModel.ProfilesSection.SelectedProfile);
            }
        }
        _cacheDiscoveryOutlineCheck.Toggled += OnCacheDiscoveryOutlineToggled;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_cacheDiscoveryOutlineCheck)) _cacheDiscoveryOutlineCheck.Toggled -= OnCacheDiscoveryOutlineToggled; });

        void OnCacheRunContextToggled(bool val)
        {
            if (!_suppressCallbacks && _viewModel?.ProfilesSection.SelectedProfile != null)
            {
                _viewModel.ProfilesSection.SelectedProfile.CacheRunContext = val;
                RefreshRequestControls(_viewModel.ProfilesSection.SelectedProfile);
            }
        }
        _cacheRunContextCheck.Toggled += OnCacheRunContextToggled;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_cacheRunContextCheck)) _cacheRunContextCheck.Toggled -= OnCacheRunContextToggled; });
    }
}
