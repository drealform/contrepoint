using System.Net;
using System.Text;
using System.Text.Json;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Services.Audio;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// The LlmAudioApi narrator over a fake network. The request is the contract of OpenAI's POST /v1/audio/speech, which
/// OpenRouter documents as its own (openrouter.ai/docs/guides/overview/multimodal/tts).
/// </summary>
public sealed class SpeechApiNarratorTests
{
    private const string Key = "sk-secret-123";

    [Theory]
    [InlineData("https://openrouter.ai/api/v1", "https://openrouter.ai/api/v1/audio/speech")]
    [InlineData(" http://localhost:8880/v1/ ", "http://localhost:8880/v1/audio/speech")]
    [InlineData("https://api.openai.com/v1/audio/speech", "https://api.openai.com/v1/audio/speech")]
    [InlineData("openrouter.ai/api/v1", null)]
    [InlineData("file:///c:/v1", null)]
    [InlineData("", null)]
    public void EndpointOf_TakesABaseUrlWithOrWithoutThePath(string baseUrl, string? expected) =>
        Assert.Equal(expected, SpeechApiClient.EndpointOf(baseUrl)?.AbsoluteUri);

    [Fact]
    public async Task Reading_SendsTheTextToTheSetServiceAndPlaysItsAudio()
    {
        using var app = new App(_ => Audio(1, 2, 3));
        app.Settings.SetSpeechApiKey(Key);

        await app.Narrator.SpeakAsync("Hello there.");

        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.Single(app.Player.Played));
        var (request, body) = Assert.Single(app.Network.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://openrouter.ai/api/v1/audio/speech", request.RequestUri!.AbsoluteUri);
        Assert.Equal($"Bearer {Key}", request.Headers.GetValues("Authorization").Single());
        using var json = JsonDocument.Parse(body);
        Assert.Equal(new[] { "input", "model", "response_format", "voice" }, json.RootElement.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("Hello there.", json.RootElement.GetProperty("input").GetString());
        Assert.Equal("mistralai/voxtral-mini-tts-3-1", json.RootElement.GetProperty("model").GetString());
        Assert.Equal("en_paul_neutral", json.RootElement.GetProperty("voice").GetString());
        Assert.Equal("mp3", json.RootElement.GetProperty("response_format").GetString());
        Assert.Empty(app.Failures);
    }

    [Fact]
    public async Task ALocalServerWithoutKeyOrVoice_GetsNeither()
    {
        using var app = new App(_ => Audio(1));
        app.Settings.Current.SpeechApiBaseUrl = "http://localhost:8880/v1";
        app.Settings.Current.SpeechApiVoice = "";

        await app.Narrator.SpeakAsync("Hello.");

        var (request, body) = Assert.Single(app.Network.Requests);
        Assert.False(request.Headers.Contains("Authorization"));
        Assert.DoesNotContain("voice", body);
        Assert.Single(app.Player.Played);
    }

    [Fact]
    public async Task ARefusedKey_EndsTheReadingAtOnceAndSaysWhyWithoutTheKey()
    {
        using var app = new App(_ => Json(HttpStatusCode.Unauthorized, "{\"error\":{\"code\":401,\"message\":\"Bad key " + Key + "\"}}"));
        app.Settings.SetSpeechApiKey(Key);

        await app.Narrator.SpeakAsync(LongText(parts: 4));

        Assert.Single(app.Network.Requests); // neither tried again nor asked for the other parts
        Assert.Equal("openrouter.ai refused the request (HTTP 401): Bad key [key]", Assert.Single(app.Failures));
        Assert.False(app.Narrator.IsReading);
    }

    [Fact]
    public async Task ARefusalWithoutAKey_SaysThatNoneIsSet()
    {
        using var app = new App(_ => Json(HttpStatusCode.Unauthorized, "{}"));

        await app.Narrator.SpeakAsync("Hello.");

        Assert.Equal("openrouter.ai refused the request (HTTP 401). No API key is set for the narrator.", Assert.Single(app.Failures));
    }

    [Fact]
    public async Task AServiceThatStaysDown_IsTriedThreeTimesThenTheReadingSaysSo()
    {
        using var app = new App((Func<CancellationToken, HttpResponseMessage>)(_ => throw new HttpRequestException("No connection could be made")));

        await app.Narrator.SpeakAsync("Hello.");

        Assert.Equal(3, app.Network.Requests.Count);
        Assert.Contains("No connection could be made", Assert.Single(app.Failures));
    }

    [Fact]
    public async Task ARepeatedKey_IsLeftOut_WhereTheMessageIsCutToo()
    {
        const string key = "made-up-key-of-the-test";
        // The message is cut in the middle of the key.
        using var app = new App(_ => Json(HttpStatusCode.Unauthorized, "{\"message\":\"" + new string('x', 289) + $" {key} is wrong\"}}"));
        app.Settings.SetSpeechApiKey(key);

        await app.Narrator.SpeakAsync("Hello.");

        Assert.DoesNotContain("made-up", Assert.Single(app.Failures));
    }

    [Theory]
    [InlineData("sk-made\r\nX-Other: up")]
    [InlineData("sk-направен")]
    public async Task AKeyWithCharactersNoKeyHas_IsNamedWithoutAskingTheService(string key)
    {
        using var app = new App(_ => Audio(1));
        app.Settings.SetSpeechApiKey(key);

        await app.Narrator.SpeakAsync("Hello.");

        Assert.Contains("characters a key cannot have", Assert.Single(app.Failures));
        Assert.Empty(app.Network.Requests);
    }

    [Fact]
    public async Task ABusyService_IsAskedAgainAndTheTextIsRead()
    {
        int calls = 0;
        using var app = new App(_ => ++calls == 1 ? Json(HttpStatusCode.TooManyRequests, "{}") : Audio(1));

        await app.Narrator.SpeakAsync("Hello.");

        Assert.Single(app.Player.Played);
        Assert.Empty(app.Failures);
    }

    [Fact]
    public async Task ARefusalPartWay_PlaysWhatCameAndThenSaysWhy()
    {
        int calls = 0;
        using var app = new App(_ => ++calls == 1 ? Audio(1) : Json(HttpStatusCode.PaymentRequired, """{"error":{"message":"Out of credits"}}"""));

        await app.Narrator.SpeakAsync(LongText(parts: 4));

        Assert.Single(app.Player.Played);
        Assert.Contains("Out of credits", Assert.Single(app.Failures));
    }

    [Fact]
    public async Task AnAnswerThatIsNoAudio_IsNotPlayed()
    {
        using var app = new App(_ => Json(HttpStatusCode.OK, "{}"));

        await app.Narrator.SpeakAsync("Hello.");

        Assert.Empty(app.Player.Played);
        Assert.Contains("application/json instead of audio", Assert.Single(app.Failures));
    }

    [Fact]
    public async Task Stop_WhileTheServiceAnswers_IsNotAFailure()
    {
        var asked = new TaskCompletionSource();
        using var app = new App(async ct =>
        {
            asked.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return Audio(1);
        });

        var reading = app.Narrator.SpeakAsync("Hello.");
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(30));
        app.Narrator.Stop();
        await reading.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Empty(app.Failures);
        Assert.Empty(app.Player.Played);
    }

