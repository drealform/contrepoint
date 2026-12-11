using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.Services;

/// <summary>A context a Quick Ask can send (docs/quick-ask.md).</summary>
public enum QuickAskSource
{
    Journal,
    Outline,
    HydratedFiles,
    Change,
    ChangeSet,

    /// <summary>One discovery call finds and reads the files the first question needs (docs/ask-context-modes.md, AC-6).</summary>
    FoundFiles,

    /// <summary>
    /// Only the question goes into the task's kept proxy chat, which already holds its context (docs/ask-context-modes.md,
    /// AC-3, AC-6). Exclusive: the other sources are not sent with it.
    /// </summary>
    ContinueChat,

    /// <summary>The architecture subsystem or Level 1 behavioral step opened from the Architecture tab.</summary>
    ArchNode,

    /// <summary>
    /// The node's map data (its project flow, flow in and out, call evidence, Level 0 links) when it is larger than
    /// <see cref="QuickAskContextBuilder.MapInlineMaxTokens"/>; a smaller map is sent inside <see cref="ArchNode"/>.
    /// </summary>
    ArchMap
}

/// <summary>What a Quick Ask was opened on: nothing, one change, the staged change set, or an Architecture DAG node.</summary>
public sealed record QuickAskSubject
{
    private QuickAskSubject(ScopedMutationId? change, bool isChangeSet, string? archNodeId = null)
    {
        Change = change;
        IsChangeSet = isChangeSet;
        ArchNodeId = archNodeId;
    }

    public ScopedMutationId? Change { get; }
    public bool IsChangeSet { get; }
    public string? ArchNodeId { get; }

    public static QuickAskSubject Nothing { get; } = new(null, false);
    public static QuickAskSubject WholeChangeSet { get; } = new(null, true);
    public static QuickAskSubject About(ScopedMutationId change) => new(change, false);
    public static QuickAskSubject AboutArchNode(string nodeId) =>
        new(null, false, string.IsNullOrWhiteSpace(nodeId) ? throw new ArgumentException("Architecture node ID is required.", nameof(nodeId)) : nodeId);
}

/// <summary>Whether a source can be sent now, why not, and what it holds (the window's hint).</summary>
/// <param name="IsTickedByDefault">
/// Whether the window ticks the source when it opens (if available). A window opened on an architecture node ticks only
/// the node and the journal: the scope-wide outline and the staged task are about something else.
/// </param>
public sealed record QuickAskSourceState(
    QuickAskSource Source, string Title, bool IsAvailable, string? UnavailableReason, string Description, bool IsTickedByDefault = true);

/// <summary>What the window is about, for its title (one line) and the line under it.</summary>
public sealed record QuickAskSubjectText(string Title, string? Detail);

/// <summary>A context block as sent: its heading, its text and its size.</summary>
public sealed record QuickAskBlock(QuickAskSource Source, string Title, string Text, int Tokens);

/// <summary>
/// The context a discovery call found for a question: the composed text (targeted outline, files, usage excerpts) and
/// the files read; else <see cref="FailureReason"/>.
/// </summary>
public sealed record QuickAskFoundFiles(string Context, IReadOnlyList<string> Files, string? FailureReason = null)
{
    public bool Succeeded => FailureReason == null;

    public static QuickAskFoundFiles Failed(string reason) => new(string.Empty, Array.Empty<string>(), reason);
}

/// <summary>An earlier question of the window's thread and its answer.</summary>
public sealed record QuickAskExchange(string Question, string Answer);

/// <summary>
/// Where Quick Ask's context comes from outside a run: the journal and the editor. The boundary to the editor and
/// history; <see cref="QuickAskContextBuilder"/> composes the blocks from it.
/// </summary>
public interface IQuickAskSources
{
    bool IsEditorConnected { get; }
    Task<string> GetJournalAsync(CancellationToken ct);

    /// <summary>The Phase 0 lean outline of the workspace, within the scope's folders (null: the whole workspace).</summary>
    Task<string> GetOutlineAsync(IReadOnlyList<string>? scopePatterns, CancellationToken ct);

    /// <summary>The files' current text, each under its path; files that cannot be read are left out.</summary>
    Task<string> ReadFilesAsync(IReadOnlyList<string> files, CancellationToken ct);

    /// <summary>The prompt of the task whose change set is staged (from its history record); null when there is none.</summary>
    Task<string?> GetStagedTaskPromptAsync(CancellationToken ct);

    /// <summary>
    /// Finds and reads the files <paramref name="question"/> needs: one discovery call on <paramref name="profile"/>
    /// (its discovery profile and effort, as for a task), logged as a Quick Ask call. Stores nothing. A failure is
    /// returned, never thrown; cancellation throws.
    /// </summary>
    Task<QuickAskFoundFiles> FindFilesAsync(
        string question, ModelProviderConfig profile, string? reasoningLevel, IReadOnlyList<string>? scopePatterns, CancellationToken ct);
}

/// <summary>Finds a model profile by name; null or an unknown name gives the app's active profile.</summary>
public interface IModelProfileCatalog
{
    ModelProviderConfig? Find(string? profileName);
}

/// <summary>The profiles saved in the user's settings.</summary>
public sealed class ModelProfileCatalog(IUserSettingsSource settingsSource) : IModelProfileCatalog
{
    private readonly IUserSettingsSource _settings = settingsSource ?? throw new ArgumentNullException(nameof(settingsSource));

    public ModelProviderConfig? Find(string? profileName)
    {
        var settings = RunSettings.Capture(_settings.Current);
        return settings.FindProfile(profileName) ?? settings.ActiveProfile;
    }
}
