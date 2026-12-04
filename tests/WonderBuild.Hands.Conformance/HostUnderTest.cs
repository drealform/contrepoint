using System.Text;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace WonderBuild.Hands.Conformance;

/// <summary>Runs only against a live host; skipped (not failed) when the conformance environment is not set.</summary>
public sealed class ConformanceFactAttribute : FactAttribute
{
    public ConformanceFactAttribute()
    {
        if (HostUnderTest.PipeName == null || HostUnderTest.WorkspaceRoot == null)
        {
            Skip = $"No host under test: set {HostUnderTest.PipeEnv} and {HostUnderTest.WorkspaceEnv} (scripts/run-hands-conformance.ps1).";
        }
    }
}

/// <summary>
/// The host under test: one connection for the whole run (the host treats its newest client as the Brain), opened on
/// a copy of the Fixture workspace that the tests may change.
/// </summary>
public sealed class HostUnderTest : IAsyncLifetime
{
    public const string PipeEnv = "WB_CONFORMANCE_PIPE";
    public const string WorkspaceEnv = "WB_CONFORMANCE_WORKSPACE";

    public static string? PipeName => Value(PipeEnv);
    public static string? WorkspaceRoot => Value(WorkspaceEnv) is { } root ? Path.GetFullPath(root) : null;

    private HandsConnection? _connection;

    public HandsConnection Hands => _connection ?? throw new InvalidOperationException("Not connected.");

    public string Root => WorkspaceRoot!;

    public string PathOf(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>A file's text with line endings normalized, for comparing with expected text.</summary>
    public string ReadNormalized(string relative) => Normalize(File.ReadAllText(PathOf(relative), Encoding.UTF8));

    public static string Normalize(string text) => text.Replace("\r\n", "\n");

    public async Task InitializeAsync()
    {
        if (PipeName == null || WorkspaceRoot == null) return;
        _connection = await HandsConnection.ConnectAsync(PipeName, TimeSpan.FromSeconds(30));
    }

    public async Task DisposeAsync()
    {
        if (_connection != null) await _connection.DisposeAsync();
    }

    private static string? Value(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v.Trim() : null;
}

[CollectionDefinition(Name)]
public sealed class HostCollection : ICollectionFixture<HostUnderTest>
{
    public const string Name = "Host under test";
}
