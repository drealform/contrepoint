using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Components;

[GenViewModel]
public sealed partial class TaskTabViewModel : ViewModelBase
{
    public Guid Id { get; }
    public Guid SessionId { get; }
    public int Sequence { get; }
    public string Title { get; }
    public string? ActiveFilePath { get; }
    public DateTime StartedAtUtc { get; }
    public DateTime? CompletedAtUtc { get; }

    public PromptType PromptType { get; }

    private CelestialGraphTheme _timelineTheme = CelestialGraphTheme.CopernicanHeliocentric;

    public CelestialGraphTheme TimelineTheme
    {
        get => _timelineTheme;
        set
        {
            if (_timelineTheme == value) return;
            _timelineTheme = value;
            OnPropertyChanged(string.Empty);
        }
    }

    /// <summary>The plan the tab belongs to: its Plan tab (the planning call) or one of its tasks (docs/plan-feature.md, step 1.9f).</summary>
    public Guid? PlanId { get; }

    public bool IsInPlan => PlanId != null;

    /// <summary>The plan's own tab, where its group starts.</summary>
    public bool IsPlanHead => IsInPlan && PromptType == PromptType.Plan;

    /// <summary>A task of a plan: it shows a link back to its plan.</summary>
    public bool IsPlanMember => IsInPlan && PromptType != PromptType.Plan;

    /// <summary>The tab before this one is of the same plan, so the strip draws them as one group.</summary>
    [GenProp]
    private bool _continuesPlanGroup;

    /// <summary>The tab after this one is not of the same plan: the group's band ends here (with an end tick).</summary>
    [GenProp]
    [AlsoNotify(nameof(BridgesPlanGroupOverCommits))]
    private bool _endsPlanGroup;

    /// <summary>True when commit markers follow this tab inside an ongoing plan group, so the group's band bridges across them.</summary>
    public bool BridgesPlanGroupOverCommits => IsInPlan && !EndsPlanGroup && CommitsAfter.Count > 0;

    /// <summary>For a plan's own tab: its planned tasks' statuses in run order (null until known). Set by <c>PlanTabProgress</c>.</summary>
    [GenProp]
    [AlsoNotify(nameof(PlanCornerMarks))]
    [AlsoNotify(nameof(StatusGlyph))]
    [AlsoNotify(nameof(StatusColorHex))]
    [AlsoNotify(nameof(StateBadgeText))]
    [AlsoNotify(nameof(ProgressText))]
    private IReadOnlyList<PlanTaskStatus>? _planTaskStatuses;

    /// <summary>For a plan's own tab: the plan's state (null until known). Set by <c>PlanTabProgress</c>.</summary>
    [GenProp]
    [AlsoNotify(nameof(StatusGlyph))]
    [AlsoNotify(nameof(StatusColorHex))]
    [AlsoNotify(nameof(StateBadgeText))]
    private PlanState? _planState;

    /// <summary>
    /// For a plan task's tab: why its generated changes are stale (decision 43), one cause per line; null when they are
    /// not. Set by <c>PlanTabProgress</c>.
    /// </summary>
    [GenProp]
    [AlsoNotify(nameof(IsStale))]
    [AlsoNotify(nameof(StatusGlyph))]
    [AlsoNotify(nameof(StatusColorHex))]
    [AlsoNotify(nameof(StateBadgeText))]
    [AlsoNotify(nameof(HoverText))]
    private string? _staleReason;

    public bool IsStale => StaleReason != null;

    /// <summary>
    /// For a plan task's tab: this run is no longer its planned task's current run (the task ran again or was reset;
    /// its changes were dropped), so the strip mutes it. Set by <c>PlanTabProgress</c>.
    /// </summary>
    [GenProp]
    [AlsoNotify(nameof(StatusGlyph))]
    [AlsoNotify(nameof(StatusColorHex))]
    [AlsoNotify(nameof(StateBadgeText))]
    [AlsoNotify(nameof(HoverText))]
    private bool _isReplacedRun;

    /// <summary>
    /// Where the plan of a plan's own tab stands. The tab's run is only the planning call, which is done as soon as the
    /// plan is drafted; the tab shows the plan itself: still a draft, replaced by a revision, discarded, with work left, or done.
    /// </summary>
    private enum PlanStanding
    {
        Unknown,
        Draft,
        Replaced,
        Discarded,
        Unfinished,
        Done
    }

    private PlanStanding Standing
    {
        get
        {
            if (!IsPlanHead || Status != TaskRunStatus.Completed || PlanState is not { } state) return PlanStanding.Unknown;
            if (state == Core.History.PlanState.Corrected) return PlanStanding.Replaced;
            if (state == Core.History.PlanState.Discarded) return PlanStanding.Discarded;
            if (state == Core.History.PlanState.Draft) return PlanStanding.Draft;

            bool workLeft = false;
            foreach (var status in PlanTaskStatuses ?? Array.Empty<PlanTaskStatus>()) workLeft |= PlanRunState.IsOpen(status);
            return workLeft ? PlanStanding.Unfinished : PlanStanding.Done;
        }
    }

