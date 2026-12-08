using System;
using System.IO;
using System.Text.Json;
using Serilog;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Configuration.Secrets;

namespace WonderBuild.Presentation.Licensing;

/// <summary>What is kept about the licence between runs (license.json in the profile folder).</summary>
public sealed record LicenseRecord
{
    /// <summary>When this install first ran with licensing: the 14-day trial counts from here.</summary>
    public DateTime TrialStartedUtc { get; init; }

    /// <summary>When the stored key was validated against Polar; null when no key is registered.</summary>
    public DateTime? ValidatedUtc { get; init; }

    /// <summary>The registered key's last characters, shown in Settings › Licence ("…3B4C5D").</summary>
    public string? KeyTail { get; init; }

    /// <summary>
    /// The key itself, only when the platform has no keyring to keep it in (a Linux desktop without a Secret Service).
    /// A licence key is not a credential: a leaked one unlocks only themes, which $0 unlocks too.
    /// </summary>
    public string? KeyWithoutKeyring { get; init; }

    /// <summary>When the trial reminder was last dismissed: it shows again a day later.</summary>
    public DateTime? ReminderDismissedUtc { get; init; }
}

/// <summary>
/// Keeps the <see cref="LicenseRecord"/> in its own file, not in the settings, so resetting or deleting the settings
/// neither restarts the trial nor drops a registered key. The key goes to the OS keychain like the API keys.
/// </summary>
public sealed class LicenseStore
{
    /// <summary>The name the key is filed under in the secret store (DPAPI vault, Keychain, Secret Service).</summary>
    public const string SecretName = "ContrepointLicenseKey";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _filePath;
    private readonly UserSettingsManager _settings;
    private readonly object _lock = new();

    public LicenseStore(UserSettingsManager settings, string? folder = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _filePath = Path.Combine(folder ?? settings.AppFolder, "license.json");
    }

    /// <summary>The kept record, or null when none was ever written (a first run).</summary>
    public LicenseRecord? Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_filePath)) return null;
                return JsonSerializer.Deserialize<LicenseRecord>(File.ReadAllText(_filePath), JsonOptions);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // A damaged file starts the record over rather than failing the app; the key, if any, is still in the keychain.
                Log.Warning(ex, "[License] license.json could not be read; starting the record over.");
                return null;
            }
        }
    }

    public void Save(LicenseRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            string temp = _filePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(record, JsonOptions));
            File.Move(temp, _filePath, overwrite: true);
        }
    }

    /// <summary>The registered key: the keychain's, else the one kept in the record when there was no keyring.</summary>
    public string? ReadKey(LicenseRecord? record)
    {
        try
        {
            string? stored = _settings.GetStoredSecret(SecretName);
            if (!string.IsNullOrWhiteSpace(stored)) return stored;
        }
        catch (SecretStoreException ex)
        {
            Log.Warning(ex, "[License] The keychain could not be read; using the key kept in license.json, if any.");
        }

        return string.IsNullOrWhiteSpace(record?.KeyWithoutKeyring) ? null : record.KeyWithoutKeyring;
    }

    /// <summary>
    /// Keeps the key in the keychain; true when it went there, false when the platform has no keyring (the caller keeps
    /// it in the record instead).
    /// </summary>
    public bool TryWriteKey(string key)
    {
        try
        {
            _settings.SetSecret(SecretName, key);
            return true;
        }
        catch (SecretStoreException ex)
        {
            Log.Warning(ex, "[License] No keyring for the licence key; it is kept in license.json.");
            return false;
        }
    }

    public void DeleteKey()
    {
        try
        {
            _settings.SetSecret(SecretName, string.Empty);
        }
        catch (SecretStoreException ex)
        {
            Log.Warning(ex, "[License] The licence key could not be removed from the keychain.");
        }
    }
}
