using System;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;

namespace WonderBuild.Presentation.Architecture.Graph;

// The structured tooltip of each Architecture card (ArchCardToolTip): built when the tooltip opens, from what the card
// already holds, so both shells show the same title, kind, summary, facts and hint.

public sealed partial class ArchSubsystemVertex
{
    public ArchCardToolTip CardTip => new(
        Title,
        Tier switch
        {
            ArchSubsystemTier.SharedFoundation => "Foundation",
            ArchSubsystemTier.TestSuite => "Tests",
            _ => "Project"
        },
        Summary,
        ArchCardToolTip.FactsOf(
            ("Folders", FolderPatternSummary),
            ("Files", FileCount > 0 ? ArchGraphProjector.Plural(FileCount, "file") : null),
            ("Flow", HasLevel1Graph
                ? Level1OwnedFileCount > 0 ? $"{Level1StepsLabel} · anchors {Level1CoveredFileCount} of {ArchGraphProjector.Plural(Level1OwnedFileCount, "file")}" : Level1StepsLabel
                : "not mapped"),
            ("Invariant", InvariantNote),
            ("Status", StatusBadgeText)),
        "Double-click to go in.");
}

public sealed partial class ArchGroupVertex
{
    public ArchCardToolTip CardTip => new(
        Title,
        "Group",
        Summary,
        ArchCardToolTip.FactsOf(
            ("Projects", MemberTitles.Count > 0 ? $"{MemberCountText}: {MembersSummary}" : MemberCountText),
            ("Status", StatusBadgeText)),
        "Double-click to show its projects.");
}

public sealed partial class ArchStepVertex
{
    /// <summary>The step's own code (files and lines its anchors point at); null without a symbol map.</summary>
    public ArchStepWeight? Weight { get; set; }

    /// <summary>The code no step covers that this step reaches, and whether it is worth a room; null without a symbol map.</summary>
    public ArchStepRoomSignal? RoomSignal { get; set; }

    /// <summary>The room expanded from this step, inner rooms included: its steps' own files and lines.</summary>
    public int RoomWeightFiles { get; set; }
    public int RoomWeightLines { get; set; }

    /// <summary>"3 anchors · 2 files · 140 lines", or "2 anchors · 1 file gone" (only the anchors without a symbol map).</summary>
    public string WeightText
    {
        get
        {
            if (Weight is not { Anchors: > 0 } w) return Anchors.Count == 0 ? "No anchors" : ArchGraphProjector.Plural(Anchors.Count, "anchor");
            return ArchViewProjector.WeightSizeText(w);
        }
    }

    public ArchCardToolTip CardTip => new(
        Title,
        Kind == ArchStepKind.Step ? IsStart ? "Step · start" : "Step" : IsStart ? $"{KindBadgeText} · start" : KindBadgeText,
        BehaviorSummary,
        ArchCardToolTip.FactsOf(
            ("Flow", FlowTitle),
            ("Size", WeightText),
            ("Behind it", RoomSignal is { Files.Count: > 0 } behind
                ? $"{ArchGraphProjector.Plural(behind.Files.Count, "file")} · {ArchViewProjector.FormatLines(behind.Lines)} no step covers"
                : null),
            ("Room", HasRoom
                ? $"{RoomTitle} · {ArchGraphProjector.Plural(RoomStepCount, "step")}" +
                  (RoomWeightLines > 0 ? $" · {ArchGraphProjector.Plural(RoomWeightFiles, "file")} · {ArchViewProjector.FormatLines(RoomWeightLines)}" : string.Empty)
                : null),
            ("Inside", RoomStatusText.StartsWith("inside: ", StringComparison.Ordinal) ? RoomStatusText["inside: ".Length..] : null),
            ("Invariant", InvariantNote),
            ("Status", StatusBadgeText)),
        HasRoom ? "Double-click or Go in to open the room."
            : RoomSignal is { IsSuggested: true } ? "Worth a room of its own: Expand into room is in the inspector."
            : null);
}

public sealed partial class ArchPortalVertex
{
    public ArchCardToolTip CardTip => new(
        ProjectTitle,
        IsIncoming ? "Called from another project" : "Calls into another project",
        PortalAction,
        ArchCardToolTip.FactsOf(("Status", StatusBadgeText)),
        "Go or double-click opens that project's flow.");
}

public sealed partial class ArchStructuralFileVertex
{
    public ArchCardToolTip CardTip => new(
        FileName,
        "File",
        RelativeFilePath,
        ArchCardToolTip.FactsOf(
            ("Symbols", SymbolCount > 0 ? $"{SymbolCount}: {SymbolsSummary}" : SymbolsSummary),
            ("Status", StatusBadgeText)));
}