    /// <summary>The plan node's corners: a progress bead per planned task, a star where there is none.</summary>
    public IReadOnlyList<PlanCornerMark> PlanCornerMarks => PlanNodeDecorators.CornerMarks(PlanTaskStatuses, TimelineTheme);

    // Alternating topology: Odd = Top, Even = Bottom
    public bool IsTop => Sequence % 2 != 0;

    /// <summary>Task and Bug runs produce a change set; the others are consultations (a legacy Bug consultation reads as Ask).</summary>
    public bool IsTask => PromptTypes.IsTaskLike(PromptType);
    public bool IsConsultation => !IsTask;

    public string PromptTypeGlyph => PromptType switch
    {
        PromptType.Ask => "🕮",
        PromptType.Plan => "⬡",
        PromptType.Bug => SymbolGlyphs.Bug, // not ⋈: that reads as Dagaz, the focus walk
        _ => SymbolGlyphs.Task
    };

    public string PromptTypeBadge => PromptType switch
    {
        PromptType.Ask => "ASK",
        PromptType.Plan => "PLAN",
        PromptType.Bug => "BUG",
        _ => "TASK"
    };

    [GenProp]
    [AlsoNotify(nameof(ComplexityColorHex))]
    [AlsoNotify(nameof(ComplexityGlowHex))]
    [AlsoNotify(nameof(DecoratorColorHex))]
    [AlsoNotify(nameof(CoronaColorHex))]
    private string _challengeLevel = "Unloaded";

    public string TelemetryTitle => SemanticTitleGenerator.ExtractTelemetryTitle(Title);

    /// <summary>
    /// The badge under the node: applied / total changes for a task; for a plan's own tab, applied / (applied + open)
    /// tasks, so it reaches n / n exactly when the plan shows done. Completed is still open (decision 42: final, not yet
    /// applied); rejected, cancelled and dropped tasks are not counted. "—" when there is nothing to count.
    /// </summary>
    public string ProgressText => IsPlanHead && PlanTaskStatuses is { } statuses
        ? Progress(statuses.Count(s => s == PlanTaskStatus.Applied), statuses.Count(s => s == PlanTaskStatus.Applied || PlanRunState.IsOpen(s)))
        : Progress(MutationSummary.AppliedMutations, MutationSummary.TotalMutations);

    private static string Progress(int done, int total) => total <= 0 ? "—" : $"{done} / {total}";

    [GenProp]
    [AlsoNotify(nameof(StatusGlyph))]
    [AlsoNotify(nameof(StatusColorHex))]
    [AlsoNotify(nameof(StateBadgeText))]
    [AlsoNotify(nameof(IsRunning))]
    [AlsoNotify(nameof(HasNoChanges))]
    [AlsoNotify(nameof(HoverText))]
    private TaskRunStatus _status;

    [GenProp]
    [AlsoNotify(nameof(MutationProgressText))]
    [AlsoNotify(nameof(ProgressText))]
    [AlsoNotify(nameof(HasMutations))]
    [AlsoNotify(nameof(StateBadgeText))]
    [AlsoNotify(nameof(StatusGlyph))]
    [AlsoNotify(nameof(StatusColorHex))]
    [AlsoNotify(nameof(HasNoChanges))]
    [AlsoNotify(nameof(HoverText))]
    private TaskMutationSummary _mutationSummary;

    [GenProp]
    private bool _isSelected;

    // Tooltip: which profile, model and thinking level ran the task, and what it took.
    [GenProp]
    [AlsoNotify(nameof(HoverText))]
    private string _runDetails = string.Empty;

    /// <summary>
    /// The short SHA of the revert that undid the commit holding this run's changes (docs/workspace-commits.md); null
    /// when they are not reverted. Set by <c>SessionHistoryViewModel</c>.
    /// </summary>
    [GenProp]
    [AlsoNotify(nameof(IsCommitReverted))]
    [AlsoNotify(nameof(StateBadgeText))]
    [AlsoNotify(nameof(HoverText))]
    private string? _revertedByCommit;

    public bool IsCommitReverted => RevertedByCommit != null;

    /// <summary>The workspace commits drawn on the timeline right after this tab, oldest first.</summary>
    public ObservableCollection<CommitMarkerViewModel> CommitsAfter { get; } = new();

