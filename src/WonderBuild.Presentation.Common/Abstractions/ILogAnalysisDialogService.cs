using WonderBuild.Core.Logging;

namespace WonderBuild.Presentation.Common.Abstractions;

public interface ILogAnalysisDialogService
{
    void ShowDialog(LogAnalysisResult result);
}
