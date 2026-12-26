using System.Net;
using System.Text;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Configuration.Secrets;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Licensing;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Presentation.Tests.Licensing;

/// <summary>
/// The licence: a 14-day trial, then a reminder that can be dismissed for a day; a key
/// validated once and kept, in its own file and the keychain; any key unlocks the key benefits, nothing else is locked.
/// </summary>
public sealed class LicenseServiceTests : IDisposable
{
    private const string Key = "CONTREPOINT-1A2B3C4D-5E6F-4A7B-8C9D-0E1F2A3B4C5D";
    private static readonly DateTime Start = new(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "wb-license-" + Guid.NewGuid().ToString("N"));
    private readonly ISecretStore _secrets = new TestSecretStore();
    private readonly FakeValidator _validator = new();
    private DateTime _now = Start;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private UserSettingsManager Settings(ISecretStore? secrets = null) => new(_root, secrets ?? _secrets);

    private LicenseService Service(UserSettingsManager? settings = null)
    {
        settings ??= Settings();
        return new LicenseService(new LicenseStore(settings), _validator, settings, () => _now);
    }

    [Fact]
    public void A_first_run_starts_the_14_day_trial_without_a_reminder()
    {
        var license = Service();

        Assert.Equal(LicenseStatus.Trial, license.Status);
        Assert.Equal(14, license.TrialDaysLeft);
        Assert.False(license.IsLicensed);
        Assert.False(license.ShouldShowReminder);
    }

    [Fact]
    public void After_the_trial_the_reminder_shows_and_a_dismiss_hides_it_for_a_day()
    {
        var license = Service();
        _now = Start.AddDays(14);

        Assert.Equal(LicenseStatus.TrialEnded, license.Status);
        Assert.Equal(0, license.TrialDaysLeft);
        Assert.True(license.ShouldShowReminder);

        license.DismissReminder();
        Assert.False(license.ShouldShowReminder);

        _now = _now.AddHours(23);
        Assert.False(Service().ShouldShowReminder); // kept across runs

        _now = _now.AddHours(1);
        Assert.True(Service().ShouldShowReminder);
    }

    [Fact]
    public async Task The_trial_is_counted_from_the_first_run_even_when_the_settings_are_reset()
    {
        var settings = Settings();
        Service(settings);
        await settings.UpdateAsync(s => s.UseSounds = false); // a settings file exists
        _now = Start.AddDays(10);
        var settingsFile = Path.Combine(_root, "Contrepoint", "settings.json");
        Assert.True(File.Exists(settingsFile));
        File.Delete(settingsFile);

        Assert.Equal(4, Service().TrialDaysLeft);
    }

    [Fact]
    public async Task A_granted_key_is_registered_once_and_never_checked_again()
    {
        var license = Service();

        Assert.Equal(LicenseActivation.Registered, await license.RegisterAsync("  " + Key.ToLowerInvariant() + " "));
        Assert.True(license.IsLicensed);
        Assert.Equal(LicenseStatus.Licensed, license.Status);
        Assert.Equal("3B4C5D", license.KeyTail);
        Assert.Equal(Key, _secrets.Get(LicenseStore.SecretName));

        _now = Start.AddYears(2);
        var later = Service();
        Assert.True(later.IsLicensed);
        Assert.False(later.ShouldShowReminder);
        Assert.Equal(1, _validator.Calls);
        Assert.DoesNotContain(Key, File.ReadAllText(Path.Combine(_root, "Contrepoint", "license.json"))); // the key is in the keychain only
    }

    [Theory]
    [InlineData(LicenseCheck.Invalid, LicenseActivation.Rejected)]
    [InlineData(LicenseCheck.Unreachable, LicenseActivation.Unreachable)]
    public async Task A_key_Polar_does_not_grant_changes_nothing(LicenseCheck check, LicenseActivation expected)
    {
        _validator.Result = check;
        var license = Service();

        Assert.Equal(expected, await license.RegisterAsync(Key));
        Assert.False(license.IsLicensed);
        Assert.Null(_secrets.Get(LicenseStore.SecretName));
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("CONTREPOINT-1234")]
    [InlineData("sk-abc123")]
    public async Task Text_that_is_not_a_key_is_never_sent_to_Polar(string text)
    {
        var license = Service();

        Assert.Equal(LicenseActivation.NotAKey, await license.RegisterAsync(text));
        Assert.Equal(0, _validator.Calls);
    }

