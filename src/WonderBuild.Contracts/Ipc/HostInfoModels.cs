using System.Text.Json;
using System.Text.Json.Serialization;
using WonderBuild.Core.Attributes;

namespace WonderBuild.Core.Ipc;

/// <summary>
/// The editor Hands runs in and what it can do. The Brain asks for it with <c>host/getInfo</c> right after connecting;
/// a Hands that predates the request is taken to be VS Code with everything supported.
/// </summary>
/// <param name="HostKind">Editor family: "vscode", "cursor", "windsurf", "vscodium", "visualstudio", "rider", "neovim", ...</param>
/// <param name="HostName">The editor's own name for display, e.g. "Visual Studio Code".</param>
/// <param name="HostVersion">The editor's version.</param>
/// <param name="HandsVersion">The Hands extension's version.</param>
/// <param name="ProtocolVersion">The Hands protocol revision (<see cref="HandsProtocol.Version"/> when both sides match).</param>
/// <param name="Pid">The process Hands runs in (for VS Code, the extension host).</param>
/// <param name="WorkspaceName">The editor's workspace name, if it has one.</param>
/// <param name="WorkspaceRoots">Absolute paths of the open workspace folders.</param>
/// <param name="Capabilities">What the editor can do.</param>
/// <param name="Keys">The editor's own keys for pasting, saving and deleting, shown in the app's hints; null (or any
/// key left out) means the usual keys of the app's OS.</param>
[GenerateTypeScript]
public sealed record HostInfoPayload(
    [property: JsonPropertyName("hostKind")] string HostKind,
    [property: JsonPropertyName("hostName")] string HostName,
    [property: JsonPropertyName("hostVersion")] string HostVersion,
    [property: JsonPropertyName("handsVersion")] string HandsVersion,
    [property: JsonPropertyName("protocolVersion")] int ProtocolVersion,
    [property: JsonPropertyName("pid")] int Pid,
    [property: JsonPropertyName("workspaceName")] string? WorkspaceName,
    [property: JsonPropertyName("workspaceRoots")] IReadOnlyList<string> WorkspaceRoots,
    [property: JsonPropertyName("capabilities")] HostCapabilities Capabilities,
    [property: JsonPropertyName("keys")] EditorKeys? Keys = null
);

/// <summary>
/// What the user presses in the editor to paste, save and delete, as the app's hints name it ("p", ":w"). Read
/// leniently: anything that is not an object of short one-line strings is dropped key by key (see <see cref="Clean"/>),
/// so a wrong value never fails the host info it came with.
/// </summary>
[GenerateTypeScript]
[JsonConverter(typeof(EditorKeysConverter))]
public sealed record EditorKeys(
    [property: JsonPropertyName("paste")] string? Paste = null,
    [property: JsonPropertyName("save")] string? Save = null,
    [property: JsonPropertyName("delete")] string? Delete = null)
{
    /// <summary>The longest key text shown; longer text is dropped as not a key.</summary>
    public const int MaxLength = 20;

    /// <summary>The key text trimmed, or null when it is empty, too long or holds control characters.</summary>
    public static string? Clean(string? key)
    {
        string? trimmed = key?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed!.Length > MaxLength) return null;
        foreach (char c in trimmed)
        {
            if (char.IsControl(c)) return null;
        }
        return trimmed;
    }

    /// <summary>The keys as read from JSON: each cleaned, and null when none is left.</summary>
    public static EditorKeys? From(string? paste, string? save, string? delete)
    {
        var keys = new EditorKeys(Clean(paste), Clean(save), Clean(delete));
        return keys.Paste == null && keys.Save == null && keys.Delete == null ? null : keys;
    }
}

/// <summary>Reads <see cref="EditorKeys"/> without ever throwing on its shape: a non-object or a non-string key is left out.</summary>
public sealed class EditorKeysConverter : JsonConverter<EditorKeys?>
{
    public override bool HandleNull => true;

