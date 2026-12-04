using WonderBuild.Benchmarking.Models;

namespace WonderBuild.Benchmarking.Scoring;

/// <summary>Shared pieces of a mechanical result: truncation check, score caps, weighted score, path normalization.</summary>
internal static class MechanicalScoring
{
    internal static void AddTruncationCheck(
        List<BenchmarkCheckOutcome> checks,
        List<string> driftFlags,
        bool truncated,
        ref double? cap)
    {
        checks.Add(new BenchmarkCheckOutcome(
            "Complete non-truncated JSON",
            !truncated,
            1.5,
            truncated ? "Response JSON was EOF-truncated and repaired." : "Complete JSON without truncation."));
        if (truncated)
        {
            driftFlags.Add("eof_truncated");
            cap = MinCap(cap, 4.0);
        }
    }

    internal static BenchmarkMechanicalResult FailedParse(string detail) =>
        new(
            ParsedCleanly: false,
            RequiredRepairOrTruncation: false,
            MechanicalScore: 0.0,
            QualityScoreCap: 0.0,
            Checks: new[] { new BenchmarkCheckOutcome("Schema deserialization", false, 10.0, detail) },
            DriftFlags: new[] { "parse_failure" });

    internal static BenchmarkMechanicalResult FinalizeResult(
        bool parsedCleanly,
        bool requiredRepairOrTruncation,
        List<BenchmarkCheckOutcome> checks,
        List<string> driftFlags,
        double? cap)
    {
        double totalWeight = checks.Sum(c => c.Weight);
        double earnedWeight = checks.Where(c => c.Passed).Sum(c => c.Weight);
        double score = totalWeight > 0
            ? Math.Round((earnedWeight / totalWeight) * 10.0, 1, MidpointRounding.AwayFromZero)
            : 10.0;

        if (cap.HasValue && score > cap.Value)
        {
            score = cap.Value;
        }

        return new BenchmarkMechanicalResult(
            ParsedCleanly: parsedCleanly,
            RequiredRepairOrTruncation: requiredRepairOrTruncation,
            MechanicalScore: score,
            QualityScoreCap: cap,
            Checks: checks,
            DriftFlags: driftFlags.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    internal static Dictionary<string, string> BuildNormalizedFileMap(IReadOnlyDictionary<string, string>? files)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (files == null) return map;

        foreach (var kv in files)
        {
            string norm = NormalizePath(kv.Key);
            map[norm] = kv.Value;
            map[kv.Key] = kv.Value;
        }

        return map;
    }

    internal static double MinCap(double? current, double candidate) =>
        current.HasValue ? Math.Min(current.Value, candidate) : candidate;

    internal static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        string p = path.Trim().Replace('\\', '/');
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        return p.TrimStart('/');
    }
}
