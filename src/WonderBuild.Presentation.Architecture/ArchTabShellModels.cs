using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace WonderBuild.Presentation.Architecture;

/// <summary>One crumb of the Architecture tab's "where am I" path (<c>MyApp › Core › CoreKernel</c>).</summary>
/// <param name="NavigateCommand">Goes to that level; null on the current crumb.</param>
/// <param name="Siblings">
/// The other places at the same depth (the shells' ▾ menu): the other groups and loose projects for a group or a loose
/// project, the group's other projects for a grouped one, the flow's other steps for a step, every room for a room
/// of a map of rooms. The root's menu lists every group and project of the workspace instead.
/// </param>
/// <param name="MenuToolTip">What the ▾ menu holds, when it is not "another place at this level".</param>
public sealed record ArchBreadcrumbItem(
    string Label,
    ICommand? NavigateCommand,
    bool IsCurrent,
    IReadOnlyList<ArchActionItem>? Siblings = null,
    string? MenuToolTip = null)
{
    /// <summary>The ▾ button's tooltip: <see cref="MenuToolTip"/> when the crumb names its menu, else the generic one.</summary>
    public string MenuButtonToolTip => MenuToolTip ?? "Go to another place at this level";

    public bool HasSiblings => Siblings is { Count: > 0 };
}

/// <summary>
/// Where an action sits in the inspector (and the right-click menu), in this order: going somewhere, the next run's
/// scope, fixing a stale flow (Update, Still correct), growing the map with the model, editing, dependency rules,
/// removing. The inspector folds Edit, Rules and Remove (and <see cref="ArchActionItem.IsSecondary"/> actions) into More.
/// </summary>
public enum ArchActionSection
{
    Go,
    NextRun,
    Fix,
    Map,
    Edit,
    Rules,
    Remove
}

/// <summary>
/// An action the shells render as a button or menu entry. <paramref name="IsPaid"/> marks an LLM call (its label names
/// the estimate); <paramref name="IsDestructive"/> marks one that removes something.
/// </summary>
public sealed record ArchActionItem(
    string Label,
    ICommand Command,
    string? ToolTip = null,
    bool IsPaid = false,
    bool IsDestructive = false)
{
    /// <summary>The label without its estimate ("Map called files · 1"); null when the label has none.</summary>
    public string? ShortLabel { get; init; }

    /// <summary>A paid action's estimate ("~2.5k"), drawn dim beside <see cref="Name"/>; null for a free action.</summary>
    public string? CostText { get; init; }

    /// <summary>What a button shows next to <see cref="CostText"/>; menus without a cost column show <see cref="Label"/>.</summary>
    public string Name => ShortLabel ?? Label;

    /// <summary>Set where it is not implied: a paid action is <see cref="ArchActionSection.Map"/>, a destructive one <see cref="ArchActionSection.Remove"/>, any other <see cref="ArchActionSection.Go"/>.</summary>
    public ArchActionSection? Section { get; init; }

    /// <summary>Rarely reached for (a full redo, a focus note): the inspector lists it under More, the right-click menu in its section.</summary>
    public bool IsSecondary { get; init; }

    /// <summary>
    /// Drawn on its row in an inspector section (a Coverage area's Map), so the action groups and More leave it out;
    /// the right-click menu still lists it in its section.
    /// </summary>
    public bool IsInRow { get; init; }

    /// <summary>Whether the inspector lists it under More rather than in its section.</summary>
    public bool IsInMore => !IsInRow && (IsSecondary || EffectiveSection >= ArchActionSection.Edit);

    public ArchActionSection EffectiveSection =>
        IsDestructive ? ArchActionSection.Remove
        : Section ?? (IsPaid ? ArchActionSection.Map : ArchActionSection.Go);
}

/// <summary>The inspector's actions of one <see cref="ArchActionSection"/>, under a small heading.</summary>
public sealed record ArchActionGroup(ArchActionSection Section, string Title, IReadOnlyList<ArchActionItem> Actions);

