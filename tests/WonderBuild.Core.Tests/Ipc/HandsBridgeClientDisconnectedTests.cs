using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Tests.Ipc;

public sealed class HandsBridgeClientDisconnectedTests
{
    [Fact]
    public async Task DisconnectedOperations_DoNotThrowAndReturnSafeFallbacks()
    {
        string? lastStatus = null;
        await using var controller = new HandsBridgeClient("NonExistentPipe_" + Guid.NewGuid().ToString("N"));
        controller.ConnectionStatusChanged += (msg, _) => lastStatus = msg;

        Assert.False(controller.IsConnected);

        // Active editor context when disconnected returns null
        var context = await controller.GetActiveEditorContextAsync(CancellationToken.None);
        Assert.Null(context);

        // Replace selection when disconnected returns false and updates UI status
        var replaced = await controller.ReplaceSelectionAsync("text", CancellationToken.None);
        Assert.False(replaced);
        Assert.NotNull(lastStatus);

        // NavigateAndSelect when disconnected returns false and updates UI status
        var navigated = await controller.NavigateAndSelectAsync("test.cs", "anchor", ct: CancellationToken.None);
        Assert.False(navigated);
    }
}
