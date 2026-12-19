using System.Text.Json;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Rpc;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>Reference rules (.contrepoint/references.json) and the hints they put in markup outlines (referenceExtractor.ts).</summary>
public sealed class ReferenceRulesTests : IDisposable
{
    private const string RulesJson = """
        {
          "rules": [
            { "id": "xaml-bindings", "glob": "**/*.xaml", "kind": "member", "pattern": "\\{(?:Binding|x:Bind)\\s+(?:Path=)?([\\w.]+)", "label": "vm" },
            { "id": "xaml-types", "glob": "**/*.xaml", "kind": "type", "pattern": "<\\w+:(\\w+)[\\s/>]", "label": "views" },
            { "id": "xaml-resources", "glob": "**/*.xaml", "kind": "file", "pattern": "Source=\"([^\"]+\\.xaml)\"", "label": "styles" },
            { "id": "tscn-scripts", "glob": "**/*.tscn", "kind": "file", "pattern": "\\[ext_resource[^\\]]*path=\"([^\"]+)\"", "pathPrefix": { "res://": "" }, "label": "scripts" },
            { "id": "tscn-node-paths", "glob": "**/*.tscn", "kind": "member", "pattern": "node_paths=PackedStringArray\\(([^)]*)\\)", "split": "\"([\\w]+)\"", "label": "nodes" },
            { "id": "html-mustache", "glob": "**/*.{html,htm}", "kind": "member", "pattern": "\\{\\{\\s*([\\w.]+)", "label": "bindings" }
          ]
        }
        """;

    private const string Xaml = """
        <UserControl x:Class="App.PromptBar" xmlns:views="clr-namespace:App.Views">
          <UserControl.Resources>
            <ResourceDictionary Source="/Themes/Colors.xaml" />
          </UserControl.Resources>
          <TextBox Text="{Binding UserPrompt.Text}" />
          <TextBlock Text="{Binding UserPrompt}" />
          <views:PromptActionBarView />
        </UserControl>
        """;

    private static readonly CoreLocator Locator = new();

    private readonly FakeEditorHost _editor = new();
    private readonly HandsCommands _hands;
    private readonly CommandRouter _router;
    private readonly List<string> _log = new();

    public ReferenceRulesTests()
    {
        _hands = new HandsCommands(_editor, Locator, new HostCapabilities(true, false, true, false, false, false, true), line => { lock (_log) _log.Add(line); });
        _router = _hands.CreateRouter();
    }

    public void Dispose()
    {
        _hands.Dispose();
        _editor.Dispose();
    }

    private static IReadOnlyList<ReferenceRule> Rules => ReferenceRules.Parse(RulesJson, "test");

