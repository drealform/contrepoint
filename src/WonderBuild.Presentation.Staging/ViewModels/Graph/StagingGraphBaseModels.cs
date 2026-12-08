using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using QuikGraph;
using WonderBuild.Core.Llm.Schemas;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

public interface IStagingVertex : INotifyPropertyChanged
{
    string DisplayTitle { get; }
    bool IsRead { get; set; }
}

public sealed record SolarRayTarget(string PlanetId, string RayColor);
public sealed class StagingGraph : BidirectionalGraph<IStagingVertex, Edge<IStagingVertex>>
{
    public double SpinnerIntensity { get; set; }
    public List<SolarRayTarget> ActiveRays { get; set; } = new();

    private IReadOnlyList<IStagingVertex>? _pendingLocate;

    /// <summary>
    /// Raised when a jump asks to show some of this graph's cards (Architecture's "Show in Staging Area", a staging
    /// card's ▣ chip opening the map): the view showing the graph brings them into view. UI thread.
    /// </summary>
    public event Action<IReadOnlyList<IStagingVertex>>? LocateRequested;

    /// <summary>
    /// Asks the view to bring <paramref name="vertices"/> into view. The request is also kept until a view takes it
    /// (<see cref="TakePendingLocate"/>), since a jump switches tabs first and the view may mount the graph only later.
    /// </summary>
    /// <param name="blink">The view also blinks the cards a few times once they are in view, so the eye finds them.</param>
    public void RequestLocate(IReadOnlyList<IStagingVertex> vertices, bool blink = false)
    {
        if (vertices.Count == 0) return;
        _pendingLocate = vertices;
        _pendingLocateBlinks = blink;
        LocateRequested?.Invoke(vertices);
    }

    private bool _pendingLocateBlinks;

    /// <summary>The cards a jump asked to show that no view has brought into view yet; null when none.</summary>
    public IReadOnlyList<IStagingVertex>? PendingLocate => _pendingLocate;

    /// <summary>Whether the pending request asks for the cards to blink once in view.</summary>
    public bool PendingLocateBlinks => _pendingLocate != null && _pendingLocateBlinks;

    /// <summary>The cards a jump asked to show that no view has brought into view yet (then cleared); null when none.</summary>
    public IReadOnlyList<IStagingVertex>? TakePendingLocate()
    {
        var pending = _pendingLocate;
        _pendingLocate = null;
        _pendingLocateBlinks = false;
        return pending;
    }

    /// <summary>
    /// Raised when the user removes some of this graph's cards (a rejected change, a removed plan task, a removed
    /// architecture room, flow map or group), while the cards are still shown: the view may let them disintegrate.
    /// Never raised when a graph is built, restored or navigated. UI thread.
    /// </summary>
    public event Action<IReadOnlyList<IStagingVertex>>? RemovedByUser;

    /// <summary>Tells the view showing this graph that the user removed <paramref name="vertices"/>; call before they leave it.</summary>
    public void AnnounceRemovedByUser(IReadOnlyList<IStagingVertex> vertices)
    {
        if (vertices.Count == 0) return;
        RemovedByUser?.Invoke(vertices);
    }
}