using WonderBuild.Core.Logging;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Presentation.Common.Services;

/// <summary>
/// Safe fallback / headless implementation of <see cref="ILogAnalysisDialogService"/>.
/// </summary>
public sealed class NoOpLogAnalysisDialogService : ILogAnalysisDialogService
{
    public void ShowDialog(LogAnalysisResult result)
    {
        // No-op for headless or unit test runs where UI is not present
    }
}
