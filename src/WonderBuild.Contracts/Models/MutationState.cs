using System.Text.Json.Serialization;
using WonderBuild.Core.Attributes;

namespace WonderBuild.Core.Models;

/// <summary>
/// A change's state as views, saved history (<c>MutationOverlay.State</c>) and Hands (generated TypeScript) see it.
/// The engine works on <see cref="MutationLifecycleState"/>; <see cref="MutationStateMapper"/> maps between the two.
/// The values are persisted by name: never rename or remove one, only add.
/// </summary>
[GenerateTypeScript]
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MutationState
{
    Pending,     // Waiting in the queue (code may still be generating); lifecycle Pending or Ready
    Active,      // Armed: the editor shows the target and watches for the paste; lifecycle Armed
    Copied,      // Legacy armed sub-state (code on the clipboard); no longer set, still read from history; lifecycle Armed
    Applied,     // Applied in the editor, or marked done; lifecycle Applied
    Skipped,     // Discarded by the user; lifecycle Discarded
    Conflict,    // The target changed in the file, or an apply failed; lifecycle Conflict
    Error        // Code generation failed (Retry); not a lifecycle state, see MutationStateMapper
}
