using System;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using Xunit;

namespace WonderBuild.Core.Tests.Ipc;

/// <summary>
/// The sample workspace runs against <see cref="SimulatedHandsServer"/>. Its answers must have the shapes Hands sends:
/// a fallback "{ success = true }" read as a payload left its lists null and failed the discovery stage
/// ("Value cannot be null. (Parameter 'source')").
/// </summary>
public sealed class SimulatedHandsServerTests
{
    [Fact]
    public async Task Reference_excerpts_and_diagnostics_come_back_empty_not_null()
    {
        string pipe = $"WonderBuildTest-{Guid.NewGuid():N}";
        await using var server = new SimulatedHandsServer(pipe);
        await server.StartAsync();
        await using var client = new HandsBridgeClient(pipe);
        await client.StartAsync(timeoutMs: 5000);

        var excerpts = await client.GetReferenceExcerptsAsync(new ReferenceExcerptsRequest(new[] { "OrderProcessingService.ExecuteOrderBatchAsync" }, 6, 8));
        var diagnostics = await client.GetDiagnosticsAsync(new DiagnosticsRequest(new[] { "OrderProcessingService.cs" }));

        Assert.Empty(excerpts.Excerpts);
        Assert.Empty(excerpts.UnresolvedSymbols);
        Assert.Empty(diagnostics.Errors);
    }

    [Fact]
    public async Task Describes_itself_as_an_editor_without_a_diff_view()
    {
        string pipe = $"WonderBuildTest-{Guid.NewGuid():N}";
        await using var server = new SimulatedHandsServer(pipe);
        await server.StartAsync();
        await using var client = new HandsBridgeClient(pipe);
        await client.StartAsync(timeoutMs: 5000);

        Assert.Equal("simulator", client.HostInfo.HostKind);
        Assert.Equal(HandsProtocol.Version, client.HostInfo.ProtocolVersion);
        Assert.False(client.HostCapabilities.DiffView);
    }
}
