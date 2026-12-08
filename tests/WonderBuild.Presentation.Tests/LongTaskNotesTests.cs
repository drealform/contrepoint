using Microsoft.Extensions.DependencyInjection;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>A task's notes show at most 15 lines ("…") on the Task Root card and in Inspect's Context; Copy all has the rest.</summary>
public sealed class LongTaskNotesTests
{
    private static string Lines(int count) => string.Join("\n", Enumerable.Range(1, count).Select(i => $"line {i}"));

    [Fact]
    public void ATextOfManyLines_ShowsItsFirst15_AndEndsInAnEllipsis()
    {
        var (shown, clamped) = TextClamp.Clamp(Lines(200));

        Assert.True(clamped);
        Assert.Equal(15, shown.Split('\n').Length);
        Assert.StartsWith("line 1\n", shown);
        Assert.EndsWith("line 15 …", shown);
    }

    [Fact]
    public void AShortText_IsShownAsItIs()
    {
        Assert.Equal((Lines(15), false), TextClamp.Clamp(Lines(15) + "\r\n"));
        Assert.Equal((string.Empty, false), TextClamp.Clamp(null));
    }

    [Fact]
    public void OneLongParagraph_IsCutAtAWord()
    {
        string paragraph = string.Join(" ", Enumerable.Repeat("word", 1000));

        var (shown, clamped) = TextClamp.Clamp(paragraph);

        Assert.True(clamped);
        Assert.True(shown.Length <= TextClamp.MaxChars + 2);
        Assert.EndsWith("word …", shown);
    }

    [Fact]
    public async Task TheTaskRootCard_ShowsLongNotesCut_AndCopiesThemWhole()
    {
        var sp = PresentationHost.Create();
        var coord = sp.GetRequiredService<StagingAreaCoordinatorViewModel>();
        var clipboard = (DummyClipboardService)sp.GetRequiredService<IClipboardService>();
        string notes = Lines(200);
        coord.AcceptPayload(new TaskOutlineSchema(architecturalNotes: notes, targetChanges: new[]
        {
            new TargetChangeItem("m1", "src/A.cs", "d", "Run1", MutationAction.ReplaceSymbol, "void Run1()")
        }));

        var root = coord.StagingGraph!.Vertices.OfType<ChangeSetRootVertex>().Single();
        Assert.True(root.OffersCopyArchitecturalNotes);
        Assert.EndsWith("line 15 …", root.ArchitecturalNotesShown);

        root.CopyArchitecturalNotesCommand!.Execute(null);
        await Task.Yield();

        Assert.Equal(notes, clipboard.LastCopiedText);
    }

    [Fact]
    public void ShortNotes_OfferNoCopy()
    {
        var sp = PresentationHost.Create();
        var coord = sp.GetRequiredService<StagingAreaCoordinatorViewModel>();
        coord.AcceptPayload(new TaskOutlineSchema(architecturalNotes: "Short notes", targetChanges: new[]
        {
            new TargetChangeItem("m1", "src/A.cs", "d", "Run1", MutationAction.ReplaceSymbol, "void Run1()")
        }));

        var root = coord.StagingGraph!.Vertices.OfType<ChangeSetRootVertex>().Single();
        Assert.False(root.OffersCopyArchitecturalNotes);
        Assert.Equal("Short notes", root.ArchitecturalNotesShown);
    }

    [Fact]
    public void InspectsContext_ShowsTheNotesCut()
    {
        var change = new MutationVertex { Id = "m1", FilePath = "src/A.cs", TargetSymbol = "Run", ReplacementCode = "void Run() { }" };
        var focus = new InspectionFocusViewModel(change, Lines(40), "Primary Execution Branch");

        Assert.True(focus.IsArchitectureDescriptionClamped);
        Assert.EndsWith("line 15 …", focus.ArchitectureDescriptionShown);
    }
}
