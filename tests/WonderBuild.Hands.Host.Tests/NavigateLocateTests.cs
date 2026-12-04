using WonderBuild.Hands.Host;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Symbols;
using Xunit;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>"Locate" navigation: a dotted symbol path resolved through the document's symbols.</summary>
public sealed class NavigateLocateTests
{
    private static DocumentSymbol Sym(string name, int kind, int line, params DocumentSymbol[] children) =>
        new(name, string.Empty, kind, TextRange.At(new TextPosition(line, 0)), TextRange.At(new TextPosition(line, 4)), children);

    private static readonly DocumentSymbol[] Tree =
    {
        Sym("Game", SymbolKinds.Namespace, 0,
            Sym("RunChannels", SymbolKinds.Class, 1,
                Sym("BroadcastMapGenerated(Map m)", SymbolKinds.Method, 2),
                Sym("Reset()", SymbolKinds.Method, 5)),
            Sym("Other", SymbolKinds.Class, 9, Sym("Reset()", SymbolKinds.Method, 10)))
    };

    [Fact]
    public void Dotted_path_walks_through_namespaces_and_ignores_parameters()
    {
        Assert.Equal(2, HandsCommands.FindSymbolByPath(Tree, "RunChannels.BroadcastMapGenerated")!.SelectionRange.Start.Line);
        Assert.Equal(2, HandsCommands.FindSymbolByPath(Tree, "RunChannels.BroadcastMapGenerated(Map)")!.SelectionRange.Start.Line);
        Assert.Equal(1, HandsCommands.FindSymbolByPath(Tree, "RunChannels")!.SelectionRange.Start.Line);
    }

    private static readonly DocumentSymbol[] GenericTree =
    {
        Sym("WonderBuild.Core", SymbolKinds.Namespace, 0,
            Sym("Repository<T>", SymbolKinds.Class, 1,
                Sym("Find(System.String id)", SymbolKinds.Method, 2),
                Sym("Find(int id)", SymbolKinds.Method, 3)),
            Sym("Runner", SymbolKinds.Class, 6, Sym("Find()", SymbolKinds.Method, 7)))
    };

    [Fact]
    public void Generic_types_dotted_namespaces_and_dotted_parameters_resolve()
    {
        Assert.Equal(2, HandsCommands.FindSymbolByPath(GenericTree, "Repository<T>.Find(System.String)")!.SelectionRange.Start.Line);
        Assert.Equal(2, HandsCommands.FindSymbolByPath(GenericTree, "Repository.Find")!.SelectionRange.Start.Line);
        Assert.Equal(7, HandsCommands.FindSymbolByPath(GenericTree, "WonderBuild.Core.Runner.Find")!.SelectionRange.Start.Line);
        Assert.Equal(1, HandsCommands.FindSymbolByPath(GenericTree, "WonderBuild.Core.Repository")!.SelectionRange.Start.Line);
        Assert.Equal("Repo.Find", string.Join(".", SymbolPathText.Segments("Repo<Ns.Item>.Find(System.Int32 x)")));
    }

    [Fact]
    public void Falls_back_to_a_unique_last_segment_and_gives_up_when_ambiguous_or_missing()
    {
        Assert.Equal(2, HandsCommands.FindSymbolByPath(Tree, "Renamed.BroadcastMapGenerated")!.SelectionRange.Start.Line);
        Assert.Null(HandsCommands.FindSymbolByPath(Tree, "Gone.Reset"));   // two Reset() methods
        Assert.Null(HandsCommands.FindSymbolByPath(Tree, "RunChannels.Missing"));
        Assert.Null(HandsCommands.FindSymbolByPath(null, "RunChannels"));
    }
}
