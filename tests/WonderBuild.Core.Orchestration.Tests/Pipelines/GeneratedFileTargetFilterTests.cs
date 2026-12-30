using System;
using System.Linq;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Pipelines.Stages;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Tests.Shared;
using Xunit;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class GeneratedFileTargetFilterTests
{
    private static TargetChangeItem Change(string id, string path, params string[] needs) =>
        new(id, path, "d", "S", MutationAction.ReplaceSymbol, "", DependsOn: needs);

    [Fact]
    public void ChangesToGeneratedFiles_AreDropped_AndNoChangeWaitsOnThem()
    {
        var outline = new TaskOutlineSchema(
            alternatives: new[]
            {
                new AlternativeOption("a", "t", "d", true, new[]
                {
                    Change("c1", "src/Core/Ipc/IpcModels.cs"),
                    Change("c2", "WonderBuild.Hands/src/ipc/types.generated.ts", "c1"),
                    Change("c3", "WonderBuild.Hands/src/commands/workspaceCommands.ts", "c1", "c2")
                })
            });

        var result = GeneratedFileTargetFilter.DropGeneratedTargets(outline, new[] { @"C:\Ws\WonderBuild.Hands\src\ipc\types.generated.ts" }, out var dropped);

        Assert.Equal(new[] { "c2" }, dropped.Select(t => t.Id));
        var kept = result.Alternatives![0].TargetChanges;
        Assert.Equal(new[] { "c1", "c3" }, kept.Select(t => t.Id));
        Assert.Equal(new[] { "c1" }, kept.Single(t => t.Id == "c3").DependsOn);
    }

    [Fact]
    public void ChangesWithoutAFilePath_AreDropped_InDirectChangesAndAlternatives()
    {
        // Claude Haiku once put an option-shaped object into the change list: {"id":"c1","options":null,"changes":null}.
        var outline = new TaskOutlineSchema(
            targetChanges: new[] { Change("c1", null!), Change("c2", "src/A.cs", "c1") },
            alternatives: new[] { new AlternativeOption("a", "t", "d", true, new[] { Change("c3", "  "), Change("c4", "src/B.cs") }) });

        var result = GeneratedFileTargetFilter.DropTargetsWithoutPath(outline, out var dropped);

        Assert.Equal(new[] { "c1", "c3" }, dropped.Select(t => t.Id));
        Assert.Equal(new[] { "c2" }, result.TargetChanges!.Select(t => t.Id));
        Assert.Empty(result.TargetChanges!.Single().DependsOn ?? Array.Empty<string>());
        Assert.Equal(new[] { "c4" }, result.Alternatives![0].TargetChanges.Select(t => t.Id));
    }

    [Fact]
    public void AManualChangeWithoutAFile_IsKept()
    {
        var outline = new TaskOutlineSchema(targetChanges: new[]
        {
            new TargetChangeItem("h1", null!, "d", "Docker", MutationAction.Manual, ""),
            Change("c1", "src/A.cs", "h1")
        });

        var result = GeneratedFileTargetFilter.DropTargetsWithoutPath(outline, out var dropped);

        Assert.Empty(dropped);
        Assert.Equal(new[] { "h1" }, result.TargetChanges!.Single(t => t.Id == "c1").DependsOn);
        Assert.Equal(string.Empty, TaskOutlineNormalizer.NormalizePlan(result).DirectTargets.Single(t => t.Id == "h1").FilePath);
    }

    [Fact]
    public void ADroppedTarget_DoesNotRemoveTheSameIdInAnotherAlternative()
    {
        var outline = new TaskOutlineSchema(
            alternatives: new[]
            {
                new AlternativeOption("a", "t", "d", true, new[]
                {
                    Change("c1", "src/types.generated.ts"),
                    Change("c2", "src/b.ts", "c1")
                }),
                new AlternativeOption("b", "t", "d", false, new[]
                {
                    Change("c1", "src/a.ts"),
                    Change("c2", "src/b.ts", "c1")
                })
            });

        var result = GeneratedFileTargetFilter.DropGeneratedTargets(outline, new[] { "src/types.generated.ts" }, out var dropped);

        Assert.Single(dropped);
        Assert.Equal(new[] { "c2" }, result.Alternatives![0].TargetChanges.Select(t => t.Id));
        Assert.Empty(result.Alternatives[0].TargetChanges.Single().DependsOn!);
        Assert.Equal(new[] { "c1", "c2" }, result.Alternatives[1].TargetChanges.Select(t => t.Id));
        Assert.Equal(new[] { "c1" }, result.Alternatives[1].TargetChanges.Single(t => t.Id == "c2").DependsOn);
    }

    private static readonly WorkspaceSymbolMapPayload Map = new(new[]
    {
        new FileSymbolOutline("C:/ws/hands/src/ipc/types.generated.ts", new[] { new OutlineSymbol("ReferenceExcerptsRequest", "interface", 1, 9) }, IsGenerated: true),
        new FileSymbolOutline("C:/ws/src/Ipc/IpcModels.cs", new[] { new OutlineSymbol("ReferenceExcerptsRequest", "record", 1, 9) }),
        new FileSymbolOutline("C:/ws/hands/src/commands/excerpts.ts", new[] { new OutlineSymbol("handleExcerpts(request)", "function", 1, 9) })
    });

    private static TargetChangeItem Edit(string id, string path, string symbol, MutationAction action = MutationAction.ReplaceSymbol) =>
        new(id, path, "d", symbol, action, "a");

    [Fact]
    public void AChangeToASymbolOnlyGeneratedCodeDeclares_IsDropped_EvenThroughAReExportingFile()
    {
        var outline = new TaskOutlineSchema(targetChanges: new[]
        {
            Edit("ts", "hands/src/ipc/types.ts", "ReferenceExcerptsRequest"),
            Edit("cs", "src/Ipc/IpcModels.cs", "ReferenceExcerptsRequest"),
            Edit("fn", "hands/src/commands/excerpts.ts", "handleExcerpts")
        });

        GeneratedFileTargetFilter.DropGeneratedTargets(outline, Map, out var dropped);

        Assert.Equal(new[] { "ts" }, dropped.Select(t => t.Id));
    }

    [Fact]
    public void NewCode_AndSymbolsAHandWrittenFileAlsoDeclares_AreKept()
    {
        var map = Map with
        {
            Outlines = Map.Outlines.Append(new FileSymbolOutline("C:/ws/hands/src/legacy.ts", new[] { new OutlineSymbol("ReferenceExcerptsRequest", "interface", 1, 9) })).ToList()
        };
        var insert = new TaskOutlineSchema(targetChanges: new[] { Edit("ins", "hands/src/ipc/types.ts", "ReferenceExcerptsRequest", MutationAction.InsertBefore) });
        var shadowed = new TaskOutlineSchema(targetChanges: new[] { Edit("ts", "hands/src/ipc/types.ts", "ReferenceExcerptsRequest") });

        GeneratedFileTargetFilter.DropGeneratedTargets(insert, Map, out var insertDropped);
        GeneratedFileTargetFilter.DropGeneratedTargets(shadowed, map, out var shadowedDropped);

        Assert.Empty(insertDropped);
        Assert.Empty(shadowedDropped);
    }

    [Fact]
    public void WithoutGeneratedFiles_TheOutlineIsUnchanged()
    {
        var outline = new TaskOutlineSchema(targetChanges: new[] { Change("c1", "src/A.cs") });

        Assert.Same(outline, GeneratedFileTargetFilter.DropGeneratedTargets(outline, Array.Empty<string>(), out var dropped));
        Assert.Empty(dropped);
    }

    [Fact]
    public void AlreadyLoadedNote_NamesTheFilesWorkspaceRelative()
    {
        string root = Path.Combine(Path.GetTempPath(), "wb-gen-root");
        var map = new WorkspaceSymbolMapPayload(Array.Empty<FileSymbolOutline>(), root);

        string note = DesignStage.AlreadyLoadedNote(TestPrompts.Catalog, new[] { Path.Combine(root, "src", "ipc", "types.generated.ts") }, map);

        Assert.Contains("src/ipc/types.generated.ts", note);
        Assert.DoesNotContain(root.Replace('\\', '/'), note.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
    }
}
