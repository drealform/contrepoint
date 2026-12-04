using System;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level0;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>One field of an editor: its caption, the text it opens with, its placeholder, whether it can be edited.</summary>
public sealed record ArchEditField(string Caption, string Text, string Placeholder = "", bool ReadOnly = false, string? ToolTip = null);

/// <summary>
/// What a shell's editor shows and how it saves: the heading, the title field (a group's name, a transition's label;
/// read only where it only names what is edited), the note field (a note, a focus text; none for a label), and the
/// save. A shell needs nothing else: no lookups in the map, no knowing which kind of node it edits.
/// </summary>
/// <param name="LongNote">The note is a few lines (a focus text): Enter adds a line there.</param>
/// <param name="InlineNodeId">A card the shell may edit in place instead (WPF's card editor); null: an editor only.</param>
/// <param name="Commit">Saves what was typed: the title (null when read only) and the note (null when there is none).</param>
public sealed record ArchEditRequest(
    string Heading,
    ArchEditField Title,
    ArchEditField? Note,
    bool LongNote,
    string? InlineNodeId,
    Action<string?, string?> Commit);

public sealed partial class ArchTabViewModel
{
    /// <summary>
    /// Raised by "Rename / edit note…", "Edit label…" and the focus actions: the shell opens its editor for the request
    /// (<see cref="ArchEditRequest"/>) and saves through its <see cref="ArchEditRequest.Commit"/>.
    /// </summary>
    public event Action<ArchEditRequest>? EditRequested;

    /// <summary>
    /// The editor of <paramref name="nodeId"/>: a card (group, project, step), the opened group, or a project's or room's
    /// focus text (<see cref="ArchMapFocus"/>); null when there is nothing to edit.
    /// </summary>
    public ArchEditRequest? EditRequestFor(string? nodeId)
    {
        if (string.IsNullOrWhiteSpace(nodeId)) return null;
        if (ArchMapFocus.TryParse(nodeId, out _, out var focusFlow))
        {
            bool room = focusFlow != null;
            return new ArchEditRequest(
                room ? "Room focus" : "Map focus",
                new ArchEditField(room ? "Room" : "Project", GetMapFocusTitle(nodeId), ReadOnly: true),
                new ArchEditField(
                    "Focus (optional)",
                    GetMapFocus(nodeId) ?? string.Empty,
                    room
                        ? "What Remap this room should focus on, e.g. \"show the retry and drift checks as steps\". Empty: fully automatic"
                        : "What Map flow, Remap and Map the rest should focus on, e.g. \"make the IPC bridge its own room; leave out styling\". Empty: fully automatic",
                    ToolTip: room
                        ? "What Remap this room should focus on. Empty: fully automatic."
                        : "What Map flow, Remap and Map the rest should focus on, e.g. \"make the IPC bridge its own room; leave out styling\". Empty: fully automatic."),
                LongNote: true,
                InlineNodeId: null,
                (_, note) => SetMapFocus(nodeId, note));
        }

        var vertex = ArchitectureGraph?.Vertices.OfType<IArchPositionedVertex>()
                         .FirstOrDefault(v => string.Equals(v.NodeId, nodeId, StringComparison.OrdinalIgnoreCase))
                     ?? FoundationSubsystems.Concat(TestSuiteSubsystems)
                         .FirstOrDefault(v => string.Equals(v.NodeId, nodeId, StringComparison.OrdinalIgnoreCase));
        switch (vertex)
        {
            case ArchGroupVertex group:
                return GroupEdit(group.NodeId, group.Title, group.Summary, inline: true, (title, note) =>
                {
                    Quietly(group, () =>
                    {
                        if (title != null) group.Title = title;
                        group.Summary = note;
                    });
                });
            case ArchSubsystemVertex sub:
                return NoteEdit("Edit project note", sub.NodeId, sub.Title, sub.InvariantNote, note => Quietly(sub, () => sub.InvariantNote = note));
            case ArchStepVertex step:
                return NoteEdit("Edit step note", step.NodeId, step.Title, step.InvariantNote, note => Quietly(step, () => step.InvariantNote = note));
            case ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Ghost, StepId: { } ghostStepId }:
                // A ghost (F2): the step it stands for, in its own room.
                return EditRequestFor(ghostStepId);
        }
        // A step not drawn here (a ghost's "Edit note…" names the step in its own room): edited in the editor, by its record.
        if (CurrentArchitecture is { } arch && ArchRecordQueries.FindStep(arch, nodeId) is { } found)
        {
            return NoteEdit("Edit step note", found.Step.Id, found.Step.Title, found.Step.InvariantNote, showOnCard: null);
        }
        // The opened group is not drawn as a card.
        return ArchSubsystemGrouping.FindGroup(CurrentArchitecture, nodeId) is { } opened
            ? GroupEdit(opened.Id, opened.Title, opened.Summary, inline: false, null)
            : null;
    }

    /// <summary>The label editor of the flow transition <paramref name="edgeId"/> (an empty label clears it); null for another edge.</summary>
    public ArchEditRequest? EdgeLabelEditRequestFor(string? edgeId)
    {
        if (!CanEditEdgeLabel(edgeId)) return null;
        return new ArchEditRequest(
            "Transition label",
            new ArchEditField("Label", GetEdgeLabel(edgeId!) ?? string.Empty, "When this transition happens, e.g. \"Encounter lost\" (empty clears it)"),
            Note: null,
            LongNote: false,
            InlineNodeId: null,
            (label, _) => SetEdgeLabel(edgeId!, label));
    }

    private ArchEditRequest GroupEdit(string groupId, string title, string? summary, bool inline, Action<string?, string?>? showOnCard) =>
        new(
            "Rename group",
            new ArchEditField("Title", title, "Title"),
            new ArchEditField("Note", summary ?? string.Empty, "Group note (optional)"),
            LongNote: false,
            InlineNodeId: inline ? groupId : null,
            (typedTitle, typedNote) =>
            {
                string? newTitle = string.IsNullOrWhiteSpace(typedTitle) ? null : typedTitle.Trim();
                string? newNote = string.IsNullOrWhiteSpace(typedNote) ? null : typedNote.Trim();
                showOnCard?.Invoke(newTitle, newNote);
                RenameGroup(groupId, newTitle, newNote);
            });

    /// <param name="showOnCard">Shows the note on the drawn card; null for a node not drawn (no card to edit in place).</param>
    private ArchEditRequest NoteEdit(string heading, string nodeId, string title, string? note, Action<string?>? showOnCard) =>
        new(
            heading,
            new ArchEditField("Title", title, ReadOnly: true),
            new ArchEditField("Invariant note", note ?? string.Empty, "What must stay true here (optional); it goes into code generation for pinned nodes"),
            LongNote: false,
            InlineNodeId: showOnCard == null ? null : nodeId,
            (_, typedNote) =>
            {
                string? newNote = string.IsNullOrWhiteSpace(typedNote) ? null : typedNote.Trim();
                showOnCard?.Invoke(newNote);
                UpdateNodeMetadata(nodeId, null, newNote);
            });

    /// <summary>
    /// Shows an edit on the drawn card at once (the edit is committed without a redraw) with the card's own save muted,
    /// so its property setters do not commit half-edited values; the request's commit saves once.
    /// </summary>
    private static void Quietly(IArchMetadataEditable card, Action apply)
    {
        var callback = card.MetadataEdited;
        card.MetadataEdited = null;
        try
        {
            apply();
        }
        finally
        {
            card.MetadataEdited = callback;
        }
    }
}
