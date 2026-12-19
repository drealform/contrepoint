using System.Text;
using System.Text.Json;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Tests.Ipc;

/// <summary>
/// The app reads a host answer as deep as the host writes it (<see cref="IpcJsonDepth"/>): each outline symbol level is
/// two JSON levels, and the default depth of 64 failed a symbol map with an outline deeper than about 31 levels.
/// </summary>
public sealed class IpcJsonDepthTests
{
    /// <summary>A symbol-map answer whose one outline nests <paramref name="levels"/> symbols, built without recursion.</summary>
    private static string SymbolMapAnswer(int levels)
    {
        var json = new StringBuilder("{\"jsonrpc\":\"2.0\",\"id\":\"1\",\"result\":{\"outlines\":[{\"filePath\":\"/a.ts\",\"symbols\":[");
        for (int level = 1; level <= levels; level++)
        {
            json.Append("{\"name\":\"S").Append(level).Append("\",\"kind\":\"class\",\"startLine\":0,\"endLine\":1,\"children\":[");
        }
        for (int level = 1; level <= levels; level++) json.Append("]}");
        return json.Append("]}]}}").ToString();
    }

    private static int Depth(IReadOnlyList<OutlineSymbol>? symbols)
    {
        int depth = 0;
        for (var level = symbols; level is { Count: > 0 }; level = level[0].Children) depth++;
        return depth;
    }

    [Theory]
    [InlineData(100)]
    [InlineData(IpcJsonDepth.MaxSymbolLevels)]
    public void A_symbol_map_as_deep_as_the_host_cuts_trees_is_read_whole(int levels)
    {
        string line = SymbolMapAnswer(levels);

        using (JsonDocument.Parse(line, NamedPipeBridgeClient.ReadDocument)) { }
        var answer = JsonSerializer.Deserialize<JsonRpcResponse<WorkspaceSymbolMapPayload>>(line, NamedPipeBridgeClient.ReadJson);

        Assert.Equal(levels, Depth(answer!.Result!.Outlines.Single().Symbols));
        // The default depth: what failed before.
        Assert.ThrowsAny<JsonException>(() => JsonDocument.Parse(line));
    }
}
