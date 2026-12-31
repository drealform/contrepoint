using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration.Secrets;
using WonderBuild.Core.Llm;

namespace WonderBuild.Core.Configuration;

public sealed class UserSettingsManager : IUserSettingsSource
{
    private static readonly Lazy<UserSettingsManager> _lazy = new(() => new UserSettingsManager(BrainLaunchOptions.Current.ProfileRoot));
    public static UserSettingsManager Instance => _lazy.Value;

    private readonly string _appFolder;
    private readonly string _configFilePath;
    private readonly ISecretStore _secrets;
    private readonly SemaphoreSlim _fileLock = new(1, 1);
    private readonly JsonSerializerOptions _jsonOptions = UserSettingsJsonContext.CreateOptions();

    private UserSettings? _cachedSettings;
    private string? _loadFailure;

    public event Action<UserSettings>? SettingsChanged;

    /// <summary>
    /// The one in-memory settings object. The first access loads it (creating the file on a first run) under the file
    /// lock, so threads reaching it together neither write the file at once nor end up holding different objects.
    /// </summary>
    public UserSettings Current
    {
        get
        {
            if (_cachedSettings is { } cached) return cached;

            _fileLock.Wait();
            try
            {
                return _cachedSettings ??= LoadOrCreateDefaults();
            }
            finally
            {
                _fileLock.Release();
            }
        }
    }
    public string AppFolder => _appFolder;

    /// <summary>The history file: the configured one, or history.db in <see cref="AppFolder"/>.</summary>
    public string HistoryDatabaseFile => !string.IsNullOrWhiteSpace(Current.HistoryDatabasePath)
        ? Current.HistoryDatabasePath
        : Path.Combine(AppFolder, "history.db");

    /// <param name="customRoot">The profile root; null for the user's default profile.</param>
    /// <param name="secretStore">Where API keys are kept; by default the platform's store (<see cref="SecretStores"/>).</param>
    public UserSettingsManager(string? customRoot = null, ISecretStore? secretStore = null)
    {
        var root = customRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        _appFolder = Path.Combine(root, "Contrepoint");
        _configFilePath = Path.Combine(_appFolder, "settings.json");

        Directory.CreateDirectory(_appFolder);
        _secrets = secretStore ?? SecretStores.ForCurrentPlatform(_appFolder, isDefaultProfile: customRoot == null);
    }

    // --- Configuration (JSON) ---

