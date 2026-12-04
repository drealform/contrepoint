using System;
using System.Linq;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Services;
using Xunit;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Presentation.Tests;

public sealed class CorrectionPromptComposerTests
{
    [Fact]
    public void Compose_ListsThePreviousRequestAndEachError()
    {
        string prompt = CorrectionPromptComposer.Compose(TestPrompts.Catalog, "Add MaxTotal to the request.", new[]
        {
            new WorkspaceDiagnostic("src/Ipc/IpcModels.cs", 96, "CS0103", "The name 'MaxTotal' does not exist"),
            new WorkspaceDiagnostic("WonderBuild.Hands/src/commands/dispatcher.ts", 96, null, "Type 'number | undefined' is not assignable")
        });

        Assert.Contains("Previous request:\nAdd MaxTotal to the request.".Replace("\n", Environment.NewLine), prompt);
        Assert.Contains("- src/Ipc/IpcModels.cs:96 CS0103 The name 'MaxTotal' does not exist", prompt);
        Assert.Contains("- WonderBuild.Hands/src/commands/dispatcher.ts:96 Type 'number | undefined' is not assignable", prompt);
    }

    [Fact]
    public void Compose_CapsTheListedErrors()
    {
        var errors = Enumerable.Range(1, 25).Select(i => new WorkspaceDiagnostic("a.cs", i, "CS1", "e")).ToList();

        string prompt = CorrectionPromptComposer.Compose(TestPrompts.Catalog, "x", errors);

        Assert.Contains("(+5 more)", prompt);
        Assert.Throws<ArgumentException>(() => CorrectionPromptComposer.Compose(TestPrompts.Catalog, "x", Array.Empty<WorkspaceDiagnostic>()));
    }
}
