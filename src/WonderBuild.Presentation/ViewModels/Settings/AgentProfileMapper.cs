using Riok.Mapperly.Abstractions;
using WonderBuild.Core.Llm;

namespace WonderBuild.Presentation.ViewModels.Settings;

[Mapper]
public static partial class AgentProfileMapper
{
    [MapperIgnoreTarget(nameof(IAgentProfileModel.ApiKey))]
    [MapperIgnoreSource(nameof(ModelProviderConfig.ApiKey))]
    [MapperIgnoreSource(nameof(ModelProviderConfig.MaxErrorRetriesBeforeFallback))]
    [MapperIgnoreSource(nameof(ModelProviderConfig.UsesOpenAiResponses))]
    [MapProperty(nameof(ModelProviderConfig.FallbackProfileName), nameof(IAgentProfileModel.FallbackProfileName), Use = nameof(MapToViewModelOptionName))]
    [MapProperty(nameof(ModelProviderConfig.DiscoveryProfileName), nameof(IAgentProfileModel.DiscoveryProfileName), Use = nameof(MapToViewModelOptionName))]
    [MapProperty(nameof(ModelProviderConfig.DiscoveryReasoningEffort), nameof(IAgentProfileModel.DiscoveryReasoningEffort), Use = nameof(MapToViewModelThinkingLevel))]
    [MapProperty(nameof(ModelProviderConfig.SynthesisProfileName), nameof(IAgentProfileModel.SynthesisProfileName), Use = nameof(MapToViewModelOptionName))]
    [MapProperty(nameof(ModelProviderConfig.SynthesisReasoningEffort), nameof(IAgentProfileModel.SynthesisReasoningEffort), Use = nameof(MapToViewModelThinkingLevel))]
    [MapProperty(nameof(ModelProviderConfig.PlanningReasoningEffort), nameof(IAgentProfileModel.PlanningReasoningEffort), Use = nameof(MapToViewModelThinkingLevel))]
    public static partial void ApplyConfigToViewModel(ModelProviderConfig config, IAgentProfileModel viewModel);

    [MapperIgnoreTarget(nameof(ModelProviderConfig.ApiKey))]
    [MapperIgnoreTarget(nameof(ModelProviderConfig.MaxErrorRetriesBeforeFallback))]
    [MapperIgnoreSource(nameof(IAgentProfileModel.ApiKey))]
    [MapProperty(nameof(IAgentProfileModel.BaseUrl), nameof(ModelProviderConfig.BaseUrl), Use = nameof(NormalizeBaseUrl))]
    [MapProperty(nameof(IAgentProfileModel.FallbackProfileName), nameof(ModelProviderConfig.FallbackProfileName), Use = nameof(NormalizeOptionalName))]
    [MapProperty(nameof(IAgentProfileModel.DiscoveryProfileName), nameof(ModelProviderConfig.DiscoveryProfileName), Use = nameof(NormalizeOptionalName))]
    [MapProperty(nameof(IAgentProfileModel.DiscoveryReasoningEffort), nameof(ModelProviderConfig.DiscoveryReasoningEffort), Use = nameof(NormalizeOptionalThinkingLevel))]
    [MapProperty(nameof(IAgentProfileModel.SynthesisProfileName), nameof(ModelProviderConfig.SynthesisProfileName), Use = nameof(NormalizeOptionalName))]
    [MapProperty(nameof(IAgentProfileModel.SynthesisReasoningEffort), nameof(ModelProviderConfig.SynthesisReasoningEffort), Use = nameof(NormalizeOptionalThinkingLevel))]
    [MapProperty(nameof(IAgentProfileModel.PlanningReasoningEffort), nameof(ModelProviderConfig.PlanningReasoningEffort), Use = nameof(NormalizeOptionalThinkingLevel))]
    public static partial ModelProviderConfig ToConfigInternal(IAgentProfileModel viewModel);

    public static ModelProviderConfig ToConfig(AgentProfileItemViewModel viewModel)
    {
        var config = ToConfigInternal(viewModel);
        if (!config.UseStrictJsonSchema)
        {
            config = config with { SendJsonSchemaInPrompt = true };
        }
        return config with { ApiKey = string.Empty };
    }

    private static string? NormalizeBaseUrl(string? baseUrl) =>
        string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl.Trim();

    private static string? NormalizeOptionalName(string? name) =>
        (string.IsNullOrWhiteSpace(name) || name.StartsWith('['))
            ? null
            : name;

    private static string MapToViewModelOptionName(string? name) =>
        (string.IsNullOrWhiteSpace(name) || name.StartsWith('['))
            ? AgentProfilesSettingsSectionViewModel.NoneOption
            : name;

    private static string? NormalizeOptionalThinkingLevel(string? name) =>
        (string.IsNullOrWhiteSpace(name) || name.StartsWith('['))
            ? null
            : name;

    private static string MapToViewModelThinkingLevel(string? name) =>
        (string.IsNullOrWhiteSpace(name) || name.StartsWith('['))
            ? AgentProfilesSettingsSectionViewModel.UseSelectedOption
            : name;
}
