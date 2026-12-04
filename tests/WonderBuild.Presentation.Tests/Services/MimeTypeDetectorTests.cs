using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.Tests.Services;

public sealed class MimeTypeDetectorTests
{
    private const string Octet = "application/octet-stream";

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46];
    private static readonly byte[] Gif = [0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00];
    private static readonly byte[] Pdf = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x34];
    private static readonly byte[] Webp = [0x52, 0x49, 0x46, 0x46, 0x24, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50];

    [Theory]
    [InlineData("a.png", "image/png")]
    [InlineData("a.jpg", "image/jpeg")]
    [InlineData("a.jpeg", "image/jpeg")]
    [InlineData("a.webp", "image/webp")]
    [InlineData("a.gif", "image/gif")]
    [InlineData("a.bmp", "image/bmp")]
    [InlineData("a.svg", "image/svg+xml")]
    [InlineData("a.cs", "text/plain")]
    [InlineData("a.ts", "text/plain")]
    [InlineData("a.js", "text/plain")]
    [InlineData("a.json", "application/json")]
    [InlineData("a.xml", "application/xml")]
    [InlineData("a.xaml", "application/xml")]
    [InlineData("a.axaml", "application/xml")]
    [InlineData("a.html", "text/html")]
    [InlineData("a.css", "text/css")]
    [InlineData("a.md", "text/markdown")]
    [InlineData("a.txt", "text/plain")]
    [InlineData("a.csv", "text/csv")]
    [InlineData("a.py", "text/plain")]
    [InlineData("a.rs", "text/plain")]
    [InlineData("a.go", "text/plain")]
    [InlineData("a.sql", "text/plain")]
    [InlineData("a.sh", "text/plain")]
    [InlineData("a.yaml", "text/plain")]
    [InlineData("a.yml", "text/plain")]
    [InlineData("a.pdf", "application/pdf")]
    public void Detect_KnownExtension_ReturnsMappedMime(string fileName, string expected)
    {
        Assert.Equal(expected, MimeTypeDetector.Detect(fileName));
    }

    [Theory]
    [InlineData("A.PNG", "image/png")]
    [InlineData("photo.JpG", "image/jpeg")]
    [InlineData("Main.CS", "text/plain")]
    [InlineData("View.AXAML", "application/xml")]
    [InlineData("doc.Pdf", "application/pdf")]
    public void Detect_ExtensionCase_IsIgnored(string fileName, string expected)
    {
        Assert.Equal(expected, MimeTypeDetector.Detect(fileName));
    }

    [Theory]
    [InlineData("dir/sub.folder/readme.md", "text/markdown")]
    [InlineData(@"C:\work\src\app.json", "application/json")]
    [InlineData("archive.tar.json", "application/json")]
    [InlineData("archive.json.bak", Octet)]
    [InlineData("/abs/path/to/pic.gif", "image/gif")]
    public void Detect_PathAndMultipleDots_UsesLastExtension(string fileName, string expected)
    {
        Assert.Equal(expected, MimeTypeDetector.Detect(fileName));
    }

    [Theory]
    [InlineData("a.unknown")]
    [InlineData("a.exe")]
    [InlineData("a.png.zip")]
    [InlineData("noextension")]
    [InlineData("trailingdot.")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("dir.with.dots/file")]
    public void Detect_UnknownOrMissingExtension_ReturnsOctetStream(string fileName)
    {
        Assert.Equal(Octet, MimeTypeDetector.Detect(fileName));
    }

    [Fact]
    public void Detect_NullFileName_ReturnsOctetStream()
    {
        Assert.Equal(Octet, MimeTypeDetector.Detect(null!));
    }

    [Fact]
    public void Detect_DotfileWithoutExtension_ReturnsMappedByLeadingDotName()
    {
        // Path.GetExtension(".png") is ".png", so a bare dotfile name resolves like an extension.
        Assert.Equal("image/png", MimeTypeDetector.Detect(".png"));
    }

    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    [InlineData("gif")]
    [InlineData("webp")]
    [InlineData("pdf")]
    public void Detect_NoSignatureAndFileNameWithoutDot_ReturnsOctetStream(string fileName)
    {
        Assert.Equal(Octet, MimeTypeDetector.Detect(fileName));
    }

    [Theory]
    [MemberData(nameof(Signatures))]
    public void Detect_MagicBytes_ReturnsSniffedMime(string label, byte[] header, string expected)
    {
        _ = label;
        Assert.Equal(expected, MimeTypeDetector.Detect("file.bin", header));
    }

    public static TheoryData<string, byte[], string> Signatures => new()
    {
        { "png signature", Png, "image/png" },
        { "jpeg signature", Jpeg, "image/jpeg" },
        { "jpeg minimal 8 bytes with FF D8 FF", [0xFF, 0xD8, 0xFF, 0, 0, 0, 0, 0], "image/jpeg" },
        { "webp RIFF....WEBP (12 bytes)", Webp, "image/webp" },
        { "gif89a signature", Gif, "image/gif" },
        { "gif87a signature", [0x47, 0x49, 0x46, 0x38, 0x37, 0x61, 0, 0], "image/gif" },
        { "pdf signature", Pdf, "application/pdf" },
    };

    [Theory]
    [InlineData("a.txt", "image/png")]
    [InlineData("a.unknown", "image/png")]
    [InlineData("", "image/png")]
    public void Detect_PngMagicBytes_WinOverExtension(string fileName, string expected)
    {
        Assert.Equal(expected, MimeTypeDetector.Detect(fileName, Png));
    }

    [Fact]
    public void Detect_PdfMagicBytes_WinOverImageExtension()
    {
        Assert.Equal("application/pdf", MimeTypeDetector.Detect("a.png", Pdf));
    }

    [Fact]
    public void Detect_NullFileNameWithMagicBytes_StillSniffs()
    {
        Assert.Equal("image/jpeg", MimeTypeDetector.Detect(null!, Jpeg));
    }

    [Fact]
    public void Detect_WebpMagicBytes_WinOverExtension()
    {
        Assert.Equal("image/webp", MimeTypeDetector.Detect("a.png", Webp));
    }

    [Theory]
    [InlineData("a.txt", "text/plain")]
    [InlineData("a.png", "image/png")]
    [InlineData("a.zip", Octet)]
    public void Detect_UnrecognisedSignature_FallsBackToExtension(string fileName, string expected)
    {
        byte[] header = [0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07];
        Assert.Equal(expected, MimeTypeDetector.Detect(fileName, header));
    }

    [Theory]
    [MemberData(nameof(ShortHeaders))]
    public void Detect_HeaderShorterThanEight_IgnoresSignatureAndUsesExtension(string label, byte[] header, string fileName, string expected)
    {
        _ = label;
        Assert.Equal(expected, MimeTypeDetector.Detect(fileName, header));
    }

    public static TheoryData<string, byte[], string, string> ShortHeaders => new()
    {
        { "empty header, known ext", [], "a.txt", "text/plain" },
        { "empty header, unknown ext", [], "a.zip", Octet },
        { "png 4 bytes only", [0x89, 0x50, 0x4E, 0x47], "a.txt", "text/plain" },
        { "png 7 bytes (one short)", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A], "a.dat", Octet },
        { "pdf 7 bytes (one short)", [0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E], "a.md", "text/markdown" },
        { "jpeg 3 bytes only", [0xFF, 0xD8, 0xFF], "a.dat", Octet },
    };

    [Fact]
    public void Detect_DefaultHeader_UsesExtension()
    {
        Assert.Equal("text/css", MimeTypeDetector.Detect("a.css", default));
    }

    [Fact]
    public void Detect_ExactlyEightBytesPng_IsSniffed()
    {
        Assert.Equal("image/png", MimeTypeDetector.Detect("a.dat", Png));
    }

    [Fact]
    public void Detect_WebpRiffHeaderTruncatedBelowTwelveBytes_FallsBackToTheExtension()
    {
        // The WebP tag sits at bytes 8..11, so a shorter RIFF header cannot be sniffed and must not throw.
        byte[] riffEightBytes = [0x52, 0x49, 0x46, 0x46, 0x00, 0x00, 0x00, 0x00];
        byte[] riffElevenBytes = [0x52, 0x49, 0x46, 0x46, 0x00, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42];

        Assert.Equal("image/webp", MimeTypeDetector.Detect("a.webp", riffEightBytes));
        Assert.Equal("image/webp", MimeTypeDetector.Detect("a.webp", riffElevenBytes));
    }

    [Fact]
    public void Detect_RiffWithoutWebpTag_FallsThroughToOtherChecksAndExtension()
    {
        byte[] riffWave = [0x52, 0x49, 0x46, 0x46, 0x00, 0x00, 0x00, 0x00, 0x57, 0x41, 0x56, 0x45];

        Assert.Equal(Octet, MimeTypeDetector.Detect("a.wav", riffWave));
    }
}
