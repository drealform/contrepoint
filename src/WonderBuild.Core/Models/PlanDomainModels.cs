using System;
using System.Collections.Generic;
using WonderBuild.Core.Llm;

namespace WonderBuild.Core.Models;

public sealed record PlanChallenge(
    string Category,
    string Description,
    string Severity
);

public sealed record MutationTarget(
    string Id,
    string FilePath,
    string Description, // Replaced BlockDescription
    string TargetSymbol,
    MutationAction Action,
    string SearchAnchor,
    string ChallengeLevel = "Moderate",
    int ExecutionOrder = 1,
    IReadOnlyList<string>? DependsOn = null,
    IReadOnlyList<string>? Provides = null,
    IReadOnlyList<string>? Consumes = null,
    MutationKind? Kind = null
);

public sealed record PlanAlternative(
    string Id,
    string Title,
    string Description,
    bool IsRecommended,
    IReadOnlyList<MutationTarget> Targets
);

public sealed record ChangeSet(
    string ChallengeLevel,
    string ArchitecturalNotes,
    bool HasIncompleteContext,
    string MissingFilesSummary,
    IReadOnlyList<PlanChallenge> Challenges,
    IReadOnlyList<PlanAlternative> Alternatives,
    IReadOnlyList<MutationTarget> DirectTargets,
    IReadOnlyList<string>? HydratedFiles = null,

    // The proxy chats the gateway kept for the run (docs/ask-context-modes.md): the last per scoped change. Null in
    // history saved before they were kept and for a run that kept none.
    IReadOnlyList<KeptChatHandle>? KeptChats = null,

    // The change baselines of the target files (docs/ubiquitous_language_dictionary.md). Null in history saved before
    // they were kept and while the run has not finished.
    IReadOnlyList<FileBaseline>? FileBaselines = null,

    // Target files outside the folder scope or pinned architecture nodes the run was given (the open editor file and
    // attachments excepted): their changes are made and shown with a muted "outside the scope" hint, never blocked.
    // Null when the run had no scope (and in history saved before it was kept).
    IReadOnlyList<string>? OutOfScopeFiles = null
);
