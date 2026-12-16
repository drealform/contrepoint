using System;
using System.Windows;
using System.Windows.Media;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Wpf.Views;

/// <summary>
/// A card whose detail opens or closes keeps its top edge where it was on screen while the re-layout moves the other
/// cards, as in the Godot app. The layout itself is not changed: during its move animation the view scrolls by however
/// far the card has drifted, frame by frame, so it follows any easing and any change of the canvas size. Only the
/// vertical edge, and only as far as the scroll range allows: a card near the top of a short graph can still move.
/// </summary>
public partial class StagingGraphView
{
    private MutationVertex? _lastDetailChange;
    private FrameworkElement? _heldCard;
    private double _heldCardTop;
    private DateTime _holdCardTopUntil;
    private bool _holdingCardTop;

    /// <summary>
    /// The card to hold is the one that opened: arming the next change closes one card and opens another, and the
    /// user is looking at the one that opened.
    /// </summary>
    private void NoteDetailChange(MutationVertex mutation)
    {
        if (_lastDetailChange is not { ShowsDetail: true } || mutation.ShowsDetail)
        {
            _lastDetailChange = mutation;
        }
    }

    /// <summary>Remembers where the changed card's top is on screen, before the re-layout moves it.</summary>
    private void CaptureHeldCardTop()
    {
        StopHoldingCardTop();
        var mutation = _lastDetailChange;
        _lastDetailChange = null;
        if (mutation == null ||
            GraphLayoutControl.GetVertexControl(mutation) is not { ActualHeight: > 0 } card ||
            !GraphScrollViewer.IsAncestorOf(card))
        {
            return;
        }

        _heldCard = card;
        _heldCardTop = card.TranslatePoint(new Point(0, 0), GraphScrollViewer).Y;
    }

    /// <summary>Holds the captured card's top for as long as the re-layout's move animation runs.</summary>
    private void StartHoldingCardTop()
    {
        if (_heldCard == null || _holdingCardTop)
        {
            return;
        }

        _holdCardTopUntil = DateTime.UtcNow + GraphLayoutControl.AnimationLength + SettledFitMargin;
        _holdingCardTop = true;
        CompositionTarget.Rendering += OnHoldCardTopFrame;
    }

    private void OnHoldCardTopFrame(object? sender, EventArgs e)
    {
        if (_heldCard is not { } card || !IsLoaded || DateTime.UtcNow > _holdCardTopUntil ||
            !GraphScrollViewer.IsAncestorOf(card))
        {
            StopHoldingCardTop();
            return;
        }

        // The animation has moved the card's position this frame; arrange first so the measured top is this frame's.
        GraphScrollViewer.UpdateLayout();
        double drift = card.TranslatePoint(new Point(0, 0), GraphScrollViewer).Y - _heldCardTop;
        if (Math.Abs(drift) >= 0.5)
        {
            GraphScrollViewer.ScrollToVerticalOffset(GraphScrollViewer.VerticalOffset + drift);
        }
    }

    /// <summary>Stops holding: a fit, a new graph, the user's own pan or zoom, or leaving the view take over.</summary>
    private void StopHoldingCardTop()
    {
        if (_holdingCardTop)
        {
            CompositionTarget.Rendering -= OnHoldCardTopFrame;
            _holdingCardTop = false;
        }

        _heldCard = null;
    }
}
