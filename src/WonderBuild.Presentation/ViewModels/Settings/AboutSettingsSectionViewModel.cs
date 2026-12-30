using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using Serilog;
using WonderBuild.Core;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Audio.Phonon;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.ViewModels.Settings;

[GenViewModel]
public sealed partial class AboutSettingsSectionViewModel : ViewModelBase, ISettingsSectionViewModel
{
    private readonly IExternalBrowserService _browserService;

    public string SectionTitle => "About";

    public string AppVersion => BuildInfo.GetVersion();
    public string BuildTimestamp => BuildInfo.GetBuildTimestamp();
    public string FullVersionDisplay => BuildInfo.GetDisplayString("Contrepoint");

    /// <summary>Short brand tagline aligned with the manifesto; both shells show this text.</summary>
    public string Tagline => "A hands-on AI workbench for deliberate software craft and flow";

    /// <summary>The manifesto (docs/manifesto.md) condensed to one paragraph; both shells show this text.</summary>
    public string ManifestoSummary =>
        "Contrepoint exists for the builder who refuses to be evicted from their own craft. " +
        "It is shaped around the conditions of flow: small vertical slices, one clear horizon, short turns and no chat noise. " +
        "The model carries the plumbing and the syntax drag; you keep the shaping and the decisions, " +
        "and paste each change yourself. " +
        "It gives up a little raw speed rather than pay for it in cognitive debt: you understand what you built, because you built it.";

    /// <summary>No warranty and no guaranteed support (docs/manual.md, section 8); both shells show this text.</summary>
    public string Disclaimer =>
        "Provided as is, without warranty of any kind; you use it at your own risk. " +
        "It changes, replaces and deletes files in your workspace, so data loss is possible: keep your work in version control " +
        "and review every change before you apply or commit it. " +
        "Bug fixes, updates and support are not guaranteed. Pay what you want (suggested $15; $0 is fine). A payment gets you a licence key for your copy; " +
        "it does not buy support or guaranteed fixes and updates. This does not affect any rights you have by law as a consumer. " +
        "Charges from your model provider are between you and that provider. The licence sets the full terms.";

    /// <summary>INVARIANT: the first line of the repository's LICENSE file, word for word (pinned by a test).</summary>
    public const string RequiredNotice = "Required Notice: Copyright (c) 2026 drealform (https://github.com/drealform)";

    public const string LicenceUrl = "https://polyformproject.org/licenses/shield/1.0.0";

    /// <summary>The licence and its Required Notice, which every copy must carry; both shells show this text.</summary>
    public string LicenceText => $"Licensed under the PolyForm Shield License 1.0.0 ({LicenceUrl}). {RequiredNotice}";

    /// <summary>What's new in this version, from the shipped CHANGELOG.md; null when it cannot be read.</summary>
    private readonly Lazy<WhatsNew?> _whatsNew = new(() => WhatsNew.Load(AppDocuments.ChangelogPath, BuildInfo.GetVersion()));

    public bool HasWhatsNew => _whatsNew.Value != null;
    public string WhatsNewTitle => $"What's new in {_whatsNew.Value?.Version}";
    public string WhatsNewText => _whatsNew.Value?.Text ?? "";

    public ObservableCollection<ThirdPartyLibraryInfo> Libraries { get; }

    public AboutSettingsSectionViewModel(IExternalBrowserService? browserService = null)
    {
        _browserService = browserService ?? new SafeExternalBrowserService();
        Libraries = new ObservableCollection<ThirdPartyLibraryInfo>(GetDefaultLibraries());
    }

