using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using Xunit;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class NewFileExampleSelectorTests
{
    private static readonly OutlineSymbol[] AnySymbol = { new("T", "class", 1, 2) };

    private static WorkspaceSymbolMapPayload Map(params FileSymbolOutline[] outlines) => new(outlines, "C:/Ws");

    private static string Create(string path) => path;

    [Fact]
    public void PicksAFileOfTheSameTypeFromTheSameFolder()
    {
        var map = Map(
            new("C:/Ws/tests/Core.Tests/History/JournalTests.cs", AnySymbol),
            new("C:/Ws/tests/Core.Tests/History/notes.ts", AnySymbol),
            new("C:/Ws/src/Core/History/Pruner.cs", AnySymbol));

        var picked = NewFileExampleSelector.Select(new[] { Create("tests/Core.Tests/History/PrunerTests.cs") }, map, Array.Empty<string>());

        Assert.Equal(new[] { "C:/Ws/tests/Core.Tests/History/JournalTests.cs" }, picked);
    }

    [Fact]
    public void FallsBackToTheFolderAbove_ButNoFurther()
    {
        var map = Map(new("C:/Ws/tests/Core.Tests/SessionTests.cs", AnySymbol), new("C:/Ws/Root.cs", AnySymbol));

        Assert.Equal(new[] { "C:/Ws/tests/Core.Tests/SessionTests.cs" },
            NewFileExampleSelector.Select(new[] { Create("tests/Core.Tests/History/PrunerTests.cs") }, map, Array.Empty<string>()));
        Assert.Empty(NewFileExampleSelector.Select(new[] { Create("tests/Core.Tests/History/Deep/PrunerTests.cs") }, map, Array.Empty<string>()));
    }

    [Fact]
    public void NothingIsAdded_WhenAFileLikeItIsAlreadyInContext_OrOnlyGeneratedFilesExist()
    {
        var map = Map(
            new("C:/Ws/tests/Core.Tests/History/JournalTests.cs", AnySymbol),
            new("C:/Ws/src/ipc/types.generated.ts", AnySymbol, IsGenerated: true));

        Assert.Empty(NewFileExampleSelector.Select(new[] { Create("tests/Core.Tests/History/PrunerTests.cs") }, map,
            new[] { @"C:\Ws\tests\Core.Tests\History\JournalTests.cs" }));
        Assert.Empty(NewFileExampleSelector.Select(new[] { Create("src/ipc/extra.ts") }, map, Array.Empty<string>()));
    }

}
