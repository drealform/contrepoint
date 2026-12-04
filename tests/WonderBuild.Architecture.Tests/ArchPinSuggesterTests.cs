using WonderBuild.Architecture;

using WonderBuild.Architecture.Runs;
namespace WonderBuild.Architecture.Tests;

public sealed class ArchPinSuggesterTests
{
    private static ArchStepNode Step(string id, string title, params (string File, string Symbol)[] anchors) =>
        new(id, "sub:auth", title, "b", ArchStepKind.Step, anchors.Select(a => new ArchAnchor(a.File, a.Symbol, "method", "sig")).ToArray());

    private static WorkspaceArchitectureRecord Record()
    {
        var auth = new ArchSubsystemNode("sub:auth", "Auth", "s", new[] { "src/Auth/**" }, "src/Auth")
        {
            Level1Graph = new ArchLevel1Graph("sub:auth", new[]
            {
                Step("step:login", "Authenticate", ("src/Auth/LoginService.cs", "LoginService.Authenticate(string, string)")),
                Step("step:token", "Issue token", ("src/Auth/Tokens/TokenIssuer.cs", "TokenIssuer.Issue")),
                Step("step:run", "Run", ("src/Auth/Runner.cs", "Runner.Run")),
                Step("step:a", "Validate A", ("src/Auth/Shared.cs", "Validator.Check")),
                Step("step:b", "Validate B", ("src/Auth/Shared.cs", "Validator.Check"))
            }, Array.Empty<ArchStepEdge>())
        };
        var billing = new ArchSubsystemNode("sub:billing", "Billing", "s", new[] { "src/Billing/**" }, "src/Billing");
        var tests = new ArchSubsystemNode("sub:tests", "Tests", "s", new[] { "tests/**" }, "tests", ArchSubsystemTier.TestSuite);
        return WorkspaceArchitectureRecord.Empty("ws") with { Subsystems = new[] { auth, billing, tests } };
    }

    [Fact]
    public void Prompt_naming_files_and_symbols_suggests_their_steps_in_order()
    {
        var suggester = new ArchPinSuggester(Record());

        var result = suggester.Suggest("Make tokenissuer.cs rotate keys, then fix LoginService so Authenticate logs failures", null);

        Assert.Equal(new[] { "step:login", "step:token" }, result.Select(s => s.NodeId).ToArray()); // login: 2 hits
        Assert.Equal("Auth ▸ Authenticate", result[0].Label);
        Assert.Equal("`LoginService`", result[0].Reason);
        Assert.Equal("`tokenissuer.cs`", result[1].Reason); // as the prompt wrote it
    }

    [Fact]
    public void Prose_short_names_ambiguous_symbols_and_wrong_case_identifiers_do_not_trigger()
    {
        var suggester = new ArchPinSuggester(Record());

        Assert.Empty(suggester.Suggest("run the loginservice validator Check, auth is slow", null));
        Assert.Empty(suggester.Suggest("Validator rules are too strict", null)); // anchored by two steps
    }

    [Fact]
    public void Subsystem_titles_match_whole_words_and_steps_win_over_their_subsystem()
    {
        var suggester = new ArchPinSuggester(Record());

        Assert.Equal(new[] { "sub:billing" }, suggester.Suggest("Add refunds to Billing", null).Select(s => s.NodeId).ToArray());
        Assert.Empty(suggester.Suggest("Add refunds to BillingV2 and Tests", null));
        Assert.Equal(new[] { "step:login" }, suggester.Suggest("In Auth, LoginService needs retries", null).Select(s => s.NodeId).ToArray());
    }

    [Fact]
    public void Pinned_dismissed_and_covered_nodes_are_not_suggested_and_max_applies()
    {
        var suggester = new ArchPinSuggester(Record());
        const string prompt = "LoginService and TokenIssuer and Billing";

        Assert.Equal(3, suggester.Suggest(prompt, null).Count);
        Assert.Equal(2, suggester.Suggest(prompt, null, max: 2).Count);
        Assert.Equal(new[] { "sub:billing" }, suggester.Suggest(prompt, new[] { "sub:auth" }).Select(s => s.NodeId).ToArray());
        Assert.Equal(new[] { "step:token" }, suggester.Suggest(prompt, new[] { "step:login" }, dismissedNodeIds: new[] { "sub:billing" }).Select(s => s.NodeId).ToArray());
        Assert.Empty(new ArchPinSuggester(null).Suggest(prompt, null));
    }
}
