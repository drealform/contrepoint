using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Models;
using WonderBuild.Core.Plans;

namespace WonderBuild.Core.History;

/// <summary>The journal text a compaction would summarise, and the task runs it covers.</summary>
public sealed record JournalCompactionSource(string Text, IReadOnlyList<Guid> TaskIds);

/// <summary>
/// The H0 conversation journal: the session's last finished task runs, as text for the next prompt. A plan counts as one
/// slot (its request, approach and task list, then its task runs), so a long plan does not push out the rest. Runs a
/// compaction covered are left out; its summary comes first.
/// </summary>
public sealed class ConversationJournalCoordinator
{
    public const int DefaultMaxSlots = 10;

    private const string Header = "=== PRIOR SESSION CONVERSATION HISTORY ===";
    private const string Footer = "==========================================";
    private const int MaxPlannedTaskLines = 15;

    /// <summary>What the journal adds to a stale plan task's status, in the app's words (the task's stale tooltip).</summary>
    public const string StaleMark = "stale: a task it needs changed after it ran";

    /// <summary>What the journal says of a plan never approved, in place of its approach and tasks.</summary>
    public const string DraftNotApprovedLine = "Draft, not approved: not a template for a new plan.";

    /// <summary>What the journal says of a draft the user discarded.</summary>
    public const string DiscardedLine = "Discarded by the user.";

    private readonly ISessionRepository _repository;
    private readonly SessionHistoryService _historyService;
    private readonly int _maxTurns;

