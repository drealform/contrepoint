using WonderBuild.Architecture;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests.Architecture;

public sealed class AgentConfigArchScopeTests : IDisposable
{
    private readonly string _settingsDir = Path.Combine(Path.GetTempPath(), $"WB_AgentArch_{Guid.NewGuid():N}");

    public AgentConfigArchScopeTests()
    {
        Directory.CreateDirectory(_settingsDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_settingsDir)) Directory.Delete(_settingsDir, recursive: true);
        }
        catch { }
    }

    private AgentConfigViewModel CreateViewModel(bool enableArchDag)
    {
        var settingsMgr = new UserSettingsManager(_settingsDir);
        settingsMgr.Current.EnableArchitectureDag = enableArchDag;
        var profiles = new AgentProfileService(new LlmServiceFactory(settingsMgr), settingsMgr);
        return new AgentConfigViewModel(profiles, settingsManager: settingsMgr);
    }

    [Fact]
    public void Prompt_naming_an_anchored_symbol_offers_a_one_click_pin_that_dismiss_hides_until_the_prompt_clears()
    {
        using var vm = CreateViewModel(enableArchDag: true);
        var step = new ArchStepNode("step:login", "sub:auth", "Authenticate", "b", ArchStepKind.Step,
            new[] { new ArchAnchor("src/Auth/LoginService.cs", "LoginService.Authenticate", "method", "sig") });
        var arch = new WorkspaceArchitectureRecord(
            "ws-1", "C:/Fake",
            new[] { new ArchSubsystemNode("sub:auth", "Auth", "s", new[] { "src/Auth/**" }, "src/Auth",
                Level1Graph: new ArchLevel1Graph("sub:auth", new[] { step }, Array.Empty<ArchStepEdge>())) },
            Array.Empty<ArchSubsystemEdge>());
        vm.ArchScope.SetPinnedArchNodes(arch, Array.Empty<string>());

        vm.ArchScope.UpdateArchPinSuggestions("Retry LoginService on timeouts");
        var item = Assert.Single(vm.ArchScope.ArchPinSuggestions.Items);
        Assert.Equal("Pin Auth ▸ Authenticate?", item.Text);

        item.AcceptCommand.Execute(null);
        Assert.Equal(new[] { "step:login" }, vm.ArchScope.PinnedArchNodeIds);
        Assert.Contains("Authenticate", vm.ArchScope.PinnedArchScopeChipText);
        Assert.False(vm.ArchScope.ArchPinSuggestions.HasItems); // pinned now

        vm.ArchScope.ClearPinnedArchNodes();
        Assert.True(vm.ArchScope.ArchPinSuggestions.HasItems);
        vm.ArchScope.ArchPinSuggestions.DismissCommand.Execute(null);
        vm.ArchScope.UpdateArchPinSuggestions("Retry LoginService on timeouts!");
        Assert.False(vm.ArchScope.ArchPinSuggestions.HasItems);

        vm.ArchScope.UpdateArchPinSuggestions(string.Empty);
        vm.ArchScope.UpdateArchPinSuggestions("LoginService again");
        Assert.True(vm.ArchScope.ArchPinSuggestions.HasItems);
    }

    [Fact]
    public void DisabledMasterSwitch_HardGatesPinnedArchNodes_AndLeavesFolderScopesUntouched()
    {
        using var vm = CreateViewModel(enableArchDag: false);
        var arch = new WorkspaceArchitectureRecord(
            "ws-1", "C:/Fake",
            new[] { new ArchSubsystemNode("sub:core", "Core", "Domain", new[] { "src/Core/**" }, "src/Core") },
            Array.Empty<ArchSubsystemEdge>(),
            SelectedNodeIds: new[] { "sub:core" },
            NodeScopeMode: ArchNodeScopeMode.StrictNode);

        vm.ArchScope.SetPinnedArchNodes(arch, new[] { "sub:core" }, mode: ArchNodeScopeMode.StrictNode);

        Assert.False(vm.ArchScope.IsArchitectureDagEnabled);
        Assert.False(vm.ArchScope.HasPinnedArchNodes);
        Assert.Empty(vm.ArchScope.PinnedArchNodeIds);
        Assert.Equal(string.Empty, vm.ArchScope.PinnedArchScopeChipText);
        Assert.Null(vm.ArchScope.BuildActiveArchSelection());
    }

    [Fact]
    public void EnabledMasterSwitch_ExposesRemovableChip_ModeToggle_AndVisibleStrictDowngradeWarning()
    {
        using var vm = CreateViewModel(enableArchDag: true);
        var arch = new WorkspaceArchitectureRecord(
            "ws-1", "C:/Fake",
            new[]
            {
                new ArchSubsystemNode("sub:core", "Core", "Domain", new[] { "src/Core/**" }, "src/Core"),
                new ArchSubsystemNode("sub:billing", "Billing", "Payments", new[] { "src/Billing/**" }, "src/Billing")
            },
            Array.Empty<ArchSubsystemEdge>());

        vm.ArchScope.SetPinnedArchNodes(arch, new[] { "sub:core", "sub:billing" }, mode: ArchNodeScopeMode.Seeded);
        Assert.True(vm.ArchScope.HasPinnedArchNodes);
        Assert.Equal("Scope: ▣ Core +1 (Look around)", vm.ArchScope.PinnedArchScopeChipText);
        Assert.False(vm.ArchScope.HasArchScopeDowngradeWarning);

        // Projects with no flow mapped are pinned: Only these is off with its reason, and choosing it anyway (an older
        // record, the toggle) keeps the run on Look around and says why; never a silent downgrade at run time.
        Assert.False(vm.ArchScope.CanUseOnlyThese);
        Assert.Contains("has no Level 1 map", vm.ArchScope.OnlyTheseUnavailableReason);
        vm.ArchScope.ToggleArchNodeScopeMode();
        Assert.True(vm.ArchScope.IsStrictNodeScope);
        Assert.False(vm.ArchScope.IsOnlyThese);
        Assert.Equal("Scope: ▣ Core +1 (Look around)", vm.ArchScope.PinnedArchScopeChipText);
        Assert.True(vm.ArchScope.HasArchScopeDowngradeWarning);

        var runScope = ArchRunScopeBuilder.Resolve(vm.ArchScope.BuildActiveArchSelection(), symbolMap: null);
        Assert.NotNull(runScope);
        Assert.Equal(ArchNodeScopeMode.Seeded, runScope!.RequestedMode);
        Assert.Equal(ArchNodeScopeMode.Seeded, runScope.EffectiveMode);

        // Clearing pinned nodes restores clean state
        vm.ArchScope.ClearPinnedArchNodes();
        Assert.False(vm.ArchScope.HasPinnedArchNodes);
        Assert.Null(vm.ArchScope.BuildActiveArchSelection());
    }

    [Fact]
    public void One_scope_folders_and_pins_share_a_chip_a_preview_and_Only_these_needs_pins_alone()
    {
        using var vm = CreateViewModel(enableArchDag: true);
        var steps = new[]
        {
            new ArchStepNode("step:a", "sub:auth", "Authenticate", "b", ArchStepKind.Step,
                new[] { new ArchAnchor("src/Auth/LoginService.cs", "LoginService.Authenticate", "method", "sig") }),
            new ArchStepNode("step:b", "sub:auth", "Issue token", "b", ArchStepKind.Step,
                new[] { new ArchAnchor("src/Auth/TokenService.cs", "TokenService.Issue", "method", "sig") })
        };
        var arch = new WorkspaceArchitectureRecord(
            "ws-1", "C:/Fake",
            new[] { new ArchSubsystemNode("sub:auth", "Auth", "s", new[] { "src/Auth/**" }, "src/Auth",
                Level1Graph: new ArchLevel1Graph("sub:auth", steps, Array.Empty<ArchStepEdge>())) },
            Array.Empty<ArchSubsystemEdge>());
        vm.AvailableScopes.Add(new ScopeSelectionItemViewModel("Web", new[] { "src/Web/**" }, isSelected: false));

        // Nothing chosen: the whole workspace.
        Assert.Equal("Scope: ALL", vm.ScopeChipText);
        Assert.Contains("Searches the whole workspace", vm.RunScopePreviewText);

        // A mapped pin: its folders searched, its anchored files named for the search.
        vm.ArchScope.SetPinnedArchNodes(arch, new[] { "sub:auth" });
        Assert.Equal("Scope: Auth", vm.ScopeChipText);
        Assert.Contains("points the search at 2 pinned files", vm.RunScopePreviewText);
        var pinned = Assert.Single(vm.ArchScope.PinnedItems);
        Assert.Equal("Auth", pinned.Label);
        Assert.Equal("project", pinned.Kind);

        // Only these: no search, just the pinned files.
        Assert.True(vm.ArchScope.CanUseOnlyThese);
        vm.ArchScope.UseOnlyTheseCommand.Execute(null);
        Assert.True(vm.ArchScope.IsOnlyThese);
        Assert.Equal("Scope: Auth · Only these", vm.ScopeChipText);
        Assert.StartsWith("Next run: Reads only 2 pinned files in full", vm.RunScopePreviewText);
        Assert.Equal(ArchNodeScopeMode.StrictNode, vm.ArchScope.BuildActiveArchSelection()!.Mode);

        // A ticked folder scope does not turn Only these off: there is no search, so the folders are just not used.
        vm.SelectAllScopes();
        Assert.True(vm.ArchScope.CanUseOnlyThese);
        Assert.Equal("Scope: Web + Auth · Only these", vm.ScopeChipText);
        Assert.Equal(ArchNodeScopeMode.StrictNode, vm.ArchScope.BuildActiveArchSelection()!.Mode);
        Assert.EndsWith("no search (the ticked folders are not used)", vm.RunScopePreviewText);

        // Look around searches the ticked folder.
        vm.ArchScope.UseLookAround();
        Assert.Equal("Scope: Web + Auth", vm.ScopeChipText);
        Assert.Contains("Searches Web and the folders of Auth · points the search at 2 pinned files", vm.RunScopePreviewText);
        vm.ClearAllScopes();

        // The picker's × unpins.
        pinned.UnpinCommand.Execute(null);
        Assert.False(vm.ArchScope.HasPinnedArchNodes);
        Assert.Equal("Scope: ALL", vm.ScopeChipText);
    }

    [Fact]
    public void A_pinned_room_is_one_chip_entry_and_the_run_reads_its_steps_code()
    {
        using var vm = CreateViewModel(enableArchDag: true);
        var steps = new[]
        {
            new ArchStepNode("step:a", "sub:auth", "Authenticate", "b", ArchStepKind.Step,
                new[] { new ArchAnchor("src/Auth/LoginService.cs", "LoginService.Authenticate", "method", "sig") }, FlowId: "f:login"),
            new ArchStepNode("step:b", "sub:auth", "Issue token", "b", ArchStepKind.Step,
                new[] { new ArchAnchor("src/Auth/TokenService.cs", "TokenService.Issue", "method", "sig") }, FlowId: "f:token"),
            new ArchStepNode("step:c", "sub:auth", "Refresh token", "b", ArchStepKind.Step,
                new[] { new ArchAnchor("src/Auth/RefreshService.cs", "RefreshService.Refresh", "method", "sig") }, FlowId: "f:token")
        };
        var arch = new WorkspaceArchitectureRecord(
            "ws-1", "C:/Fake",
            new[] { new ArchSubsystemNode("sub:auth", "Auth", "s", new[] { "src/Auth/**" }, "src/Auth",
                Level1Graph: new ArchLevel1Graph("sub:auth", steps, new[] { new ArchStepEdge("e", "step:a", "step:b") },
                    Flows: new[] { new ArchLevel1Flow("f:login", "Login"), new ArchLevel1Flow("f:token", "Tokens") })) },
            Array.Empty<ArchSubsystemEdge>());

        vm.ArchScope.SetPinnedArchNodes(arch, new[] { ArchRoomPins.IdFor("sub:auth", "f:token") });

        var pinned = Assert.Single(vm.ArchScope.PinnedItems);
        Assert.Equal("Auth ▸ Tokens (room)", pinned.Label);
        Assert.Equal("room", pinned.Kind);
        Assert.Equal("Scope: Auth ▸ Tokens (room)", vm.ScopeChipText);
        Assert.Contains("points the search at 2 pinned files", vm.RunScopePreviewText);
        var scope = ArchRunScopeBuilder.Resolve(vm.ArchScope.BuildActiveArchSelection(), null)!;
        Assert.Equal(new[] { "step:b", "step:c" }, scope.SelectedNodeIds);

        // Its steps are pinned already: naming one in the prompt suggests nothing; a step outside the room still is.
        vm.ArchScope.UpdateArchPinSuggestions("Make TokenService.Issue shorter");
        Assert.False(vm.ArchScope.ArchPinSuggestions.HasItems);
        vm.ArchScope.UpdateArchPinSuggestions("Make LoginService faster");
        Assert.True(vm.ArchScope.ArchPinSuggestions.HasItems);
        // Plan here names the room as one.
        Assert.Equal("Auth ▸ Tokens (room)", ArchScopeChipViewModel.FocusLabelOf(arch, ArchRoomPins.IdFor("sub:auth", "f:token")));
    }

    [Fact]
    public void Every_folder_ticked_and_a_project_with_no_flow_pinned_reads_short_and_says_why_Only_these_is_off()
    {
        using var vm = CreateViewModel(enableArchDag: true);
        var arch = new WorkspaceArchitectureRecord(
            "ws-1", "C:/Fake",
            new[] { new ArchSubsystemNode("sub:pres", "Presentation", "s", new[] { "src/Presentation/**" }, "src/Presentation") },
            Array.Empty<ArchSubsystemEdge>());
        foreach (var name in new[] { "Core", "Web", "Tools" })
        {
            vm.AvailableScopes.Add(new ScopeSelectionItemViewModel(name, new[] { $"src/{name}/**" }, isSelected: false));
        }
        vm.SelectAllScopes();
        vm.ArchScope.SetPinnedArchNodes(arch, new[] { "sub:pres" });

        Assert.Equal("Scope: All 3 folders + Presentation", vm.ScopeChipText);
        Assert.Equal(
            "Next run: Searches all 3 folder scopes and the folders of Presentation · map its flow to point the search at its steps",
            vm.RunScopePreviewText);
        Assert.False(vm.ArchScope.CanUseOnlyThese);
        Assert.Contains("'Presentation' has no Level 1 map (Map flow) yet", vm.ArchScope.OnlyTheseUnavailableReason);
        Assert.Equal("project, no flow", Assert.Single(vm.ArchScope.PinnedItems).Kind);
    }

    [Fact]
    public void ForbiddenRules_MakeASelectionWithNothingPinned_ButNotWhenTheSwitchIsOff()
    {
        var arch = ArchForbiddenEdges.Forbid(
            new WorkspaceArchitectureRecord(
                "ws-1", "C:/Fake",
                new[]
                {
                    new ArchSubsystemNode("sub:core", "Core", "Domain", new[] { "src/Core/**" }, "src/Core"),
                    new ArchSubsystemNode("sub:ui", "Ui", "Shell", new[] { "src/Ui/**" }, "src/Ui")
                },
                Array.Empty<ArchSubsystemEdge>()),
            "sub:core", "sub:ui");

        using (var enabled = CreateViewModel(enableArchDag: true))
        {
            enabled.ArchScope.SetPinnedArchNodes(arch, Array.Empty<string>());
            var selection = enabled.ArchScope.BuildActiveArchSelection();
            Assert.NotNull(selection);
            Assert.Empty(selection!.NodeIds);
            Assert.False(enabled.ArchScope.HasPinnedArchNodes); // no chip for rules alone
        }

        using var disabled = CreateViewModel(enableArchDag: false);
        disabled.ArchScope.SetPinnedArchNodes(arch, Array.Empty<string>());
        Assert.Null(disabled.ArchScope.BuildActiveArchSelection());
    }

    [Fact]
    public void Only_these_over_the_full_text_cap_says_which_files_go_in_as_outlines_before_the_run()
    {
        using var vm = CreateViewModel(enableArchDag: true);
        int total = ArchRunScopeBuilder.MaxSeededFiles + 4;
        var steps = Enumerable.Range(0, total)
            .Select(i => new ArchStepNode($"step:{i}", "sub:big", $"Step {i}", "b", ArchStepKind.Step,
                new[] { new ArchAnchor($"src/Big/File{i}.cs", $"Type{i}", "class", "sig") }))
            .ToArray();
        var arch = new WorkspaceArchitectureRecord("ws-1", "C:/Fake",
            new[] { new ArchSubsystemNode("sub:big", "Big", "s", new[] { "src/Big/**" }, "src/Big",
                Level1Graph: new ArchLevel1Graph("sub:big", steps, Array.Empty<ArchStepEdge>())) },
            Array.Empty<ArchSubsystemEdge>());

        vm.ArchScope.SetPinnedArchNodes(arch, new[] { "sub:big" });
        vm.ArchScope.UseOnlyTheseCommand.Execute(null);

        Assert.True(vm.ArchScope.IsOnlyThese);
        Assert.Equal($"{total} pinned files: 16 read in full, 4 as outlines only. Pin fewer steps to choose which.", vm.ArchScope.OnlyTheseNote);
        Assert.StartsWith($"Next run: Reads only 16 of {total} pinned files in full (4 as outlines only), plus outlines", vm.RunScopePreviewText);
    }

    [Fact]
    public void A_broken_anchor_turns_Only_these_off_before_the_run_and_the_chip_says_so()
    {
        using var vm = CreateViewModel(enableArchDag: true);
        var steps = new[]
        {
            new ArchStepNode("step:a", "sub:auth", "Authenticate", "b", ArchStepKind.Step,
                new[] { new ArchAnchor("src/Auth/LoginService.cs", "LoginService.Authenticate", "method", "sig") })
        };
        var arch = new WorkspaceArchitectureRecord("ws-1", "C:/Fake",
            new[] { new ArchSubsystemNode("sub:auth", "Auth", "s", new[] { "src/Auth/**" }, "src/Auth",
                Level1Graph: new ArchLevel1Graph("sub:auth", steps, Array.Empty<ArchStepEdge>())) },
            Array.Empty<ArchSubsystemEdge>());
        vm.ArchScope.SetPinnedArchNodes(arch, new[] { "sub:auth" });
        vm.ArchScope.UseOnlyTheseCommand.Execute(null);
        Assert.True(vm.ArchScope.IsOnlyThese);   // no symbol map yet: nothing to check against

        // The map tab's symbol map no longer has the anchored file.
        vm.ArchScope.SetSymbolMap(new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Auth/Other.cs", new[] { new OutlineSymbol("Other", "class", 1, 5) })
        }));

        Assert.False(vm.ArchScope.CanUseOnlyThese);
        Assert.Contains("LoginService.cs", vm.ArchScope.OnlyTheseUnavailableReason);
        Assert.Equal("Scope: Auth · Only these off", vm.ScopeChipText);
        Assert.Equal(ArchNodeScopeMode.Seeded, vm.ArchScope.BuildActiveArchSelection()!.Mode);
    }
}
