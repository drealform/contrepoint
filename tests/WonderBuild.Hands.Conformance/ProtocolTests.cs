using System.Text.Json;

namespace WonderBuild.Hands.Conformance;

/// <summary>Framing, errors and the handshake (docs/hands-protocol.md: Framing, Errors, Handshake).</summary>
[Collection(HostCollection.Name)]
public sealed class ProtocolTests(HostUnderTest host)
{
    private static readonly string[] CapabilityNames =
        ["decorations", "diffView", "reliableSaveSignal", "problemsPush", "diagnosticsForUnopenedFiles", "windowReload", "clipboardPaste"];

    [ConformanceFact]
    public async Task HostInfo_DescribesTheEditorTheWorkspaceAndEveryCapability()
    {
        var info = (await host.Hands.CallAsync("host/getInfo")).RequireResult("host/getInfo");

        Assert.False(string.IsNullOrWhiteSpace(info.GetProperty("hostKind").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(info.GetProperty("hostName").GetString()));
        Assert.True(info.GetProperty("protocolVersion").GetInt32() >= 1);
        // 0 is "unknown": an editor in WSL, whose Linux pid means nothing to Windows (docs/editor-protocol.md).
        Assert.True(info.GetProperty("pid").GetInt32() >= 0);
        Assert.Contains(info.GetProperty("workspaceRoots").EnumerateArray(), r => SamePath(r.GetString(), host.Root));

        var capabilities = info.GetProperty("capabilities");
        foreach (var name in CapabilityNames)
        {
            Assert.True(capabilities.TryGetProperty(name, out var value), $"capabilities.{name} is missing");
            Assert.True(value.ValueKind is JsonValueKind.True or JsonValueKind.False, $"capabilities.{name} is not a boolean");
        }
    }

    [ConformanceFact]
    public async Task UnknownMethod_AnswersMethodNotFound()
    {
        var response = await host.Hands.CallAsync("conformance/noSuchMethod");

        Assert.Equal(-32601, response.ErrorCode);
    }

    [ConformanceFact]
    public async Task MissingRequiredParameter_AnswersInvalidParams()
    {
        var response = await host.Hands.CallAsync("workspace/readFile", new { });

        Assert.Equal(-32602, response.ErrorCode);
    }

    [ConformanceFact]
    public async Task ALineThatIsNotJson_AnswersParseError_AndTheConnectionKeepsWorking()
    {
        await host.Hands.SendLineAsync("this is not json");

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!host.Hands.UnmatchedResponses.Any(r => r.ErrorCode == -32700) && DateTime.UtcNow < deadline) await Task.Delay(50);
        Assert.Contains(host.Hands.UnmatchedResponses, r => r.ErrorCode == -32700);

        var info = await host.Hands.CallAsync("workspace/getWorkspaceInfo");
        Assert.False(info.IsError);
    }

    [ConformanceFact]
    public async Task APathOutsideTheWorkspace_IsRefused()
    {
        string outside = Path.Combine(Path.GetDirectoryName(host.Root)!, "outside-the-conformance-workspace.txt");

        var response = await host.Hands.CallAsync("workspace/readFile", new { filePath = outside });

        Assert.True(response.IsError, "reading outside the workspace must fail");
    }

    internal static bool SamePath(string? a, string b) =>
        a != null && string.Equals(
            Path.GetFullPath(a).TrimEnd('\\', '/'),
            Path.GetFullPath(b).TrimEnd('\\', '/'),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