    /// <summary>The tab's tooltip: the stale causes first when it is stale, then the run details.</summary>
    public string HoverText => IsCommitReverted
        ? $"Reverted: the commit holding its changes was undone by {RevertedByCommit}"
          + (string.IsNullOrEmpty(RunDetails) ? string.Empty : Environment.NewLine + RunDetails)
        : IsReplacedRun
        ? "Replaced: no longer its plan task's current run (it ran again or was reset); its changes were dropped"
          + (string.IsNullOrEmpty(RunDetails) ? string.Empty : Environment.NewLine + RunDetails)
        : IsStale
        ? $"Stale: a task it depends on changed after it ran; Regenerate, or apply it anyway{Environment.NewLine}{StaleReason}"
          + (string.IsNullOrEmpty(RunDetails) ? string.Empty : Environment.NewLine + RunDetails)
        : HasNoChanges
        ? NoChangesHint + (string.IsNullOrEmpty(RunDetails) ? string.Empty : Environment.NewLine + RunDetails)
        : RunDetails;

    public const string NoChangesHint = "No changes: the run finished without changing any file. Check that this is what you expected.";

    public int AttachmentCount { get; }
    public bool HasAttachments => AttachmentCount > 0;
    public string AttachmentBadgeText => HasAttachments ? $"{SymbolGlyphs.Attached} {AttachmentCount}" : string.Empty;    

    public bool IsRunning => Status == TaskRunStatus.Running;
    public bool HasMutations => IsTask && MutationSummary.TotalMutations > 0;

    /// <summary>
    /// A Task or Bug run that finished without a single change. That can be right (the work was already done) or the
    /// model gave up, so the tab says so instead of showing a plain tick.
    /// </summary>
    public bool HasNoChanges => IsTask && Status == TaskRunStatus.Completed && MutationSummary.TotalMutations == 0;

    public string MutationProgressText => PromptType switch
    {
        PromptType.Task or PromptType.Bug => $"{MutationSummary.AppliedMutations}/{MutationSummary.TotalMutations}",
        PromptType.Ask => "ASK",
        PromptType.Plan => "PLAN",
        _ => $"{MutationSummary.AppliedMutations}/{MutationSummary.TotalMutations}"
    };

    public string StatusGlyph
    {
        get
        {
            if (Status == TaskRunStatus.Running) return "⟳";
            if (Status == TaskRunStatus.Failed) return "✕";
            if (Status is TaskRunStatus.Cancelled or TaskRunStatus.Interrupted) return SymbolGlyphs.Stop;
            if (IsReplacedRun) return "⊘";
            if (IsStale) return SymbolGlyphs.Stale;

            switch (Standing)
            {
                case PlanStanding.Replaced:
                case PlanStanding.Discarded: return "⊘";
                case PlanStanding.Draft: return "⚗"; // an alembic: the plan is still being worked out
                case PlanStanding.Unfinished: return "◐";
            }

            return PromptType switch
            {
                PromptType.Ask => Status == TaskRunStatus.Completed ? "✓" : "🕮",
                PromptType.Plan => Status == TaskRunStatus.Completed ? "✓" : "⬡",
                _ => MutationSummary.TotalMutations > 0
                    ? (MutationSummary.AppliedMutations == MutationSummary.TotalMutations ? "✓" :
                       MutationSummary.AppliedMutations > 0 ? "◐" : "◈")
                    : (Status == TaskRunStatus.Completed ? "∅" : "◈")
            };
        }
    }

    public string StateBadgeText
    {
        get
        {
            if (Status == TaskRunStatus.Running) return "ACTIVE";
            if (Status == TaskRunStatus.Failed) return "ERROR";
            if (Status is TaskRunStatus.Cancelled or TaskRunStatus.Interrupted) return "STOPPED";
            if (IsCommitReverted) return "REVERTED";
            if (IsReplacedRun) return "REPLACED";
            if (IsStale) return "STALE";

            switch (Standing)
            {
                case PlanStanding.Replaced: return "REPLACED";
                case PlanStanding.Discarded: return "DISCARDED";
                case PlanStanding.Draft: return "DRAFT";
                case PlanStanding.Unfinished: return "PARTIAL";
            }

            return PromptType switch
            {
                PromptType.Ask => Status == TaskRunStatus.Completed ? "DONE" : "ASK",
                PromptType.Plan => Status == TaskRunStatus.Completed ? "DONE" : "PLAN",
                _ => MutationSummary.TotalMutations > 0
                    ? (MutationSummary.AppliedMutations == MutationSummary.TotalMutations ? "DONE" :
                       MutationSummary.AppliedMutations > 0 ? "PARTIAL" : "LOADED")
                    : (Status == TaskRunStatus.Completed ? "NO CHANGES" : "READY")
            };
        }
    }

