using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace WonderBuild.Core.Audio.Phonon;

/// <summary>A file of the Phonon install: where it comes from, its exact size and hash, and its place in the folder.</summary>
public sealed record PhononFile(string Url, string Path, long Size, string Sha256);

/// <summary>A voice that comes with the install, named and described as in Gradium's catalog.</summary>
public sealed record PhononVoiceInfo(string Name, string Description)
{
    public string DisplayName => $"{Name} ({Description})";
}

/// <summary>
/// The one version of Phonon this app uses: Gradium's ptts program and the 31M English model, both Apache 2.0.
/// INVARIANT: exact versions and hashes, so an install is always the files that were tried. The other Phonon models are for
/// non-commercial use only. To move to a new version, change every value here together: the hashes are those the GitHub
/// release and the Hugging Face repositories state.
/// </summary>
public static class PhononFiles
{
    public const string Version = "0.10.2";
    public const string DefaultVoice = "Harper";

    internal const string ModelFolder = "model";
    internal const string VoicesFolder = "voices";

    private const string Program = "https://github.com/gradium-ai/xn-ptts/releases/download/v" + Version + "/ptts-" + Version + "-";
    private const string Model = "https://huggingface.co/gradium/phonon-31m-en/resolve/92741c5b07d085ff840e26fea8ce43110b87852f/";
    private const string Catalog = "https://huggingface.co/gradium/phonon-voices/resolve/48cc4f312168a83651a71485b58640f09ad4bc36/voices/";
    private const long VoiceSize = 256_136;

    private static readonly (PhononVoiceInfo Info, string Id, string Sha256)[] VoiceFiles =
    [
        (new("Harper", "US, female"), "4SZHfMpw-p46Ywgs", "6b3da6e2d796a20c51af892c482bd6509fb88267a221aff83c870843dee2a123"),
        (new("Hadley", "US, female"), "bXwrkHhURL1VFJdG", "a879938aa9a2df0a8220bdadef88137929f71e887bd91e7db205bd5fa11661d2"),
        (new("Everly", "US, female"), "vjFyp2BcCyTlUmYb", "958ea94da14f46dd48c7f64adac11ed2ad2aa45f7ccd165dfebab5272664402e"),
        (new("Easton", "US, male"), "LMDIYE0Oa377Qh6Z", "45c582673cb20edb04ddcca2b5a8865ddfb0a82599efadb269021e87d20fbdd4"),
        (new("Miles", "US, male"), "d9XCyhjo4JhkHF1d", "eab20e4f159b48cfbc01b1885804e24f681f80e7a64f909182763a4e3361bee8"),
        (new("Russell", "US, male"), "_6Aslh2DxfmnRLmP", "beae9e4030efce0a935fcb0f807dc0784d598bcaa87ad4aacb047436b1eaa411"),
        (new("Imogen", "UK, female"), "gDT1nz7Ie36ZhL-C", "1980ab3c35fa98a25b5f3b5e643fd852e14ca8a12a4a26b06aaf1abf2a8c68b1"),
        (new("Bryony", "UK, female"), "gfP44RlHwr2kEwk7", "bcc207a73b7885e45b49ab633d3377a10158292e3a7cef9cd6764ad107f1cb9b"),
        (new("Edwin", "UK, male"), "zUCxzrOrugTSis03", "ff1d0735b8b45710462b1d1f846da040f970c6eb62c7c2f36dbfb8e5bde74f1e"),
        (new("Hugh", "UK, male"), "YyKcxPG7iIgS3jsK", "3169d74b47a54d1eb15e4c243f56393abe9fe90c7e1c308ecf96ee67618b152a"),
    ];

    public static IReadOnlyList<PhononVoiceInfo> Voices { get; } = VoiceFiles.Select(voice => voice.Info).ToArray();

