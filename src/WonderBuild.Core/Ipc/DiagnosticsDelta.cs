using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Core.Ipc;

public static class DiagnosticsDelta
{
    /// <summary>
    /// Errors present after the edits but not before. Matched by file, code and message (lines shift with edits) and
    /// counted, so a second identical error in the same file is still new.
    /// </summary>
    public static IReadOnlyList<WorkspaceDiagnostic> NewErrors(IReadOnlyList<WorkspaceDiagnostic> before, IReadOnlyList<WorkspaceDiagnostic> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var remaining = before.GroupBy(Key).ToDictionary(g => g.Key, g => g.Count());
        var added = new List<WorkspaceDiagnostic>();
        foreach (var error in after)
        {
            string key = Key(error);
            if (remaining.TryGetValue(key, out int count) && count > 0) remaining[key] = count - 1;
            else added.Add(error);
        }
        return added;
    }

    private static string Key(WorkspaceDiagnostic d) =>
        $"{d.FilePath.Replace('\\', '/').ToLowerInvariant()}|{d.Code}|{d.Message.Trim()}";
}
