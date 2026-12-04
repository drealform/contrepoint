using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace WonderBuild.Core.Configuration.Secrets;

/// <summary>Windows: one DPAPI-encrypted file per secret (current user scope) in the profile's vault folder.</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiFileSecretStore : ISecretStore
{
    private readonly string _vaultFolder;

    public DpapiFileSecretStore(string vaultFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vaultFolder);
        _vaultFolder = vaultFolder;
        Directory.CreateDirectory(_vaultFolder);
    }

    public string? Get(string name)
    {
        string path = PathFor(name);
        if (!File.Exists(path)) return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser));
        }
        catch (CryptographicException ex)
        {
            throw new SecretStoreException(
                $"The stored {name} cannot be decrypted: it was saved by another Windows user or on another machine. " +
                "Enter the key again in Settings.", ex);
        }
    }

    public void Set(string name, string value) =>
        File.WriteAllBytes(PathFor(name), ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));

    public void Delete(string name)
    {
        string path = PathFor(name);
        if (File.Exists(path)) File.Delete(path);
    }

    private string PathFor(string name) => Path.Combine(_vaultFolder, $"{name.ToLowerInvariant()}.dat");
}
