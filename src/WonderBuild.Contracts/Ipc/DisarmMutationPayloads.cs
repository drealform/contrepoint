using System;
using System.Text.Json.Serialization;
using WonderBuild.Core.Attributes;

namespace WonderBuild.Core.Ipc;

[GenerateTypeScript]
public sealed record DisarmMutationPayload(
    [property: JsonPropertyName("mutationId")] string MutationId,
    [property: JsonPropertyName("armSessionToken")] Guid? ArmSessionToken = null
);

[GenerateTypeScript]
public sealed record MutationDisarmedEventPayload(
    [property: JsonPropertyName("mutationId")] string MutationId,
    [property: JsonPropertyName("armSessionToken")] Guid? ArmSessionToken = null,
    [property: JsonPropertyName("reason")] string Reason = ""
);