    [GenCommand(Name = "OpenUrlCommand")]
    public void OpenUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        _browserService.OpenUrl(url);
    }

    [GenCommand(Name = "OpenManifestoCommand")]
    public void OpenManifesto() => OpenDocument(AppDocuments.ManifestoPath);

    [GenCommand(Name = "OpenManualCommand")]
    public void OpenManual() => OpenDocument(AppDocuments.ManualPath);

    [GenCommand(Name = "OpenReferenceCommand")]
    public void OpenReference() => OpenDocument(AppDocuments.ReferencePath);

    [GenCommand(Name = "OpenChangelogCommand")]
    public void OpenChangelog() => OpenDocument(AppDocuments.ChangelogPath);

    /// <summary>Opens a shipped document; when it cannot be opened (no app for .md), shows its folder instead.</summary>
    private void OpenDocument(string path)
    {
        try
        {
            _browserService.OpenDocument(path);
        }
        catch (Exception ex) when (IsShellFailure(ex))
        {
            Log.Warning(ex, "[About] Could not open {Document}; opening its folder instead.", path);
            try
            {
                _browserService.OpenFolder(AppDocuments.Folder);
            }
            catch (Exception folderEx) when (IsShellFailure(folderEx))
            {
                Log.Warning(folderEx, "[About] Could not open the documents folder {Folder}.", AppDocuments.Folder);
            }
        }
    }

    private static bool IsShellFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception;

    public void LoadFrom(UserSettings settings)
    {
    }

    public void SaveTo(UserSettings settings)
    {
    }

    public void ResetToDefaults()
    {
    }

    // Only what ships with the app (build-time tools such as Roslyn are left out), most used first: the model clients
    // every run goes through, the store, the graphs, then the supporting pieces and dictation. The Godot Brain puts
    // Godot Engine above these. THIRD-PARTY-NOTICES.md has the full list with copyrights.
    private static IReadOnlyList<ThirdPartyLibraryInfo> GetDefaultLibraries() =>
    [
        new("Microsoft.Extensions.AI", "11.1.0", "MIT", "Standardized abstractions and middleware for Generative AI and LLM client pipelines.", "https://github.com/dotnet/extensions"),
        new("OpenAI .NET SDK", "2.15.0", "MIT", "Official .NET client library for OpenAI and compatible REST inference endpoints.", "https://github.com/openai/openai-dotnet"),
        new("Anthropic .NET SDK", "13.25.0", "Apache-2.0", "Official .NET client library for the Anthropic API (Claude models).", "https://github.com/anthropics/anthropic-sdk-csharp"),
        new("LiteDB", "5.0.21", "MIT", "Embedded serverless NoSQL document database with ACID transactions and BSON storage.", "https://github.com/mbdavid/LiteDB"),
        new("QuikGraph", "2.5.0", "MS-PL", "Generic directed and undirected graph data structures and graph algorithms for .NET (SharpGraph).", "https://github.com/KeRNeLith/QuikGraph"),
        new("GraphShape", "1.2.1", "MS-PL", "Graph layout framework based on Graph# providing layout and overlap removal algorithms.", "https://github.com/KeRNeLith/GraphShape"),
        new("ColorCode.Core", "2.0.15", "MIT", "Source code colorizer and syntax highlighting engine for rich text presentation.", "https://github.com/CommunityToolkit/ColorCode-Universal"),
        new("Serilog", "4.4.2", "Apache-2.0", "High-performance structured diagnostic logging framework for .NET applications.", "https://serilog.net/"),
        new("Riok.Mapperly", "4.3.1", "Apache-2.0", "Compile-time source generator for zero-allocation object-to-object mapping.", "https://mapperly.riok.app/"),
        new("Whisper.net", "1.9.6", "MIT", "On-device prompt dictation for WPF and Godot, running whisper.cpp (MIT, the ggml authors) as its native speech-recognition library.", "https://github.com/sandrohanea/whisper.net"),
        new("Whisper Base model (OpenAI)", "base (ggml)", "MIT", "Speech-recognition model for dictation, downloaded on first use in whisper.cpp's ggml format.", "https://github.com/openai/whisper"),
        new("Phonon", PhononFiles.Version, "Apache-2.0", "Local English voice for reading aloud: the ptts program and the Phonon 31M model, downloaded only when you install it.", "https://github.com/gradium-ai/xn-ptts"),
        new("NAudio", "2.4.0", "MIT", "Audio library for .NET: microphone capture (WASAPI) for prompt dictation, and the cross-platform app's sounds on Windows.", "https://github.com/naudio/NAudio")
    ];
}
