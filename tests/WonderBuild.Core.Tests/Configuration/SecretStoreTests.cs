using WonderBuild.Core.Configuration;
using WonderBuild.Core.Configuration.Secrets;

namespace WonderBuild.Core.Tests.Configuration;

/// <summary>
/// The macOS and Linux stores against a scripted keyring tool: the secret goes to stdin only, a missing item reads as
/// null, and a missing or failing keyring makes saving fail with what to do instead (no file fallback).
/// </summary>
public sealed class SecretStoreTests
{
    private const string Secret = "sk-test-0123456789";

    private sealed class ScriptedRunner : ICommandRunner
    {
        private readonly Queue<Func<CommandResult>> _results = new();
        public List<(string File, IReadOnlyList<string> Arguments, string? Input)> Calls { get; } = new();

        public ScriptedRunner Then(int exitCode, string output = "", string error = "")
        {
            _results.Enqueue(() => new CommandResult(exitCode, output, error));
            return this;
        }

        /// <summary>The tool is not installed: the runner wraps the Win32Exception, as ProcessCommandRunner does.</summary>
        public ScriptedRunner ThenUnavailable()
        {
            _results.Enqueue(() => throw new SecretStoreException(
                "secret-tool is not installed or cannot be run.", new System.ComponentModel.Win32Exception(2)));
            return this;
        }

        /// <summary>The tool did not finish (a keyring waiting to be unlocked).</summary>
        public ScriptedRunner ThenTimesOut()
        {
            _results.Enqueue(() => throw new SecretStoreException("secret-tool did not finish within 60 s (is the keyring locked?)."));
            return this;
        }

        public CommandResult Run(string fileName, IReadOnlyList<string> arguments, string? standardInput = null)
        {
            Calls.Add((fileName, arguments, standardInput));
            return _results.Dequeue()();
        }
    }

    private static void AssertSecretNeverInArguments(ScriptedRunner runner) =>
        Assert.All(runner.Calls, call => Assert.DoesNotContain(call.Arguments, a => a.Contains(Secret)));

    [Fact]
    public void Keychain_Set_SendsTheSecretOnStdinAndChecksItByReadingBack()
    {
        var runner = new ScriptedRunner().Then(0).Then(0, Secret + "\n");
        new MacKeychainSecretStore("Contrepoint", runner).Set("OPENAI_API_KEY", Secret);

        Assert.Equal(new[] { "-i" }, runner.Calls[0].Arguments);
        Assert.Equal($"add-generic-password -U -s \"Contrepoint\" -a \"OPENAI_API_KEY\" -w \"{Secret}\"\n", runner.Calls[0].Input);
        Assert.Equal(new[] { "find-generic-password", "-s", "Contrepoint", "-a", "OPENAI_API_KEY", "-w" }, runner.Calls[1].Arguments);
        AssertSecretNeverInArguments(runner);
    }

    [Fact]
    public void Keychain_Set_FailsWhenTheItemDoesNotReadBack()
    {
        var runner = new ScriptedRunner().Then(0, error: "security: SecKeychainItemCreateFromContent: User interaction is not allowed.").Then(44);

        var ex = Assert.Throws<SecretStoreException>(() => new MacKeychainSecretStore("Contrepoint", runner).Set("OPENAI_API_KEY", Secret));

        Assert.Contains("OPENAI_API_KEY environment variable", ex.Message);
    }

