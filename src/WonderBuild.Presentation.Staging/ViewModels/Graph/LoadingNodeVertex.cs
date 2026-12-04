
namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

public sealed class LoadingNodeVertex : StagingVertexBase
{
    public string Id { get; init; } = string.Empty;
    public string Label { get; init; } = "SYNAPSE";
    public string AccentColor { get; init; } = "#00F0FF";
    public double NodeSize { get; init; } = 54.0;
    public double OrbitRadius { get; set; } = 90.0;
    public double OrbitSpeedRadPerSec { get; init; } = 1.2;
    public double CurrentAngleRad { get; set; } = 0.0;
    public string SymbolGeometry { get; init; } = "M 0,0 L 4,4 L 0,8 Z";
    public string? ParentSatelliteId { get; init; }
    public double X { get; set; }
    public double Y { get; set; }
    public bool IsCenterCore => OrbitRadius <= 0 && ParentSatelliteId == null;
    public bool IsSubOrbiter => !string.IsNullOrEmpty(ParentSatelliteId);

    public override string DisplayTitle => Label;
}