    [Fact]
    public async Task Without_a_keyring_the_key_is_kept_in_the_licence_file()
    {
        var settings = Settings(new NoKeyring());
        var license = Service(settings);

        Assert.Equal(LicenseActivation.Registered, await license.RegisterAsync(Key));
        Assert.True(Service(settings).IsLicensed);
    }

    [Fact]
    public async Task A_licence_whose_key_left_the_keychain_is_no_longer_registered()
    {
        await Service().RegisterAsync(Key);
        _secrets.Delete(LicenseStore.SecretName);

        Assert.False(Service().IsLicensed);
    }

    [Fact]
    public async Task Without_a_key_a_key_benefit_left_in_the_settings_goes_back_to_the_free_theme()
    {
        var settings = Settings();
        await settings.UpdateAsync(s =>
        {
            s.GraphTheme = CelestialGraphTheme.CopernicanHeliocentric;
            s.SoundTheme = CueSoundTheme.CampanileBells;
        });

        await Service(settings).EnforceKeyBenefitsAsync();

        Assert.Equal(KeyBenefits.FreeGraphTheme, settings.Current.GraphTheme);
        Assert.Equal(KeyBenefits.FreeSoundTheme, settings.Current.SoundTheme);
    }

    [Fact]
    public async Task With_a_key_the_key_benefits_stay_and_removing_the_key_takes_them_back()
    {
        var settings = Settings();
        var license = Service(settings);
        await license.RegisterAsync(Key);
        await settings.UpdateAsync(s => s.GraphTheme = CelestialGraphTheme.RenaissanceCodexDrafting);

        await license.EnforceKeyBenefitsAsync();
        Assert.Equal(CelestialGraphTheme.RenaissanceCodexDrafting, settings.Current.GraphTheme);

        await license.RemoveKeyAsync();
        Assert.False(license.IsLicensed);
        Assert.Null(_secrets.Get(LicenseStore.SecretName));
        Assert.Equal(KeyBenefits.FreeGraphTheme, settings.Current.GraphTheme);
    }

    [Fact]
    public void A_new_install_starts_on_a_free_theme()
    {
        var defaults = new UserSettings();

        Assert.False(KeyBenefits.IsKeyBenefit(defaults.GraphTheme));
        Assert.False(KeyBenefits.IsKeyBenefit(defaults.SoundTheme));
        Assert.Equal(KeyBenefits.FreeGraphTheme, defaults.GraphTheme);
        Assert.Equal(KeyBenefits.FreeSoundTheme, defaults.SoundTheme);
    }

