using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WonderBuild.Hands.Host.Tests.Core.Oracle;

/// <summary>
/// One frozen answer of the TypeScript core: the method (a locator method, or a probe the fixtures' writer added), its
/// parameters as the core received them, and its result (or the error message it failed with). <see cref="Group"/> is the
/// replay test row the case belongs to; <see cref="Link"/> points to another case of the same fixture when a replay needs
/// it (a counts case to the files case it was counted from).
/// </summary>
internal sealed record OracleCase(string Group, string Method, JsonObject Params, JsonNode? Result, string? Error, int? Link);

/// <summary>
/// The fixture files (Core/Oracle/Fixtures/*.json.gz): one per area, a table of shared values and the cases. A string
/// or JSON subtree of 200 characters or more is stored once in the table and referenced as <c>{"$": index}</c> (a
/// document is probed many times); the file is gzipped.
/// <para>
/// The fixtures are final: they were written by the TypeScript core (WonderBuild.Hands/src/core, run in a JavaScript
/// engine inside the test process), which is gone, so they can no longer be regenerated, and they are never edited. When
/// the C# core corrects a behavior on purpose, the frozen cases it changes are recorded instead in
/// Fixtures/intended/*.json, with the reason and the test that pins the new answer (see <see cref="IntendedDifferences"/>).
/// </para>
/// </summary>
internal static class OracleFixture
{
    public static string FixtureDir
    {
        get
        {
            string relative = Path.Combine("tests", "WonderBuild.Hands.Host.Tests", "Core", "Oracle", "Fixtures");
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                string path = Path.Combine(dir.FullName, relative);
                if (Directory.Exists(path)) return path;
            }
            throw new DirectoryNotFoundException($"The oracle fixtures ({relative}) were not found above " + AppContext.BaseDirectory);
        }
    }

    public static IEnumerable<string> Areas() =>
        Directory.EnumerateFiles(FixtureDir, "*.json.gz").Select(f => Path.GetFileName(f)[..^".json.gz".Length]).OrderBy(a => a, StringComparer.Ordinal);

    private static readonly Dictionary<string, Lazy<Cases>> Loaded = new(StringComparer.Ordinal);

    /// <summary>An area's cases, read once per process.</summary>
    public static Cases Load(string area)
    {
        Lazy<Cases> lazy;
        lock (Loaded)
        {
            if (!Loaded.TryGetValue(area, out lazy!)) Loaded[area] = lazy = new Lazy<Cases>(() => new Cases(Path.Combine(FixtureDir, area + ".json.gz")));
        }
        return lazy.Value;
    }

    /// <summary>
    /// An area's cases, each built when first asked for (a replay builds them in parallel), from the parsed file. Nodes are
    /// built from values, not views of the parsed document: cloning one shares its strings, so a document referenced by
    /// many cases costs little.
    /// </summary>
    internal sealed class Cases : IReadOnlyList<OracleCase>
    {
        private readonly JsonDocument _document; // kept: the elements below read from it
        private readonly JsonElement[] _table;
        private readonly JsonNode?[] _expanded;
        private readonly JsonElement[] _cases;
        private readonly string[] _groups;
        private readonly OracleCase?[] _built;

        public Cases(string path)
        {
            using (var file = File.OpenRead(path))
            using (var gzip = new GZipStream(file, CompressionMode.Decompress))
            {
                _document = JsonDocument.Parse(gzip);
            }
            _table = _document.RootElement.GetProperty("t").EnumerateArray().ToArray();
            _expanded = new JsonNode?[_table.Length];
            _cases = _document.RootElement.GetProperty("c").EnumerateArray().ToArray();
            _groups = _cases.Select(c => string.Intern(c.GetProperty("g").GetString()!)).ToArray();
            _built = new OracleCase?[_cases.Length];
        }

        public int Count => _cases.Length;

        /// <summary>The case's group, without building the case.</summary>
        public string GroupOf(int index) => _groups[index];

        public OracleCase this[int index]
        {
            get
            {
                if (Volatile.Read(ref _built[index]) is { } built) return built;
                var c = _cases[index];
                var made = new OracleCase(
                    _groups[index],
                    c.GetProperty("m").GetString()!,
                    Expand(c.GetProperty("p"))!.AsObject(),
                    c.TryGetProperty("r", out var r) ? Expand(r) : null,
                    c.TryGetProperty("e", out var e) ? e.GetString() : null,
                    c.TryGetProperty("l", out var l) ? l.GetInt32() : null);
                return Interlocked.CompareExchange(ref _built[index], made, null) ?? made;
            }
        }

        public IEnumerator<OracleCase> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>A table entry with its references expanded, built once (an entry refers only to earlier ones).</summary>
        private JsonNode Entry(int index)
        {
            if (Volatile.Read(ref _expanded[index]) is { } built) return built;
            var made = Expand(_table[index])!;
            return Interlocked.CompareExchange(ref _expanded[index], made, null) ?? made;
        }

        private JsonNode? Expand(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    if (element.TryGetProperty("$", out var reference) && reference.ValueKind == JsonValueKind.Number && element.EnumerateObject().Count() == 1)
                    {
                        return Entry(reference.GetInt32()).DeepClone();
                    }
                    var copy = new JsonObject();
                    foreach (var property in element.EnumerateObject()) copy[property.Name] = Expand(property.Value);
                    return copy;
                case JsonValueKind.Array:
                    var array = new JsonArray();
                    foreach (var item in element.EnumerateArray()) array.Add(Expand(item));
                    return array;
                case JsonValueKind.String:
                    return JsonValue.Create(element.GetString());
                case JsonValueKind.Number:
                    return element.TryGetInt32(out int i) ? JsonValue.Create(i) : element.TryGetInt64(out long n) ? JsonValue.Create(n) : JsonValue.Create(element.GetDouble());
                case JsonValueKind.True:
                    return JsonValue.Create(true);
                case JsonValueKind.False:
                    return JsonValue.Create(false);
                default:
                    return null;
            }
        }
    }

    /// <summary>A short, single-line rendering of a value for a difference report.</summary>
    public static string Show(JsonNode? n, int max = 600)
    {
        string s = n?.ToJsonString() ?? "null";
        return s.Length > max ? s[..max] + "..." : s;
    }

    public static string Show(string s, int max = 600) => Show(JsonValue.Create(s), max);
}
