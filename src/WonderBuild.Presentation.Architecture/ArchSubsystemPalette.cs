namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// A stable colour per subsystem (same id, same colour, in every view and session) for the plan graph's card stripes:
/// ten hues readable on the dark and light themes, picked by a hash of the subsystem id.
/// </summary>
public static class ArchSubsystemPalette
{
    private static readonly string[] Colors =
    {
        "#4EC9B0", "#C586C0", "#DCDCAA", "#569CD6", "#CE9178",
        "#9CDCFE", "#F48771", "#B5CEA8", "#D7BA7D", "#7FB2F0"
    };

    public static string ColorFor(string subsystemId)
    {
        System.ArgumentNullException.ThrowIfNull(subsystemId);
        unchecked
        {
            uint hash = 2166136261;
            foreach (char c in subsystemId.ToLowerInvariant()) hash = (hash ^ c) * 16777619;
            return Colors[hash % (uint)Colors.Length];
        }
    }
}
