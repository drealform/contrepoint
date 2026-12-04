using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;

namespace WonderBuild.Presentation.Abstractions;

public interface IAgentProfileProvider
{
    ModelProviderConfig? GetActiveProfileConfig();
    string SelectedReasoningLevel { get; }
}
