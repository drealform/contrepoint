using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Audio;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services.Audio.EdgeReadAloud;

namespace WonderBuild.Presentation.Services.Audio;

public sealed class EdgeNeuralNarratorProvider : ChunkedNarratorProvider, IVoiceConfigurableNarratorProvider
{
    public enum VoiceGender
    {
        Female,
        Male
    }

    public sealed class VoiceOption
    {
        public string ShortName { get; }
        public string Description { get; }
        public VoiceGender Gender { get; }
        public string DisplayName => $"{ShortName} — {Description}";

        public VoiceOption(string shortName, string description, VoiceGender gender)
        {
            ShortName = shortName;
            Description = description;
            Gender = gender;
        }

        public override string ToString() => DisplayName;
    }

    public static IReadOnlyList<VoiceOption> MajorVoices { get; } = new List<VoiceOption>
    {
        new("en-US-EmmaMultilingualNeural", "Female / US — Natural, warm, expressive", VoiceGender.Female),
        new("en-US-AvaMultilingualNeural", "Female / US — Crisp, clear, friendly assistant", VoiceGender.Female),
        new("en-US-AriaNeural", "Female / US — Neutral, polished, classic news / reader", VoiceGender.Female),
        new("en-GB-SoniaNeural", "Female / UK — Crisp, polite, formal British", VoiceGender.Female),
        new("en-AU-NatashaNeural", "Female / Australia — Friendly, clear Australian accent", VoiceGender.Female),
        new("en-US-ChristopherNeural", "Male / US — Professional, technical explainer (default)", VoiceGender.Male),
        new("en-US-AndrewMultilingualNeural", "Male / US — Warm, conversational, documentary style", VoiceGender.Male),
        new("en-US-BrianMultilingualNeural", "Male / US — Deep, authoritative, clear diction", VoiceGender.Male),
        new("en-US-GuyNeural", "Male / US — Casual, energetic, everyday narrator", VoiceGender.Male),
        new("en-GB-RyanNeural", "Male / UK — Modern, calm British narration", VoiceGender.Male),
    }.OrderBy(v => v.Gender).ThenBy(v => v.ShortName).ToList();

    private readonly Func<EdgeSpeechRequest, Stream, CancellationToken, Task> _synthesize;

    public string Voice { get; set; } = "en-US-ChristopherNeural";
    public string Rate { get; set; } = "+0%";
    public string Pitch { get; set; } = "+0Hz";
    public string Volume { get; set; } = "+0%";

    public override NarratorType ProviderType => NarratorType.EdgeNeural;

    public EdgeNeuralNarratorProvider(IUiDispatcher uiDispatcher, IAudioPlayer audioPlayer)
        : this(uiDispatcher, audioPlayer, new EdgeReadAloudClient().SynthesizeAsync, Task.Delay)
    {
    }

    /// <summary>Tests replace the speech service and the waits.</summary>
    internal EdgeNeuralNarratorProvider(
        IUiDispatcher uiDispatcher,
        IAudioPlayer audioPlayer,
        Func<EdgeSpeechRequest, Stream, CancellationToken, Task> synthesize,
        Func<TimeSpan, CancellationToken, Task> delay)
        : base(uiDispatcher, audioPlayer, delay)
    {
        _synthesize = synthesize ?? throw new ArgumentNullException(nameof(synthesize));
    }

    protected override Task SynthesizeAsync(string text, Stream output, CancellationToken ct) =>
        _synthesize(new EdgeSpeechRequest(text, Voice, Rate, Pitch, Volume), output, ct);
}
