using System;
using System.Collections.Generic;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;

namespace WonderBuild.Presentation.Abstractions;

/// <summary>
/// What the panels show for the run of one staging session: its answer, phase, hydrated files, token usage (on the run's
/// own profile) and prompt compositions. The prompt pipeline writes the generating run's state; the panels read the
/// selected session's, so a run filling a session that is not shown never takes them over (docs/plan-feature.md, "Run
/// display per session"). Written on the UI dispatcher; every value is replaced whole, never changed in place.
/// </summary>
public sealed class RunDisplayState
{
    private volatile IReadOnlyList<PromptCompositionRecord> _compositions = Array.Empty<PromptCompositionRecord>();

    public string AgentResponse { get; set; } = string.Empty;

    /// <summary>The run's phase while it generates; empty once it ended.</summary>
    public string PhaseLabel { get; set; } = string.Empty;

    public IReadOnlyList<string> HydrationFiles { get; set; } = Array.Empty<string>();

    /// <summary>The run's hydration reported (possibly no file).</summary>
    public bool HasHydrationFiles { get; set; }

    /// <summary>
    /// The proxy chats the run kept so far (docs/ask-context-modes.md, Continue chat): the last one per
    /// scoped change, in the order first kept.
    /// </summary>
    public IReadOnlyList<KeptChatHandle> KeptChats { get; set; } = Array.Empty<KeptChatHandle>();

    /// <summary>Adds <paramref name="chat"/>, or replaces the chat kept earlier for its change key (a re-plan, a regeneration).</summary>
    public void KeepChat(KeptChatHandle chat)
    {
        ArgumentNullException.ThrowIfNull(chat);
        var list = new List<KeptChatHandle>(KeptChats);
        int index = list.FindIndex(chat.HasSameChange);
        if (index >= 0) list[index] = chat;
        else list.Add(chat);
        KeptChats = list;
    }

    /// <summary>The run's last token usage; null before its first.</summary>
    public TokenUsageInfo? Usage { get; set; }

    /// <summary>The context window of the run's own profile; 0 while no run reported usage.</summary>
    public int ContextLimit { get; set; }

    public string? ProfileName { get; set; }

    /// <summary>One record per phase, in the order the phases composed.</summary>
    public IReadOnlyList<PromptCompositionRecord> Compositions => _compositions;

    public void ResetCompositions() => _compositions = Array.Empty<PromptCompositionRecord>();

    /// <summary>Replaces every record (a run restored from history); null or empty clears them.</summary>
    public void SetCompositions(IReadOnlyList<PromptCompositionRecord>? records) =>
        _compositions = records is { Count: > 0 } ? new List<PromptCompositionRecord>(records) : Array.Empty<PromptCompositionRecord>();

    /// <summary>Adds <paramref name="record"/>, or replaces the record of its phase.</summary>
    public void UpsertComposition(PromptCompositionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var list = new List<PromptCompositionRecord>(_compositions);
        int index = list.FindIndex(r => SamePhase(r.PhaseId, record.PhaseId));
        // The phase's next call (Phase 2 makes one per change or batch) keeps the calls counted so far.
        if (index >= 0) list[index] = PromptCacheReport.CarryCalls(list[index], record);
        else list.Add(PromptCacheReport.CarryCalls(null, record));
        _compositions = list;
    }

    /// <summary>Replaces the record of phase <paramref name="phaseId"/>; nothing when that phase has not composed.</summary>
    public void UpdateComposition(string phaseId, Func<PromptCompositionRecord, PromptCompositionRecord> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        var list = new List<PromptCompositionRecord>(_compositions);
        int index = list.FindIndex(r => SamePhase(r.PhaseId, phaseId));
        if (index < 0) return;
        list[index] = update(list[index]);
        _compositions = list;
    }

    private static bool SamePhase(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
