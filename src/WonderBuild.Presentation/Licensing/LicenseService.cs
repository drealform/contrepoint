using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.Licensing;

/// <summary>Where the licence stands.</summary>
public enum LicenseStatus
{
    /// <summary>Within the 14-day trial, no key: everything works, the key benefits are not included.</summary>
    Trial,

    /// <summary>The trial is over and there is no key: everything still works; a reminder can be dismissed for a day.</summary>
    TrialEnded,

    /// <summary>A key was validated: the key benefits are unlocked and the reminder never shows.</summary>
    Licensed
}

/// <summary>What registering a key did.</summary>
public enum LicenseActivation
{
    Registered,
    NotAKey,
    Rejected,
    Unreachable
}

/// <summary>
/// The one owner of the licence: a 14-day trial, then a reminder that can always be
/// dismissed; a key validated once against Polar and kept; any key, $0 included, unlocks the <see cref="KeyBenefits"/>.
/// INVARIANT: nothing in the work is ever locked, and a key, once validated, is never checked again (no network call
/// after registration, offline forever after); only the key benefits depend on <see cref="IsLicensed"/>.
/// </summary>
public sealed class LicenseService
{
    public static readonly TimeSpan TrialLength = TimeSpan.FromDays(14);
    public static readonly TimeSpan ReminderPause = TimeSpan.FromDays(1);

    // CONTREPOINT- and a GUID, the shape Polar issues with the "CONTREPOINT" prefix.
    private static readonly Regex KeyShape = new(
        @"^CONTREPOINT-[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly LicenseStore _store;
    private readonly ILicenseValidator _validator;
    private readonly UserSettingsManager _settings;
    private readonly Func<DateTime> _utcNow;
    private readonly object _lock = new();
    private LicenseRecord _record;
    private string? _key;

    public LicenseService(LicenseStore store, ILicenseValidator validator, UserSettingsManager settings, Func<DateTime>? utcNow = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);

        var loaded = _store.Load();
        _record = loaded ?? new LicenseRecord { TrialStartedUtc = _utcNow() };
        if (loaded == null) TrySave(_record);
        _key = _record.ValidatedUtc != null ? _store.ReadKey(_record) : null;
        // A record that says validated but whose key is gone (keychain wiped) is no longer licensed.
        if (_record.ValidatedUtc != null && _key == null) _record = _record with { ValidatedUtc = null, KeyTail = null };
    }

    /// <summary>The status or the reminder may have changed.</summary>
    public event Action? Changed;

    public bool IsLicensed
    {
        get { lock (_lock) return _record.ValidatedUtc != null; }
    }

    public LicenseStatus Status
    {
        get
        {
            lock (_lock)
            {
                if (_record.ValidatedUtc != null) return LicenseStatus.Licensed;
                return _utcNow() - _record.TrialStartedUtc < TrialLength ? LicenseStatus.Trial : LicenseStatus.TrialEnded;
            }
        }
    }

    /// <summary>Whole days left in the trial (0 once it is over).</summary>
    public int TrialDaysLeft
    {
        get
        {
            lock (_lock)
            {
                var left = _record.TrialStartedUtc + TrialLength - _utcNow();
                return left <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(left.TotalDays);
            }
        }
    }

    /// <summary>The registered key's last characters ("3B4C5D"), or null.</summary>
    public string? KeyTail
    {
        get { lock (_lock) return _record.KeyTail; }
    }

    /// <summary>The reminder shows after the trial, without a key, and not within a day of being dismissed.</summary>
    public bool ShouldShowReminder
    {
        get
        {
            lock (_lock)
            {
                if (Status != LicenseStatus.TrialEnded) return false;
                return _record.ReminderDismissedUtc is not { } dismissed || _utcNow() - dismissed >= ReminderPause;
            }
        }
    }

    /// <summary>Whether <paramref name="text"/> is shaped like a Contrepoint key (it is not checked with Polar).</summary>
    public static bool LooksLikeKey(string? text) => text != null && KeyShape.IsMatch(text.Trim());

    /// <summary>
    /// Checks <paramref name="key"/> with Polar once and, when granted, keeps it and unlocks the key benefits. An
    /// unreachable Polar changes nothing: the user tries again later.
    /// </summary>
    public async Task<LicenseActivation> RegisterAsync(string key, CancellationToken ct = default)
    {
        key = (key ?? string.Empty).Trim().ToUpperInvariant();
        if (!LooksLikeKey(key)) return LicenseActivation.NotAKey;

        var check = await _validator.ValidateAsync(key, ct);
        if (check == LicenseCheck.Unreachable) return LicenseActivation.Unreachable;
        if (check == LicenseCheck.Invalid) return LicenseActivation.Rejected;

        bool inKeychain = _store.TryWriteKey(key);
        lock (_lock)
        {
            _key = key;
            _record = _record with
            {
                ValidatedUtc = _utcNow(),
                KeyTail = key[^6..],
                KeyWithoutKeyring = inKeychain ? null : key
            };
            TrySave(_record);
        }

        Log.Information("[License] A licence key was registered.");
        Changed?.Invoke();
        return LicenseActivation.Registered;
    }

    /// <summary>Forgets the key on this install; the key benefits fall back to the free themes.</summary>
    public async Task RemoveKeyAsync()
    {
        _store.DeleteKey();
        lock (_lock)
        {
            _key = null;
            _record = _record with { ValidatedUtc = null, KeyTail = null, KeyWithoutKeyring = null };
            TrySave(_record);
        }

        await EnforceKeyBenefitsAsync();
        Changed?.Invoke();
    }

    /// <summary>Hides the reminder for a day.</summary>
    public void DismissReminder()
    {
        lock (_lock)
        {
            _record = _record with { ReminderDismissedUtc = _utcNow() };
            TrySave(_record);
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Without a key, a key benefit set in the settings (an earlier default, a hand-edited file, a removed key) goes
    /// back to the free theme, so the app never shows a key benefit it has not unlocked.
    /// </summary>
    public Task EnforceKeyBenefitsAsync()
    {
        if (IsLicensed) return Task.CompletedTask;
        return _settings.UpdateIfChangedAsync(settings =>
        {
            var graph = KeyBenefits.Allowed(settings.GraphTheme, licensed: false);
            var sound = KeyBenefits.Allowed(settings.SoundTheme, licensed: false);
            if (graph == settings.GraphTheme && sound == settings.SoundTheme) return false;
            settings.GraphTheme = graph;
            settings.SoundTheme = sound;
            return true;
        }, notify: true);
    }

    private void TrySave(LicenseRecord record)
    {
        try
        {
            _store.Save(record);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "[License] license.json could not be written.");
        }
    }
}
