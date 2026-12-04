using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace WonderBuild.Hands.Host.Rpc;

/// <summary>
/// Which pipe an editor window serves (docs/hands-protocol.md, Transport): the configured name when one is set, else
/// the shared default, else <c>WonderBuildBridge-&lt;hostKind&gt;-&lt;pid&gt;</c> when another window already serves
/// the default.
/// </summary>
public static class PipeNames
{
    public const string Default = "WonderBuildBridge";

    public static string Fallback(string hostKind, int pid) => $"{Default}-{hostKind}-{pid}";

    /// <summary>
    /// The pipe to serve, with a claim that stops a second process of the same editor from taking it at the same time.
    /// Dispose the claim when the pipe closes. <paramref name="isServed"/> tells whether any process (a VS Code window,
    /// say) already serves a name.
    /// </summary>
    public static PipeClaim Choose(string? configuredName, string hostKind, int pid, Func<string, bool>? isServed = null)
    {
        isServed ??= IsServed;
        if (!string.IsNullOrWhiteSpace(configuredName)) return PipeClaim.Take(configuredName!.Trim(), PipeScope.Isolated);

        var claim = PipeClaim.TryTake(Default);
        if (claim != null && !isServed(Default)) return claim.WithScope(PipeScope.Default);
        claim?.Dispose();
        return PipeClaim.Take(Fallback(hostKind, pid), PipeScope.Fallback);
    }

    /// <summary>True when some process serves a pipe of this name (Windows: WaitNamedPipe finds it).</summary>
    public static bool IsServed(string name)
    {
        if (WaitNamedPipe($@"\\.\pipe\{name}", 1)) return true;
        return Marshal.GetLastWin32Error() != ErrorFileNotFound;
    }

    private const int ErrorFileNotFound = 2;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WaitNamedPipe(string name, int timeoutMs);
}

/// <summary>How a window got its pipe: the shared default, its own fallback, or a configured (test) name.</summary>
public enum PipeScope
{
    Default,
    Fallback,
    Isolated,
}

/// <summary>
/// A pipe name this process has claimed. The claim is a named mutex: it exists while a handle to it is open, so another
/// process that creates it learns the name is taken. Ownership is never needed.
/// </summary>
public sealed class PipeClaim : IDisposable
{
    private readonly Mutex? _mutex;

    private PipeClaim(string name, PipeScope scope, Mutex? mutex)
    {
        Name = name;
        Scope = scope;
        _mutex = mutex;
    }

    public string Name { get; }

    public PipeScope Scope { get; }

    internal static PipeClaim? TryTake(string name)
    {
        var mutex = new Mutex(initiallyOwned: false, MutexName(name), out bool createdNew);
        if (createdNew) return new PipeClaim(name, PipeScope.Default, mutex);
        mutex.Dispose();
        return null;
    }

    internal static PipeClaim Take(string name, PipeScope scope) =>
        (TryTake(name) ?? new PipeClaim(name, scope, null)).WithScope(scope);

    internal PipeClaim WithScope(PipeScope scope) => scope == Scope ? this : new PipeClaim(Name, scope, _mutex);

    public void Dispose()
    {
        _mutex?.Dispose();
    }

    private static string MutexName(string pipeName) => $@"Local\WonderBuildHandsPipe-{pipeName}";
}
