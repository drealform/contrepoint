using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using WonderBuild.Core.Context;
using WonderBuild.Core.Models;

// Lenient readers for the enums the model writes in the orchestration schemas.
namespace WonderBuild.Core.Orchestration.Schemas
{
    public sealed class FlexibleChallengeCategoryConverter : JsonConverter<ChallengeCategory>
    {
        public override ChallengeCategory Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                var raw = reader.GetString()?.Trim();
                if (!string.IsNullOrEmpty(raw))
                {
                    if (Enum.TryParse<ChallengeCategory>(raw, ignoreCase: true, out var parsed))
                    {
                        return parsed;
                    }

                    var normalized = raw.Replace("_", string.Empty).Replace("-", string.Empty).Replace(" ", string.Empty).ToLowerInvariant();
                    if (normalized.Contains("concurren") || normalized.Contains("thread") || normalized.Contains("race") || normalized.Contains("async") || normalized.Contains("sync"))
                        return ChallengeCategory.Concurrency;
                    if (normalized.Contains("exception") || normalized.Contains("error") || normalized.Contains("cancel") || normalized.Contains("resilien") || normalized.Contains("fault"))
                        return ChallengeCategory.ExceptionHandling;
                    if (normalized.Contains("logic") || normalized.Contains("bug") || normalized.Contains("correct") || normalized.Contains("algorithm"))
                        return ChallengeCategory.Logic;
                    if (normalized.Contains("secur") || normalized.Contains("auth") || normalized.Contains("vulnerab") || normalized.Contains("inject"))
                        return ChallengeCategory.Security;
                    if (normalized.Contains("edge") || normalized.Contains("boundary") || normalized.Contains("null") || normalized.Contains("validat"))
                        return ChallengeCategory.EdgeCase;
                    if (normalized.Contains("perf") || normalized.Contains("memory") || normalized.Contains("alloc") || normalized.Contains("latency") || normalized.Contains("optimiz"))
                        return ChallengeCategory.Performance;
                    if (normalized.Contains("clarif") || normalized.Contains("ambigu") || normalized.Contains("question") || normalized.Contains("requir"))
                        return ChallengeCategory.Clarification;
                }
            }

            // An object or array is skipped whole, so the rest of the payload still parses.
            reader.Skip();
            return ChallengeCategory.Architecture;
        }

        public override void Write(Utf8JsonWriter writer, ChallengeCategory value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(value.ToString().ToLowerInvariant());
        }
    }

    public sealed class FlexibleChallengeLevelConverter : JsonConverter<ChallengeLevel>
    {
        public override ChallengeLevel Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                var raw = reader.GetString()?.Trim().ToLowerInvariant();
                return raw switch
                {
                    "trivial" or "easy" => ChallengeLevel.Trivial,
                    "low" or "minor" => ChallengeLevel.Low,
                    "moderate" or "medium" or "normal" => ChallengeLevel.Moderate,
                    "high" or "hard" => ChallengeLevel.High,
                    "complex" or "critical" or "expert" => ChallengeLevel.Complex,
                    _ => ChallengeLevel.Moderate
                };
            }

            // An object or array is skipped whole, so the rest of the payload still parses.
            reader.Skip();
            return ChallengeLevel.Moderate;
        }

        public override void Write(Utf8JsonWriter writer, ChallengeLevel value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(value.ToString());
        }
    }

    /// <summary>Reads the model's action leniently (current names, legacy Replace/Delete, common synonyms); unknown values fail.</summary>
    public sealed class FlexibleMutationActionConverter : JsonConverter<MutationAction>
    {
        public const string ExpectedActionList = "InsertBefore, ReplaceBlock, DeleteBlock, ReplaceSymbol, DeleteSymbol, CreateFile, ReplaceFile, DeleteFile";

        public override MutationAction Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
            {
                throw new JsonException($"Mutation action must be a JSON string, got {reader.TokenType}.");
            }

            var raw = reader.GetString();
            return TryParseAction(raw, out var action)
                ? action
                : throw new JsonException($"Unknown mutation action '{raw}'. Expected one of: {ExpectedActionList}.");
        }

        public override void Write(Utf8JsonWriter writer, MutationAction value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());

        public static bool TryParseAction(string? raw, out MutationAction action)
        {
            if (MutationActions.TryParse(raw, legacyWholeSymbol: false, out action)) return true;

            string key = (raw ?? string.Empty).Trim().Replace("_", string.Empty).Replace("-", string.Empty).Replace(" ", string.Empty).ToLowerInvariant();
            MutationAction? synonym = key switch
            {
                "newfile" or "addfile" => MutationAction.CreateFile,
                "rewritefile" or "overwritefile" => MutationAction.ReplaceFile,
                "removefile" => MutationAction.DeleteFile,
                "prepend" => MutationAction.InsertBefore,
                "modify" or "edit" or "update" => MutationAction.ReplaceBlock,
                _ => null
            };
            action = synonym ?? default;
            return synonym.HasValue;
        }
    }
}
