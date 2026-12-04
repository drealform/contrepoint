using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Core.Tests.Schemas;

/// <summary>The tool registry is process-wide; these tests change it, so they run alone.</summary>
[CollectionDefinition(nameof(ToolRegistryChanges), DisableParallelization = true)]
public sealed class ToolRegistryChanges
{
}

[Collection(nameof(ToolRegistryChanges))]
public sealed class OrchestrationToolRegistrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wb-tool-reg-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void The_warm_up_leaves_the_registered_tools_unchanged()
    {
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        string manifest = UnifiedToolRegistry.ToolsManifestJson;

        OrchestrationToolInitializer.WarmUp();

        Assert.Equal(manifest, UnifiedToolRegistry.ToolsManifestJson);
    }

    [Fact]
    public void A_reload_re_registers_the_tools_with_the_edited_description()
    {
        var catalog = new PromptCatalogService(PromptCatalogService.BinDefaultsFolder, Path.Combine(_root, "prompts"));
        Assert.False(catalog.LoadFromUserFolder().HasProblems);
        using var registration = new OrchestrationToolRegistration(catalog);

        string path = Path.Combine(catalog.UserFolder, PromptDefinitions.SystemFile);
        File.WriteAllText(path, File.ReadAllText(path).Replace(
            "Submits the plan: its difficulty, approach and challenges, and the tasks the goal is sliced into.",
            "Submits the edited plan.",
            StringComparison.Ordinal));
        Assert.False(catalog.LoadFromUserFolder().HasProblems);

        var plan = UnifiedToolRegistry.AllSpecs.Single(s => s.ToolName == OrchestrationToolSpecs.SubmitTaskPlanTool);
        Assert.Equal("Submits the edited plan.", plan.ToolDescription);
        Assert.Contains("Submits the edited plan.", UnifiedToolRegistry.ToolsManifestJson);
    }

    [Fact]
    public void A_reload_re_registers_the_tools_with_the_edited_field_description()
    {
        var catalog = new PromptCatalogService(PromptCatalogService.BinDefaultsFolder, Path.Combine(_root, "prompts"));
        Assert.False(catalog.LoadFromUserFolder().HasProblems);
        using var registration = new OrchestrationToolRegistration(catalog);

        string path = Path.Combine(catalog.UserFolder, PromptDefinitions.SchemaFile);
        File.WriteAllText(path, File.ReadAllText(path).Replace(
            "Concise intent of this mutation",
            "Edited intent of this change",
            StringComparison.Ordinal));
        Assert.False(catalog.LoadFromUserFolder().HasProblems);

        var changeSet = UnifiedToolRegistry.AllSpecs.Single(s => s.ToolName == OrchestrationToolSpecs.SubmitChangeSetTool);
        Assert.Contains("Edited intent of this change", changeSet.Schema.GetRawText());
        Assert.DoesNotContain("Concise intent of this mutation", UnifiedToolRegistry.ToolsManifestJson);
        Assert.Contains("Edited intent of this change", UnifiedToolRegistry.ToolsManifestJson);
        Assert.Contains("Edited intent of this change", OrchestrationToolSpecs.SubmitChangeSet(catalog).Schema.GetRawText());
    }

    [Fact]
    public void A_disposed_registration_no_longer_follows_reloads()
    {
        var catalog = PromptCatalogService.LoadDefaults(userFolder: Path.Combine(_root, "prompts"));
        var registration = new OrchestrationToolRegistration(catalog);
        registration.Dispose();
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        string manifest = UnifiedToolRegistry.ToolsManifestJson;

        catalog.ApplyDefaults();

        Assert.Same(manifest, UnifiedToolRegistry.ToolsManifestJson);
    }
}
