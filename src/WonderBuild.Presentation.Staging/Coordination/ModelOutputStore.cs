#nullable enable
using WonderBuild.Core.History;

namespace WonderBuild.Presentation.Staging.Coordination;

/// <summary>What the models produced for a task and what the tool changed in it. Safe to record from any thread.</summary>
public sealed class ModelOutputStore
{
    private readonly object _lock = new();
    private readonly List<ModelOutputEntry> _outputs = new();
    private readonly List<ToolAdjustment> _adjustments = new();

    public TaskModelOutput Current
    {
        get
        {
            lock (_lock) return new TaskModelOutput(_outputs.ToArray(), _adjustments.ToArray());
        }
    }

    /// <summary>
    /// Adds a model's raw output and/or the tool's changes to it. Adjustments without a scope get <paramref name="scopeId"/>
    /// (a branch synthesized on its own); without either they belong to the active plan. Returns true when a change of
    /// meaning was added (the nodes' markers need redrawing).
    /// </summary>
    public bool Record(ModelOutputEvent modelEvent, string? scopeId)
    {
        ArgumentNullException.ThrowIfNull(modelEvent);

        lock (_lock)
        {
            if (modelEvent.Output != null && _outputs.Count < TaskModelOutput.MaxEntries)
            {
                _outputs.Add(modelEvent.Output);
            }

            foreach (var adjustment in modelEvent.Adjustments)
            {
                _adjustments.Add(adjustment.ScopeId == null && scopeId != null ? adjustment with { ScopeId = scopeId } : adjustment);
            }
        }

        return modelEvent.Adjustments.Any(a => a.Kind == ToolAdjustmentKind.Meaning);
    }

    /// <summary>Replaces everything with a restored task's output (or clears it).</summary>
    public void Set(TaskModelOutput? output)
    {
        lock (_lock)
        {
            _outputs.Clear();
            _adjustments.Clear();
            if (output == null) return;
            _outputs.AddRange(output.Outputs ?? Array.Empty<ModelOutputEntry>());
            _adjustments.AddRange(output.Adjustments ?? Array.Empty<ToolAdjustment>());
        }
    }
}
