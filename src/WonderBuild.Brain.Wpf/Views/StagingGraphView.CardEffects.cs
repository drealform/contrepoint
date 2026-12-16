using System;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using GraphShape.Controls;
using WonderBuild.Brain.Wpf.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Wpf.Views;

/// <summary>
/// The card effects of the plan graph, as in the Godot app: a change whose card this view has never shown fades in when
/// it arrives during a run (staggered when several arrive together), and a card flashes once when its code arrives.
/// Reopening a task shows its cards at once.
/// </summary>
public partial class StagingGraphView
{
    // A run's phases hand over (Design to Coding) with a short gap in the generating flag: still the same run.
    private static readonly TimeSpan RunHandoverGap = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ArrivalStagger = TimeSpan.FromMilliseconds(70);
    private static readonly TimeSpan ArrivalStaggerCap = TimeSpan.FromMilliseconds(420);
    private static readonly TimeSpan ArrivalBurstGap = TimeSpan.FromMilliseconds(400);

    private readonly ConditionalWeakTable<MutationVertex, object> _shownMutations = new();
    private DateTime _generationEndedAt;
    private DateTime _lastArrivalAt;
    private int _arrivalIndex;

    private bool IsInRun =>
        _monitoredPromptExecution?.IsGenerating == true || DateTime.UtcNow - _generationEndedAt < RunHandoverGap;

    private void OnVertexControlCreated(IStagingVertex vertex, VertexControl control)
    {
        // Every change shown is remembered, whether it fades in or not, so a later card for it does not fade in again.
        if (vertex is not MutationVertex mutation || _shownMutations.TryGetValue(mutation, out _))
        {
            return;
        }

        _shownMutations.AddOrUpdate(mutation, true);
        if (!IsLoaded || !IsInRun || !CardArrivalEffects.AreEnabled)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (now - _lastArrivalAt > ArrivalBurstGap)
        {
            _arrivalIndex = 0;
        }

        _lastArrivalAt = now;
        var delay = TimeSpan.FromTicks(Math.Min(_arrivalIndex++ * ArrivalStagger.Ticks, ArrivalStaggerCap.Ticks));
        CardArrivalEffects.FadeIn(control, delay);
    }

    /// <summary>Its code arrived (a synthesis or a load finished): the card flashes once it has grown to show it.</summary>
    private void FlashLoadedCode(MutationVertex mutation)
    {
        if (string.IsNullOrWhiteSpace(mutation.ReplacementCode) || !CardArrivalEffects.AreEnabled)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (IsLoaded && GraphLayoutControl.GetVertexControl(mutation) is { } card)
            {
                CardArrivalEffects.Flash(card);
            }
        }));
    }
}
