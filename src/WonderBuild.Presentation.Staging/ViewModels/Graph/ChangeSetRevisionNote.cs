using System;
using WonderBuild.Core.Attributes;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

/// <summary>
/// A change set's revision note, on its root: what should change, filled by the user and by Push back on a challenge.
/// Revise asks for the change set again with the note (the same task run again). Kept off the root vertex so typing
/// in it never rebuilds the graph's cards; not saved (it is gone with the change set). Closed until the user opens it
/// (Revise…) or pushes back on a challenge; closing it keeps the note.
/// </summary>
[GenViewModel]
public sealed partial class ChangeSetRevisionNote : ViewModelBase
{
    private readonly Action<string> _revise;

    public ChangeSetRevisionNote(Action<string> revise) => _revise = revise ?? throw new ArgumentNullException(nameof(revise));

    [GenProp]
    private string _note = string.Empty;

    [GenProp]
    private bool _isOpen;

    public bool CanRevise => !string.IsNullOrWhiteSpace(Note);

    partial void OnNoteChanged(string value)
    {
        OnPropertyChanged(nameof(CanRevise));
        RaiseCommandStates();
    }

    /// <summary>Push back on a challenge: it is added to the note, for the user to say what should change about it.</summary>
    public void AddChallenge(string description)
    {
        Note = RevisionNotes.AddChallenge(Note, description);
        IsOpen = true;
    }

    [GenCommand(Name = "OpenCommand")]
    public void Open() => IsOpen = true;

    [GenCommand(Name = "CloseCommand")]
    public void Close() => IsOpen = false;

    [GenCommand(nameof(CanRevise), Name = "ReviseCommand")]
    public void Revise()
    {
        if (CanRevise) _revise(Note.Trim());
    }
}
