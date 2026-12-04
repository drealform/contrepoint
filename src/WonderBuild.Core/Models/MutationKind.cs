using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WonderBuild.Core.Models;

/// <summary>
/// Ranked classification of a code mutation's primary role, ordered from lowest (1) to highest (8) review priority.
/// </summary>
[JsonConverter(typeof(MutationKindJsonConverter))]
public enum MutationKind
{
    Boilerplate = 1,
    Config = 2,
    Test = 3,
    Helper = 4,
    Ui = 5,
    Presentation = 6,
    Integration = 7,
    CoreLogic = 8
}

/// <summary>
/// Minimum <see cref="MutationKind"/> rank at or above which staging graph change cards auto-expand.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<MutationExpandThreshold>))]
public enum MutationExpandThreshold
{
    None = 0,
    All = (int)MutationKind.Boilerplate,
    Config = (int)MutationKind.Config,
    Test = (int)MutationKind.Test,
    Helper = (int)MutationKind.Helper,
    Ui = (int)MutationKind.Ui,
    Presentation = (int)MutationKind.Presentation,
    Integration = (int)MutationKind.Integration,
    CoreLogic = (int)MutationKind.CoreLogic
}

public static class MutationKinds
{
    public static bool ShouldAutoExpand(MutationKind? kind, MutationExpandThreshold threshold) =>
        threshold != MutationExpandThreshold.None &&
        kind.HasValue &&
        (int)kind.Value >= (int)threshold;

    public static IReadOnlyList<MutationExpandThreshold> ThresholdDisplayOrder { get; } = new[]
    {
        MutationExpandThreshold.None,
        MutationExpandThreshold.CoreLogic,
        MutationExpandThreshold.Integration,
        MutationExpandThreshold.Presentation,
        MutationExpandThreshold.Ui,
        MutationExpandThreshold.Helper,
        MutationExpandThreshold.Test,
        MutationExpandThreshold.Config,
        MutationExpandThreshold.All
    };

    public static string ThresholdDisplayName(MutationExpandThreshold threshold) => threshold switch
    {
        MutationExpandThreshold.None => "None (all collapsed)",
        MutationExpandThreshold.CoreLogic => "Core Logic only (8)",
        MutationExpandThreshold.Integration => "Integration+ (7+)",
        MutationExpandThreshold.Presentation => "Presentation+ (6+)",
        MutationExpandThreshold.Ui => "UI+ (5+)",
        MutationExpandThreshold.Helper => "Helper+ (4+)",
        MutationExpandThreshold.Test => "Test+ (3+)",
        MutationExpandThreshold.Config => "Config+ (2+)",
        MutationExpandThreshold.All => "All expanded (1+)",
        _ => threshold.ToString()
    };

    public static bool TryParse(string? raw, out MutationKind kind)
    {
        kind = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string key = raw.Trim()
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant();

        MutationKind? parsed = key switch
        {
            "boilerplate" => MutationKind.Boilerplate,
            "config" or "configuration" => MutationKind.Config,
            "test" or "tests" => MutationKind.Test,
            "helper" => MutationKind.Helper,
            "ui" => MutationKind.Ui,
            "presentation" or "presentationlogic" => MutationKind.Presentation,
            "integration" => MutationKind.Integration,
            "corelogic" => MutationKind.CoreLogic,
            _ => null
        };

        if (parsed is not { } value)
        {
            return false;
        }

        kind = value;
        return true;
    }
}

/// <summary>
/// Reads <see cref="MutationKind"/> case- and separator-tolerantly; rejects unknown values and non-string tokens.
/// </summary>
public sealed class MutationKindJsonConverter : JsonConverter<MutationKind>
{
    public const string ExpectedKindList = "Boilerplate, Config, Test, Helper, Ui, Presentation, Integration, CoreLogic";

    public override MutationKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException($"Mutation kind must be a JSON string, got {reader.TokenType}.");
        }

        var raw = reader.GetString();
        return MutationKinds.TryParse(raw, out var kind)
            ? kind
            : throw new JsonException($"Unknown mutation kind '{raw}'. Expected one of: {ExpectedKindList}.");
    }

    public override void Write(Utf8JsonWriter writer, MutationKind value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
