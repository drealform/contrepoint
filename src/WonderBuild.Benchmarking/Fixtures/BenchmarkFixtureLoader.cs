using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Serilog;
using WonderBuild.Benchmarking.Models;

namespace WonderBuild.Benchmarking.Fixtures;

public sealed record BenchmarkFixtureLoadResult(
    IReadOnlyList<BenchmarkFixture> Fixtures,
    IReadOnlyList<string> UserWarnings);

/// <summary>
/// Loads and fail-fast validates shipped benchmark fixtures (&lt;bin&gt;\Benchmarks\*.json) and optional user-added
/// fixtures (%APPDATA%\Contrepoint\benchmarks\*.json). Faulty user fixtures are skipped with visible warnings so they
/// never break the built-in suite.
/// </summary>
public sealed class BenchmarkFixtureLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static string BinFixturesFolder => Path.Combine(AssemblyFolder ?? AppContext.BaseDirectory, "Benchmarks");
    public static string UserFixturesFolderIn(string appFolder) => Path.Combine(appFolder, "benchmarks");

    private static string? AssemblyFolder =>
        string.IsNullOrEmpty(typeof(BenchmarkFixtureLoader).Assembly.Location)
            ? null
            : Path.GetDirectoryName(typeof(BenchmarkFixtureLoader).Assembly.Location);

    private readonly string _builtInFolder;
    private readonly string? _userFolder;

    public BenchmarkFixtureLoader(string? builtInFolder = null, string? userFolder = null)
    {
        _builtInFolder = builtInFolder ?? BinFixturesFolder;
        _userFolder = userFolder;
    }

    public IReadOnlyList<BenchmarkFixture> LoadAll() => LoadAllWithWarnings().Fixtures;

    public BenchmarkFixtureLoadResult LoadAllWithWarnings()
    {
        var byId = new Dictionary<string, BenchmarkFixture>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<BenchmarkFixture>();
        var warnings = new List<string>();

        LoadFolder(_builtInFolder, isBuiltIn: true, byId, ordered, warnings);

        if (!string.IsNullOrWhiteSpace(_userFolder) && Directory.Exists(_userFolder))
        {
            LoadFolder(_userFolder, isBuiltIn: false, byId, ordered, warnings);
        }

        return new BenchmarkFixtureLoadResult(ordered, warnings);
    }

    private static void LoadFolder(
        string folder,
        bool isBuiltIn,
        Dictionary<string, BenchmarkFixture> byId,
        List<BenchmarkFixture> ordered,
        List<string> warnings)
    {
        if (!Directory.Exists(folder))
        {
            if (isBuiltIn)
            {
                throw new DirectoryNotFoundException($"Shipped benchmark fixtures folder not found: '{folder}'.");
            }
            return;
        }

        var files = Directory.GetFiles(folder, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase);

        foreach (string file in files)
        {
            try
            {
                string json = File.ReadAllText(file);
                var fixture = JsonSerializer.Deserialize<BenchmarkFixture>(json, JsonOptions)
                    ?? throw new InvalidDataException($"Benchmark fixture '{file}' deserialized to null.");

                ValidateFixture(fixture, file);

                if (byId.TryGetValue(fixture.Id, out var existing))
                {
                    int idx = ordered.IndexOf(existing);
                    if (idx >= 0) ordered[idx] = fixture;
                    byId[fixture.Id] = fixture;
                }
                else
                {
                    byId[fixture.Id] = fixture;
                    ordered.Add(fixture);
                }
            }
            catch (Exception ex) when (!isBuiltIn)
            {
                string name = Path.GetFileName(file);
                string warning = $"Skipped invalid user fixture '{name}': {ex.Message}";
                warnings.Add(warning);
                Log.Warning(ex, "[Benchmark] {Warning}", warning);
            }
        }
    }

    public static void ValidateFixture(BenchmarkFixture fixture, string sourceName)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        if (string.IsNullOrWhiteSpace(fixture.Id))
            throw new InvalidDataException($"Fixture '{sourceName}' is missing 'id'.");
        if (string.IsNullOrWhiteSpace(fixture.Title))
            throw new InvalidDataException($"Fixture '{sourceName}' is missing 'title'.");
        if (string.IsNullOrWhiteSpace(fixture.UserPrompt))
            throw new InvalidDataException($"Fixture '{sourceName}' is missing 'user_prompt'.");
        if (string.IsNullOrWhiteSpace(fixture.GoldenAnswer))
            throw new InvalidDataException($"Fixture '{sourceName}' is missing 'golden_answer'.");

        if (fixture.Category is BenchmarkCategory.CodingSingle or BenchmarkCategory.CodingBatch
            && (fixture.SynthesisTargets == null || fixture.SynthesisTargets.Count == 0))
        {
            throw new InvalidDataException($"Coding fixture '{fixture.Id}' ({sourceName}) must define 'synthesis_targets'.");
        }
    }
}
