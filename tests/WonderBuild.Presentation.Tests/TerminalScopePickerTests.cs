using System.Text.RegularExpressions;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level0;
using WonderBuild.Brain.Terminal;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>The terminal's /scope: the workspace's folder scopes and what the Architecture map has pinned.</summary>
public sealed class TerminalScopePickerTests : IDisposable
{
    private sealed class Scopes : IWorkspaceExclusionRepository
    {
        public WorkspaceExclusionRecord Record { get; private set; } = new() { Id = "default" };

        public Scopes(params string[] names) => Record = Record with
        {
            Scopes = names.Select(name => new WorkspaceScopeDefinition { Name = name, FolderPatterns = [$"src/{name}/**"] }).ToList(),
        };

        public Task<WorkspaceExclusionRecord> GetExclusionsAsync(string workspaceKey, string? workspaceRoot = null, CancellationToken ct = default) => Task.FromResult(Record);

        public Task SaveExclusionsAsync(WorkspaceExclusionRecord record, CancellationToken ct = default)
        {
            Record = record;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<WorkspaceExclusionRecord>> ListWorkspaceExclusionsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WorkspaceExclusionRecord>>([Record]);
    }

    private readonly List<AgentConfigViewModel> _configs = [];

    public void Dispose() => _configs.ForEach(config => config.Dispose());

    private async Task<AgentConfigViewModel> ConfigAsync(Scopes scopes, bool withPin = false)
    {
        var settings = TestSettings.NewManager();
        settings.Current.EnableArchitectureDag = true;
        var config = new AgentConfigViewModel(new AgentProfileService(new LlmServiceFactory(settings), settings), settings, scopes);
        _configs.Add(config);
        await config.RefreshScopesAsync();
        if (withPin)
        {
            var map = new WorkspaceArchitectureRecord("default", "", [new ArchSubsystemNode("sub:billing", "Billing", "s", ["src/Billing/**"], "src/Billing")], []);
            config.ArchScope.SetPinnedArchNodes(map, ["sub:billing"]);
        }
        return config;
    }

    private static void Press(ScopePicker picker, params ConsoleKey[] keys)
    {
        foreach (var key in keys) picker.OnKey(new TermKey(new ConsoleKeyInfo('\0', key, false, false, false), false));
    }

    private static string[] Rows(ScopePicker picker, int width = 90, int height = 20) =>
        picker.Render(width, height).Rows.Select(row => Regex.Replace(row, "\x1b\\[[0-9;]*m", string.Empty)).ToArray();

    [Fact]
    public async Task A_scope_ticked_here_is_what_the_next_run_searches_and_is_ticked_in_the_other_apps()
    {
        var saved = new Scopes("Core", "Web");
        var config = await ConfigAsync(saved);
        var picker = new ScopePicker(config);
        Assert.Null(ScopePicker.StatusOf(config));

        picker.Open();
        Assert.Contains(Rows(picker), row => row.StartsWith(" ❯ [x] All"));
        Press(picker, ConsoleKey.DownArrow, ConsoleKey.DownArrow, ConsoleKey.Spacebar);

        Assert.Equal(["src/Web/**"], config.GetActiveScopePatterns()!);
        Assert.Equal("Scope: Web", ScopePicker.StatusOf(config));
        Assert.Contains(Rows(picker), row => row.Contains("[ ] All"));
        Assert.Contains(Rows(picker), row => row.Contains("[x] Web") && row.Contains("src/Web/**"));

        var otherApp = await ConfigAsync(saved);
        Assert.Equal("Web", Assert.Single(otherApp.AvailableScopes, scope => scope.IsSelected).Name);

        Press(picker, ConsoleKey.UpArrow, ConsoleKey.UpArrow, ConsoleKey.Spacebar, ConsoleKey.Enter);
        Assert.Null(config.GetActiveScopePatterns());
        Assert.Null(ScopePicker.StatusOf(config));
        Assert.False(picker.IsOpen);
    }

