namespace WonderBuild.Presentation.Common.Abstractions;

/// <summary>Short cue sounds that mark a moment in the workflow.</summary>
public enum CueSound
{
    /// <summary>Arm &amp; Locate selected code to delete: there is nothing to paste.</summary>
    Delete,

    /// <summary>Dictation is about to record: one soft high blip followed by a short settle tail before the microphone opens.</summary>
    DictationStart,

    /// <summary>Dictation stopped recording (silence, button or shortcut): two quick lower blips.</summary>
    DictationEnd,

    /// <summary>Arm &amp; Locate (Space) found the target in the editor: a quick rising send-off.</summary>
    Locate,

    /// <summary>The Brain got focus back during Inspect (focus) mode: a soft falling three-note landing.</summary>
    FocusReturn,

    /// <summary>The Errors pill appeared with editor errors.</summary>
    ErrorsPillAppeared,

    /// <summary>A Design (Phase 1) answer arrived: a change set, a plan draft or an Ask answer. A soft rising organ phrase left open.</summary>
    DesignArrived,

    /// <summary>Coding (Phase 2) finished every change of the run: a soft organ cadence that resolves home.</summary>
    CodingDone
}

/// <summary>Plays cue sounds; <see cref="Play"/> does not block and <see cref="PlayAsync"/> completes when playback finishes. Failures are silent.</summary>
public interface ICueSoundPlayer
{
    void Play(CueSound cue);

    Task PlayAsync(CueSound cue, CancellationToken cancellationToken = default);
}

/// <summary>Plays a cue in a theme that is not saved yet, so the user can hear a Sound Theme before choosing it. Does not block; failures are silent.</summary>
public interface ICueSoundPreviewer
{
    void Preview(WonderBuild.Core.Audio.CueSoundTheme theme, CueSound cue, int? volumePercent = null);
}

public static class CueSoundPlayerExtensions
{
    /// <summary>Plays the cue unless the "Use Sounds" setting is off or effects volume is 0; a missing player plays nothing.</summary>
    public static void PlayIfEnabled(this ICueSoundPlayer? player, CueSound cue)
    {
        var settings = WonderBuild.Core.Configuration.UserSettingsManager.Instance.Current;
        if (player != null && settings.UseSounds && settings.GetEffectsVolumePercent() > 0)
        {
            player.Play(cue);
        }
    }

    /// <summary>Plays the cue and awaits completion unless the "Use Sounds" setting is off or effects volume is 0; a missing player completes immediately.</summary>
    public static Task PlayIfEnabledAsync(
        this ICueSoundPlayer? player, CueSound cue, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        var settings = WonderBuild.Core.Configuration.UserSettingsManager.Instance.Current;
        if (player == null || !settings.UseSounds || settings.GetEffectsVolumePercent() <= 0)
        {
            return Task.CompletedTask;
        }

        return player.PlayAsync(cue, cancellationToken);
    }
}
