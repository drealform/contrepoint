using Riok.Mapperly.Abstractions;
using WonderBuild.Core.Llm.Schemas;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

[Mapper]
public static partial class ChangeSetAssemblyMapper
{
    [MapperIgnoreSource(nameof(TargetChangeItem.FilePath))]
    [MapperIgnoreTarget(nameof(CodeMutation.Warning))]
    public static partial CodeMutation ToCodeMutation(TargetChangeItem target, string replacementCode);
}
