using System;

namespace WonderBuild.Presentation.Staging.Services;

/// <summary>
/// The IDE could not be asked for its workspace (disconnected, or the request failed), so whether a file is in the
/// workspace is unknown. Distinct from a file that is genuinely not there.
/// </summary>
public sealed class WorkspaceUnavailableException : Exception
{
    public WorkspaceUnavailableException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}