    public override EditorKeys? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return null;
        }

        using var document = JsonDocument.ParseValue(ref reader);
        string? Key(string name) =>
            document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return EditorKeys.From(Key("paste"), Key("save"), Key("delete"));
    }

    public override void Write(Utf8JsonWriter writer, EditorKeys? value, JsonSerializerOptions options)
    {
        if (value == null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartObject();
        if (value.Paste != null) writer.WriteString("paste", value.Paste);
        if (value.Save != null) writer.WriteString("save", value.Save);
        if (value.Delete != null) writer.WriteString("delete", value.Delete);
        writer.WriteEndObject();
    }
}

/// <summary>
/// What the Brain says about itself in <c>host/getInfo</c> (optional parameters: a Brain from before them sends none,
/// and a Hands from before them ignores them). Hands compares the versions with its own and offers to reopen an app
/// older than the extension.
/// </summary>
/// <param name="AppVersion">The app's version, e.g. "0.9.1".</param>
/// <param name="ProtocolVersion">The Hands protocol revision the app speaks (<see cref="HandsProtocol.Version"/>).</param>
/// <param name="AppPid">The app's process, so Hands can wait for it to exit before starting the app again.</param>
[GenerateTypeScript]
public sealed record HostInfoRequest(
    [property: JsonPropertyName("appVersion")] string? AppVersion,
    [property: JsonPropertyName("protocolVersion")] int? ProtocolVersion,
    [property: JsonPropertyName("appPid")] int? AppPid
);

/// <summary>Editor features the Brain may rely on. A missing feature hides or replaces the Brain UI that needs it.</summary>
/// <param name="Decorations">Highlights the armed change in the editor.</param>
/// <param name="DiffView">Shows a commit's changes in a diff view (<c>scm/showCommitChanges</c>).</param>
/// <param name="ReliableSaveSignal">A save means the user saved, so saving the armed file marks the change applied.
/// False where the editor saves on its own (auto-save on focus loss).</param>
/// <param name="ProblemsPush">Pushes problem counts (<c>workspace/problemsChanged</c>) without being asked.</param>
/// <param name="DiagnosticsForUnopenedFiles">Reports diagnostics for files that are not open in the editor.</param>
/// <param name="WindowReload">Accepts <c>window/reload</c> (automation windows only).</param>
/// <param name="ClipboardPaste">Arm &amp; Locate puts the change on the clipboard for the user to paste.</param>
[GenerateTypeScript]
public sealed record HostCapabilities(
    [property: JsonPropertyName("decorations")] bool Decorations,
    [property: JsonPropertyName("diffView")] bool DiffView,
    [property: JsonPropertyName("reliableSaveSignal")] bool ReliableSaveSignal,
    [property: JsonPropertyName("problemsPush")] bool ProblemsPush,
    [property: JsonPropertyName("diagnosticsForUnopenedFiles")] bool DiagnosticsForUnopenedFiles,
    [property: JsonPropertyName("windowReload")] bool WindowReload,
    [property: JsonPropertyName("clipboardPaste")] bool ClipboardPaste
);

public static class HandsProtocol
{
    /// <summary>
    /// The Hands protocol revision this Brain speaks. 0 is a Hands without <c>host/getInfo</c>; 1 adds it. Raise it when
    /// a change needs both sides updated, and keep the Brain working with the older revision where it can.
    /// </summary>
    public const int Version = 1;

    /// <summary>
    /// What the Brain assumes about a Hands that does not answer <c>host/getInfo</c>: the VS Code extension from before
    /// the request, with every feature (window reload is only ever offered by automation windows, so it stays off).
    /// </summary>
    public static HostInfoPayload LegacyVsCodeHost { get; } = new(
        HostKind: "vscode",
        HostName: "VS Code",
        HostVersion: string.Empty,
        HandsVersion: string.Empty,
        ProtocolVersion: 0,
        Pid: 0,
        WorkspaceName: null,
        WorkspaceRoots: Array.Empty<string>(),
        Capabilities: new HostCapabilities(
            Decorations: true,
            DiffView: true,
            ReliableSaveSignal: true,
            ProblemsPush: true,
            DiagnosticsForUnopenedFiles: true,
            WindowReload: false,
            ClipboardPaste: true));
}
