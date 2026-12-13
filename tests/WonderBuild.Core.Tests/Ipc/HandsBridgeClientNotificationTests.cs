using System.Text.Json;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Tests.Ipc;

public sealed class HandsBridgeClientNotificationTests
{
    private static JsonElement ParseJson(string json) => JsonDocument.Parse(json).RootElement;

    [Theory]
    [InlineData("window/focusBrain", true)]
    [InlineData("FOCUS_BRAIN", true)]
    [InlineData("window/closeBrain", false)]
    [InlineData("CLOSE_BRAIN", false)]
    public async Task Dispatch_FocusOrCloseBrain_InvokesOnlyTheMatchingEvent(string method, bool isFocus)
    {
        await using var client = new HandsBridgeClient();
        int focusCount = 0, closeCount = 0;
        client.FocusRequested += () => focusCount++;
        client.CloseRequested += () => closeCount++;

        bool handled = client.DispatchNotificationForTesting(method, ParseJson("{}"));

        Assert.True(handled);
        Assert.Equal(isFocus ? 1 : 0, focusCount);
        Assert.Equal(isFocus ? 0 : 1, closeCount);
    }

    [Fact]
    public async Task Dispatch_DirtyFilesChanged_RaisesTheUnsavedFiles()
    {
        await using var client = new HandsBridgeClient();
        IReadOnlyList<string>? received = null;
        ((IEditorWorkspaceActions)client).DirtyFilesChanged += files => received = files;

        bool handled = client.DispatchNotificationForTesting("workspace/dirtyFilesChanged", ParseJson("{\"files\":[\"C:\\\\src\\\\A.cs\"]}"));

        Assert.True(handled);
        Assert.Equal(new[] { @"C:\src\A.cs" }, received);
    }

    [Theory]
    [InlineData("workspace/activeFileChanged", "{\"payload\":{\"filePath\":\"src/App.cs\",\"version\":7}}")]
    [InlineData("ACTIVE_FILE_CHANGED", "{\"filePath\":\"src/App.cs\",\"version\":7}")]
    public async Task Dispatch_ActiveFileChanged_InvokesActiveFileChangedEvent(string method, string json)
    {
        await using var client = new HandsBridgeClient();
        string? receivedPath = null;
        int? receivedVersion = null;

        client.ActiveFileChanged += (path, version) =>
        {
            receivedPath = path;
            receivedVersion = version;
        };

        bool handled = client.DispatchNotificationForTesting(method, ParseJson(json));

        Assert.True(handled);
        Assert.Equal("src/App.cs", receivedPath);
        Assert.Equal(7, receivedVersion);
    }

    [Fact]
    public async Task Dispatch_LanguageIndexChanged_KeepsTheStatus_AndRaisesItsEvent()
    {
        await using var client = new HandsBridgeClient();
        LanguageIndexStatusPayload? received = null;
        client.LanguageIndexChanged += status => received = status;

        // The params as Hands' pipeServer.notify sends them: the payload itself, no wrapper.
        bool handled = client.DispatchNotificationForTesting("workspace/languageIndexChanged",
            ParseJson("{\"language\":\"csharp\",\"projectCount\":24,\"unloadedProjects\":[\"tests/Core.Tests/Core.Tests.csproj\"]}"));

        Assert.True(handled);
        Assert.NotNull(received);
        Assert.Equal("csharp", received.Language);
        Assert.Equal(24, received.ProjectCount);
        Assert.Equal(new[] { "tests/Core.Tests/Core.Tests.csproj" }, received.UnloadedProjects);
        Assert.Same(received, client.LanguageIndex);
    }

    [Theory]
    [InlineData("editor/mutationStatusChanged", "{\"payload\":{\"mutationId\":\"mut-1\",\"state\":\"Active\",\"filePath\":\"src/App.cs\"}}")]
    [InlineData("MUTATION_STATUS_CHANGED", "{\"mutationId\":\"mut-1\",\"state\":\"Active\",\"filePath\":\"src/App.cs\"}")]
    public async Task Dispatch_MutationStatusChanged_InvokesMutationStatusChangedEvent(string method, string json)
    {
        await using var client = new HandsBridgeClient();
        MutationStatusEventPayload? received = null;
        client.MutationStatusChanged += payload => received = payload;

        bool handled = client.DispatchNotificationForTesting(method, ParseJson(json));

        Assert.True(handled);
        Assert.NotNull(received);
        Assert.Equal("mut-1", received.MutationId);
        Assert.Equal(MutationState.Active, received.State);
        Assert.Equal("src/App.cs", received.FilePath);
    }

    [Theory]
    [InlineData("editor/mutationDisarmed", "{\"payload\":{\"mutationId\":\"mut-99\",\"reason\":\"UserRequested\"}}")]
    [InlineData("MUTATION_DISARMED", "{\"mutationId\":\"mut-99\",\"reason\":\"UserRequested\"}")]
    public async Task Dispatch_MutationDisarmed_InvokesMutationDisarmedEvent(string method, string json)
    {
        await using var client = new HandsBridgeClient();
        MutationDisarmedEventPayload? received = null;
        client.MutationDisarmed += payload => received = payload;

        bool handled = client.DispatchNotificationForTesting(method, ParseJson(json));

        Assert.True(handled);
        Assert.NotNull(received);
        Assert.Equal("mut-99", received.MutationId);
        Assert.Equal("UserRequested", received.Reason);
    }

    // Docking is gone, but an older Hands still sends DOCK_TO_HOST when the Brain connects: it must be ignored.
    [Theory]
    [InlineData("window/dockToHost", "{\"payload\":{\"hostPid\":5432}}")]
    [InlineData("DOCK_TO_HOST", "{\"hostPid\":5432}")]
    public async Task Dispatch_DockToHost_FromAnOlderHands_IsIgnored(string method, string json)
    {
        await using var client = new HandsBridgeClient();
        bool anyEvent = false;
        client.FocusRequested += () => anyEvent = true;
        client.CloseRequested += () => anyEvent = true;

        bool handled = client.DispatchNotificationForTesting(method, ParseJson(json));

        Assert.False(handled);
        Assert.False(anyEvent);
    }

    [Fact]
    public async Task Dispatch_UnrecognizedMethod_ReturnsFalseAndNoEventFires()
    {
        await using var client = new HandsBridgeClient();
        bool anyEvent = false;
        client.FocusRequested += () => anyEvent = true;

        bool handled = client.DispatchNotificationForTesting("unrecognized/testMethod", ParseJson("{}"));

        Assert.False(handled);
        Assert.False(anyEvent);
    }
}
