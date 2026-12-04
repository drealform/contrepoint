using System;
using System.Collections.Generic;
using System.Text;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Llm;

/// <summary>
/// Provides fast, lightweight token estimation for text, attachments, and conversational messages
/// to give immediate UI feedback on context window capacity before and during streaming.
/// </summary>
public static class TokenEstimator
{
    public const int DefaultImageTokens = 300;
    public const int DefaultBinaryDocTokensPerMegabyte = 1000;

    /// <summary>
    /// Estimates the token count for a block of text based on character and word distributions.
    /// Code and formatted text typically average ~3.8 characters per token.
    /// </summary>
    public static int EstimateTokens(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        int charCount = text.Length;
        int wordCount = 0;
        bool inWord = false;

        for (int i = 0; i < charCount; i++)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                inWord = false;
            }
            else if (!inWord)
            {
                inWord = true;
                wordCount++;
            }
        }

        // Blended heuristic: English/code tokens average ~3.8 chars or ~1.3 tokens per word
        double charEstimate = charCount / 3.8;
        double wordEstimate = wordCount * 1.3;
        int estimated = (int)Math.Ceiling(Math.Max(charEstimate, wordEstimate));

        return Math.Max(1, estimated);
    }

    /// <summary>
    /// Estimates tokens consumed by an individual attachment.
    /// </summary>
    public static int EstimateTokens(PromptAttachment? attachment)
    {
        if (attachment == null || attachment.Data.IsEmpty)
        {
            return 0;
        }

        if (attachment.ExplicitTokenCount.HasValue)
        {
            return Math.Max(1, attachment.ExplicitTokenCount.Value);
        }

        return attachment.Kind switch
        {
            AttachmentKind.Image => DefaultImageTokens,
            AttachmentKind.TextFile => EstimateTokens(Encoding.UTF8.GetString(attachment.Data.Span)),
            AttachmentKind.BinaryDocument => Math.Max(
                50,
                (int)Math.Ceiling((attachment.ByteLength / (1024.0 * 1024.0)) * DefaultBinaryDocTokensPerMegabyte)),
            _ => (int)Math.Ceiling(attachment.ByteLength / 4.0)
        };
    }

    /// <summary>
    /// Estimates total tokens for a sequence of chat messages, including framing overhead and attachments.
    /// </summary>
    public static int EstimateTokens(IEnumerable<LlmChatMessage> messages)
    {
        int total = 0;
        foreach (var msg in messages)
        {
            // ~4 tokens per message framing overhead (role, markers, delimiters)
            total += EstimateTokens(msg.Content) + 4;

            if (msg.Attachments is { Count: > 0 })
            {
                foreach (var att in msg.Attachments)
                {
                    total += EstimateTokens(att);
                }
            }
        }

        // Base conversation primer tokens (~3)
        return total > 0 ? total + 3 : 0;
    }
}