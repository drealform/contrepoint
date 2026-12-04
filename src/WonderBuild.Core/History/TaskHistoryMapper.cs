using System.Collections.Generic;
using Riok.Mapperly.Abstractions;

namespace WonderBuild.Core.History;

[Mapper]
public static partial class TaskHistoryMapper
{
    [MapperIgnoreSource(nameof(TaskRecord.UserPrompt))]
    [MapperIgnoreSource(nameof(TaskRecord.ProviderId))]
    [MapperIgnoreSource(nameof(TaskRecord.ErrorMessage))]
    [MapperIgnoreSource(nameof(TaskRecord.GraphJson))]
    [MapperIgnoreSource(nameof(TaskRecord.GraphSchemaVersion))]
    [MapperIgnoreSource(nameof(TaskRecord.ContextId))]
    [MapperIgnoreSource(nameof(TaskRecord.LogId))]
    [MapperIgnoreSource(nameof(TaskRecord.AttachmentPhases))]
    [MapperIgnoreSource(nameof(TaskRecord.LlmCalls))]
    [MapperIgnoreSource(nameof(TaskRecord.ScopePatterns))]
    [MapperIgnoreSource(nameof(TaskRecord.UseCraftStub))]
    [MapProperty(nameof(TaskRecord.Attachments), nameof(TaskHeaderRecord.AttachmentCount), Use = nameof(CountAttachments))]
    [MapProperty(nameof(TaskRecord.Usage), nameof(TaskHeaderRecord.TotalTokens), Use = nameof(TotalTokensOf))]
    public static partial TaskHeaderRecord ToHeaderRecord(TaskRecord task);

    private static long TotalTokensOf(TaskTokenUsage usage) => usage.TotalTokens;

    private static int CountAttachments(IReadOnlyList<TaskAttachmentRecord>? attachments) =>
        attachments?.Count ?? 0;
}