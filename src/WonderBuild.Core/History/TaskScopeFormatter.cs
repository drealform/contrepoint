using System;
using System.Collections.Generic;

namespace WonderBuild.Core.History;

/// <summary>
/// Describes the AST scope a task ran with. No selected scope means the whole workspace was in scope; a null name list
/// means the task predates scope recording.
/// </summary>
public static class TaskScopeFormatter
{
    public const string WholeWorkspace = "whole workspace";

    public static string? DescribeNames(IReadOnlyList<string>? names) =>
        names == null ? null : names.Count == 0 ? WholeWorkspace : string.Join(", ", names);

    public static string Describe(IReadOnlyList<string>? names, IReadOnlyList<string>? patterns)
    {
        string described = DescribeNames(names) ?? WholeWorkspace;
        return patterns is { Count: > 0 }
            ? $"{described} ({patterns.Count} folder pattern(s): {string.Join(", ", patterns)})"
            : described;
    }
}
