using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Microsoft.VisualStudio.Shell;
using WonderBuild.Hands.Host.Brain;

namespace WonderBuild.Hands.VisualStudio;

public enum BrainHostKind
{
    Wpf,
    Godot,
}

/// <summary>
/// Tools > Options > WonderBuild > General: the counterparts of VS Code Hands' wb.* settings. Test-window isolation
/// (pipe name, Brain profile, automation agent) comes from environment variables instead: WB_HANDS_PIPE,
/// WB_BRAIN_PROFILE_ROOT, WB_AUTOMATION_PIPE and WB_AUTOMATION_AGENT.
/// </summary>
public sealed class HandsOptions : DialogPage
{
    [Category("App")]
    [DisplayName("App")]
    [Description("Which app Open Contrepoint App and Show or Open Contrepoint App (Ctrl+Alt+D) start.")]
    public BrainHostKind BrainHost { get; set; } = BrainHostKind.Wpf;

    [Category("App")]
    [DisplayName("Windows app (WPF) executable")]
    [Description("Path to the app (Contrepoint.Wpf.exe). Empty: the app installed with the extension, else the build in the repository the extension was built from.")]
    public string BrainExecutablePath { get; set; } = "";

    [Category("App")]
    [DisplayName("Open the Contrepoint app when Visual Studio starts")]
    [Description("Starts the Contrepoint app as soon as the extension is ready.")]
    public bool AutoLaunchBrain { get; set; }

    [Category("Cross-platform app (Godot)")]
    [DisplayName("Godot editor")]
    [Description("The Godot 4.8 .NET editor that runs the cross-platform app (Godot) from source. Empty: the GODOT environment variable.")]
    public string GodotEditorPath { get; set; } = "";

    [Category("Cross-platform app (Godot)")]
    [DisplayName("Godot project folder")]
    [Description("Folder of the cross-platform app (Godot) project (src/WonderBuild.Brain.Godot). Empty: the repository the extension was built from.")]
    public string GodotProjectPath { get; set; } = "";

    [Category("Cross-platform app (Godot)")]
    [DisplayName("Exported cross-platform app (Godot)")]
    [Description("An exported cross-platform app (Godot) exe (scripts/export-godot.ps1). When set and present it is used instead of running from source.")]
    public string GodotBrainExecutablePath { get; set; } = "";

    [Category("Workspace")]
    [DisplayName("Knowledge files")]
    [Description("More files for the Contrepoint app's workspace knowledge, relative to the workspace folder, separated by ';'. Sent to the app when Visual Studio connects to it.")]
    public string KnowledgeFiles { get; set; } = "";

    public BrainSettings ToBrainSettings() => new(
        BrainHost == BrainHostKind.Godot ? "godot" : "wpf",
        BrainExecutablePath, GodotEditorPath, GodotProjectPath, GodotBrainExecutablePath);

    /// <summary>The settings were saved (OK in Tools > Options, or a path picked for the app); raised on the UI thread.</summary>
    public event EventHandler? Saved;

    public override void SaveSettingsToStorage()
    {
        base.SaveSettingsToStorage();
        Saved?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<string> KnowledgeFileList() =>
        (KnowledgeFiles ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
}
