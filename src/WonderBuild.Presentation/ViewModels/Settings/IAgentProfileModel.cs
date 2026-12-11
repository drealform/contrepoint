namespace WonderBuild.Presentation.ViewModels.Settings;

public interface IAgentProfileModel
{
    string ProfileName { get; set; }
    string ProviderId { get; set; }
    string ModelName { get; set; }
    string ApiKey { get; set; }
    string? BaseUrl { get; set; }
    int ContextWindow { get; set; }
    double Temperature { get; set; }
    int? MaxOutputTokens { get; set; }
    bool UseStrictJsonSchema { get; set; }
    bool UseStreaming { get; set; }
    bool SupportsForcedToolChoice { get; set; }
    bool ForcedToolChoiceOnlyWithoutReasoning { get; set; }
    bool SendJsonSchemaInPrompt { get; set; }
    bool PassReasoningEffort { get; set; }
    bool HasNone { get; set; }
    bool HasMinimal { get; set; }
    bool KeepProxyChats { get; set; }
    bool CacheRunContext { get; set; }
    bool CacheDiscoveryOutline { get; set; }
    bool WarmRunContextCache { get; set; }
    string? FallbackProfileName { get; set; }
    string? DiscoveryProfileName { get; set; }
    string? DiscoveryReasoningEffort { get; set; }
    string? SynthesisProfileName { get; set; }
    string? SynthesisReasoningEffort { get; set; }
    string? PlanReasoningEffort { get; set; }
    int MaxConcurrentRequests { get; set; }
    int StallTimeoutSeconds { get; set; }
    double Phase0LatencyWarningSeconds { get; set; }
    double Phase0LatencyDangerSeconds { get; set; }
    double Phase1LatencyWarningSeconds { get; set; }
    double Phase1LatencyDangerSeconds { get; set; }
    double Phase2LatencyWarningSeconds { get; set; }
    double Phase2LatencyDangerSeconds { get; set; }
    double GeneralLatencyWarningSeconds { get; set; }
    double GeneralLatencyDangerSeconds { get; set; }
}