/// <summary>A paid call that failed: what it was ("Map flow for Core"), the project it was for, and why.</summary>
/// <param name="TargetId">The step (Expand into a room) or room flow (Remap this room) the failed call was for.</param>
/// <param name="NotSent">Refused before anything was sent (no model picked): nothing failed, and no tokens were spent.</param>
/// <param name="WithTargetIds">The neighbours an "Expand with …" call took into the room, so Try again takes them in too.</param>
public sealed record ArchLlmFailure(ArchLlmOperation Operation, string What, string? SubsystemId, string Reason, string? TargetId = null, bool NotSent = false,
    IReadOnlyList<string>? WithTargetIds = null)
{
    /// <summary>"Map flow for Core failed: the model did not answer in time."; "Map flow for Core was not sent: …".</summary>
    public string Text => NotSent ? $"{What} was not sent: {Reason}" : $"{What} failed: {Reason}";
}

public enum ArchLlmOperation
{
    MapFlow,
    UpdateSteps,
    MapRest,
    /// <summary>The cheaper Map the rest that sends only the uncovered files the mapped steps call or use.</summary>
    MapCalled,
    RefineNames,
    ExpandRoom,
    RemapRoom,
    /// <summary>Map this area: one group of code no step covers or reaches, as a room.</summary>
    MapArea
}

public enum ArchIssueKind
{
    /// <summary>A paid call failed or timed out (red, first in the list); Try again or Dismiss.</summary>
    LlmFailure,

    /// <summary>Code calls between steps in a way the Level 1 flow does not show (amber).</summary>
    Divergence,

    /// <summary>Code depends on something an avoid rule names (a muted hint).</summary>
    ForbiddenViolation,

    /// <summary>An avoid rule nothing violates right now.</summary>
    ForbiddenRule,

    /// <summary>A refresh found a Level 0 dependency the map did not have before (allowed; Avoid or Dismiss).</summary>
    NewDependency,

    /// <summary>History rewritten or branch switched since a flow was mapped; Re-sync fixes it.</summary>
    GitBaseline,

    /// <summary>Anchored paths exist in several workspace roots and cannot be checked for edits.</summary>
    MultiRoot,

    /// <summary>Mapped steps are broken or drifted, or new files are not in the flow yet.</summary>
    Drift,

    /// <summary>The pinned scope asks for Strict Node but the next run would fall back to Seeded.</summary>
    StrictDowngrade
}

/// <summary>One row of the Hints list that replaces the old banners and the divergence strip.</summary>
/// <param name="NodeId">The node the issue is about (selectable), or null for a workspace-wide issue.</param>
public sealed record ArchIssueItem(ArchIssueKind Kind, string Text, string? NodeId, IReadOnlyList<ArchActionItem> Actions);

public enum ArchLegendSwatch
{
    SolidArrow,
    DashedErrorArrow,
    DivergenceArrow,
    ForbiddenArrow,

    /// <summary>
    /// A dashed arrow in the edge colour: a step's link to another project's card, or between a step and the room card
    /// it opens or is entered from.
    /// </summary>
    DashedLinkArrow,

    /// <summary>A hollow double-line arrow: the step does not wait for the next one.</summary>
    ParallelArrow,

    /// <summary>The Start chip on a flow's or room's first step.</summary>
    StartChip,

    /// <summary>A dashed card: a project the active plan creates that has no code yet.</summary>
    GhostCard,
    GroupCard,
    PortalPill,
    BrokenBadge,
    DriftedBadge,
    /// <summary>Edited and committed since the map was made: a muted badge.</summary>
    EditedBadge,

    /// <summary>Work in progress (Unsaved filled, Uncommitted outlined): a badge in <see cref="ArchStatusColors.InProgress"/>.</summary>
    InProgressBadge,
    StagedBadge,
    BlastRadiusBadge,

    /// <summary>A Decision step card: gold border with diamond notches on its sides (ArchStepKindColors.Decision).</summary>
    DecisionStep,

    /// <summary>A Boundary step card: periwinkle border with thick left and right sides (ArchStepKindColors.Boundary).</summary>
    BoundaryStep,

    /// <summary>An Error handler step card: rose border (ArchStepKindColors.ErrorHandler).</summary>
    ErrorHandlerStep
}

