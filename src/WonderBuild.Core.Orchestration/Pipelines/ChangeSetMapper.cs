using System;
using System.Collections.Generic;
using System.Linq;
using Riok.Mapperly.Abstractions;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Orchestration.Pipelines;

[Mapper]
public static partial class ChangeSetMapper
{
    public static ChangeSet ToDomain(TaskOutlineSchema outline)
    {
        ArgumentNullException.ThrowIfNull(outline);
        return TaskOutlineNormalizer.NormalizePlan(outline);
    }

    [MapProperty(nameof(ChallengeItem.Category), nameof(PlanChallenge.Category))]
    [MapProperty(nameof(ChallengeItem.Severity), nameof(PlanChallenge.Severity))]
    public static partial PlanChallenge ToDomainChallenge(ChallengeItem challenge);

    public static partial IReadOnlyList<PlanChallenge> ToDomainChallenges(IReadOnlyList<ChallengeItem> challenges);

    [MapProperty(nameof(AlternativeOption.TargetChanges), nameof(PlanAlternative.Targets), Use = nameof(ToDomainTargets))]
    public static partial PlanAlternative ToDomainAlternativeCore(AlternativeOption option);

    public static PlanAlternative ToDomainAlternative(AlternativeOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        return TaskOutlineNormalizer.NormalizeAlternative(ToDomainAlternativeCore(option));
    }

    public static partial MutationTarget ToDomainTargetCore(TargetChangeItem target);

    public static MutationTarget ToDomainTarget(TargetChangeItem target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return TaskOutlineNormalizer.NormalizeTarget(ToDomainTargetCore(target));
    }

    public static IReadOnlyList<MutationTarget> ToDomainTargets(IReadOnlyList<TargetChangeItem> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        return targets.Select(ToDomainTarget).ToList();
    }

    [MapProperty(nameof(MutationTarget.ChallengeLevel), nameof(TargetChangeItem.ChallengeLevel), Use = nameof(MapToChallengeLevel))]
    [UserMapping(Default = true)]
    private static partial TargetChangeItem ToDtoCore(MutationTarget target);

    public static TargetChangeItem ToDto(MutationTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return ToDtoCore(target);
    }

    public static partial IReadOnlyList<TargetChangeItem> ToDto(IEnumerable<MutationTarget> targets);

    private static ChallengeLevel MapToChallengeLevel(string level)
        => Enum.TryParse<ChallengeLevel>(level, ignoreCase: true, out var parsedLevel)
            ? parsedLevel
            : ChallengeLevel.Moderate;
}