using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace WonderBuild.Core.Prompts;

/// <summary>
/// <c>&lt;UserFolder&gt;/.shipped.json</c>: per prompt id, the hash of the shipped text the user's text was last in sync
/// with (the base). A missing, unreadable or unknown-version file reads as no base for any id, with a warning.
/// </summary>
internal sealed class ShippedPromptRecord
{
    public const string FileName = ".shipped.json";
    private const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions _options = new() { WriteIndented = true };
    private static readonly Regex _hash = new("^[0-9a-f]{64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string _path;
    private readonly Dictionary<string, string> _bases;

    private ShippedPromptRecord(string path, Dictionary<string, string> bases, string? warning)
    {
        _path = path;
        _bases = bases;
        Warning = warning;
    }

    public string? Warning { get; }

    /// <summary>The lowercase hex SHA-256 of the UTF-8 text: the normalized text, so line ends and outer blank lines never count.</summary>
    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    public static ShippedPromptRecord Read(string folder)
    {
        string path = Path.Combine(folder, FileName);
        var empty = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(path))
        {
            return new ShippedPromptRecord(path, empty, $"{FileName} is missing from {folder}; no prompt has a recorded shipped version.");
        }

        try
        {
            var dto = JsonSerializer.Deserialize<RecordDto>(File.ReadAllText(path), _options);
            if (dto == null || dto.Version != CurrentVersion || dto.Prompts == null)
            {
                return new ShippedPromptRecord(path, empty, $"{FileName} in {folder} has an unknown version or no prompts; it is ignored.");
            }

            foreach (var (id, hash) in dto.Prompts)
            {
                if (hash == null || !_hash.IsMatch(hash))
                {
                    return new ShippedPromptRecord(path, empty, $"{FileName} in {folder} has an invalid hash for '{id}'; it is ignored.");
                }
            }

            return new ShippedPromptRecord(path, new Dictionary<string, string>(dto.Prompts, StringComparer.Ordinal), null);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new ShippedPromptRecord(path, empty, $"{FileName} in {folder} could not be read ({ex.Message}); it is ignored.");
        }
    }

    public string? Get(string id) => _bases.GetValueOrDefault(id);

    public void Set(string id, string hash)
    {
        PromptDefinitions.Require(id);
        _bases[id] = hash;
    }

    /// <summary>Writes the record, without ids the app does not define, only when its content changes; atomic (temp file, then move).</summary>
    public void Save()
    {
        var prompts = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, hash) in _bases)
        {
            if (PromptDefinitions.Find(id) != null) prompts[id] = hash;
        }

        string content = JsonSerializer.Serialize(new RecordDto { Version = CurrentVersion, Prompts = prompts }, _options) + "\n";
        if (File.Exists(_path) && string.Equals(ReadOrNull(_path), content, StringComparison.Ordinal)) return;

        string temp = _path + ".tmp";
        File.WriteAllText(temp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temp, _path, overwrite: true);
    }

    private static string? ReadOrNull(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed class RecordDto
    {
        [JsonPropertyName("version")]
        public int Version { get; set; }

        [JsonPropertyName("prompts")]
        public SortedDictionary<string, string>? Prompts { get; set; }
    }
}
