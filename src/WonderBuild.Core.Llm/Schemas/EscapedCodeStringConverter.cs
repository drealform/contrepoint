using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WonderBuild.Core.Llm.Schemas;

/// <summary>
/// Deserializes code strings from LLMs, stripping redundant markdown fences or CDATA blocks if emitted.
/// </summary>
public sealed class EscapedCodeStringConverter : JsonConverter<string>
{
    private const string CDataStart = "<![CDATA[";
    private const string CDataEnd = "]]>";

    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var raw = reader.GetString() ?? string.Empty;
        var span = raw.AsSpan().Trim();

        // 1. Unwrap CDATA framing if present
        if (span.StartsWith(CDataStart, StringComparison.OrdinalIgnoreCase) &&
            span.EndsWith(CDataEnd, StringComparison.OrdinalIgnoreCase))
        {
            span = span.Slice(CDataStart.Length, span.Length - CDataStart.Length - CDataEnd.Length).Trim();
        }

        // 2. Unwrap Markdown code fences if emitted inside the JSON string
        if (span.StartsWith("```") && span.EndsWith("```"))
        {
            int firstNewline = span.IndexOf('\n');
            if (firstNewline != -1)
            {
                span = span.Slice(firstNewline + 1);
            }
            if (span.EndsWith("```"))
            {
                span = span.Slice(0, span.Length - 3);
            }
        }

        return span.ToString();
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value);
    }
}