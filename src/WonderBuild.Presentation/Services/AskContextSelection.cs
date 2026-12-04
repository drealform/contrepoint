using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// What an Ask in each context mode is given, and whether it can run now (docs/ask-context-modes.md, AC-1, AC-7).
/// The engine fails the Ask with its own error when the files are empty or the editor is disconnected.
/// </summary>
public static class AskContextSelection
{
    public const string NoFiles = "The selected task read no files.";
    public const string NoEditor = "The editor is not connected.";
    public const string NoChat = "The selected task has no kept proxy chat.";
    public const string NoProfile = "No model profile is set up.";

    /// <summary>
    /// The selected task's files: its run's reported hydration files when there are any, else its change set's (a task
    /// restored from history), else none.
    /// </summary>
    public static IReadOnlyList<string> SelectedTaskFiles(RunDisplayState display, ChangeSet? changeSet)
    {
        ArgumentNullException.ThrowIfNull(display);
        if (display.HasHydrationFiles && display.HydrationFiles.Count > 0) return display.HydrationFiles;
        return changeSet?.HydratedFiles is { Count: > 0 } files ? files : Array.Empty<string>();
    }

    /// <summary>Why the selected task's context cannot be sent now; null when it can.</summary>
    public static string? UnavailableReason(IReadOnlyList<string> files, bool editorConnected)
    {
        ArgumentNullException.ThrowIfNull(files);
        return files.Count == 0 ? NoFiles : !editorConnected ? NoEditor : null;
    }

    /// <summary>Why own hydration cannot run now; null when it can.</summary>
    public static string? OwnHydrationUnavailableReason(bool editorConnected) => editorConnected ? null : NoEditor;

    /// <summary>
    /// The selected task's proxy chat (AC-3, AC-4): its run's latest planning or Ask chat (a task that just ran, or an
    /// Ask, so a follow-up Ask continues the same chat), else its change set's planning chat (a task restored from
    /// history), else none. Phase 2 chats (with a change key) are Quick Ask's, per change.
    /// </summary>
    public static KeptChatHandle? SelectedTaskChat(RunDisplayState display, ChangeSet? changeSet)
    {
        ArgumentNullException.ThrowIfNull(display);
        return display.KeptChats.LastOrDefault(c => c.ChangeKey == null)
            ?? changeSet?.KeptChats?.LastOrDefault(c => c.ChangeKey == null);
    }

    /// <summary>Why the selected task's chat cannot be continued on <paramref name="profile"/> (the Ask's); null when it can.</summary>
    public static string? ContinueChatUnavailableReason(KeptChatHandle? chat, ModelProviderConfig? profile) =>
        chat == null ? NoChat
        : profile == null ? NoProfile
        : ChatContinuation.UnavailableReason(chat, profile);

    /// <summary>The request for an Ask in <paramref name="mode"/>; null (the outline, as before) for the outline.</summary>
    public static AskContextRequest? RequestFor(AskContextMode mode, IReadOnlyList<string> selectedTaskFiles, KeptChatHandle? selectedTaskChat = null) => mode switch
    {
        AskContextMode.Outline => null,
        AskContextMode.SelectedTaskContext => new AskContextRequest(mode, selectedTaskFiles.ToArray()),
        AskContextMode.OwnHydration => new AskContextRequest(mode, Array.Empty<string>()),
        AskContextMode.ContinueChat => new AskContextRequest(mode, Array.Empty<string>(), selectedTaskChat),
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown Ask context mode.")
    };
}