    public async Task<UserSettings> LoadAsync(CancellationToken ct = default)
    {
        await _fileLock.WaitAsync(ct);
        try
        {
            if (!File.Exists(_configFilePath))
            {
                var defaults = new UserSettings();
                var defaultJson = JsonSerializer.Serialize(defaults, _jsonOptions);
                await WriteSettingsFileAsync(defaultJson, ct);
                _cachedSettings = defaults;
                return defaults;
            }

            var json = await File.ReadAllTextAsync(_configFilePath, ct);
            _cachedSettings = ParseOrQuarantine(json);
            return _cachedSettings;
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public Task SaveAsync(UserSettings settings, CancellationToken ct = default) => SaveAsync(settings, notify: true, ct);

    /// <summary>
    /// Saves the settings. <paramref name="notify"/> false skips <see cref="SettingsChanged"/>, for a value only its
    /// owner reads (e.g. the remembered prompt mode), so listeners do not reload for it.
    /// </summary>
    public async Task SaveAsync(UserSettings settings, bool notify, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await _fileLock.WaitAsync(ct);
        try
        {
            if (_loadFailure != null)
            {
                throw new InvalidOperationException($"Settings were not saved: {_loadFailure}");
            }

            _cachedSettings = settings;
            var json = JsonSerializer.Serialize(settings, _jsonOptions);
            await WriteOffCallerThreadAsync(json, ct);
        }
        finally
        {
            _fileLock.Release();
        }

        if (notify) RaiseSettingsChanged(settings);
    }

    /// <summary>
    /// Writes the file on a pool thread: creating, flushing to disk and replacing it block for 10–30 ms, which froze
    /// the UI when a save ran there. The JSON is made before, on the caller's thread, from the object the UI edits;
    /// the await returns to the caller's context, so <see cref="SettingsChanged"/> is still raised there.
    /// </summary>
    private Task WriteOffCallerThreadAsync(string json, CancellationToken ct) =>
        Task.Run(() => WriteSettingsFileAsync(json, ct), ct);

    /// <summary>
    /// INVARIANT: settings.json is replaced whole, never written in place. A write that is interrupted or cancelled
    /// leaves the previous file, not a truncated one (which the next start could not read, see ParseOrQuarantine).
    /// </summary>
    private async Task WriteSettingsFileAsync(string json, CancellationToken ct)
    {
        string pending = _configFilePath + ".tmp";
        await using (var stream = new FileStream(pending, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
        {
            await stream.WriteAsync(Utf8NoBom.GetBytes(json), ct);
            // On disk before the replace: a power loss after the move must not leave an empty settings.json.
            stream.Flush(flushToDisk: true);
        }

        for (int attempt = 1; !TryReplaceSettingsFile(pending, lastAttempt: attempt == ReplaceAttempts); attempt++)
        {
            await Task.Delay(ReplaceRetryDelay * attempt, CancellationToken.None);
        }
    }

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private const int ReplaceAttempts = 6;
    private static readonly TimeSpan ReplaceRetryDelay = TimeSpan.FromMilliseconds(25);

    /// <summary>Called when the replace was refused, before the next try: a test frees the file there instead of racing the retries.</summary>
    internal Action? ReplaceRefused { get; init; }

    /// <summary>
    /// Windows refuses the replace while another reader has settings.json open (a second manager, a scanner), which
    /// lasts moments: false asks the caller to try again, and the last attempt lets the error through.
    /// </summary>
    private bool TryReplaceSettingsFile(string pending, bool lastAttempt)
    {
        try
        {
            File.Move(pending, _configFilePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (!lastAttempt && ex is IOException or UnauthorizedAccessException)
        {
            ReplaceRefused?.Invoke();
            return false;
        }
    }

    public Task UpdateAsync(Action<UserSettings> mutate, CancellationToken ct = default) =>
        UpdateIfChangedAsync(settings => { mutate(settings); return true; }, notify: true, ct);

    /// <summary>
    /// Changes the settings and saves them as one step, under the file lock: no other update or save runs between
    /// the change and the write, so two updates of different fields both land and none is written half-changed.
    /// <paramref name="mutate"/> returns false when it changed nothing, and then nothing is written.
    /// INVARIANT: the change is made to <see cref="Current"/> itself, never to a copy read again from disk, so every
    /// holder of the settings object sees it and an update cannot drop a change another caller made in memory.
    /// </summary>
    /// <returns>Whether the settings were changed and written.</returns>
    public async Task<bool> UpdateIfChangedAsync(Func<UserSettings, bool> mutate, bool notify, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        UserSettings settings;
        await _fileLock.WaitAsync(ct);
        try
        {
            settings = _cachedSettings ??= LoadOrCreateDefaults();
            if (_loadFailure != null)
            {
                throw new InvalidOperationException($"Settings were not saved: {_loadFailure}");
            }

            if (!mutate(settings)) return false;
            var json = JsonSerializer.Serialize(settings, _jsonOptions);
            await WriteOffCallerThreadAsync(json, ct);
        }
        finally
        {
            _fileLock.Release();
        }

        if (notify) RaiseSettingsChanged(settings);
        return true;
    }

    private void RaiseSettingsChanged(UserSettings settings) => SettingsChanged?.Invoke(settings);

    // --- Secrets (ISecretStore: DPAPI files, macOS Keychain, Linux Secret Service) ---

    /// <summary>
    /// Stores an API key or other secret for the current user; an empty value deletes it. Throws
    /// <see cref="SecretStoreException"/> when the platform has no keyring to keep it in.
    /// INVARIANT: never falls back to a readable file.
    /// </summary>
    public void SetSecret(string keyName, string secretValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyName);

        if (string.IsNullOrWhiteSpace(secretValue)) _secrets.Delete(keyName);
        else _secrets.Set(keyName, secretValue);
    }

    /// <summary>The stored secret, or else its environment variable; null when there is neither.</summary>
    public string? GetSecret(string keyName)
    {
        string? stored = GetStoredSecret(keyName);
        if (stored != null) return stored;

        string? variable = FindSecretEnvironmentVariable(keyName);
        return variable == null ? null : Environment.GetEnvironmentVariable(variable);
    }

    /// <summary>
    /// A profile's API key: the stored one first, then its environment variable; empty when there is neither. Throws
    /// <see cref="SecretStoreException"/> when a stored key cannot be read, instead of falling back to the environment.
    /// </summary>
    public string GetProfileApiKey(string profileName)
    {
        string? stored = GetStoredProfileApiKey(profileName);
        if (stored != null) return stored;

        string? variable = FindProfileKeyEnvironmentVariable(profileName, Current.AgentProfiles.Select(p => p.ProfileName));
        return variable == null ? string.Empty : Environment.GetEnvironmentVariable(variable) ?? string.Empty;
    }

    private static StringComparer SecretAccountComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public void SetProfileApiKey(string profileName, string value) => NamingItsVariable(profileName, () =>
    {
        string account = ProfileApiKeyNames.Keyring(profileName);
        if (!string.IsNullOrWhiteSpace(value)) SetSecret(account, value);

        foreach (string alias in ProfileApiKeyNames.For(profileName).Distinct(SecretAccountComparer))
        {
            _secrets.Delete(alias);
        }

        if (string.IsNullOrWhiteSpace(value)) _secrets.Delete(account);
        return true;
    });

    /// <summary>
    /// A store's error names the entry it was given, which for a profile is a hash nothing reads from the environment:
    /// the user is told the profile's own variable instead (<see cref="FindProfileKeyEnvironmentVariable"/> reads it).
    /// </summary>
    private static T NamingItsVariable<T>(string profileName, Func<T> useStore) =>
        NamingTheVariable(ProfileApiKeyNames.Keyring(profileName), ProfileApiKeyNames.Stored(profileName), useStore);

    private static T NamingTheVariable<T>(string account, string variable, Func<T> useStore)
    {
        try
        {
            return useStore();
        }
        catch (SecretStoreException ex) when (ex.Message.Contains(account, StringComparison.Ordinal))
        {
            throw new SecretStoreException(ex.Message.Replace(account, variable), ex);
        }
    }

    // The narrator's speech API key: kept like a profile's key, under an account no profile name can produce (theirs end
    // in _API_KEY or start with CONTREPOINT_PROFILE_).
    private const string SpeechApiKeyAccount = "CONTREPOINT_NARRATOR_V1";

    /// <summary>The environment variable read when no speech API key is stored.</summary>
    public const string SpeechApiKeyVariable = "CONTREPOINT_SPEECH_API_KEY";

    /// <summary>Stores the narrator's speech API key for the current user; an empty value deletes it. Throws as <see cref="SetSecret"/>.</summary>
    public void SetSpeechApiKey(string value) => NamingTheVariable(SpeechApiKeyAccount, SpeechApiKeyVariable, () =>
    {
        SetSecret(SpeechApiKeyAccount, value);
        return true;
    });

    /// <summary>The stored speech API key, or null when none is stored. Never reads the environment.</summary>
    public string? GetStoredSpeechApiKey() =>
        NamingTheVariable(SpeechApiKeyAccount, SpeechApiKeyVariable, () => GetStoredSecret(SpeechApiKeyAccount));

    /// <summary>
    /// The stored speech API key, else its environment variable; empty when there is neither. Throws
    /// <see cref="SecretStoreException"/> when a stored key cannot be read.
    /// </summary>
    public string GetSpeechApiKey() =>
        GetStoredSpeechApiKey() ?? Environment.GetEnvironmentVariable(SpeechApiKeyVariable) ?? string.Empty;

    public void DiscardResolvedProfileKeyAliases(IEnumerable<string> previousProfiles, IEnumerable<string> nextProfiles)
    {
        var stillShared = SharedProfileKeyAliases(nextProfiles);
        foreach (string alias in SharedProfileKeyAliases(previousProfiles))
        {
            if (!stillShared.Contains(alias)) _secrets.Delete(alias);
        }
    }

    private static HashSet<string> SharedProfileKeyAliases(IEnumerable<string> profileNames) =>
        profileNames.Distinct(StringComparer.Ordinal)
            .SelectMany(name => ProfileApiKeyNames.For(name).Distinct(SecretAccountComparer))
            .GroupBy(alias => alias, SecretAccountComparer)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key).ToHashSet(SecretAccountComparer);

    /// <summary>
    /// The profile's stored API key, or null when none is stored. Never reads the environment. A key that older saves
    /// kept only under the legacy name is moved to the one stored name on the way.
    /// </summary>
    public string? GetStoredProfileApiKey(string profileName, IEnumerable<string>? profileNames = null)
    {
        profileNames ??= Current.AgentProfiles.Select(p => p.ProfileName);
        string[] names = profileNames.ToArray();
        if (names.Count(name => string.Equals(name, profileName, StringComparison.OrdinalIgnoreCase)) > 1)
            throw new SecretStoreException($"Multiple profiles are named '{profileName}'. Give each profile a distinct name in Settings.");

        string name = ProfileApiKeyNames.Keyring(profileName);
        return NamingItsVariable(profileName, () => _secrets.Get(name) ?? ReadHistoricalProfileKey(profileName, name, names));
    }

    private string? ReadHistoricalProfileKey(string profileName, string account, string[] profileNames)
    {
        var otherAccounts = OtherProfileKeyAliases(profileName, profileNames, SecretAccountComparer);
        bool ambiguous = false;
        var aliases = ProfileApiKeyNames.For(profileName).Distinct(SecretAccountComparer).ToArray();
        foreach (string alias in aliases)
        {
            string? old = _secrets.Get(alias);
            if (old == null) continue;
            if (otherAccounts.Contains(alias))
            {
                ambiguous = true;
                continue;
            }

            MigrateProfileKey(account, old, alias, aliases, otherAccounts);
            return old;
        }

        if (ambiguous) throw AmbiguousProfileKey(profileName);
        return null;
    }

    private void MigrateProfileKey(string account, string value, string source, string[] aliases, HashSet<string> otherAccounts)
    {
        try
        {
            _secrets.Set(account, value);
            foreach (string alias in aliases)
            {
                if (!otherAccounts.Contains(alias)) _secrets.Delete(alias);
            }
        }
        catch (SecretStoreException ex)
        {
            Serilog.Log.Warning(ex, "[Secrets] The key under {Legacy} could not be fully migrated.", source);
        }
    }

    public static string? FindProfileKeyEnvironmentVariable(string profileName, IEnumerable<string> profileNames)
    {
        var otherVariables = OtherProfileKeyAliases(profileName, profileNames, StringComparer.OrdinalIgnoreCase);
        bool ambiguous = false;
        foreach (string alias in ProfileApiKeyNames.For(profileName))
        {
            string? variable = FindSecretEnvironmentVariable(alias);
            if (variable == null) continue;
            if (!otherVariables.Contains(variable)) return variable;
            ambiguous = true;
        }
        if (ambiguous) throw AmbiguousProfileKey(profileName);
        return null;
    }

    private static HashSet<string> OtherProfileKeyAliases(string profileName, IEnumerable<string> profileNames, StringComparer comparer) =>
        profileNames.Where(name => !string.Equals(name, profileName, StringComparison.Ordinal))
            .SelectMany(ProfileApiKeyNames.For).ToHashSet(comparer);

    private static SecretStoreException AmbiguousProfileKey(string profileName) =>
        new($"An older key or environment variable for '{profileName}' is shared by multiple profiles. Enter the key for this profile again in Settings.");

    /// <summary>
    /// The environment variable that holds this secret (e.g. OPENAI_API_KEY), or null when none is set. Its value is
    /// used when nothing is stored; it is never copied into the store.
    /// </summary>
    public static string? FindSecretEnvironmentVariable(string keyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyName);

        string upper = keyName.ToUpperInvariant();
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(upper))) return upper;
        return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(keyName)) ? keyName : null;
    }

