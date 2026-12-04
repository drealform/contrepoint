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
}
