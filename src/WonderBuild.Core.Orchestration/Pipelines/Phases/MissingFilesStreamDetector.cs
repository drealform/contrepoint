using System;
using System.Collections.Generic;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

public enum MissingFilesInspectionStatus
{
    Pending,
    Empty,
    TriggerEject
}

/// <summary>
/// Fast zero-allocation streaming detector that monitors Phase 1 SSE tokens.
/// The moment "missing_files": [...] closes, it determines if an immediate Eject (Cancel) is needed.
/// </summary>
public static class MissingFilesStreamDetector
{
    private const string PropertyKey = "\"missing_files\"";

    public static MissingFilesInspectionStatus Inspect(
        string? snapshot,
        out IReadOnlyList<string> missingFiles)
    {
        missingFiles = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(snapshot))
        {
            return MissingFilesInspectionStatus.Pending;
        }

        int propIdx = snapshot.IndexOf(PropertyKey, StringComparison.OrdinalIgnoreCase);
        if (propIdx == -1)
        {
            return MissingFilesInspectionStatus.Pending;
        }

        int colonIdx = snapshot.IndexOf(':', propIdx + PropertyKey.Length);
        if (colonIdx == -1)
        {
            return MissingFilesInspectionStatus.Pending;
        }

        int openBracket = snapshot.IndexOf('[', colonIdx + 1);
        if (openBracket == -1)
        {
            return MissingFilesInspectionStatus.Pending;
        }

        int closeBracket = snapshot.IndexOf(']', openBracket + 1);
        if (closeBracket == -1)
        {
            return MissingFilesInspectionStatus.Pending;
        }

        string inner = snapshot.Substring(openBracket + 1, closeBracket - openBracket - 1).Trim();
        if (inner.Length == 0)
        {
            return MissingFilesInspectionStatus.Empty;
        }

        var files = new List<string>();
        int searchIdx = 0;
        while (searchIdx < inner.Length)
        {
            int qStart = inner.IndexOf('"', searchIdx);
            if (qStart == -1) break;
            int qEnd = inner.IndexOf('"', qStart + 1);
            if (qEnd == -1) break;

            string path = inner.Substring(qStart + 1, qEnd - qStart - 1).Trim();
            if (!string.IsNullOrWhiteSpace(path))
            {
                files.Add(path);
            }
            searchIdx = qEnd + 1;
        }

        if (files.Count > 0)
        {
            missingFiles = files;
            return MissingFilesInspectionStatus.TriggerEject;
        }

        return MissingFilesInspectionStatus.Empty;
    }
}