    [Theory]
    [InlineData("not a url", "model", "base URL")]
    [InlineData("https://openrouter.ai/api/v1", " ", "no model")]
    public async Task MissingSettings_AreNamedWithoutAskingTheService(string baseUrl, string model, string expected)
    {
        using var app = new App(_ => Audio(1));
        app.Settings.Current.SpeechApiBaseUrl = baseUrl;
        app.Settings.Current.SpeechApiModel = model;
        string? missing = null;
        app.Narrator.VoiceMissing += (_, reason) => missing = reason;

        await app.Narrator.SpeakAsync("Hello.");

        Assert.Contains(expected, missing);
        Assert.Empty(app.Network.Requests);
    }

    [Fact]
    public async Task TheApi_IsNeverAFallbackForAMissingVoice()
    {
        using var app = new App(_ => Audio(1), NarratorType.WindowsOffline); // chosen in the Windows app

        await app.Narrator.SpeakAsync("Hello.");

        Assert.Empty(app.Network.Requests);
    }

    private static string LongText(int parts) => string.Join("\n\n", Enumerable.Range(1, parts).Select(i => $"Part {i}. " + new string('a', 1500)));

    private static HttpResponseMessage Audio(params byte[] bytes)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        response.Content.Headers.ContentType = new("audio/mpeg");
        return response;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>The app's narrator with the speech API selected, its settings and key store, a fake network and player.</summary>
    private sealed class App : IDisposable
    {
        private readonly LlmAudioApiNarratorProvider _voice;

        public UserSettingsManager Settings { get; } = new(TestSettings.NewManager().AppFolder, new TestSecretStore());
        public Network Network { get; }
        public Player Player { get; } = new();
        public Narrator Narrator { get; }
        public List<string> Failures { get; } = [];

        public App(Func<CancellationToken, HttpResponseMessage> answer, NarratorType selected = NarratorType.LlmAudioApi)
            : this(ct => Task.FromResult(answer(ct)), selected) { }

        public App(Func<CancellationToken, Task<HttpResponseMessage>> answer, NarratorType selected = NarratorType.LlmAudioApi)
        {
            Settings.Current.SelectedNarrator = selected;
            Network = new Network(answer);
            _voice = new LlmAudioApiNarratorProvider(new ImmediateUiDispatcher(), Player, Settings,
                new SpeechApiClient(Network, timeout: null), (_, _) => Task.CompletedTask);
            Narrator = new Narrator(Settings);
            Narrator.RegisterProvider(_voice);
            Narrator.ReadingFailed += Failures.Add;
        }

        public void Dispose()
        {
            Narrator.Dispose();
            _voice.Dispose();
        }
    }

    private sealed class Network(Func<CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request, await request.Content!.ReadAsStringAsync(ct)));
            var response = await answer(ct);
            response.RequestMessage = request;
            return response;
        }
    }

    private sealed class Player : IAudioPlayer
    {
        public List<byte[]> Played { get; } = [];
        public bool IsPlaying => false;
        public double Volume { get; set; }
        public Task PlayFileAsync(string filePath, CancellationToken ct = default)
        {
            Played.Add(File.ReadAllBytes(filePath));
            return Task.CompletedTask;
        }
        public void Pause() { }
        public void Resume() { }
        public void Stop() { }
        public void Dispose() { }
    }
}
