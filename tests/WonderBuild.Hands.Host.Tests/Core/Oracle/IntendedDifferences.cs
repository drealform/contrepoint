using System.Text.Json;

namespace WonderBuild.Hands.Host.Tests.Core.Oracle;

/// <summary>
/// Frozen cases whose TypeScript answer was wrong and that the C# core now answers differently on purpose. The fixtures
/// stay as the TypeScript core wrote them; each corrected behavior is one file in Fixtures/intended/ listing the cases it
/// changes, why, and the test that pins the new answer:
/// <code>{ "reason": "...", "test": "Class.Method", "cases": [ { "area": "locator", "index": 123 } ] }</code>
/// The replay skips a listed case only while it still differs: <see cref="IntendedDifferencesTests"/> fails when a listed
/// case answers as the TypeScript core did again (the entry is stale, or the fix was lost).
/// </summary>
internal static class IntendedDifferences
{
    public sealed record Entry(string File, string Reason, string Test, IReadOnlyList<(string Area, int Index)> Cases);

    private static readonly Lazy<IReadOnlyList<Entry>> Loaded = new(Load);
    private static readonly Lazy<HashSet<(string, int)>> Listed =
        new(() => Loaded.Value.SelectMany(e => e.Cases).ToHashSet());

    public static IReadOnlyList<Entry> All => Loaded.Value;

    public static bool Covers(string area, int index) => Listed.Value.Contains((area, index));

    private static IReadOnlyList<Entry> Load()
    {
        string dir = Path.Combine(OracleFixture.FixtureDir, "intended");
        if (!Directory.Exists(dir)) return [];
        var entries = new List<Entry>();
        foreach (string file in Directory.EnumerateFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            string reason = root.GetProperty("reason").GetString() ?? "";
            string test = root.GetProperty("test").GetString() ?? "";
            var cases = root.GetProperty("cases").EnumerateArray()
                .Select(c => (c.GetProperty("area").GetString()!, c.GetProperty("index").GetInt32())).ToList();
            entries.Add(new Entry(Path.GetFileName(file), reason, test, cases));
        }
        return entries;
    }
}

public sealed class IntendedDifferencesTests
{
    [Fact]
    public void EveryEntryNamesAReasonATestAndCasesThatStillDiffer()
    {
        var stale = new List<string>();
        foreach (var entry in IntendedDifferences.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Reason), $"{entry.File}: no reason");
            Assert.False(string.IsNullOrWhiteSpace(entry.Test), $"{entry.File}: no test");
            Assert.NotEmpty(entry.Cases);
            foreach (var (area, index) in entry.Cases)
            {
                var all = OracleFixture.Load(area);
                Assert.InRange(index, 0, all.Count - 1);
                if (!OracleReplay.Check(all, index).Any()) stale.Add($"{entry.File}: {area} #{index}");
            }
        }
        Assert.True(stale.Count == 0,
            "These answer as the TypeScript core did again (or a rule covers them now); drop them from the list or restore the fix: " +
            string.Join("; ", stale));
    }
}