public sealed partial class ArchFolderLabelVertex
{
    public ArchCardToolTip CardTip => new(
        FolderPath,
        KindLabel,
        Summary,
        ArchCardToolTip.FactsOf(("Files", ArchGraphProjector.Plural(FileCount, "file"))));
}

public sealed partial class ArchLaneTitleVertex
{
    public ArchCardToolTip CardTip => new(
        FlowTitle,
        "Flow",
        Facts: ArchCardToolTip.FactsOf(("Steps", CountText), ("To update", DirtyStepCount > 0 ? DirtyStepCount.ToString() : null)),
        Hint: "Click to show only this flow.");
}

public sealed partial class ArchFlowCardVertex
{
    public ArchCardToolTip CardTip => new(
        Title,
        "Room",
        Facts: ArchCardToolTip.FactsOf(
            ("Steps", ArchGraphProjector.Plural(StepCount, "step")),
            ("Starts at", EntryTitle),
            ("To update", DirtyStepCount > 0 ? DirtyStepCount.ToString() : null),
            ("Here", IsHere ? "the file open in the editor is in it" : null),
            ("Status", StatusBadgeText)),
        Hint: "Double-click or Open to show its steps.");
}

public sealed partial class ArchRoomLinkVertex
{
    public ArchCardToolTip CardTip => new(
        Title,
        Kind switch
        {
            ArchRoomLinkKind.Door => "Connected room",
            ArchRoomLinkKind.Other => "Room",
            ArchRoomLinkKind.Jump => "Jump",
            ArchRoomLinkKind.Area => "Unmapped code",
            ArchRoomLinkKind.Ghost => "Step of another room",
            _ => "More rooms"
        },
        Kind switch
        {
            ArchRoomLinkKind.Door => "Arrows into the card go out of this room; arrows from it come in.",
            ArchRoomLinkKind.Other => "A room nothing here hands over to.",
            ArchRoomLinkKind.Jump => "This edge goes far across the flow, so it ends here instead.",
            ArchRoomLinkKind.Area => "Code no step covers or reaches.",
            ArchRoomLinkKind.Ghost => "Shown here faded so you can see which step this edge reaches.",
            _ => "More rooms than fit here."
        },
        ArchCardToolTip.FactsOf(
            ("Room", Kind is ArchRoomLinkKind.Jump or ArchRoomLinkKind.Ghost ? RoomTitle : null),
            ("Leads to", Kind == ArchRoomLinkKind.Jump ? JumpTargetDescription : null),
            ("Edge", Kind == ArchRoomLinkKind.Jump ? JumpLabel : null),
            ("In from", Kind == ArchRoomLinkKind.Door ? InFromTitle : null),
            ("Out to", Kind == ArchRoomLinkKind.Door ? OutToTitle : null),
            ("Steps", Kind is ArchRoomLinkKind.Door or ArchRoomLinkKind.Other
                ? ArchGraphProjector.Plural(StepCount, "step") + (DirtyStepCount > 0 ? $" · {DirtyStepCount} to update" : string.Empty)
                : null),
            ("Starts at", Kind == ArchRoomLinkKind.Other ? StepTitle : null),
            ("Size", Kind == ArchRoomLinkKind.Area ? $"{ArchGraphProjector.Plural(FileCount, "file")} · {ArchViewProjector.FormatLines(Lines)}" : null),
            ("Also", FarStepCount > 0
                ? $"{ArchGraphProjector.Plural(FarStepCount, "more step")} of this room {(FarStepCount == 1 ? "connects" : "connect")} through a small jump card"
                : null),
            ("Here", IsHere ? "the file open in the editor is in this room" : null),
            ("Status", StatusBadgeText)),
        Kind switch
        {
            ArchRoomLinkKind.Door => "Double-click or Go in to open it.",
            ArchRoomLinkKind.Other => "Double-click or Open to go in.",
            ArchRoomLinkKind.Jump => "Show selects where it leads.",
            ArchRoomLinkKind.Area => "Map this area makes it a room of its own (paid, one call).",
            ArchRoomLinkKind.Ghost => "Click to see it; double-click or Go to opens the room on it.",
            _ => "Opens the Flows overview."
        });
}

public sealed partial class ArchGhostVertex
{
    public ArchCardToolTip CardTip => new(
        Title,
        "Planned project",
        $"The active plan creates {ArchGraphProjector.Plural(NewFiles.Count, "file")} here; no project owns them yet.",
        ArchCardToolTip.FactsOf(
            ("Tasks", TaskNumbers.Count > 0 ? string.Join(", ", TaskNumbers.Select(n => $"#{n}")) : null),
            ("Status", StatusBadgeText)));
}