    [Fact]
    public void The_theme_pickers_mark_the_key_benefits_and_save_the_free_theme_without_a_key()
    {
        var license = Service();
        var appearance = new AppearanceSettingsSectionViewModel(license) { SelectedGraphTheme = CelestialGraphTheme.CopernicanHeliocentric };
        var audio = new AudioSettingsSectionViewModel(license: license) { SoundTheme = CueSoundTheme.GlassArmonica };
        var saved = new UserSettings();

        appearance.SaveTo(saved);
        audio.SaveTo(saved);

        Assert.Equal(KeyBenefits.FreeGraphTheme, saved.GraphTheme);
        Assert.Equal(KeyBenefits.FreeSoundTheme, saved.SoundTheme);
        Assert.Contains("key benefit", appearance.GraphThemeNote);
        Assert.Contains("key benefit", audio.SoundThemeNote);

        var themeItem = Assert.IsType<EnumSettingPropertyViewModel>(appearance.PropertyItems.Single(i => i.PropertyName == nameof(AppearanceSettingsSectionViewModel.SelectedGraphTheme)));
        Assert.Contains(themeItem.AvailableOptions, o => (CelestialGraphTheme)o.Value == CelestialGraphTheme.CopernicanHeliocentric && o.DisplayName.EndsWith("(key benefit)", StringComparison.Ordinal));
        Assert.Contains(themeItem.AvailableOptions, o => (CelestialGraphTheme)o.Value == KeyBenefits.FreeGraphTheme && !o.DisplayName.Contains("key benefit", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_key_benefit_notes_follow_a_key_registered_or_removed_with_Settings_open()
    {
        var license = Service();
        var appearance = new AppearanceSettingsSectionViewModel(license) { SelectedGraphTheme = CelestialGraphTheme.CopernicanHeliocentric };
        var audio = new AudioSettingsSectionViewModel(license: license) { SoundTheme = CueSoundTheme.GlassArmonica };
        var themeItem = appearance.PropertyItems.Single(i => i.PropertyName == nameof(AppearanceSettingsSectionViewModel.SelectedGraphTheme));
        var changed = new List<string?>();
        appearance.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        audio.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        await license.RegisterAsync(Key);

        Assert.Null(appearance.GraphThemeNote);
        Assert.Null(audio.SoundThemeNote);
        Assert.Contains(nameof(AppearanceSettingsSectionViewModel.GraphThemeNote), changed);
        Assert.Contains(nameof(AudioSettingsSectionViewModel.SoundThemeNote), changed);
        Assert.False(themeItem.HasNote);

        await license.RemoveKeyAsync();

        Assert.Contains("key benefit", appearance.GraphThemeNote);
        Assert.Contains("key benefit", audio.SoundThemeNote);
        Assert.True(themeItem.HasNote);
    }

    [Fact]
    public void The_pickers_list_the_free_themes_first_and_the_key_benefits_last()
    {
        var appearance = new AppearanceSettingsSectionViewModel();
        var audio = new AudioSettingsSectionViewModel();
        var graph = Assert.IsType<EnumSettingPropertyViewModel>(appearance.PropertyItems.Single(i => i.PropertyName == nameof(AppearanceSettingsSectionViewModel.SelectedGraphTheme)));
        var sound = Assert.IsType<EnumSettingPropertyViewModel>(audio.PropertyItems.Single(i => i.PropertyName == nameof(AudioSettingsSectionViewModel.SoundTheme)));

        Assert.Equal(
            new object[] { CelestialGraphTheme.CopernicanHeliocentric, CelestialGraphTheme.RenaissanceCodexDrafting },
            graph.AvailableOptions.TakeLast(2).Select(o => o.Value));
        Assert.All(graph.AvailableOptions.SkipLast(2), o => Assert.False(KeyBenefits.IsKeyBenefit((CelestialGraphTheme)o.Value)));
        Assert.Equal(
            new object[] { CueSoundTheme.MusicaUniversalis, CueSoundTheme.PythagoreanMonochord, CueSoundTheme.CampanileBells, CueSoundTheme.GlassArmonica },
            sound.AvailableOptions.Select(o => o.Value));
        Assert.Equal(KeyBenefits.PickerOrder(CelestialThemePalette.DisplayOrder), appearance.AvailableGraphThemes);
    }

    [Fact]
    public async Task A_copied_key_fills_the_empty_key_box_and_other_clipboard_text_is_left_alone()
    {
        var clipboard = new FakeClipboard { Text = "some code the user copied" };
        var section = new LicenseSettingsSectionViewModel(Service(), new NoBrowser(), clipboard);

        await section.PickUpCopiedKeyAsync();
        Assert.Equal(string.Empty, section.KeyInput);

        clipboard.Text = "  " + Key + "\n";
        await section.PickUpCopiedKeyAsync();
        Assert.Equal(Key, section.KeyInput);
        Assert.Equal(0, _validator.Calls); // picked up, not registered
    }

    [Fact]
    public void Get_a_key_on_the_reminder_opens_the_checkout_and_asks_for_Settings_Licence()
    {
        var browser = new NoBrowser();
        var reminder = new WonderBuild.Presentation.ViewModels.Components.LicenseReminderViewModel(Service(), browser);
        var opened = new List<string>();
        reminder.LicenceTabRequested += () => opened.Add("Licence");

        reminder.GetKeyCommand.Execute(null);

        Assert.Equal(new[] { PolarLicenseValidator.CheckoutUrl }, browser.Opened);
        Assert.Equal(new[] { "Licence" }, opened);
    }

    [Fact]
    public async Task Polar_validation_sends_only_the_key_and_organization_and_reads_only_the_status()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, """{"status":"granted","customer":{"email":"buyer@example.com"}}""");
        var validator = new PolarLicenseValidator(new HttpClient(handler), "https://polar.test/validate", "org-1");

        Assert.Equal(LicenseCheck.Valid, await validator.ValidateAsync(Key));
        Assert.Equal("""{"key":"CONTREPOINT-1A2B3C4D-5E6F-4A7B-8C9D-0E1F2A3B4C5D","organization_id":"org-1"}""", handler.Body);
        Assert.Null(handler.Authorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, LicenseCheck.Invalid)]
    [InlineData(HttpStatusCode.UnprocessableEntity, LicenseCheck.Invalid)]
    [InlineData(HttpStatusCode.InternalServerError, LicenseCheck.Unreachable)]
    [InlineData(HttpStatusCode.TooManyRequests, LicenseCheck.Unreachable)]
    public async Task Polar_answers_map_to_invalid_or_try_later(HttpStatusCode status, LicenseCheck expected)
    {
        var validator = new PolarLicenseValidator(new HttpClient(new FakeHandler(status, "{}")), "https://polar.test/validate", "org-1");

        Assert.Equal(expected, await validator.ValidateAsync(Key));
    }

    [Theory]
    [InlineData("""{"status":"revoked"}""", LicenseCheck.Invalid)]
    [InlineData("""{"status":1}""", LicenseCheck.Unreachable)]
    [InlineData("""{"status":null}""", LicenseCheck.Unreachable)]
    [InlineData("""{}""", LicenseCheck.Unreachable)]
    [InlineData("""[]""", LicenseCheck.Unreachable)]
    public async Task An_answer_without_a_text_status_is_try_later_not_invalid(string body, LicenseCheck expected)
    {
        var validator = new PolarLicenseValidator(new HttpClient(new FakeHandler(HttpStatusCode.OK, body)), "https://polar.test/validate", "org-1");

        Assert.Equal(expected, await validator.ValidateAsync(Key));
    }

    [Fact]
    public async Task No_network_is_try_later_not_invalid()
    {
        var validator = new PolarLicenseValidator(new HttpClient(new FakeHandler(throws: true)), "https://polar.test/validate", "org-1");

        Assert.Equal(LicenseCheck.Unreachable, await validator.ValidateAsync(Key));
    }

    private sealed class FakeValidator : ILicenseValidator
    {
        public LicenseCheck Result { get; set; } = LicenseCheck.Valid;
        public int Calls { get; private set; }

        public Task<LicenseCheck> ValidateAsync(string key, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(Result);
        }
    }

    private sealed class NoKeyring : ISecretStore
    {
        public string? Get(string name) => null;
        public void Set(string name, string value) => throw new SecretStoreException("No keyring.");
        public void Delete(string name) { }
    }

    private sealed class FakeClipboard : WonderBuild.Presentation.Abstractions.IClipboardService
    {
        public string Text { get; set; } = string.Empty;
        public Task SetTextAsync(string text) { Text = text; return Task.CompletedTask; }
        public Task<string> GetTextAsync() => Task.FromResult(Text);
    }

    private sealed class NoBrowser : WonderBuild.Presentation.Abstractions.IExternalBrowserService
    {
        public List<string> Opened { get; } = new();
        public void OpenUrl(string url) => Opened.Add(url);
        public void OpenDocument(string path) { }
        public void OpenFolder(string path) { }
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;
        private readonly bool _throws;

        public FakeHandler(HttpStatusCode status = HttpStatusCode.OK, string body = "{}", bool throws = false)
        {
            _status = status;
            _body = body;
            _throws = throws;
        }

        public string? Body { get; private set; }
        public string? Authorization { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (_throws) throw new HttpRequestException("No network.");
            Body = request.Content == null ? null : await request.Content.ReadAsStringAsync(ct);
            Authorization = request.Headers.Authorization?.ToString();
            return new HttpResponseMessage(_status) { Content = new StringContent(_body, Encoding.UTF8, "application/json") };
        }
    }
}
