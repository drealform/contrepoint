using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using WonderBuild.Core.Context;
using WonderBuild.Core.Models;
using WonderBuild.Core.Prompts;

// Phase 0 (request_workspace_files): the files and usage symbols the discovery call asks for.
namespace WonderBuild.Core.Orchestration.Schemas
{
    public sealed record FileRequisitionSchema(
        [property: JsonPropertyName("intent"), SchemaPrompt(PromptIds.SchemaDiscoveryIntent)] string Intent,
        [property: JsonPropertyName("required_files"), SchemaPrompt(PromptIds.SchemaDiscoveryRequiredFiles)] IReadOnlyList<string> RequiredFiles,
        [property: JsonPropertyName("usage_symbols"), SchemaPrompt(PromptIds.SchemaDiscoveryUsageSymbols)] IReadOnlyList<string>? UsageSymbols = null
    ) : WonderBuild.Core.Llm.Schemas.IStructuredPayload;
}
