using System.IO.Pipes;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Remote;

// Serves one editor plugin with the in-app Hands host, without the app (docs/editor-protocol.md):
//   --hands-pipe <name>      the Hands pipe to serve for the session (required)
//   --editor-pipe <name>     wait for a native plugin on this editor pipe, or
//   --wsl-folder <dir>       wait for a WSL plugin's discovery file in this folder
//   --profile-root <dir>     Windows, with --editor-pipe: write the pipe's token file in this profile and send the
//                            token in the hello, as the app does (EditorPipeToken); without it no Windows plugin answers
// Exits when the plugin disconnects (0) or none came within --timeout seconds (default 120; exit code 2). A plugin that
// closes the editor pipe before answering the hello (on Windows it may have connected before the token file was
// written, and read none) is waited for again, as the app's accept loop does (InAppEditorHosts).

string? Arg(string name)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

string handsPipe = Arg("--hands-pipe") ?? throw new ArgumentException("--hands-pipe is required.");
string? editorPipe = Arg("--editor-pipe");
string? wslFolder = Arg("--wsl-folder");
string? profileRoot = Arg("--profile-root");
int timeoutSeconds = int.TryParse(Arg("--timeout"), out int t) ? t : 120;
if ((editorPipe == null) == (wslFolder == null)) throw new ArgumentException("Give exactly one of --editor-pipe and --wsl-folder.");
// The token file goes there, its folder restricted to this user: a relative or blank path would land beside the working
// folder (the app refuses one too, BrainLaunchOptions).
if (profileRoot != null && (string.IsNullOrWhiteSpace(profileRoot) || !Path.IsPathFullyQualified(profileRoot)))
{
    throw new ArgumentException($"--profile-root must be a full path, got '{profileRoot}'.");
}

void Log(string message) => Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {message}");

var locator = new CoreLocator();
var app = new EditorAppInfo("0.0.0", Environment.ProcessId);
using var waiting = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));

EditorSession? session = null;
try
{
    if (editorPipe != null)
    {
        string? pipeToken = null;
        bool tokenWritten = false;
        while (session == null)
        {
            // Claimed again (its first instance) for each try: the pipe stays this host's.
            NamedPipeServerStream server;
            try
            {
                server = new NamedPipeServerStream(editorPipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | (OperatingSystem.IsWindows() ? PipeOptions.FirstPipeInstance : PipeOptions.None));
            }
            catch (Exception ex) when (tokenWritten && ex is IOException or UnauthorizedAccessException)
            {
                // The refused instance's name not let go yet (Windows answers a first-instance claim with access denied,
                // UnauthorizedAccessException): tried again until the timeout.
                await Task.Delay(100, waiting.Token);
                continue;
            }
            try
            {
                // Once the pipe is ours, as the app does (InAppEditorHosts), and once. Without a profile a Windows plugin
                // answers nothing.
                if (!tokenWritten)
                {
                    if (profileRoot != null && OperatingSystem.IsWindows())
                    {
                        string tokenFile = EditorPipeToken.FileFor(profileRoot, editorPipe);
                        try
                        {
                            pipeToken = EditorPipeToken.Write(tokenFile);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            // Not a plugin closing the pipe (the catch below): without its token no Windows plugin answers.
                            throw new InvalidOperationException($"Could not write the editor pipe's token to {tokenFile}: {ex.Message}", ex);
                        }
                        Log($"Wrote the editor pipe's token to {tokenFile}.");
                    }
                    else if (OperatingSystem.IsWindows())
                    {
                        Log("No --profile-root: no pipe token, so a Windows plugin will not answer.");
                    }
                    tokenWritten = true;
                    Log($"Waiting for a plugin on the editor pipe '{editorPipe}'...");
                }
                await server.WaitForConnectionAsync(waiting.Token);
                session = await EditorSession.StartAsync(server, EditorPathMapper.Native, null, app, locator, Log, waiting.Token, handsPipe, pipeToken);
            }
            catch (IOException ex)
            {
                // The plugin closed before answering the hello (it refused, or probed the pipe): it tries again.
                Log($"A plugin closed the editor pipe before its hello ({ex.Message}); waiting for it again.");
                await server.DisposeAsync();
            }
            catch
            {
                await server.DisposeAsync();
                throw;
            }
        }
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
