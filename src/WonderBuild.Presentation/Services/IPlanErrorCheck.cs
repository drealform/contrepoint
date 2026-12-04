using System;
using System.Threading.Tasks;

namespace WonderBuild.Presentation.Services;

/// <summary>Checks a plan task's applied changes for new errors (docs/plan-feature.md, decision 34).</summary>
public interface IPlanErrorCheck
{
    /// <summary>
    /// Waits for the check of the run <paramref name="taskRecordId"/>'s changes: a description of the new errors, or null
    /// when there are none, the run is not the one being checked, or the check takes too long (its result is then kept on
    /// the planned task as a warning when it comes).
    /// </summary>
    Task<string?> NewErrorsAfterApplyAsync(Guid planId, Guid taskRecordId);
}