    public string StatusColorHex
    {
        get
        {
            var palette = CelestialThemePalette.GetTimelinePalette(TimelineTheme);
            if (Status == TaskRunStatus.Running) return palette.HighHex;
            if (Status == TaskRunStatus.Failed) return palette.FailedHex;
            if (Status is TaskRunStatus.Cancelled or TaskRunStatus.Interrupted || IsReplacedRun) return palette.MutedHex;
            if (IsStale) return palette.FailedHex;

            return Standing switch
            {
                PlanStanding.Replaced or PlanStanding.Discarded => palette.MutedHex,
                PlanStanding.Draft or PlanStanding.Unfinished => CelestialThemePalette.GetPlanPalette(TimelineTheme).AccentHex,
                _ => ResolveProgressColor(palette)
            };
        }
    }

    private string ResolveProgressColor(CelestialTimelinePalette palette)
    {
        var completed = Status == TaskRunStatus.Completed;
        if (PromptType == PromptType.Ask) return completed ? palette.AskHex : palette.MutedHex;
        if (PromptType == PromptType.Plan)
        {
            var plan = CelestialThemePalette.GetPlanPalette(TimelineTheme);
            return completed ? plan.AccentSoftHex : plan.AccentHex;
        }

        if (MutationSummary.TotalMutations == 0) return completed ? palette.ModerateHex : palette.TaskHex;
        if (MutationSummary.AppliedMutations == MutationSummary.TotalMutations) return palette.AppliedHex;
        return MutationSummary.AppliedMutations > 0 ? palette.HighHex : palette.ModerateHex;
    }

    public string ComplexityColorHex
    {
        get
        {
            var palette = CelestialThemePalette.GetTimelinePalette(TimelineTheme);
            return PromptType switch
            {
                PromptType.Ask => palette.AskHex,
                PromptType.Bug => palette.BugHex,
                PromptType.Plan => CelestialThemePalette.GetPlanPalette(TimelineTheme).AccentSoftHex,
                _ => ChallengeLevel.ToLowerInvariant() switch
                {
                    "trivial" or "low" => palette.LowHex,
                    "moderate" => palette.ModerateHex,
                    "high" => palette.HighHex,
                    "complex" => palette.ComplexHex,
                    _ => palette.TaskHex
                }
            };
        }
    }

    public string DecoratorColorHex => PromptType == PromptType.Plan
        ? CelestialThemePalette.GetPlanPalette(TimelineTheme).AccentHex
        : ComplexityColorHex;

    public string CoronaColorHex => ComplexityColorHex;

    public string ComplexityGlowHex => DecoratorColorHex;

    public TaskTabViewModel(TaskHeaderRecord header)
    {
        ArgumentNullException.ThrowIfNull(header);

        Id = header.Id;
        SessionId = header.SessionId;
        Sequence = header.Sequence;
        Title = header.Title;
        ActiveFilePath = header.ActiveFilePath;
        StartedAtUtc = header.StartedAtUtc;
        CompletedAtUtc = header.CompletedAtUtc;
        AttachmentCount = header.AttachmentCount;

        PromptType = RecordedPromptType.Of(header);
        PlanId = header.PlanId;

        _status = header.Status;
        _mutationSummary = header.MutationSummary;
        _challengeLevel = header.ChallengeLevel ?? "Unloaded";
        _runDetails = DescribeRun(header);
        CommitsAfter.CollectionChanged += (_, _) => OnPropertyChanged(nameof(BridgesPlanGroupOverCommits));
    }

    public static string DescribeRun(TaskHeaderRecord header)
    {
        ArgumentNullException.ThrowIfNull(header);

        var lines = new System.Collections.Generic.List<string>(3);
        if (!string.IsNullOrWhiteSpace(header.ProfileName) || !string.IsNullOrWhiteSpace(header.ModelName))
        {
            string model = string.IsNullOrWhiteSpace(header.ModelName) ? string.Empty : $" ({header.ModelName})";
            lines.Add($"Profile: {header.ProfileName ?? "—"}{model}");
        }
        if (!string.IsNullOrWhiteSpace(header.ReasoningLevel))
        {
            lines.Add($"Thinking: {header.ReasoningLevel}");
        }
        if (TaskScopeFormatter.DescribeNames(header.ScopeNames) is { } scope)
        {
            lines.Add($"Scope: {scope}");
        }

        var cost = new System.Collections.Generic.List<string>(2);
        if (header.DurationMs is > 0) cost.Add($"{header.DurationMs.Value / 1000.0:0.0} s");
        if (header.TotalTokens > 0) cost.Add($"{header.TotalTokens:N0} tokens");
        if (cost.Count > 0) lines.Add(string.Join(" · ", cost));

        return string.Join(Environment.NewLine, lines);
    }

    public TaskTabViewModel(TaskRecord task) : this(ToHeader(task))
    {
    }

    private static TaskHeaderRecord ToHeader(TaskRecord task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task.ToHeaderRecord();
    }

    public void RefreshDecorators()
    {
        OnPropertyChanged(string.Empty);
    }    
}