    public ConversationJournalCoordinator(
        ISessionRepository repository,
        SessionHistoryService historyService,
        int maxTurns = DefaultMaxSlots)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _historyService = historyService ?? throw new ArgumentNullException(nameof(historyService));
        _maxTurns = Math.Max(1, maxTurns);
    }

    public async Task<string> BuildCurrentSessionJournalAsync(CancellationToken ct = default)
    {
        var session = _historyService.ActiveSession;
        if (session == null) return string.Empty;

        return await BuildJournalAsync(session.Id, ct);
    }

    public async Task<string> BuildJournalAsync(Guid sessionId, CancellationToken ct = default)
    {
        var compaction = (await _repository.GetSessionAsync(sessionId, ct))?.JournalCompaction;
        var slots = await LoadSlotsAsync(sessionId, compaction, ct);

        // Bound to the last N slots to avoid unbounded token inflation
        var recent = slots.Count > _maxTurns ? slots.Skip(slots.Count - _maxTurns).ToList() : slots;
        bool hasSummary = !string.IsNullOrWhiteSpace(compaction?.Summary);
        if (recent.Count == 0 && !hasSummary) return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine(Header);
        if (hasSummary)
        {
            sb.AppendLine("[Compacted earlier history - summary]");
            sb.AppendLine(compaction!.Summary.Trim());
            if (recent.Count > 0) sb.AppendLine();
        }

        await AppendSlotsAsync(sb, recent, ct);
        sb.Append(Footer);
        return sb.ToString();
    }

    /// <summary>
    /// What a compaction would summarise: the earlier summary, if any, and every slot not compacted yet except the latest,
    /// which stays as it is (with its code) for "fix what you just did" follow-ups. Null when there is nothing to compact.
    /// </summary>
    public async Task<JournalCompactionSource?> BuildCompactionSourceAsync(Guid sessionId, CancellationToken ct = default)
    {
        var compaction = (await _repository.GetSessionAsync(sessionId, ct))?.JournalCompaction;
        var slots = await LoadSlotsAsync(sessionId, compaction, ct);
        if (slots.Count < 2) return null;

        var older = slots.Take(slots.Count - 1).ToList();
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(compaction?.Summary))
        {
            sb.AppendLine("=== EARLIER SUMMARY (merge it in) ===");
            sb.AppendLine(compaction.Summary.Trim());
            sb.AppendLine();
        }

        sb.AppendLine(Header);
        await AppendSlotsAsync(sb, older, ct);
        sb.Append(Footer);
        return new JournalCompactionSource(sb.ToString(), older.SelectMany(s => s.Tasks).Select(t => t.Id).ToList());
    }

    /// <summary>One journal slot: a standalone task run, or a plan with the runs of it that finished.</summary>
    private sealed record JournalSlot(PlanRecord? Plan, IReadOnlyList<TaskRecord> Tasks)
    {
        public int LastSequence => Tasks.Max(t => t.Sequence);
    }

    private async Task<List<JournalSlot>> LoadSlotsAsync(Guid sessionId, JournalCompaction? compaction, CancellationToken ct)
    {
        var compacted = new HashSet<Guid>(compaction?.TaskIds ?? Array.Empty<Guid>());

        // Only include completed, failed, or interrupted tasks (exclude current in-flight task)
        var finished = (await _repository.ListTasksAsync(sessionId, ct))
            .Where(t => t.Status is TaskRunStatus.Completed or TaskRunStatus.Failed or TaskRunStatus.Interrupted)
            .Where(t => !compacted.Contains(t.Id))
            .OrderBy(t => t.Sequence)
            .ToList();
        if (finished.Count == 0) return new List<JournalSlot>();

        var plans = finished.Any(t => t.PlanId != null)
            ? (await _repository.ListPlansAsync(sessionId, ct)).ToDictionary(p => p.Id)
            : new Dictionary<Guid, PlanRecord>();

        var slots = new List<JournalSlot>();
        foreach (var group in finished.GroupBy(t => t.PlanId is { } id && plans.ContainsKey(id) ? id : (Guid?)null))
        {
            if (group.Key is { } planId) slots.Add(new JournalSlot(plans[planId], group.ToList()));
            else slots.AddRange(group.Select(t => new JournalSlot(null, new[] { t })));
        }

        return slots.OrderBy(s => s.LastSequence).ToList();
    }

    private async Task AppendSlotsAsync(StringBuilder sb, IReadOnlyList<JournalSlot> slots, CancellationToken ct)
    {
        // Follow-ups usually concern the latest work: its code and answer get more room than older turns.
        var runs = slots.SelectMany(s => s.Tasks).Where(t => !PlanTaskRecords.IsPlanningCall(t)).OrderBy(t => t.Sequence).ToList();
        var latestCodeTask = runs.LastOrDefault(t => !IsConsultation(t));
        var latestConsultation = runs.LastOrDefault(IsConsultation);

        for (int i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            if (slot.Plan is { } plan)
            {
                AppendPlan(sb, plan, slot.Tasks);
                foreach (var task in slot.Tasks.Where(t => !PlanTaskRecords.IsPlanningCall(t)))
                {
                    sb.AppendLine();
                    await AppendTaskAsync(sb, task, latestCodeTask, latestConsultation, ct);
                }
            }
            else
            {
                await AppendTaskAsync(sb, slot.Tasks[0], latestCodeTask, latestConsultation, ct);
            }

            if (i < slots.Count - 1)
            {
                sb.AppendLine();
            }
        }
    }

    /// <summary>The plan as the user and the model see it: the request, the approach and the tasks with where each stands.</summary>
    private static void AppendPlan(StringBuilder sb, PlanRecord plan, IReadOnlyList<TaskRecord> runs)
    {
        var tasks = plan.Tasks ?? Array.Empty<PlannedTask>();
        int applied = tasks.Count(t => t.Status == PlanTaskStatus.Applied);
        sb.AppendLine($"[Plan - {plan.State} - {applied}/{tasks.Count} tasks applied]");

        var planningCall = runs.FirstOrDefault(PlanTaskRecords.IsPlanningCall);
        string request = planningCall != null ? JournalPrompt(planningCall) : string.Empty;
        sb.AppendLine($"User Request: {(string.IsNullOrWhiteSpace(request) ? plan.Goal : request)}");

        if (plan.State == PlanState.Corrected)
        {
            sb.AppendLine("Superseded by a revised plan.");
            return;
        }

        // INVARIANT: a plan that was never approved is its request alone. Written in full, a new Plan in the same session
        // took the old draft as its template (2026-12-18: four tasks and their titles copied). A re-plan gets the plan it
        // revises explicitly (PlanRevision), so nothing needs it here.
        if (plan.State is PlanState.Draft or PlanState.Discarded)
        {
            sb.AppendLine(plan.State == PlanState.Draft ? DraftNotApprovedLine : DiscardedLine);
            return;
        }

        if (!string.IsNullOrWhiteSpace(plan.Approach)) sb.AppendLine($"Approach: {ExtractExecutiveSummary(plan.Approach, 300)}");
        if (tasks.Count == 0) return;

        sb.AppendLine("Planned tasks:");
        // Numbered by position from 1, as the app and the earlier tasks' changes (PredecessorDeltaPrompt) number them;
        // Order counts from 0.
        int number = 0;
        foreach (var task in tasks.OrderBy(t => t.Order).Take(MaxPlannedTaskLines))
        {
            string title = !string.IsNullOrWhiteSpace(task.Title) ? task.Title : ExtractExecutiveSummary(task.Prompt, 120);
            // A stale task reads as the app shows it: its generated changes no longer match a task it needs.
            string status = PlanRunState.IsStale(task) ? $"{task.Status}, {StaleMark}" : task.Status.ToString();
            sb.AppendLine($"- {++number}. {title} [{status}]");
        }
        if (tasks.Count > MaxPlannedTaskLines) sb.AppendLine($"- (+{tasks.Count - MaxPlannedTaskLines} more)");
    }

    private async Task AppendTaskAsync(
        StringBuilder sb, TaskRecord task, TaskRecord? latestCodeTask, TaskRecord? latestConsultation, CancellationToken ct)
    {
        if (!IsConsultation(task))
        {
            sb.AppendLine($"[Task #{task.Sequence} - {task.Status}]");
            sb.AppendLine($"User Prompt: {JournalPrompt(task)}");

            AppendCodeTask(sb, task, includeCode: task == latestCodeTask);
            return;
        }

        sb.AppendLine($"[Task #{task.Sequence} - {task.PromptType} - {task.Status}]");
        sb.AppendLine($"User Query: {JournalPrompt(task)}");

        // A planning call whose plan is gone: its answer is the plan's JSON, which says nothing as a summary.
        if (PlanTaskRecords.IsPlanningCall(task))
        {
            sb.AppendLine($"Response Summary: {task.Title} (plan no longer in history)");
            return;
        }

        string responseSummary = task.Title;

        if (!string.IsNullOrWhiteSpace(task.GraphJson))
        {
            try
            {
                var snapshot = TaskSnapshotSerializer.Deserialize(task.GraphJson, task.GraphSchemaVersion);
                if (!string.IsNullOrWhiteSpace(snapshot?.RawAgentResponse))
                {
                    responseSummary = SummarizeAnswer(snapshot.RawAgentResponse, task == latestConsultation);
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "[JournalCoordinator] Could not load graph snapshot for consultation task #{Sequence}.", task.Sequence);
            }
        }

        if (responseSummary == task.Title && task.LogId.HasValue)
        {
            try
            {
                var logDoc = await _repository.GetTaskLogAsync(task.LogId.Value, ct);
                if (logDoc?.Lines != null && logDoc.Lines.Count > 0)
                {
                    var extracted = ExtractResponseFromLog(logDoc.Lines);
                    if (!string.IsNullOrWhiteSpace(extracted))
                    {
                        responseSummary = SummarizeAnswer(extracted, task == latestConsultation);
                    }
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "[JournalCoordinator] Could not load log document for consultation task #{Sequence}.", task.Sequence);
            }
        }

        sb.AppendLine($"Response Summary: {responseSummary}");
    }

    /// <summary>The prompt as the user's turn reads: a plan task's copy of its earlier tasks' changes, and of its plan's
    /// goal, is left out.</summary>
    private static string JournalPrompt(TaskRecord task) => WonderBuild.Core.Plans.PlanTaskPrompt.WithoutGoal(
        WonderBuild.Core.Plans.PredecessorDeltaPrompt.WithoutSection(task.UserPrompt)).Trim();

    private const int MaxChangeLines = 12;
    private const int MaxCodeLinesPerChange = 40;
    private const int MaxCodeChars = 8000;

    // Task and Bug runs are code tasks; a missing type reads as Task, a legacy Bug consultation as Ask.
    private static bool IsConsultation(TaskRecord task) => !WonderBuild.Core.Llm.PromptTypes.IsTaskLike(RecordedPromptType.Of(task));

    private static string SummarizeAnswer(string response, bool isLatest) =>
        isLatest ? Collapse(response, 1000) : ExtractExecutiveSummary(response, 400);

    /// <summary>
    /// One line per change (path, symbol, action, state, intent) so later requests can find the exact files; the latest
    /// code task also carries its generated code, capped, for "fix what you just did" follow-ups.
    /// </summary>
    private static void AppendCodeTask(StringBuilder sb, TaskRecord task, bool includeCode)
    {
        TaskGraphSnapshot? snapshot = null;
        if (!string.IsNullOrWhiteSpace(task.GraphJson))
        {
            try
            {
                snapshot = TaskSnapshotSerializer.Deserialize(task.GraphJson, task.GraphSchemaVersion);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[JournalCoordinator] Skipping unparseable GraphJson for task #{Sequence} ({TaskId}).", task.Sequence, task.Id);
            }
        }

        string planSummary = !string.IsNullOrWhiteSpace(snapshot?.ChangeSet?.ArchitecturalNotes)
            ? ExtractExecutiveSummary(snapshot.ChangeSet.ArchitecturalNotes, 220)
            : task.Title;
        sb.AppendLine($"Change set summary: {planSummary}");

        var changes = DescribeChanges(snapshot);
        if (changes.Count == 0)
        {
            sb.AppendLine(task.MutationSummary.AppliedMutations > 0
                ? $"Changes: {task.MutationSummary.AppliedMutations}/{task.MutationSummary.TotalMutations} mutations applied"
                : "Changes: None");
            return;
        }

        sb.AppendLine("Changes:");
        foreach (var change in changes.Take(MaxChangeLines)) sb.AppendLine($"- {change.Line}");
        if (changes.Count > MaxChangeLines) sb.AppendLine($"- (+{changes.Count - MaxChangeLines} more)");

        if (includeCode) AppendLatestCode(sb, changes);
    }

    private sealed record ChangeEntry(string Line, string Label, string? Code);

    private static List<ChangeEntry> DescribeChanges(TaskGraphSnapshot? snapshot)
    {
        if (snapshot?.Mutations == null || snapshot.Mutations.Count == 0) return new List<ChangeEntry>();

        return snapshot.ChosenMutations()
            .Select(m =>
            {
                // Ids repeat across alternatives, so the change's own scope picks its target.
                var target = PredecessorDeltaPrompt.TargetOf(snapshot.ChangeSet, m);
                string path = target?.FilePath.Replace('\\', '/') ?? $"mutation {m.MutationId}";
                string label = string.IsNullOrWhiteSpace(target?.TargetSymbol) ? path
                    : path.Length == 0 ? target!.TargetSymbol // a Manual change need not concern a file
                    : $"{path} :: {target!.TargetSymbol}";
                string intent = target == null ? string.Empty : $" - {ExtractExecutiveSummary(target.Description, 120)}";
                // A change marked done may differ from the generated code, so that code is never offered as the file's; a
                // Manual change has steps, which are no code at all.
                bool hasFileCode = !m.IsMarkedDone && !m.Action.IsManual();
                return new ChangeEntry($"{label} [{m.Action}] {StateOf(m)}{intent}", label, hasFileCode ? m.ReplacementCode : null);
            })
            .ToList();
    }

    private static string StateOf(MutationOverlay m) => m.IsRejected ? "rejected" : m.State switch
    {
        MutationState.Applied when m.Action.IsManual() => "done by the user by hand",
        MutationState.Pending or MutationState.Active or MutationState.Copied when m.Action.IsManual() => "not done by the user yet",
        MutationState.Applied when m.IsMarkedDone => "marked done by the user (not checked; the file may differ from the generated code)",
        MutationState.Applied => "applied",
        MutationState.Conflict => "failed to apply",
        MutationState.Error => "synthesis failed",
        MutationState.Skipped => "skipped",
        _ => "not applied"
    };

    private static void AppendLatestCode(StringBuilder sb, IReadOnlyList<ChangeEntry> changes)
    {
        int budget = MaxCodeChars;
        foreach (var change in changes.Where(c => !string.IsNullOrWhiteSpace(c.Code)))
        {
            var lines = change.Code!.Replace("\r\n", "\n").Split('\n');
            string code = string.Join("\n", lines.Take(MaxCodeLinesPerChange))
                          + (lines.Length > MaxCodeLinesPerChange ? $"\n... ({lines.Length - MaxCodeLinesPerChange} more lines)" : string.Empty);
            if (code.Length > budget)
            {
                sb.AppendLine("(further generated code omitted)");
                return;
            }

            budget -= code.Length;
            // A fence longer than any backtick run in the code, so code holding a fence (Markdown, XML docs) stays inside.
            string fence = PredecessorDeltaPrompt.FenceFor(code);
            sb.AppendLine($"Generated code for {change.Label} (the user may have edited it; where the file differs, the file is right):");
            sb.AppendLine(fence);
            sb.AppendLine(code);
            sb.AppendLine(fence);
        }
    }

    private static string Collapse(string text, int maxLength)
    {
        string flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length > maxLength ? flat[..maxLength].TrimEnd() + "..." : flat;
    }

    private static string ExtractResponseFromLog(IReadOnlyList<string>? lines)
    {
        if (lines == null || lines.Count == 0) return string.Empty;

        int start = -1;
        int end = -1;

        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Contains("--- RESPONSE ---", StringComparison.Ordinal))
            {
                start = i + 1;
            }
            else if (start != -1 && (line.StartsWith("========================", StringComparison.Ordinal)
                                  || line.Contains("=== PROMPT EXECUTION COMPLETED", StringComparison.Ordinal)))
            {
                end = i;
                break;
            }
        }

        if (start != -1)
        {
            if (end == -1) end = lines.Count;
            return string.Join(Environment.NewLine, lines.Skip(start).Take(end - start)).Trim();
        }

        return string.Empty;
    }

    private static string ExtractExecutiveSummary(string notes, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(notes)) return string.Empty;
        var trimmed = notes.Trim();
        int newlineIdx = trimmed.IndexOfAny(['\r', '\n']);
        if (newlineIdx > 0 && newlineIdx < maxLength)
        {
            trimmed = trimmed[..newlineIdx].Trim();
        }
        else if (trimmed.Length > maxLength)
        {
            trimmed = trimmed[..maxLength].TrimEnd() + "...";
        }
        return trimmed;
    }
}