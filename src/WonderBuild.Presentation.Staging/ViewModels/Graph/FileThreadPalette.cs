namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

/// <summary>The colour of each file's thread, by the file's place in its scope.</summary>
public static class FileThreadPalette
{
    private static readonly string[] Colors =
    {
        "#7AA2F7", "#C586C0", "#9CDCFE", "#D7BA7D", "#B5CEA8", "#F78C6C", "#A78BFA", "#56B6C2"
    };

    /// <summary>The Manual lane's, in every task: the orange of the Manual badge and the step mark, which no file gets.</summary>
    public const string Manual = "#FB923C";

    public static string ColorFor(int fileIndex)
    {
        int index = fileIndex % Colors.Length;
        return Colors[index < 0 ? index + Colors.Length : index];
    }
}
