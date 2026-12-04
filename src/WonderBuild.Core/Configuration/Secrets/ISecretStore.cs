namespace WonderBuild.Core.Configuration.Secrets;

/// <summary>
/// Where API keys are kept for the current user: DPAPI-encrypted files on Windows, the login Keychain on macOS, the
/// Secret Service (GNOME Keyring, KWallet) on Linux. Never a readable file.
/// </summary>
public interface ISecretStore
{
    /// <summary>
    /// The secret, or null when none is stored or there is no keyring at all (so nothing can have been stored).
    /// Throws <see cref="SecretStoreException"/> when a keyring exists but cannot be read (locked, refused, or a key
    /// that cannot be decrypted), so a stored key is never silently replaced by an environment variable.
    /// </summary>
    string? Get(string name);

    /// <summary>Stores the secret. Throws <see cref="SecretStoreException"/> when no keyring is available.</summary>
    void Set(string name, string value);

    /// <summary>Deletes the secret; deleting one that is not stored does nothing.</summary>
    void Delete(string name);
}

/// <summary>A secret cannot be kept: no keyring, a locked one, or a key it refuses. The message says what to do instead.</summary>
public sealed class SecretStoreException : Exception
{
    public SecretStoreException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
