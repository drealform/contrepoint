using System;
using System.IO;
using System.Linq;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Settings;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public class AboutSettingsSectionViewModelTests
{
    private sealed class MockBrowserService : IExternalBrowserService
    {
        public string? LastOpenedUrl { get; private set; }
        public int OpenCount { get; private set; }

        public void OpenUrl(string url)
        {
            LastOpenedUrl = url;
            OpenCount++;
        }

        public string? OpenedDocument { get; private set; }
        public string? OpenedFolder { get; private set; }
        public Exception? DocumentFailure { get; init; }

        public void OpenDocument(string path)
        {
            if (DocumentFailure != null) throw DocumentFailure;
            OpenedDocument = path;
        }

        public void OpenFolder(string path) => OpenedFolder = path;
    }

    [Fact]
    public void ShippedDocuments_AreCopiedNextToTheApp()
    {
        Assert.True(File.Exists(AppDocuments.ManifestoPath), $"Missing {AppDocuments.ManifestoPath}");
        Assert.True(File.Exists(AppDocuments.ManualPath), $"Missing {AppDocuments.ManualPath}");
        Assert.True(File.Exists(AppDocuments.ReferencePath), $"Missing {AppDocuments.ReferencePath}");
    }

    [Fact]
    public void Tagline_IsSingleLineAndNonEmpty()
    {
        string tagline = new AboutSettingsSectionViewModel().Tagline;

        Assert.False(string.IsNullOrWhiteSpace(tagline));
        Assert.DoesNotContain('\n', tagline);
    }

    [Fact]
    public void ManifestoSummary_IsOneParagraph()
    {
        string summary = new AboutSettingsSectionViewModel().ManifestoSummary;

        Assert.False(string.IsNullOrWhiteSpace(summary));
        Assert.DoesNotContain('\n', summary);
    }

    [Fact]
    public void OpenManifestoManualAndReference_OpenTheShippedDocuments()
    {
        var mock = new MockBrowserService();
        var vm = new AboutSettingsSectionViewModel(mock);

        vm.OpenManifestoCommand.Execute(null);
        Assert.Equal(AppDocuments.ManifestoPath, mock.OpenedDocument);

        vm.OpenManualCommand.Execute(null);
        Assert.Equal(AppDocuments.ManualPath, mock.OpenedDocument);

        vm.OpenReferenceCommand.Execute(null);
        Assert.Equal(AppDocuments.ReferencePath, mock.OpenedDocument);
        Assert.Null(mock.OpenedFolder);
    }

    [Fact]
    public void OpenManual_WhenTheDocumentCannotBeOpened_OpensItsFolder()
    {
        var mock = new MockBrowserService { DocumentFailure = new System.ComponentModel.Win32Exception(1155) };
        var vm = new AboutSettingsSectionViewModel(mock);

        vm.OpenManualCommand.Execute(null);

        Assert.Equal(AppDocuments.Folder, mock.OpenedFolder);
    }

    [Theory]
    [InlineData("tool.exe")]
    [InlineData("script.ps1")]
    [InlineData("notes")]
    public void SafeExternalBrowserService_OpenDocument_RejectsOtherFileTypes(string fileName)
    {
        var service = new SafeExternalBrowserService();
        Assert.Throws<ArgumentException>(() => service.OpenDocument(Path.Combine(Path.GetTempPath(), fileName)));
    }

    [Fact]
    public void SafeExternalBrowserService_OpenDocument_RejectsMissingFile()
    {
        var service = new SafeExternalBrowserService();
        string missing = Path.Combine(Path.GetTempPath(), $"wb-missing-{Guid.NewGuid():N}.md");
        Assert.Throws<FileNotFoundException>(() => service.OpenDocument(missing));
    }

    [Fact]
    public void SafeExternalBrowserService_ClearElectronRunAsNode_RemovesVariable()
    {
        string? original = Environment.GetEnvironmentVariable("ELECTRON_RUN_AS_NODE");
        try
        {
            Environment.SetEnvironmentVariable("ELECTRON_RUN_AS_NODE", "1");
            SafeExternalBrowserService.ClearElectronRunAsNode();
            Assert.Null(Environment.GetEnvironmentVariable("ELECTRON_RUN_AS_NODE"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ELECTRON_RUN_AS_NODE", original);
        }
    }

    [Fact]
    public void Libraries_ContainRequiredThirdPartyLibrariesWithValidMetadata()
    {
        var vm = new AboutSettingsSectionViewModel();
        Assert.NotEmpty(vm.Libraries);

        Assert.Contains(vm.Libraries, lib => lib.Name.Contains("Serilog", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(vm.Libraries, lib => lib.Name.Contains("ColorCode", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(vm.Libraries, lib => lib.Name.Contains("LiteDB", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(vm.Libraries, lib => lib.Name.Contains("Microsoft.Extensions.AI", StringComparison.OrdinalIgnoreCase));

        foreach (var lib in vm.Libraries)
        {
            Assert.False(string.IsNullOrWhiteSpace(lib.Name), "Library Name cannot be blank.");
            Assert.False(string.IsNullOrWhiteSpace(lib.Version), $"Library {lib.Name} Version cannot be blank.");
            Assert.False(string.IsNullOrWhiteSpace(lib.License), $"Library {lib.Name} License cannot be blank.");
            Assert.True(Uri.TryCreate(lib.Url, UriKind.Absolute, out var uri), $"Library {lib.Name} URL '{lib.Url}' must be an absolute URI.");
            Assert.True(uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }
    }

    /// <summary>The notices are generated from what the apps ship, and CI keeps them current; About's list is written by hand.</summary>
    [Fact]
    public void Libraries_NameTheVersionsOfTheThirdPartyNotices()
    {
        string? folder = AppContext.BaseDirectory;
        while (folder != null && !File.Exists(Path.Combine(folder, "THIRD-PARTY-NOTICES.md"))) folder = Path.GetDirectoryName(folder);
        Assert.NotNull(folder);
        var shipped = File.ReadLines(Path.Combine(folder!, "THIRD-PARTY-NOTICES.md"))
            .Select(line => System.Text.RegularExpressions.Regex.Match(line, @"^\| \[([^\]]+)\]\([^)]*\) \| ([^|]+) \|"))
            .Where(match => match.Success)
            .ToLookup(match => match.Groups[1].Value, match => match.Groups[2].Value.Trim());

        foreach (var library in new AboutSettingsSectionViewModel().Libraries.Where(l => !l.Name.StartsWith("Whisper Base", StringComparison.Ordinal)))
        {
            string package = library.Name switch
            {
                "OpenAI .NET SDK" => "OpenAI",
                "Anthropic .NET SDK" => "Anthropic",
                "NAudio" => "NAudio.Core",
                var name => name,
            };
            Assert.True(shipped[package].Contains(library.Version), $"About says {library.Name} {library.Version}; the notices have {string.Join(", ", shipped[package])}.");
        }
    }

    [Theory]
    [InlineData("https://serilog.net/", true)]
    [InlineData("   ", false)]
    public void OpenUrlCommand_DispatchesOnlyValidUrls(string? url, bool shouldDispatch)
    {
        var mock = new MockBrowserService();
        var vm = new AboutSettingsSectionViewModel(mock);

        vm.OpenUrlCommand.Execute(url);

        Assert.Equal(shouldDispatch ? 1 : 0, mock.OpenCount);
        Assert.Equal(shouldDispatch ? url : null, mock.LastOpenedUrl);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("ftp://unsafe.example.com")]
    [InlineData("file:///C:/secrets.txt")]
    [InlineData("powershell.exe")]
    public void SafeExternalBrowserService_RejectsInvalidOrUnsafeSchemes(string? invalidUrl)
    {
        var service = new SafeExternalBrowserService();
        Assert.ThrowsAny<ArgumentException>(() => service.OpenUrl(invalidUrl!));
    }

    [Fact]
    public void LicenceText_CarriesTheRequiredNoticeFromTheRepositoryLicense()
    {
        string? folder = AppContext.BaseDirectory;
        while (folder != null && !File.Exists(Path.Combine(folder, "LICENSE"))) folder = Path.GetDirectoryName(folder);
        Assert.NotNull(folder);

        string firstLine = File.ReadLines(Path.Combine(folder!, "LICENSE")).First();
        Assert.Equal(AboutSettingsSectionViewModel.RequiredNotice, firstLine);
        Assert.Contains("PolyForm Shield License 1.0.0", new AboutSettingsSectionViewModel(new MockBrowserService()).LicenceText);
        Assert.Contains(firstLine, File.ReadAllText(Path.Combine(folder!, "WonderBuild.Hands", "LICENSE")));
    }

    private const string Changelog = """
        # Changelog

        Intro.

        ## 2.1.0

        - **Newest.** Not this one.

        ## 2.0.0

        - **First thing.** Uses `code`, *Settings* and a
          [link](https://example.com).
          - nested `*.cs`

        ## 1.0.0

        - Old.
        """;

    [Fact]
    public void WhatsNew_IsTheVersionsSectionAsPlainText()
    {
        var whatsNew = WhatsNew.Parse(Changelog.Replace("\n", "\r\n"), "2.0.0");

        Assert.Equal(new WhatsNew("2.0.0", "• First thing. Uses code, Settings and a link.\n\n    – nested *.cs"), whatsNew);
        Assert.Equal("2.1.0", WhatsNew.Parse(Changelog, "3.0.0-dev")?.Version);
        Assert.Null(WhatsNew.Parse("# Changelog", "2.0.0"));
        Assert.Null(WhatsNew.Load(Path.Combine(Path.GetTempPath(), $"wb-missing-{Guid.NewGuid():N}.md"), "2.0.0"));
    }

    [Fact]
    public void WhatsNew_ComesFromTheShippedChangelogAndOpensIt()
    {
        var mock = new MockBrowserService();
        var vm = new AboutSettingsSectionViewModel(mock);

        Assert.True(vm.HasWhatsNew);
        Assert.StartsWith("What's new in ", vm.WhatsNewTitle);
        Assert.StartsWith("• ", vm.WhatsNewText);
        Assert.DoesNotContain("**", vm.WhatsNewText);
        vm.OpenChangelogCommand.Execute(null);
        Assert.Equal(AppDocuments.ChangelogPath, mock.OpenedDocument);
    }

    [Fact]
    public void Godot_LeavesWindowsAndTheScreenFreeToSleep()
    {
        string? folder = AppContext.BaseDirectory;
        while (folder != null && !File.Exists(Path.Combine(folder, "LICENSE"))) folder = Path.GetDirectoryName(folder);
        string project = File.ReadAllText(Path.Combine(folder!, "src", "WonderBuild.Brain.Godot", "project.godot"));

        // The Godot editor drops settings it takes for defaults when it saves the project; both are deliberate.
        Assert.Contains("driver/driver.windows=\"Dummy\"", project);
        Assert.Contains("window/energy_saving/keep_screen_on=false", project);
    }
}
