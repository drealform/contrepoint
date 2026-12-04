using System;
using System.IO;
using System.Runtime.CompilerServices;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Tests.Shared;

/// <summary>
/// The default prompts from the test bin (<c>&lt;bin&gt;\Prompts</c>), shared by the tests that compose or send prompts.
/// The tool registry is process-wide, so the tools are registered from these prompts when the test assembly loads.
/// </summary>
internal static class TestPrompts
{
    private static readonly Lazy<PromptCatalogService> _catalog = new(Create);

    public static PromptCatalogService Catalog => _catalog.Value;

    [ModuleInitializer]
    internal static void Initialize() => _ = Catalog;

    private static PromptCatalogService Create()
    {
        // The user folder is never read or written here; it only has to be a path.
        var catalog = PromptCatalogService.LoadDefaults(
            userFolder: Path.Combine(Path.GetTempPath(), "wonderbuild-tests", "prompts-unused"));
        OrchestrationToolInitializer.Register(catalog);
        return catalog;
    }
}
