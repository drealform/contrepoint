namespace WonderBuild.Core.Configuration.Secrets;

/// <summary>
/// macOS: generic passwords in the user's login Keychain, through /usr/bin/security. Writes go through its interactive
/// mode (<c>security -i</c>), so the secret is read from stdin and never appears in a process's arguments.
/// </summary>
public sealed class MacKeychainSecretStore : ISecretStore
{
    private const string Tool = "/usr/bin/security";

    /// <summary>security's exit code for "The specified item could not be found in the keychain."</summary>
    private const int ItemNotFound = 44;

    private readonly ICommandRunner _runner;
    private readonly string _service;

    public MacKeychainSecretStore(string service, ICommandRunner? runner = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        _service = service;
        _runner = runner ?? new ProcessCommandRunner();
    }

    public string? Get(string name)
    {
        CommandResult result;
        try
        {
            result = _runner.Run(Tool, ["find-generic-password", "-s", _service, "-a", name, "-w"]);
        }
        catch (SecretStoreException ex) when (ex.InnerException is System.ComponentModel.Win32Exception)
        {
            // No security tool means no Keychain, so nothing can have been stored.
            return null;
        }
        catch (SecretStoreException ex)
        {
            throw new SecretStoreException($"The macOS Keychain cannot be read ({ex.Message}). Unlock the login keychain.", ex);
        }

        if (result.ExitCode == ItemNotFound) return null;
        if (result.ExitCode != 0)
        {
            throw new SecretStoreException(
                $"The macOS Keychain cannot be read (security exit code {result.ExitCode}: {result.StandardError.Trim()}). " +
                "Unlock the login keychain, or allow Contrepoint when the Keychain asks.");
        }
        return result.StandardOutput.TrimEnd('\r', '\n');
    }

    public void Set(string name, string value)
    {
        RequireQuotable(name, nameof(name));
        RequireQuotable(value, "API key");
        RequireQuotable(_service, "service");

        // -U updates an existing item instead of failing.
        string command = $"add-generic-password -U -s \"{_service}\" -a \"{name}\" -w \"{value}\"\n";
        var result = _runner.Run(Tool, ["-i"], command);

        // security -i can report a failed command and still exit 0, so the write is checked by reading it back.
        if (result.ExitCode != 0 || !string.Equals(ReadBack(name), value, StringComparison.Ordinal))
        {
            throw new SecretStoreException(
                $"The API key could not be saved in the macOS Keychain ({result.StandardError.Trim()}). " +
                $"Unlock the login keychain, or set the {name} environment variable instead.");
        }
    }

    private string? ReadBack(string name)
    {
        try
        {
            return Get(name);
        }
        catch (SecretStoreException)
        {
            return null;
        }
    }

    public void Delete(string name)
    {
        var result = _runner.Run(Tool, ["delete-generic-password", "-s", _service, "-a", name]);
        if (result.ExitCode != 0 && result.ExitCode != ItemNotFound)
        {
            throw new SecretStoreException(
                $"The API key could not be removed from the macOS Keychain: {result.StandardError.Trim()}");
        }
    }

    /// <summary>
    /// security -i splits its input on spaces and quotes; API keys never hold these, so anything that does is refused
    /// rather than escaped.
    /// </summary>
    private static void RequireQuotable(string text, string what)
    {
        foreach (char c in text)
        {
            if (c is '"' or '\\' or '\'' || char.IsWhiteSpace(c) || char.IsControl(c))
            {
                throw new SecretStoreException($"The {what} contains a space, quote, backslash or control character, which the macOS Keychain store does not accept.");
            }
        }
    }
}
