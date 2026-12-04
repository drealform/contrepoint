namespace WonderBuild.Presentation.Common.Abstractions;

/// <summary>Flashes the Brain's taskbar button to draw the user back; does nothing while the Brain has focus. Does not block; failures are silent.</summary>
public interface ITaskbarAttention
{
    void FlashIfUnfocused();
}

public static class TaskbarAttentionExtensions
{
    /// <summary>Flashes when a Task's Phase 2 (coding) finished, unless the "Flash on Task Synthesized" setting is off; a missing service does nothing.</summary>
    public static void FlashOnTaskSynthesizedIfEnabled(this ITaskbarAttention? attention)
    {
        if (attention != null && WonderBuild.Core.Configuration.UserSettingsManager.Instance.Current.FlashOnTaskSynthesized)
        {
            attention.FlashIfUnfocused();
        }
    }
}
