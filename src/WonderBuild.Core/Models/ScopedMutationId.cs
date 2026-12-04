using System;
using System.Text.Json.Serialization;

namespace WonderBuild.Core.Models;

/// <summary>
/// Uniquely identifies a mutation by its parent scope ("direct" for primary plan targets,
/// or the alternative plan's ID) and its local mutation identifier, preventing ID collisions
/// across competing design alternatives.
/// </summary>
public readonly record struct ScopedMutationId : IEquatable<ScopedMutationId>
{
    public const string DirectScope = "direct";

    [JsonPropertyName("scope_id")]
    public string ScopeId { get; init; }

    [JsonPropertyName("mutation_id")]
    public string MutationId { get; init; }

    [JsonConstructor]
    public ScopedMutationId(string? scopeId, string mutationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mutationId);
        ScopeId = string.IsNullOrWhiteSpace(scopeId) ? DirectScope : scopeId.Trim();
        MutationId = mutationId.Trim();
    }

    public static ScopedMutationId Direct(string mutationId) => new(DirectScope, mutationId);

    public static ScopedMutationId ForAlternative(string alternativeId, string mutationId) =>
        new(alternativeId, mutationId);

    public bool IsDirect => string.Equals(ScopeId, DirectScope, StringComparison.OrdinalIgnoreCase);

    public bool Equals(ScopedMutationId other) =>
        string.Equals(ScopeId, other.ScopeId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(MutationId, other.MutationId, StringComparison.OrdinalIgnoreCase);

    public override int GetHashCode() =>
        HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(ScopeId ?? DirectScope),
            StringComparer.OrdinalIgnoreCase.GetHashCode(MutationId ?? string.Empty));

    public override string ToString() => $"{ScopeId}:{MutationId}";

    public static ScopedMutationId Parse(string compositeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(compositeId);
        int colonIdx = compositeId.IndexOf(':');
        if (colonIdx <= 0 || colonIdx == compositeId.Length - 1)
        {
            return Direct(compositeId);
        }

        return new ScopedMutationId(compositeId[..colonIdx], compositeId[(colonIdx + 1)..]);
    }
}