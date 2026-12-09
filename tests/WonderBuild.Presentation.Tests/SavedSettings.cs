using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.Tests;

/// <summary>Reads the settings as saved on disk, as the next start would, for tests that wait for a background save.</summary>
internal static class SavedSettings
{
    /// <summary>
    /// The saved settings, or null while a save is replacing the file: Windows refuses the read meanwhile, and a poll
    /// (<see cref="Eventually"/>) then simply tries again.
    /// </summary>
    public static UserSettings? Read(string folder)
    {
        try
        {
            return new UserSettingsManager(folder).Current;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