    /// <summary>The model and the voices: the same on every system.</summary>
    internal static IReadOnlyList<PhononFile> Shared { get; } =
    [
        new(Model + "config.json", $"{ModelFolder}/config.json", 4_634, "b5d0f88353638370d94035b7d73d7d6577c0554d78f8d7ecfd40490aae39ae85"),
        new(Model + "tokenizer.json", $"{ModelFolder}/tokenizer.json", 277_967, "691a00068fa7b989f2f3e5ae5daa2d1a5bb319f2d5360deafcfb19a8bb6e7936"),
        new(Model + "model.q8.gguf", $"{ModelFolder}/model.q8.gguf", 64_512_352, "a7d9aad2cd6dc66473f24a08bc6d2939030ef4d751ef82349361fbef3272dbae"),
        new(Model + "default-voice.safetensors", $"{ModelFolder}/default-voice.safetensors", VoiceSize, "dc537478eaadc1a5257fcda2e3501ab81e14c111a5d95a5838f350db2afd0f1a"),
        .. VoiceFiles.Select(voice => new PhononFile($"{Catalog}{voice.Id}.safetensors", $"{VoicesFolder}/{voice.Info.Name}.safetensors", VoiceSize, voice.Sha256)),
    ];

    /// <summary>The archive with the program for a system, or null when Gradium builds none for it.</summary>
    internal static PhononFile? ProgramFor(OSPlatform system, Architecture architecture)
    {
        if (system == OSPlatform.Windows && architecture == Architecture.X64)
            return new(Program + "x86_64-pc-windows-msvc.zip", "ptts.zip", 8_025_189, "d7f509b7fc8003a408def89df62c0bfdccdea14dd50e2f781b361ff9b8dfc583");
        if (system == OSPlatform.Linux && architecture == Architecture.X64)
            return new(Program + "x86_64-unknown-linux-gnu.tar.gz", "ptts.tar.gz", 9_593_935, "67bc2a03870a1b5df3d5f168e7b33c4ac9cce5a5d2f5587c52f0a5340497ae99");
        if (system == OSPlatform.Linux && architecture == Architecture.Arm64)
            return new(Program + "aarch64-unknown-linux-gnu.tar.gz", "ptts.tar.gz", 9_320_568, "66bc1fac939d28f3be964e94c727225a7b64a2066f310636ba0689c8e1e6b296");
        if (system == OSPlatform.OSX && architecture == Architecture.Arm64)
            return new(Program + "aarch64-apple-darwin.tar.gz", "ptts.tar.gz", 8_772_646, "3211bcb6ab0b8774326c10fe2b0e6e0fe3f745962820e1d436bf93d25d48f05e");
        if (system == OSPlatform.OSX && architecture == Architecture.X64)
            return new(Program + "x86_64-apple-darwin.tar.gz", "ptts.tar.gz", 8_999_786, "d94686374cd8d6c4eb3e1d6b11a0191c8b6bf2e512982b5fc10fc78c4e35f43f");
        return null;
    }

    internal static OSPlatform CurrentSystem =>
        OperatingSystem.IsWindows() ? OSPlatform.Windows : OperatingSystem.IsMacOS() ? OSPlatform.OSX : OSPlatform.Linux;

    /// <summary>Why Phonon cannot run on this computer (a sentence for the user), or null when it should.</summary>
    internal static string? UnsupportedReason()
    {
        // The system's architecture, not this process's: x64 code emulated on an ARM PC has no AVX2.
        var architecture = RuntimeInformation.OSArchitecture;
        if (ProgramFor(CurrentSystem, architecture) == null) return $"There is no Phonon program for this system ({RuntimeInformation.OSDescription}, {architecture}).";
        if (architecture == Architecture.X64 && !(Avx2.IsSupported && Fma.IsSupported)) return "Phonon needs a processor with AVX2, which this one does not have.";
        if (OperatingSystem.IsMacOS() && !OperatingSystem.IsMacOSVersionAtLeast(15)) return "Phonon needs macOS 15 or later.";
        return null;
    }
}