/// <summary>
/// What kind of graph the view draws, beside the level badge: "Dependencies · DAG", "Call flow · 1 loop",
/// "References". <see cref="HasLoops"/> shows it in the warning colour; the tooltip names each loop.
/// </summary>
/// <param name="LoopNodeIds">The nodes of the loops it counts (steps, or projects on Level 0): hovering the badge lights them.</param>
public sealed record ArchGraphKindBadge(string Text, string ToolTip, bool HasLoops, IReadOnlyList<string>? LoopNodeIds = null)
{
    public static ArchGraphKindBadge None { get; } = new(string.Empty, string.Empty, false);

    public IReadOnlyList<string> SafeLoopNodeIds => LoopNodeIds ?? Array.Empty<string>();
}

/// <summary>One legend row for the current level: what a swatch on the canvas means.</summary>
public sealed record ArchLegendItem(ArchLegendSwatch Swatch, string Text);

/// <summary>
/// A short status chip under the inspector's details ("5 edited"), its explanation in the tooltip. Warning chips mark
/// what makes the flow need an update.
/// </summary>
public sealed record ArchInspectorChip(string Text, string ToolTip, bool IsWarning = true);

/// <summary>A dependency to avoid touching the inspected node, with its Remove rule action.</summary>
public sealed record ArchInspectorRule(string Key, string Text, ArchActionItem RemoveAction);

/// <summary>A group member or a step anchor listed in the inspector; the command opens or locates it.</summary>
public sealed record ArchInspectorLink(string Label, string? Detail, ICommand? Command)
{
    /// <summary>A button at the end of the row (a Coverage area's paid Map); null for none.</summary>
    public ArchActionItem? Action { get; init; }

    /// <summary>A small heading drawn above this row: set on the first row of each group of a section ("Areas").</summary>
    public string? GroupHeading { get; init; }
}

/// <summary>A titled list of links in the inspector ("Calls"), with an optional muted note under the title.</summary>
public sealed record ArchInspectorSection(string Title, IReadOnlyList<ArchInspectorLink> Links, string? Note)
{
    /// <summary>
    /// Starts collapsed behind its title and <see cref="Note"/> (the one-line summary); the shells remember, per title,
    /// that the user opened it.
    /// </summary>
    public bool IsCollapsible { get; init; }

    /// <summary>The longer explanation, in the note's tooltip.</summary>
    public string? NoteToolTip { get; init; }
}

/// <summary>
/// The inspector panel's content: the selected node, or an overview of the current view when nothing is selected.
/// Immutable; <see cref="ArchTabViewModel.Inspector"/> is replaced (and raises PropertyChanged) on every selection change
/// and projection.
/// </summary>
public sealed class ArchInspectorModel
{
    public static ArchInspectorModel Empty { get; } = new();

    /// <summary>The inspected node, or null for the overview.</summary>
    public string? NodeId { get; init; }

    /// <summary>"Group", "Subsystem", "Step", "Planned project", "File" or "Overview".</summary>
    public string KindLabel { get; init; } = "Overview";

    /// <summary>Shared section header for <see cref="Members"/> across WPF and Godot.</summary>
    // A step's members are its code anchors (a ghost step's too: "Step in Retry loop").
    public string MembersHeader =>
        KindLabel.StartsWith("Step", StringComparison.OrdinalIgnoreCase) ? "CODE ANCHORS" : "MEMBERS";

    public string Title { get; init; } = string.Empty;
    public string? Subtitle { get; init; }

    /// <summary>Summary, invariant, counts, staleness reason; one line each.</summary>
    public IReadOnlyList<string> Details { get; init; } = Array.Empty<string>();

    /// <summary>Status chips under the details (a project's stale, drifted, edited and new counts).</summary>
    public IReadOnlyList<ArchInspectorChip> Chips { get; init; } = Array.Empty<ArchInspectorChip>();

    private readonly IReadOnlyList<ArchActionItem> _actions = Array.Empty<ArchActionItem>();

