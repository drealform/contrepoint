using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// One compiled rule of <c>.contrepoint/references.json</c>: in files matching <see cref="Glob"/>, the first group of
/// each <see cref="Pattern"/> match names a member, a type or a file the markup refers to (referenceExtractor.ts in
/// VS Code Hands).
/// </summary>
public sealed class ReferenceRule
{
    public ReferenceRule(string id, string glob, string kind, Regex pattern, Regex? split, IReadOnlyList<KeyValuePair<string, string>>? pathPrefix, string? label)
    {
        Id = id;
        Glob = glob;
        Kind = kind;
        Pattern = pattern;
        Split = split;
        PathPrefix = pathPrefix;
        Label = label;
    }

    public string Id { get; }
    public string Glob { get; }

    /// <summary>member, type or file; any other kind adds no hint.</summary>
    public string Kind { get; }

    public Regex Pattern { get; }
    public Regex? Split { get; }

    /// <summary>Prefixes replaced at the start of a file reference (res:// in Godot), in the file's order; the first that matches wins.</summary>
    public IReadOnlyList<KeyValuePair<string, string>>? PathPrefix { get; }

    public string? Label { get; }

    /// <summary>Set once this rule's pattern timed out and that was logged: a pathological pattern is reported once, not per file.</summary>
    internal int TimeoutLogged;

    /// <summary>What makes two rules give the same hints: outlines carrying hints are cached per signature of the rule set.</summary>
    internal string Signature =>
        $"{Id}|{Glob}|{Kind}|{Pattern}|{Split?.ToString() ?? ""}|{Label ?? ""}|{string.Join(",", (PathPrefix ?? Array.Empty<KeyValuePair<string, string>>()).Select(p => p.Key + "=" + p.Value))}";
}

/// <summary>
/// The reference rules a symbol map applies, and the reference hints they give a markup file: outline symbols of kind
/// "reference" ("ref vm: UserPrompt", "ref scripts: player.gd") put first in the file's top element, so the model sees
/// what the markup binds to.
/// </summary>
public sealed class ReferenceRules
{
    public const string ConfigFolder = ".contrepoint";
    public const string ConfigFile = "references.json";

    /// <summary>At most this many hints per file, every rule together.</summary>
    public const int MaxHintsPerFile = 8;

    /// <summary>A pattern from a config file never holds the outline for long on a pathological file.</summary>
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object _gate = new();
    private string? _cachedPath;
    private DateTime _cachedModified;
    private IReadOnlyList<ReferenceRule>? _cached;

    /// <summary>
    /// The rules of <c>.contrepoint/references.json</c> under the workspace folder, cached by the file's modification
    /// time. A missing file (or no folder) is a legitimate "no rules" and gives none. A file that exists but cannot be
    /// read as rules throws <see cref="InvalidDataException"/>, so the caller fails loudly instead of silently dropping
    /// every hint.
    /// </summary>
    /// <param name="log">Hears what of a rule was ignored (an optional field of the wrong kind), once per version of the file.</param>
    public IReadOnlyList<ReferenceRule> Load(string? workspaceRoot, Action<string>? log = null)
    {
        if (string.IsNullOrEmpty(workspaceRoot)) return Array.Empty<ReferenceRule>();
        string path = Path.Combine(workspaceRoot, ConfigFolder, ConfigFile);
        var info = new FileInfo(path);
        if (!info.Exists) return Array.Empty<ReferenceRule>();

        lock (_gate)
        {
            if (_cached != null && string.Equals(_cachedPath, path, StringComparison.OrdinalIgnoreCase) && _cachedModified == info.LastWriteTimeUtc)
            {
                return _cached;
            }
        }

        var rules = Parse(File.ReadAllText(path, Utf8), path, log);
        lock (_gate)
        {
            _cached = rules;
            _cachedPath = path;
            _cachedModified = info.LastWriteTimeUtc;
        }
        return rules;
    }

