using System.Collections.Concurrent;
using System.Diagnostics;
using Xunit.Abstractions;

namespace WonderBuild.Hands.Host.Tests.Core.Oracle;

/// <summary>
/// The C# core against the TypeScript core's frozen answers (Core/Oracle/Fixtures, see <see cref="OracleFixture"/>): a
/// case is asked again of the C# and must be answered exactly as the core answered it (a listed intended difference
/// aside, <see cref="IntendedDifferences"/>).
/// <list type="bullet">
/// <item>A local run replays a fixed sample, one case in <see cref="SampleStride"/> of every area and group (an entry
/// point), in about a second.</item>
/// <item>Every case runs in CI, in a mutation run and on demand (Category=Slow): one row per area, group and chunk of at
/// most <see cref="ChunkSize"/> cases, so a mutation run maps each mutant to the few rows that reach it and runs only
/// those.</item>
/// </list>
/// </summary>
public sealed class OracleReplayTests(ITestOutputHelper output)
{
    private const int MaxReported = 20;

    /// <summary>Cases per row of the full replay: small enough that a mutation run reaches a rarely used line through few rows.</summary>
    private const int ChunkSize = 250;

    /// <summary>The local sample takes every case whose place in its group is a multiple of this (the first one always).</summary>
    private const int SampleStride = 10;

    public static TheoryData<string, string> Samples()
    {
        var data = new TheoryData<string, string>();
        foreach (string area in OracleFixture.Areas())
        {
            var cases = OracleFixture.Load(area);
            foreach (string group in Enumerable.Range(0, cases.Count).Select(cases.GroupOf).Distinct()) data.Add(area, group);
        }
        return data;
    }

    public static TheoryData<string, string, int> Chunks()
    {
        var data = new TheoryData<string, string, int>();
        foreach (string area in OracleFixture.Areas())
        {
            var cases = OracleFixture.Load(area);
            foreach (var group in Enumerable.Range(0, cases.Count).GroupBy(cases.GroupOf))
            {
                int chunks = (group.Count() + ChunkSize - 1) / ChunkSize;
                for (int chunk = 0; chunk < chunks; chunk++) data.Add(area, group.Key, chunk);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void TheCSharpCoreAnswersAsTheTypeScriptCoreDidOnASample(string area, string group)
    {
        var all = OracleFixture.Load(area);
        var cases = Enumerable.Range(0, all.Count).Where(i => all.GroupOf(i) == group).Where((_, place) => place % SampleStride == 0).ToList();
        Replay(all, area, $"{area}/{group} (sample)", cases);
    }

    [Theory]
    [Trait("Category", "Slow")]
    [MemberData(nameof(Chunks))]
    public void TheCSharpCoreAnswersAsTheTypeScriptCoreDid(string area, string group, int chunk)
    {
        var all = OracleFixture.Load(area);
        var cases = Enumerable.Range(0, all.Count).Where(i => all.GroupOf(i) == group).Skip(chunk * ChunkSize).Take(ChunkSize).ToList();
        Replay(all, area, $"{area}/{group}#{chunk}", cases);
    }

    private void Replay(OracleFixture.Cases all, string area, string label, List<int> cases)
    {
        Assert.NotEmpty(cases);

        var watch = Stopwatch.StartNew();
        var differences = new ConcurrentQueue<string>();
        int count = 0;
        Parallel.ForEach(cases, (i, state) =>
        {
            if (IntendedDifferences.Covers(area, i)) return;
            foreach (string difference in OracleReplay.Check(all, i))
            {
                if (Interlocked.Increment(ref count) > MaxReported)
                {
                    state.Stop();
                    return;
                }
                differences.Enqueue($"#{i} {difference}");
            }
        });
        output.WriteLine($"{label}: {cases.Count} cases in {watch.ElapsedMilliseconds} ms, {differences.Count}{(count > MaxReported ? "+" : "")} differences");
        foreach (string difference in differences) output.WriteLine(difference);
        Assert.True(differences.IsEmpty, $"{differences.Count}{(count > MaxReported ? "+" : "")} answers differ from the core's; first:\n{differences.FirstOrDefault()}");
    }
}
