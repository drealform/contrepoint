using System.IO.Pipes;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Remote;

// Serves one editor plugin with the in-app Hands host, without the app (docs/editor-protocol.md):
//   --hands-pipe <name>      the Hands pipe to serve for the session (required)
//   --editor-pipe <name>     wait for a native plugin on this editor pipe, or
//   --wsl-folder <dir>       wait for a WSL plugin's discovery file in this folder
// Exits when the plugin disconnects (0) or none came within --timeout seconds (default 120; exit code 2).

string? Arg(string name)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

string handsPipe = Arg("--hands-pipe") ?? throw new ArgumentException("--hands-pipe is required.");
string? editorPipe = Arg("--editor-pipe");
string? wslFolder = Arg("--wsl-folder");
int timeoutSeconds = int.TryParse(Arg("--timeout"), out int t) ? t : 120;
if ((editorPipe == null) == (wslFolder == null)) throw new ArgumentException("Give exactly one of --editor-pipe and --wsl-folder.");

void Log(string message) => Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {message}");

var locator = new CoreLocator();
locator.Warm();
var app = new EditorAppInfo("0.0.0", Environment.ProcessId);
using var waiting = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));

EditorSession? session = null;
try
{
    if (editorPipe != null)
    {
        Log($"Waiting for a plugin on the editor pipe '{editorPipe}'...");
        var server = new NamedPipeServerStream(editorPipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await server.WaitForConnectionAsync(waiting.Token);
        session = await EditorSession.StartAsync(server, EditorPathMapper.Native, null, app, locator, Log, waiting.Token, handsPipe);
    }
    else
    {
        Log($"Waiting for a WSL plugin's discovery file in '{wslFolder}'...");
        var found = new TaskCompletionSource<WslEditorEndpoint>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var discovery = new WslEditorDiscovery(wslFolder!, e => found.TrySetResult(e), Log);
        discovery.Start();
        var endpoint = await found.Task.WaitAsync(waiting.Token);
        var stream = await endpoint.ConnectAsync(TimeSpan.FromSeconds(5), waiting.Token)
            ?? throw new IOException($"The plugin did not answer on 127.0.0.1:{endpoint.Port}.");
        session = await EditorSession.StartAsync(stream, EditorPathMapper.Wsl(endpoint.Distro), endpoint.Token, app, locator, Log, waiting.Token, handsPipe);
    }
}
catch (OperationCanceledException)
{
    Log($"No plugin connected within {timeoutSeconds} s.");
    return 2;
}

var ended = new TaskCompletionSource();
session.Ended += _ => ended.TrySetResult();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    _ = session.CloseAsync();
};
Log($"Serving {session.Hello.Identity.HostName} {session.Hello.Identity.HostVersion} on Hands pipe '{handsPipe}' (workspace: {string.Join(", ", session.Hello.Workspace.Roots)}).");
await ended.Task;
return 0;
