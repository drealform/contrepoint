using System;
using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Orchestration.Pipelines;

/// <summary>
/// Extracts early draft plan root metadata (level, architectural notes) from a streaming partial JSON payload.
/// </summary>
public static class DraftChangeSetRootExtractor
{
    public static bool TryExtract(string? rawContent, [NotNullWhen(true)] out DraftChangeSetRootPayload? payload)
    {
        payload = null;
        if (string.IsNullOrWhiteSpace(rawContent))
        {
            return false;
        }

        ReadOnlySpan<char> span = rawContent.AsSpan().Trim();
        int braceIndex = span.IndexOf('{');
        if (braceIndex < 0)
        {
            return false;
        }

        span = span[braceIndex..];
        int maxByteCount = Encoding.UTF8.GetMaxByteCount(span.Length);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(maxByteCount);

        try
        {
            int bytesWritten = Encoding.UTF8.GetBytes(span, buffer);
            var reader = new Utf8JsonReader(buffer.AsSpan(0, bytesWritten), isFinalBlock: false, new JsonReaderState());

            ChallengeLevel level = ChallengeLevel.Moderate;
            string? notes = null;

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.PropertyName)
                {
                    if (reader.ValueTextEquals("level"u8))
                    {
                        if (reader.Read() && reader.TokenType == JsonTokenType.String)
                        {
                            string? levelText = reader.GetString();
                            if (!string.IsNullOrWhiteSpace(levelText) &&
                                Enum.TryParse<ChallengeLevel>(levelText, ignoreCase: true, out var parsedLevel))
                            {
                                level = parsedLevel;
                            }
                        }
                    }
                    else if (reader.ValueTextEquals("notes"u8))
                    {
                        if (reader.Read())
                        {
                            if (reader.TokenType == JsonTokenType.String)
                            {
                                notes = reader.GetString();
                            }
                            else if (reader.TokenType == JsonTokenType.StartArray)
                            {
                                var sb = new StringBuilder();
                                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                                {
                                    if (reader.TokenType == JsonTokenType.String)
                                    {
                                        if (sb.Length > 0) sb.AppendLine();
                                        sb.Append(reader.GetString());
                                    }
                                }

                                if (reader.TokenType == JsonTokenType.EndArray)
                                {
                                    notes = sb.ToString();
                                }
                            }
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(notes))
                    {
                        payload = new DraftChangeSetRootPayload(level, notes);
                        return true;
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Truncated token mid-stream; wait for further tokens.
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return false;
    }
}