    /// <summary>The user, 2026-12-26: pins hold until another scope or All is chosen; opening the list removes none.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pins_of_the_map_are_ticked_until_a_scope_or_all_is_chosen_and_can_be_ticked_again(bool chooseAll)
    {
        var config = await ConfigAsync(new Scopes("Core"), withPin: true);
        var picker = new ScopePicker(config);
        Assert.Equal("Scope: Billing", ScopePicker.StatusOf(config));

        picker.Open();
        Assert.Contains(Rows(picker), row => row.Contains("[x] Billing") && row.Contains("pinned on the map"));
        Press(picker, ConsoleKey.Escape);
        Assert.True(config.ArchScope.HasPinnedArchNodes);

        picker.Open();
        if (!chooseAll) Press(picker, ConsoleKey.DownArrow, ConsoleKey.DownArrow);
        Press(picker, ConsoleKey.Spacebar);
        Assert.False(config.ArchScope.HasPinnedArchNodes);
        Assert.Equal(chooseAll ? null : "Scope: Core", ScopePicker.StatusOf(config));
        Assert.Contains(Rows(picker), row => row.Contains("[ ] Billing"));

        Press(picker, ConsoleKey.UpArrow, ConsoleKey.UpArrow, ConsoleKey.DownArrow, ConsoleKey.Spacebar);
        Assert.Equal(["sub:billing"], config.ArchScope.PinnedArchNodeIds);
        Assert.Equal(chooseAll ? "Scope: Billing" : "Scope: Core + Billing", ScopePicker.StatusOf(config));
    }

    [Fact]
    public async Task A_pin_ticked_again_beside_a_scope_stays_when_one_more_scope_is_ticked()
    {
        var config = await ConfigAsync(new Scopes("Core", "Web"), withPin: true);
        var picker = new ScopePicker(config);
        picker.Open(); // All, Billing, Core, Web
        Press(picker, ConsoleKey.DownArrow, ConsoleKey.DownArrow, ConsoleKey.Spacebar);
        Press(picker, ConsoleKey.UpArrow, ConsoleKey.Spacebar);
        Assert.Equal("Scope: Core + Billing", ScopePicker.StatusOf(config));

        Press(picker, ConsoleKey.DownArrow, ConsoleKey.DownArrow, ConsoleKey.Spacebar);

        Assert.Equal(["sub:billing"], config.ArchScope.PinnedArchNodeIds);
        Assert.Equal(2, config.AvailableScopes.Count(scope => scope.IsSelected));
    }

    [Fact]
    public async Task Pins_of_the_workspace_before_a_switch_are_no_longer_offered()
    {
        var config = await ConfigAsync(new Scopes("Core"), withPin: true);
        var picker = new ScopePicker(config);
        picker.Open();
        Assert.Contains(Rows(picker), row => row.Contains("Billing"));

        config.ArchScope.SetPinnedArchNodes(new WorkspaceArchitectureRecord("other", "", [new ArchSubsystemNode("sub:mail", "Mail", "s", ["src/Mail/**"], "src/Mail")], []), ["sub:mail"]);

        Assert.DoesNotContain(Rows(picker), row => row.Contains("Billing"));
        Assert.Contains(Rows(picker), row => row.Contains("[x] Mail"));
    }

    [Fact]
    public async Task A_workspace_without_scopes_says_where_to_make_them_and_a_low_window_scrolls()
    {
        var empty = new ScopePicker(await ConfigAsync(new Scopes()));
        empty.Open();
        Assert.Contains(Rows(empty), row => row.Contains("Settings › Workspace"));

        var many = new ScopePicker(await ConfigAsync(new Scopes(Enumerable.Range(1, 30).Select(i => $"Part{i}").ToArray())));
        many.Open();
        for (int i = 0; i < 40; i++) { Press(many, ConsoleKey.DownArrow); Rows(many, height: 10); }
        var rows = Rows(many, height: 10);
        Assert.True(rows.Length <= 10);
        Assert.Contains(rows, row => row.StartsWith(" ❯ [ ] Part30"));
    }
}