    /// <summary>The secret saved with <see cref="SetSecret"/>, or null when none is stored. Never reads the environment.</summary>
    public string? GetStoredSecret(string keyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyName);
        return _secrets.Get(keyName);
    }

    private UserSettings LoadOrCreateDefaults()
    {
        if (!File.Exists(_configFilePath))
        {
            var defaults = new UserSettings();
            var json = JsonSerializer.Serialize(defaults, _jsonOptions);
            string pending = _configFilePath + ".tmp";
            File.WriteAllText(pending, json);
            for (int attempt = 1; !TryReplaceSettingsFile(pending, lastAttempt: attempt == ReplaceAttempts); attempt++)
            {
                Thread.Sleep(ReplaceRetryDelay * attempt);
            }

            return defaults;
        }

        return ParseOrQuarantine(File.ReadAllText(_configFilePath));
    }

    /// <summary>
    /// Falling back to defaults here would let the next save overwrite the user's profiles, so a settings file that
    /// cannot be parsed is copied aside, further saves are refused, and the load fails with the file named.
    /// </summary>
    private UserSettings ParseOrQuarantine(string json)
    {
        try
        {
            var settings = JsonSerializer.Deserialize<UserSettings>(json, _jsonOptions)
                ?? throw new JsonException("The file contains null.");
            if (settings.MigrateLegacyProfileSettings())
            {
                Serilog.Log.Information("[Settings] Moved the global parallel-batches and latency settings onto each profile.");
            }
            if (settings.RepairProfileConcurrency())
            {
                Serilog.Log.Information("[Settings] Profiles saved with 0 concurrent requests are back to {Default}.", ModelProviderConfig.DefaultMaxConcurrentRequests);
            }
            _loadFailure = null;
            WonderBuild.Core.Llm.OpenAiRouting.ForceChatCompletions = settings.UseOpenAiChatCompletions;
            return settings;
        }
        catch (JsonException ex)
        {
            string backup = Path.Combine(_appFolder, $"settings.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.Copy(_configFilePath, backup, overwrite: true);
            _loadFailure = $"'{_configFilePath}' could not be read ({ex.Message}). A copy was saved as '{backup}'; fix or delete the file and restart.";
            throw new InvalidDataException(_loadFailure, ex);
        }
    }
}