    /// <summary>The rules of a references.json text; <see cref="InvalidDataException"/> naming <paramref name="source"/> when it is not one.</summary>
    public static IReadOnlyList<ReferenceRule> Parse(string json, string source, Action<string>? log = null)
    {
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            root = document.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Invalid reference rules config {source}: {ex.Message}");
        }

        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("rules", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"Invalid reference rules config {source}: expected a top-level 'rules' array.");
        }

        var rules = new List<ReferenceRule>();
        int index = 0;
        foreach (var item in array.EnumerateArray())
        {
            rules.Add(Compile(item, source, index++, log ?? (_ => { })));
        }
        return rules;
    }

    private static ReferenceRule Compile(JsonElement item, string source, int index, Action<string> log)
    {
        // A blank one counts as missing: an empty pattern matches everywhere and an empty glob nothing, so the rule
        // would give no hints, or wrong ones, without a word.
        string Required(string name) =>
            item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()!
                : throw new InvalidDataException($"Invalid reference rules config {source}: rule {index} has no '{name}' string.");
        // An optional field of the wrong kind is left out, as before, but said: a rule that silently loses its split or
        // label gives hints nobody can explain.
        string? Optional(string name)
        {
            if (!item.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
            if (value.ValueKind == JsonValueKind.String) return value.GetString();
            log($"Reference rules config {source}: rule {index} has a '{name}' that is not a string; ignored.");
            return null;
        }

        string id = Required("id");
        string glob = Required("glob");
        string kind = Required("kind");
        string pattern = Required("pattern");
        string? split = Optional("split");

        List<KeyValuePair<string, string>>? prefixes = null;
        if (item.TryGetProperty("pathPrefix", out var prefix) && prefix.ValueKind == JsonValueKind.Object)
        {
            prefixes = prefix.EnumerateObject()
                .Where(p => p.Value.ValueKind == JsonValueKind.String)
                .Select(p => new KeyValuePair<string, string>(p.Name, p.Value.GetString()!))
                .ToList();
            if (prefixes.Count < prefix.EnumerateObject().Count())
            {
                log($"Reference rules config {source}: rule {index} has 'pathPrefix' entries that are not strings; ignored.");
            }
        }
        else if (item.TryGetProperty("pathPrefix", out prefix) && prefix.ValueKind != JsonValueKind.Null)
        {
            log($"Reference rules config {source}: rule {index} has a 'pathPrefix' that is not an object; ignored.");
        }

        try
        {
            return new ReferenceRule(id, glob, kind, CompilePattern(pattern), split != null && split.Length > 0 ? CompilePattern(split) : null, prefixes, Optional("label"));
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException($"Invalid reference rules config {source}: rule '{id}' has an invalid pattern: {ex.Message}");
        }
    }

    /// <summary>
    /// A rule's pattern is written for JavaScript: ECMAScript semantics (\w is ASCII, as there) when .NET accepts the
    /// pattern under them, else .NET's own.
    /// </summary>
    private static Regex CompilePattern(string pattern)
    {
        try
        {
            return new Regex(pattern, RegexOptions.ECMAScript | RegexOptions.CultureInvariant, MatchTimeout);
        }
        catch (ArgumentException)
        {
            return new Regex(pattern, RegexOptions.CultureInvariant, MatchTimeout);
        }
    }

    /// <summary>
    /// The rules whose ids the app activated (in the config's order), and the activated ids the config does not have,
    /// so the caller can log the misconfiguration without ever applying a rule that was not activated.
    /// </summary>
    public static (IReadOnlyList<ReferenceRule> Matched, IReadOnlyList<string> MissingIds) FilterByIds(IReadOnlyList<ReferenceRule> rules, IReadOnlyList<string> activeIds)
    {
        var wanted = new List<string>(activeIds.Distinct(StringComparer.Ordinal));
        var matched = rules.Where(r => wanted.Contains(r.Id, StringComparer.Ordinal)).ToList();
        foreach (var rule in matched) wanted.Remove(rule.Id);
        return (matched, wanted);
    }

    /// <summary>A rule set's cache key: equal for sets that give the same hints, empty for none.</summary>
    public static string VariantOf(IReadOnlyList<ReferenceRule> rules) =>
        string.Join("\n", rules.Select(r => r.Signature).OrderBy(s => s, StringComparer.Ordinal));

    /// <summary>
    /// The reference hints the rules find in a markup file's text ("ref " + label + name), each once, in the rules' order,
    /// at most <see cref="MaxHintsPerFile"/>.
    /// </summary>
    /// <param name="log">Hears a rule whose pattern timed out, once per rule.</param>
    public static IReadOnlyList<string> ExtractHints(string filePath, string content, IReadOnlyList<ReferenceRule> rules, Action<string>? log = null)
    {
        var hints = new List<string>();
        if (rules.Count == 0) return hints;
        string extension = ExtensionOf(filePath);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string hint)
        {
            if (seen.Add(hint)) hints.Add(hint);
        }

        foreach (var rule in rules)
        {
            if (!MatchesGlob(extension, rule.Glob)) continue;
            string label = rule.Label is { Length: > 0 } ? rule.Label + ": " : "";
            try
            {
                for (var m = rule.Pattern.Match(content); m.Success; m = m.NextMatch())
                {
                    string raw = m.Groups.Count > 1 && m.Groups[1].Success ? m.Groups[1].Value : "";
                    if (raw.Length == 0) continue;

                    switch (rule.Kind)
                    {
                        case "file":
                            Add($"ref {label}{BaseName(ApplyPrefix(raw, rule.PathPrefix))}");
                            break;
                        case "type":
                            // <views:PromptActionBarView /> gives PromptActionBarView; x: and d: are XAML's own.
                            string typeName = raw.Trim();
                            if (typeName.Length > 0 && !typeName.StartsWith("x:", StringComparison.Ordinal) && !typeName.StartsWith("d:", StringComparison.Ordinal))
                            {
                                Add($"ref {label}{typeName}");
                            }
                            break;
                        case "member":
                            if (rule.Split != null)
                            {
                                // Several members in one match (a node_paths array).
                                for (var sm = rule.Split.Match(raw); sm.Success; sm = sm.NextMatch())
                                {
                                    string member = sm.Groups.Count > 1 && sm.Groups[1].Success ? sm.Groups[1].Value.Trim() : "";
                                    if (member.Length > 0) Add($"ref {label}{member}");
                                }
                            }
                            else
                            {
                                // A binding path names its root property: UserPrompt.Text gives UserPrompt.
                                string root = raw.Split('.')[0].Trim();
                                if (root.Length > 0 && !root.StartsWith("{", StringComparison.Ordinal) && root != ".") Add($"ref {label}{root}");
                            }
                            break;
                    }
                    if (hints.Count >= MaxHintsPerFile) break;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // The rule gives what it found before the timeout.
                if (log != null && Interlocked.Exchange(ref rule.TimeoutLogged, 1) == 0)
                {
                    log($"Reference rule '{rule.Id}' took longer than {MatchTimeout.TotalSeconds:0} s on {filePath}; its hints there stop at the timeout (logged once per rule).");
                }
            }
            if (hints.Count >= MaxHintsPerFile) break;
        }
        return hints.Count > MaxHintsPerFile ? hints.GetRange(0, MaxHintsPerFile) : hints;
    }

    /// <summary>
    /// The outline symbols with the hints put first among the first symbol's children (that symbol is the markup's top
    /// element); unchanged when there are no hints or no symbols.
    /// </summary>
    public static JsonElement AttachHints(JsonElement symbols, IReadOnlyList<string> hints)
    {
        if (hints.Count == 0 || symbols.ValueKind != JsonValueKind.Array || symbols.GetArrayLength() == 0) return symbols;
        var array = JsonNode.Parse(symbols.GetRawText())!.AsArray();
        if (array[0] is not JsonObject top) return symbols;

        var children = new JsonArray();
        foreach (string hint in hints)
        {
            children.Add(new JsonObject { ["name"] = hint, ["kind"] = "reference", ["startLine"] = 1, ["endLine"] = 1 });
        }
        if (top["children"] is JsonArray existing)
        {
            foreach (var child in existing.ToList())
            {
                existing.Remove(child);
                children.Add(child);
            }
        }
        top["children"] = children;
        using var document = JsonDocument.Parse(array.ToJsonString());
        return document.RootElement.Clone();
    }

    /// <summary>
    /// Whether a file of this extension is one the glob names, read as VS Code Hands reads it: "**/*.{html,htm}" by its
    /// braced extensions, "**/*.xaml" by its extension, anything else by the glob's own extension.
    /// </summary>
    internal static bool MatchesGlob(string fileExtension, string glob)
    {
        string p = glob.Trim().Replace('\\', '/');
        if (p.IndexOf('{') >= 0)
        {
            var braces = Regex.Match(p, @"\{([^}]+)\}");
            if (braces.Success)
            {
                return braces.Groups[1].Value.Split(',')
                    .Select(s => s.Trim())
                    .Select(s => s.StartsWith(".", StringComparison.Ordinal) ? s : "." + s)
                    .Any(s => string.Equals(fileExtension, s.ToLowerInvariant(), StringComparison.Ordinal));
            }
        }
        if (p.StartsWith("**/*.", StringComparison.Ordinal))
        {
            return fileExtension == p.Substring(4).ToLowerInvariant();
        }
        return fileExtension == ExtensionOf(p);
    }

    /// <summary>The lower-case extension with its dot, as Node's path.extname gives it ("" for ".gitignore" or "Makefile").</summary>
    internal static string ExtensionOf(string path)
    {
        string name = BaseName(path);
        int dot = name.LastIndexOf('.');
        return dot > 0 ? name.Substring(dot).ToLowerInvariant() : "";
    }

    private static string ApplyPrefix(string raw, IReadOnlyList<KeyValuePair<string, string>>? prefixes)
    {
        if (prefixes == null) return raw;
        foreach (var prefix in prefixes)
        {
            if (raw.StartsWith(prefix.Key, StringComparison.Ordinal)) return prefix.Value + raw.Substring(prefix.Key.Length);
        }
        return raw;
    }

    private static string BaseName(string path)
    {
        string trimmed = path.TrimEnd('/', '\\');
        int slash = trimmed.LastIndexOfAny(new[] { '/', '\\' });
        return slash >= 0 ? trimmed.Substring(slash + 1) : trimmed;
    }
}
