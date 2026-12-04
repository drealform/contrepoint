using System.Text.Json.Serialization;
using WonderBuild.Core.Context;

namespace WonderBuild.Core.Orchestration.Schemas;

[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    AllowTrailingCommas = true,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    GenerationMode = JsonSourceGenerationMode.Default)]
[JsonSerializable(typeof(TaskOutlineSchema))]
[JsonSerializable(typeof(BatchMutationCodeResultSchema))]
[JsonSerializable(typeof(MutationCodeResult))]
[JsonSerializable(typeof(FileRequisitionSchema))]
[JsonSerializable(typeof(SovereignFlowResponse))]
[JsonSerializable(typeof(TargetMutationsDagSchema))]
[JsonSerializable(typeof(FileToCurate))]
[JsonSerializable(typeof(CodeMutation))]
[JsonSerializable(typeof(TargetChangeItem))]
[JsonSerializable(typeof(AlternativeOption))]
[JsonSerializable(typeof(ChallengeItem))]
[JsonSerializable(typeof(PlanDraftSchema))]
public sealed partial class OrchestrationJsonContext : JsonSerializerContext
{
}