    [Theory]
    [InlineData("has space")]
    [InlineData("has\"quote")]
    [InlineData("back\\slash")]
    public void Keychain_Set_RefusesWhatSecurityWouldSplitAndRunsNothing(string value)
    {
        var runner = new ScriptedRunner();

        Assert.Throws<SecretStoreException>(() => new MacKeychainSecretStore("Contrepoint", runner).Set("OPENAI_API_KEY", value));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public void Keychain_Get_ReadsTheItemAndTreatsNotFoundAsNothingStored()
    {
        var store = new MacKeychainSecretStore("Contrepoint", new ScriptedRunner().Then(0, Secret + "\n").Then(44));

        Assert.Equal(Secret, store.Get("OPENAI_API_KEY"));
        Assert.Null(store.Get("OPENAI_API_KEY"));
    }

    [Fact]
    public void Keychain_Get_ThatFailsIsAnErrorNotNothingStored()
    {
        var store = new MacKeychainSecretStore("Contrepoint",
            new ScriptedRunner().Then(51, error: "User interaction is not allowed.").ThenTimesOut());

        Assert.Throws<SecretStoreException>(() => store.Get("OPENAI_API_KEY"));
        Assert.Throws<SecretStoreException>(() => store.Get("OPENAI_API_KEY"));
    }

    [Fact]
    public void Keychain_ProfileService_IsStableAndHasNoSpacesForAPathWithSpaces()
    {
        const string folder = "/Users/sam/My Profiles/Contrepoint";
        string service = SecretStores.MacProfileService(folder);

        Assert.Equal(service, SecretStores.MacProfileService(folder));
        Assert.NotEqual(service, SecretStores.MacProfileService(folder + "2"));
        Assert.Matches("^Contrepoint:[0-9a-f]{12}$", service);

        var runner = new ScriptedRunner().Then(0).Then(0, Secret + "\n").Then(0);
        new MacKeychainSecretStore(service, runner, legacyService: $"Contrepoint:{folder}").Set("OPENAI_API_KEY", Secret);
        Assert.Contains($"-s \"{service}\"", runner.Calls[0].Input);
    }

    [Fact]
    public void Keychain_Get_FallsBackToTheOldServiceName()
    {
        var runner = new ScriptedRunner().Then(44).Then(0, Secret + "\n");
        var store = new MacKeychainSecretStore("Contrepoint:abc", runner, legacyService: "Contrepoint:/tmp/old");

        Assert.Equal(Secret, store.Get("OPENAI_API_KEY"));
        Assert.Equal("Contrepoint:/tmp/old", runner.Calls[1].Arguments[2]);
    }

    [Fact]
    public void Keychain_Set_ChecksTheNewNameOnlyAndClearsTheOldEntry()
    {
        // Written, read back under the new name, then the old entry deleted.
        var runner = new ScriptedRunner().Then(0).Then(0, Secret + "\n").Then(0);
        new MacKeychainSecretStore("Contrepoint:abc", runner, legacyService: "Contrepoint:/tmp/old").Set("OPENAI_API_KEY", Secret);
        Assert.Equal("Contrepoint:abc", runner.Calls[1].Arguments[2]);
        Assert.Equal(new[] { "delete-generic-password", "-s", "Contrepoint:/tmp/old", "-a", "OPENAI_API_KEY" }, runner.Calls[2].Arguments);

        // The write did not land: the old entry holding the same key must not make it look saved.
        var failing = new ScriptedRunner().Then(0).Then(44);
        Assert.Throws<SecretStoreException>(() =>
            new MacKeychainSecretStore("Contrepoint:abc", failing, legacyService: "Contrepoint:/tmp/old").Set("OPENAI_API_KEY", Secret));
        Assert.Equal(2, failing.Calls.Count);
    }

    [Fact]
    public void Keychain_Delete_RemovesTheKeyUnderBothNames()
    {
        var runner = new ScriptedRunner().Then(0).Then(44);
        new MacKeychainSecretStore("Contrepoint:abc", runner, legacyService: "Contrepoint:/tmp/old").Delete("OPENAI_API_KEY");

        Assert.Equal("Contrepoint:abc", runner.Calls[0].Arguments[2]);
        Assert.Equal("Contrepoint:/tmp/old", runner.Calls[1].Arguments[2]);
    }

    [Fact]
    public void Keychain_Delete_OfAMissingItemDoesNothing()
    {
        var runner = new ScriptedRunner().Then(44);
        new MacKeychainSecretStore("Contrepoint", runner).Delete("OPENAI_API_KEY");

        Assert.Equal(new[] { "delete-generic-password", "-s", "Contrepoint", "-a", "OPENAI_API_KEY" }, runner.Calls[0].Arguments);
    }

    [Fact]
    public void SecretService_Set_SendsTheSecretOnStdin()
    {
        var runner = new ScriptedRunner().Then(0);
        new SecretServiceSecretStore("Contrepoint", runner).Set("OPENAI_API_KEY", Secret);

        var call = Assert.Single(runner.Calls);
        Assert.Equal("secret-tool", call.File);
        Assert.Equal(new[] { "store", "--label=Contrepoint OPENAI_API_KEY", "service", "Contrepoint", "account", "OPENAI_API_KEY" }, call.Arguments);
        Assert.Equal(Secret, call.Input);
        AssertSecretNeverInArguments(runner);
    }

    [Fact]
    public void SecretService_Set_WithoutAKeyringFailsAndSaysWhatToDoInstead()
    {
        var noTool = new SecretServiceSecretStore("Contrepoint", new ScriptedRunner().ThenUnavailable());
        var noService = new SecretServiceSecretStore("Contrepoint",
            new ScriptedRunner().Then(1, error: "secret-tool: Cannot autolaunch D-Bus without X11 $DISPLAY"));

        foreach (var store in new[] { noTool, noService })
        {
            var ex = Assert.Throws<SecretStoreException>(() => store.Set("OPENAI_API_KEY", Secret));
            Assert.Contains("GNOME Keyring or KWallet", ex.Message);
            Assert.Contains("OPENAI_API_KEY environment variable", ex.Message);
        }
    }

    [Fact]
    public void SecretService_Get_ReadsTheItemAndTreatsNotFoundOrNoKeyringAsNothingStored()
    {
        var store = new SecretServiceSecretStore("Contrepoint",
            new ScriptedRunner().Then(0, Secret).Then(1).Then(1, error: "Cannot autolaunch D-Bus without X11 $DISPLAY")
                .Then(1, error: "The name org.freedesktop.secrets was not provided by any .service files").ThenUnavailable());

        Assert.Equal(Secret, store.Get("OPENAI_API_KEY"));
        Assert.Null(store.Get("OPENAI_API_KEY"));
        Assert.Null(store.Get("OPENAI_API_KEY"));
        Assert.Null(store.Get("OPENAI_API_KEY"));
        Assert.Null(store.Get("OPENAI_API_KEY"));
    }

    [Fact]
    public void SecretService_Get_FromAKeyringThatFailsIsAnErrorNotNothingStored()
    {
        var store = new SecretServiceSecretStore("Contrepoint",
            new ScriptedRunner().Then(1, error: "Cannot get secret of a locked object").ThenTimesOut());

        Assert.Contains("locked object", Assert.Throws<SecretStoreException>(() => store.Get("OPENAI_API_KEY")).Message);
        Assert.Throws<SecretStoreException>(() => store.Get("OPENAI_API_KEY"));
    }

    [Fact]
    public void SecretService_Delete_OfAMissingItemDoesNothing()
    {
        var runner = new ScriptedRunner().Then(1);
        new SecretServiceSecretStore("Contrepoint", runner).Delete("OPENAI_API_KEY");

        Assert.Equal(new[] { "clear", "service", "Contrepoint", "account", "OPENAI_API_KEY" }, runner.Calls[0].Arguments);
    }

    private sealed class RecordingStore : ISecretStore
    {
        public List<string> Log { get; } = new();
        public string? Get(string name) { Log.Add($"get {name}"); return null; }
        public void Set(string name, string value) => Log.Add($"set {name}");
        public void Delete(string name) => Log.Add($"delete {name}");
    }

    [Fact]
    public void UserSettingsManager_KeepsSecretsOnlyInItsStore()
    {
        string root = Path.Combine(Path.GetTempPath(), "WonderBuildSecretTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new RecordingStore();
            var manager = new UserSettingsManager(root, store);

            manager.SetSecret("A_API_KEY", Secret);
            manager.SetSecret("A_API_KEY", "  ");
            Assert.Null(manager.GetStoredSecret("A_API_KEY"));

            Assert.Equal(new[] { "set A_API_KEY", "delete A_API_KEY", "get A_API_KEY" }, store.Log);
            Assert.False(Directory.Exists(Path.Combine(root, "Contrepoint", "vault")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