    private async Task<JsonElement> ResultAsync(string method, object? @params = null)
    {
        string line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "1", method, @params });
        var response = JsonDocument.Parse((await _router.AnswerAsync(line, CancellationToken.None))!).RootElement;
        Assert.False(response.TryGetProperty("error", out var error), error.ToString());
        return response.GetProperty("result");
    }

    [Fact]
    public void Xaml_gives_binding_roots_view_types_and_resource_files_each_once()
    {
        var hints = ReferenceRules.ExtractHints("/ws/Views/PromptBar.xaml", Xaml, Rules);

        Assert.Equal(new[] { "ref vm: UserPrompt", "ref views: PromptActionBarView", "ref styles: Colors.xaml" }, hints);
    }

    [Fact]
    public void A_godot_scene_gives_its_scripts_without_the_res_prefix_and_each_node_path()
    {
        const string Scene = """
            [ext_resource type="Script" path="res://scripts/player.gd" id="1"]
            [node name="Hud" type="Control" node_paths=PackedStringArray("health_bar", "score")]
            """;

        var hints = ReferenceRules.ExtractHints("/ws/scenes/Hud.TSCN", Scene, Rules);

        Assert.Equal(new[] { "ref scripts: player.gd", "ref nodes: health_bar", "ref nodes: score" }, hints);
    }

    [Theory]
    [InlineData("/ws/index.html", true)]
    [InlineData("/ws/old.htm", true)]
    [InlineData("/ws/page.xhtml", false)]
    [InlineData("/ws/View.xaml", false)]
    public void A_braced_glob_names_each_extension(string path, bool expected)
    {
        var hints = ReferenceRules.ExtractHints(path, "<p>{{ user.name }}</p>", Rules.Where(r => r.Id == "html-mustache").ToList());

        Assert.Equal(expected, hints.SequenceEqual(new[] { "ref bindings: user" }));
    }

    [Fact]
    public void A_file_gets_at_most_eight_hints_and_no_rule_of_another_extension()
    {
        string many = string.Join("\n", Enumerable.Range(0, 20).Select(i => $"<TextBlock Text=\"{{Binding Prop{i}}}\" />"));

        Assert.Equal(8, ReferenceRules.ExtractHints("/ws/Many.xaml", many, Rules).Count);
        Assert.Empty(ReferenceRules.ExtractHints("/ws/Many.cs", many, Rules));
        Assert.Empty(ReferenceRules.ExtractHints("/ws/Many.xaml", many, Array.Empty<ReferenceRule>()));
    }

    [Fact]
    public void A_config_that_is_not_rules_fails_loudly_and_a_missing_one_is_no_rules()
    {
        Assert.Throws<InvalidDataException>(() => ReferenceRules.Parse("{ not json", "bad.json"));
        Assert.Throws<InvalidDataException>(() => ReferenceRules.Parse("""{ "rule": [] }""", "bad.json"));
        Assert.Throws<InvalidDataException>(() => ReferenceRules.Parse("""{ "rules": [ { "id": "a", "glob": "**/*.x", "kind": "member", "pattern": "(" } ] }""", "bad.json"));
        // A blank required string is as missing: an empty pattern would match everywhere.
        Assert.Throws<InvalidDataException>(() => ReferenceRules.Parse("""{ "rules": [ { "id": "a", "glob": "**/*.x", "kind": "member", "pattern": "" } ] }""", "bad.json"));
        Assert.Throws<InvalidDataException>(() => ReferenceRules.Parse("""{ "rules": [ { "id": " ", "glob": "**/*.x", "kind": "member", "pattern": "b=(\\w+)" } ] }""", "bad.json"));
        Assert.Empty(new ReferenceRules().Load(_editor.Root));
        Assert.Empty(new ReferenceRules().Load(null));
    }

    [Fact]
    public void An_optional_field_of_the_wrong_kind_is_ignored_and_said()
    {
        var log = new List<string>();
        var rules = ReferenceRules.Parse("""
            { "rules": [ { "id": "a", "glob": "**/*.x", "kind": "member", "pattern": "b=(\\w+)", "split": 5, "label": ["vm"], "pathPrefix": "res://" },
                         { "id": "b", "glob": "**/*.x", "kind": "member", "pattern": "c=(\\w+)", "label": null, "pathPrefix": { "res://": 1 } } ] }
            """, "refs.json", log.Add);

        Assert.Equal(2, rules.Count);
        Assert.Null(rules[0].Split);
        Assert.Null(rules[0].Label);
        Assert.Null(rules[0].PathPrefix);
        Assert.Contains(log, l => l.Contains("rule 0 has a 'split' that is not a string"));
        Assert.Contains(log, l => l.Contains("rule 0 has a 'label' that is not a string"));
        Assert.Contains(log, l => l.Contains("rule 0 has a 'pathPrefix' that is not an object"));
        Assert.Contains(log, l => l.Contains("rule 1 has 'pathPrefix' entries that are not strings"));
        Assert.DoesNotContain(log, l => l.Contains("rule 1 has a 'label'")); // null is absent, not wrong
    }

    [Fact]
    public void Activated_ids_select_rules_and_name_the_ones_the_config_lacks()
    {
        var (matched, missing) = ReferenceRules.FilterByIds(Rules, new[] { "xaml-types", "gone", "tscn-scripts" });

        Assert.Equal(new[] { "xaml-types", "tscn-scripts" }, matched.Select(r => r.Id));
        Assert.Equal(new[] { "gone" }, missing);
    }

    [Fact]
    public void The_config_is_read_again_once_it_changed()
    {
        string path = _editor.Write(".contrepoint/references.json", RulesJson);
        var rules = new ReferenceRules();
        Assert.Equal(6, rules.Load(_editor.Root).Count);

        File.WriteAllText(path, """{ "rules": [ { "id": "only", "glob": "**/*.xaml", "kind": "type", "pattern": "<(\\w+)" } ] }""");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

        Assert.Equal("only", Assert.Single(rules.Load(_editor.Root)).Id);
    }

    [Fact]
    public async Task The_symbol_map_puts_the_activated_rules_hints_first_in_a_markup_files_top_element()
    {
        _editor.Write(".contrepoint/references.json", RulesJson);
        string xaml = _editor.Write("Views/PromptBar.xaml", Xaml);
        string code = _editor.Write("src/A.cs", "class A { }");

        async Task<(List<string> Top, JsonElement Map)> MapAsync(string[]? ids)
        {
            var map = await ResultAsync("workspace/getSymbolMap", new { maxFiles = 50, activeReferenceRuleIds = ids });
            var outline = map.GetProperty("outlines").EnumerateArray().Single(o => o.GetProperty("filePath").GetString() == xaml);
            var top = outline.GetProperty("symbols")[0].TryGetProperty("children", out var children)
                ? children.EnumerateArray().Select(c => c.GetProperty("name").GetString()!).ToList()
                : new List<string>();
            return (top, map);
        }

        var all = await MapAsync(null);
        Assert.Equal(new[] { "ref vm: UserPrompt", "ref views: PromptActionBarView", "ref styles: Colors.xaml" }, all.Top.Take(3));
        Assert.DoesNotContain(all.Top.Skip(3), n => n.StartsWith("ref ", StringComparison.Ordinal)); // the skeleton follows
        var hint = all.Map.GetProperty("outlines").EnumerateArray().Single(o => o.GetProperty("filePath").GetString() == xaml)
            .GetProperty("symbols")[0].GetProperty("children")[0];
        Assert.Equal(("reference", 1, 1), (hint.GetProperty("kind").GetString(), hint.GetProperty("startLine").GetInt32(), hint.GetProperty("endLine").GetInt32()));
        Assert.Contains(code, all.Map.GetProperty("outlines").EnumerateArray().Select(o => o.GetProperty("filePath").GetString()));

        // Cached outlines never mix the hints of different activations.
        var types = await MapAsync(new[] { "xaml-types" });
        Assert.Equal(new[] { "ref views: PromptActionBarView" }, types.Top.Where(n => n.StartsWith("ref ", StringComparison.Ordinal)));

        // An unknown id is skipped, never widened to every rule.
        var unknown = await MapAsync(new[] { "not-there" });
        Assert.DoesNotContain(unknown.Top, n => n.StartsWith("ref ", StringComparison.Ordinal));
        lock (_log) Assert.Contains(_log, l => l.Contains("not found in .contrepoint/references.json (skipped): not-there"));
    }

    [Fact]
    public async Task An_unreadable_config_leaves_the_hints_out_but_still_maps_the_workspace()
    {
        _editor.Write(".contrepoint/references.json", "{ broken");
        string xaml = _editor.Write("Views/PromptBar.xaml", Xaml);

        var map = await ResultAsync("workspace/getSymbolMap", new { maxFiles = 50 });

        var outline = map.GetProperty("outlines").EnumerateArray().Single(o => o.GetProperty("filePath").GetString() == xaml);
        Assert.False(outline.GetProperty("symbols")[0].TryGetProperty("children", out _), outline.ToString());
        lock (_log) Assert.Contains(_log, l => l.StartsWith("Reference rule resolution failed", StringComparison.Ordinal));
    }
}
