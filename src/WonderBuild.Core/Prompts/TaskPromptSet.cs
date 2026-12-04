using System.Collections.Generic;
using WonderBuild.Core.Llm;

namespace WonderBuild.Core.Prompts;

/// <summary>
/// The prompts a task-like run adds after the Task prompts of each pipeline step. Task adds none; Bug adds the bug.*
/// prompts, so the Task prompts stay the base of both and their improvements reach Bug runs too.
/// <see cref="DiscoveryProblemsId"/> is set when the prompt lists problems from the errors pill, in either mode.
/// </summary>
public sealed record TaskPromptSet(
    string? DiscoveryExtraId,
    string? PlanningExtraId,
    string? SynthesisExtraId,
    string? CorrectionExtraId,
    string? DiscoveryProblemsId = null)
{
    public static TaskPromptSet Task { get; } = new(null, null, null, null);

    public static TaskPromptSet Bug { get; } = new(
        PromptIds.BugDiscovery,
        PromptIds.BugPlanning,
        PromptIds.BugSynthesis,
        PromptIds.BugCorrection);

    public static TaskPromptSet Craft { get; } = new(
        null,
        PromptIds.TaskCraftPlanning,
        PromptIds.TaskCraftSynthesis,
        PromptIds.TaskCraftCorrection);

    /// <summary>
    /// The set of a run of <paramref name="type"/>; types that are not task-like get the plain Task set.
    /// <paramref name="listsProblems"/>: the prompt still holds problems the errors pill appended.
    /// <paramref name="useCraftStub"/>: Craftsman's Stub is active for this Task run (ignored for Bug).
    /// </summary>
    public static TaskPromptSet For(PromptType type, bool listsProblems = false, bool useCraftStub = false)
    {
        var set = type == PromptType.Bug ? Bug
            : type == PromptType.Task && useCraftStub ? Craft
            : Task;
        return listsProblems ? set with { DiscoveryProblemsId = PromptIds.TaskDiscoveryProblems } : set;
    }

    /// <summary>
    /// The prefix a Craft run puts on the description of the change holding the stubbed method (task.craft.planning
    /// asks for it; task.craft.synthesis finds the method by it).
    /// </summary>
    public const string CraftStubMarker = "CRAFTSMAN STUB:";

    /// <summary>
    /// The synthesis set for changes generated again outside their run (a retry, an alternative): Craft when one of the
    /// changes is marked <see cref="CraftStubMarker"/>, so its method stays a stub; otherwise null (plain Task rules).
    /// </summary>
    public static TaskPromptSet? ForChanges(IEnumerable<string?> descriptions)
    {
        foreach (string? description in descriptions)
        {
            // The marker leads the description; markdown around it ("**CRAFTSMAN STUB:**", "**CRAFTSMAN STUB**:", "- ")
            // still counts. A change that only mentions the marker later in its text is not the stubbed one.
            if (description != null && LeadsWithMarker(description)) return Craft;
        }
        return null;
    }

    private static bool LeadsWithMarker(string description)
    {
        string head = description.TrimStart(MarkerDecoration);
        if (head.Length > CraftStubMarker.Length + 8) head = head[..(CraftStubMarker.Length + 8)];
        // Emphasis can close before or after the colon, so it is dropped from the head before comparing.
        return head.Replace("*", string.Empty).Replace("_", string.Empty)
            .StartsWith(CraftStubMarker, System.StringComparison.OrdinalIgnoreCase);
    }

    private static readonly char[] MarkerDecoration = { ' ', '\t', '\r', '\n', '*', '_', '`', '>', '-', '#' };

    /// <summary>The prompts added after the discovery scope, in order: the problems hint, then the mode's.</summary>
    public IReadOnlyList<string> DiscoveryExtraIds
    {
        get
        {
            var ids = new List<string>(2);
            if (DiscoveryProblemsId != null) ids.Add(DiscoveryProblemsId);
            if (DiscoveryExtraId != null) ids.Add(DiscoveryExtraId);
            return ids;
        }
    }

    /// <summary><paramref name="text"/> followed by the prompt <paramref name="extraId"/>, or unchanged when it is null.</summary>
    public static string Append(IPromptCatalog prompts, string text, string? extraId) =>
        extraId == null ? text : $"{text}\n\n{prompts.Get(extraId)}";

    /// <summary><paramref name="text"/> followed by each prompt of <paramref name="extraIds"/>, in order.</summary>
    public static string Append(IPromptCatalog prompts, string text, IReadOnlyList<string>? extraIds)
    {
        if (extraIds == null) return text;
        foreach (string id in extraIds) text = Append(prompts, text, id);
        return text;
    }
}
