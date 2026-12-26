namespace WonderBuild.Brain.Terminal;

/// <summary>
/// The message line of the change view. The shared status keeps its last text until another comes, and neither a save nor
/// a disarm brings one: "Paste to apply" would stand under a change that is not armed. What was up while a change was
/// armed goes once that change is no longer armed, or another one is shown.
/// </summary>
public sealed class ArmMessage
{
    private object? _change;
    private bool _wasArmed;
    private string _seen = string.Empty;
    private string? _over;

    /// <summary>The status to show for the change on the screen; called at each drawing.</summary>
    public string Of(string status, object change, bool isArmed)
    {
        bool ended = _wasArmed && (!isArmed || !ReferenceEquals(change, _change));
        // A text that came together with the end is about it (a paste that broke the file), so it stays.
        if (ended && status == _seen) _over = status;
        (_change, _wasArmed, _seen) = (change, isArmed, status);
        return status == _over ? string.Empty : status;
    }
}