    /// <summary>
    /// Only the actions that apply to this node (also the right-click menu), ordered by section and, within one, as the
    /// builder listed them. INVARIANT: every builder's list is ordered here, so all inspectors share one order.
    /// </summary>
    public IReadOnlyList<ArchActionItem> Actions
    {
        get => _actions;
        init => _actions = value.OrderBy(a => a.EffectiveSection).ToList();
    }

    /// <summary>
    /// The heading of a Map section with a paid action: "Map with PROXY-Gemini-Hydrogen" names the model every paid call
    /// uses (once, instead of in each label). Set by the inspector builder; a Map section of free actions says "Map".
    /// </summary>
    public string MapSectionTitle { get; internal set; } = "Map";

    /// <summary>
    /// What Read says for the inspected node or edge (its name and description, as its card's Read does); null for the
    /// overview. Set by the view model; the shells' Read on the inspector's header reads it.
    /// </summary>
    public string? ReadAloudText { get; internal set; }

    /// <summary>
    /// <see cref="Actions"/> by section, each with its heading; empty sections are left out, and so is what
    /// <see cref="MoreActions"/> holds. The paid model is named once: in the Map heading, or in the Fix heading when the
    /// Map section has no paid action.
    /// </summary>
    public IReadOnlyList<ArchActionGroup> ActionGroups
    {
        get
        {
            var groups = _actions.Where(a => !a.IsInMore && !a.IsInRow).GroupBy(a => a.EffectiveSection).ToList();
            bool mapIsPaid = groups.Any(g => g.Key == ArchActionSection.Map && g.Any(a => a.IsPaid));
            return groups
                .Select(g => new ArchActionGroup(g.Key, TitleOf(g.Key, g.Any(a => a.IsPaid), mapIsPaid), g.ToList()))
                .ToList();
        }
    }

    /// <summary>
    /// What the inspector folds under More, in section order: editing, Avoid…, removing, and the rarely used actions
    /// (<see cref="ArchActionItem.IsSecondary"/>). The right-click menu still lists them in their sections.
    /// </summary>
    public IReadOnlyList<ArchActionItem> MoreActions
    {
        get
        {
            var more = _actions.Where(a => a.IsInMore);
            if (AddRuleAction != null) more = more.Append(AddRuleAction);
            return more.OrderBy(a => a.IsSecondary ? ArchActionSection.Edit - 1 : a.EffectiveSection).ToList();
        }
    }

    public bool HasMoreActions => MoreActions.Count > 0;

    private string TitleOf(ArchActionSection section, bool hasPaid, bool mapIsPaid) => section switch
    {
        ArchActionSection.Go => "Go",
        ArchActionSection.NextRun => "Next run",
        ArchActionSection.Fix => hasPaid && !mapIsPaid ? $"Fix flow · {MapSectionTitle}" : "Fix flow",
        ArchActionSection.Map => hasPaid ? MapSectionTitle : "Map",
        ArchActionSection.Edit => "Edit",
        ArchActionSection.Rules => "Rules",
        _ => "Remove"
    };

    /// <summary>Forbidden dependencies touching the node (subsystems and groups only).</summary>
    public IReadOnlyList<ArchInspectorRule> Rules { get; init; } = Array.Empty<ArchInspectorRule>();

    /// <summary>Starts a Forbid pick from this subsystem; null where rules do not apply.</summary>
    public ArchActionItem? AddRuleAction { get; init; }

    /// <summary>Group members (open) or step anchors (locate).</summary>
    public IReadOnlyList<ArchInspectorLink> Members { get; init; } = Array.Empty<ArchInspectorLink>();

    /// <summary>Further titled link lists after the members (a step's Calls / Called by); shells draw them generically.</summary>
    public IReadOnlyList<ArchInspectorSection> Sections { get; init; } = Array.Empty<ArchInspectorSection>();

    public bool IsOverview => NodeId == null;
    public bool HasDetails => Details.Count > 0;
    public bool HasActions => Actions.Count > 0 || AddRuleAction != null;
    public bool HasChips => Chips.Count > 0;

    /// <summary>Rules to list (Avoid… itself is under More).</summary>
    public bool HasRules => Rules.Count > 0;
    public bool HasMembers => Members.Count > 0;
    public bool HasSections => Sections.Count > 0;
}
