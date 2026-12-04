using System;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// Pure utility class responsible for formatting error titles and sanitizing raw LLM/HTTP status messages.
/// </summary>
public static class PromptStatusTextSanitizer
{
    /// <summary>
    /// Sanitizes transport status updates, collapses HTTP 429 quota and HTTP 503 overload banners,
    /// and strips raw JSON payload segments from status bar notifications.
    /// </summary>
    public static string SanitizeStatusMessage(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return string.Empty;

        if (message.Contains("429", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Quota", StringComparison.OrdinalIgnoreCase))
        {
            string retryInfo = string.Empty;
            int retryIdx = message.IndexOf("\"retryDelay\":", StringComparison.OrdinalIgnoreCase);
            if (retryIdx != -1)
            {
                int valStart = message.IndexOf('"', retryIdx + 13);
                if (valStart != -1)
                {
                    int valEnd = message.IndexOf('"', valStart + 1);
                    if (valEnd != -1)
                    {
                        retryInfo = $" (retry in {message.Substring(valStart + 1, valEnd - valStart - 1)})";
                    }
                }
            }
            return $"Quota Exceeded (HTTP 429){retryInfo} - Check plan or switch agent";
        }

        if (message.Contains("503", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("overloaded", StringComparison.OrdinalIgnoreCase))
        {
            return "Service Unavailable (HTTP 503) - Upstream model overloaded";
        }

        int responsePayloadIdx = message.IndexOf("| Response:", StringComparison.OrdinalIgnoreCase);
        if (responsePayloadIdx != -1) message = message.Substring(0, responsePayloadIdx).Trim();

        int newlineIdx = message.IndexOfAny(['\r', '\n']);
        if (newlineIdx != -1) message = message.Substring(0, newlineIdx).Trim();

        int braceIdx = message.IndexOfAny(['{', '[']);
        if (braceIdx > 0) message = message.Substring(0, braceIdx).Trim().TrimEnd(':', '|');

        return message.Length > 90 ? message.Substring(0, 87) + "..." : message;
    }

    /// <summary>
    /// Formats error messages for consultation views (Ask, Architecture, Bug) into concise, user-friendly labels.
    /// </summary>
    public static string FormatAskErrorMessage(string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage))
        {
            return "Agent didn't respond / timeout";
        }

        if (errorMessage.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
            errorMessage.Contains("timed out", StringComparison.OrdinalIgnoreCase))
        {
            return "Agent didn't respond / timeout";
        }

        if (errorMessage.Contains("429", StringComparison.OrdinalIgnoreCase) ||
            errorMessage.Contains("Quota", StringComparison.OrdinalIgnoreCase) ||
            errorMessage.Contains("RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase))
        {
            return "Agent didn't respond (Quota exceeded)";
        }

        if (errorMessage.Contains("503", StringComparison.OrdinalIgnoreCase) ||
            errorMessage.Contains("overloaded", StringComparison.OrdinalIgnoreCase))
        {
            return "Agent didn't respond (Service overloaded)";
        }

        string clean = errorMessage;
        int newlineIdx = clean.IndexOfAny(['\r', '\n']);
        if (newlineIdx != -1) clean = clean.Substring(0, newlineIdx).Trim();
        if (clean.StartsWith("Execution Error:", StringComparison.OrdinalIgnoreCase))
        {
            clean = clean.Substring("Execution Error:".Length).Trim();
        }
        if (clean.Length > 50) clean = clean.Substring(0, 47) + "...";

        return $"Agent didn't respond ({clean})";
    }
}