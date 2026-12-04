using System;
using System.Threading.Tasks;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>
/// Compact Journal (Prompt Composition tab): after the user confirms, the prompt bar's model summarises the session
/// journal's older runs; the summary stands in for them from the next prompt on.
/// </summary>
[GenViewModel]
public sealed partial class JournalCompactionViewModel : ViewModelBase
{
    private readonly JournalCompactor _compactor;
    private readonly IUserConfirmationService _confirmation;
    private readonly Func<IAgentProfileProvider> _profiles;

    [GenProp(isPrivateSet: true)]
    private bool _isCompacting;

    [GenProp(isPrivateSet: true)]
    private string _statusText = string.Empty;

    /// <param name="profiles">Read when the user compacts: the prompt bar's model then. Lazy, because the agent config
    /// is built late and resolving it with the Prompt Composition tab would loop through the container.</param>
    public JournalCompactionViewModel(JournalCompactor compactor, IUserConfirmationService confirmation, Func<IAgentProfileProvider> profiles)
    {
        _compactor = compactor ?? throw new ArgumentNullException(nameof(compactor));
        _confirmation = confirmation ?? throw new ArgumentNullException(nameof(confirmation));
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
    }

    public bool CanCompact => !IsCompacting;

    partial void OnIsCompactingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanCompact));
        RaiseCommandStates();
    }

    [GenCommand(nameof(CanCompact), Name = "CompactJournalCommand")]
    public async Task CompactJournalAsync()
    {
        if (!CanCompact) return;
        var profiles = _profiles();
        if (profiles.GetActiveProfileConfig() is not { } profile)
        {
            StatusText = "No model profile is set up: add one in Settings.";
            return;
        }

        bool confirmed = await _confirmation.ConfirmAsync(
            "Compact Journal?",
            $"{profile.ProfileName} will summarise this session's earlier task runs, plans and answers into a short summary, " +
            "which replaces them in the journal sent with later prompts. The latest run stays as it is, and the session " +
            "history is not changed. This makes one model call.");
        if (!confirmed) return;

        IsCompacting = true;
        StatusText = "Compacting the journal...";
        try
        {
            string? effort = PhaseProfileResolver.ResolvePlanningReasoningEffort(profile, profiles.SelectedReasoningLevel);
            var (result, count) = await _compactor.CompactAsync(profile, effort);
            StatusText = result switch
            {
                JournalCompactionResult.Compacted => $"Journal compacted: {count} {(count == 1 ? "run" : "runs")} summarised.",
                JournalCompactionResult.NoSession => "There is no active session to compact.",
                _ => "Nothing to compact yet: the journal holds one run or none."
            };
        }
        catch (Exception error)
        {
            Serilog.Log.Warning(error, "[JournalCompaction] Compaction failed.");
            StatusText = $"Failed to compact the journal. {error.Message}";
        }
        finally
        {
            IsCompacting = false;
        }
    }
}
