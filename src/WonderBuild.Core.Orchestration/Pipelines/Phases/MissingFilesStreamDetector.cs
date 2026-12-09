using System;
using System.Collections.Generic;
using System.Text;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

public enum MissingFilesInspectionStatus
{
    Pending,
    Empty,
    TriggerEject
}

/// <summary>
/// Streaming detector that monitors Phase 1 SSE tokens.
/// The moment "missing_files": [...] closes, it determines if an immediate Eject (Cancel) is needed.
/// The snapshot is partial JSON: anything not yet streamed far enough to decide is Pending.
/// </summary>
public static class MissingFilesStreamDetector
{
    private const string PropertyKey = "\"missing_files\"";
    private const string NullLiteral = "null";

    public static MissingFilesInspectionStatus Inspect(
        string? snapshot,
        out IReadOnlyList<string> missingFiles)
    {
        missingFiles = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(snapshot))
        {
            return MissingFilesInspectionStatus.Pending;
        }

        int valueIdx = FindValueStart(snapshot);
        if (valueIdx == -1)
        {
            return MissingFilesInspectionStatus.Pending;
        }

        char first = snapshot[valueIdx];
        if (first == 'n')
        {
            int available = Math.Min(NullLiteral.Length, snapshot.Length - valueIdx);
            if (string.CompareOrdinal(snapshot, valueIdx, NullLiteral, 0, available) == 0)
            {
                // "null" in full is no request; a prefix of it is still streaming.
                return available == NullLiteral.Length ? MissingFilesInspectionStatus.Empty : MissingFilesInspectionStatus.Pending;
            }
            return MissingFilesInspectionStatus.Empty;
        }

        if (first != '[')
        {
            return MissingFilesInspectionStatus.Empty;
        }

        var files = new List<string>();
        int pos = valueIdx + 1;
        while (true)
        {
            pos = SkipWhitespace(snapshot, pos);
            if (pos >= snapshot.Length)
            {
                // The array has not finished streaming.
                return MissingFilesInspectionStatus.Pending;
            }

            char c = snapshot[pos];
            if (c == ']')
            {
                break;
            }

            if (c == ',')
            {
                pos++;
                continue;
            }

            if (c == '"')
            {
                string? element = ReadString(snapshot, ref pos);
                if (element == null)
                {
                    return MissingFilesInspectionStatus.Pending;
                }

                string path = element.Trim();
                if (path.Length > 0)
                {
                    files.Add(path);
                }
                continue;
            }

            // A non-string element (null, number, object...) names no file: skip to the next separator.
            pos = SkipNonStringElement(snapshot, pos);
        }

        if (files.Count > 0)
        {
            missingFiles = files;
            return MissingFilesInspectionStatus.TriggerEject;
        }

        return MissingFilesInspectionStatus.Empty;
    }

    /// <summary>The index of the first non-whitespace character after "missing_files":, or -1 when it has not streamed yet.</summary>
    private static int FindValueStart(string snapshot)
    {
        int searchFrom = 0;
        while (true)
        {
            int propIdx = snapshot.IndexOf(PropertyKey, searchFrom, StringComparison.OrdinalIgnoreCase);
            if (propIdx == -1)
            {
                return -1;
            }

            int afterKey = SkipWhitespace(snapshot, propIdx + PropertyKey.Length);
            if (afterKey >= snapshot.Length)
            {
                return -1;
            }

            if (snapshot[afterKey] != ':')
            {
                // The text appears as a value, not as the property name; look for the property further on.
                searchFrom = propIdx + PropertyKey.Length;
                continue;
            }

            int valueIdx = SkipWhitespace(snapshot, afterKey + 1);
            return valueIdx >= snapshot.Length ? -1 : valueIdx;
        }
    }

    /// <summary>
    /// Reads the JSON string whose opening quote is at <paramref name="pos"/>, unescaping it, and moves
    /// <paramref name="pos"/> past the closing quote. Returns null when the string has not finished streaming.
    /// </summary>
    private static string? ReadString(string s, ref int pos)
    {
        var sb = new StringBuilder();
        int i = pos + 1;
        while (i < s.Length)
        {
            char c = s[i];
            if (c == '"')
            {
                pos = i + 1;
                return sb.ToString();
            }

            if (c != '\\')
            {
                sb.Append(c);
                i++;
                continue;
            }

            if (i + 1 >= s.Length)
            {
                return null;
            }

            char e = s[i + 1];
            switch (e)
            {
                case '"': sb.Append('"'); break;
                case '\\': sb.Append('\\'); break;
                case '/': sb.Append('/'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'u':
                    if (i + 6 > s.Length)
                    {
                        return null;
                    }
                    if (ushort.TryParse(s.AsSpan(i + 2, 4), System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out ushort code))
                    {
                        sb.Append((char)code);
                    }
                    else
                    {
                        sb.Append(s, i, 6); // not a valid escape: keep the text as written
                    }
                    i += 6;
                    continue;
                default:
                    sb.Append(e); // invalid escape: keep the escaped character
                    break;
            }
            i += 2;
        }

        return null;
    }

    private static int SkipNonStringElement(string s, int pos)
    {
        while (pos < s.Length && s[pos] != ',' && s[pos] != ']')
        {
            pos++;
        }
        return pos;
    }

    private static int SkipWhitespace(string s, int pos)
    {
        while (pos < s.Length && char.IsWhiteSpace(s[pos]))
        {
            pos++;
        }
        return pos;
    }
}