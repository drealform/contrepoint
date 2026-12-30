using System;
using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.Common;

public static class MutationBadgeFormatter
{
    // INVARIANT: one badge names the change (no separate action chip): the glyph shows the target, the words the action.
    public const string NewFileGlyph = "+";
    public const string DeleteFileGlyph = "✕";
    public const string ReplaceFileGlyph = "↻";
    public const string FileRootGlyph = "▤";
    public const string ReplaceSymbolGlyph = "☉";
    public const string DeleteSymbolGlyph = "⊗";
    public const string ReplaceBlockGlyph = "✂";
    public const string DeleteBlockGlyph = "⌫";
    public const string InsertBeforeGlyph = "↑";
    public const string ManualGlyph = "✎";

    /// <summary>
    /// The change's badge, e.g. "☉ Replace symbol" or "⌫ Delete block". <paramref name="showFileRoot"/> (the graph)
    /// marks a block or symbol change on the file itself, with no symbol, as "▤ Replace at file root".
    /// </summary>
    public static string FormatScopeBadge(MutationAction action, bool showFileRoot = false)
    {
        bool isDelete = action is MutationAction.DeleteBlock or MutationAction.DeleteSymbol;
        (string glyph, string label) = action switch
        {
            MutationAction.CreateFile => (NewFileGlyph, "New file"),
            MutationAction.DeleteFile => (DeleteFileGlyph, "Delete file"),
            MutationAction.ReplaceFile => (ReplaceFileGlyph, "Replace file"),
            MutationAction.InsertBefore => (InsertBeforeGlyph, "Insert before"),
            _ when action.IsManual() => (ManualGlyph, ChangeLane.ManualName),
            _ when showFileRoot => (FileRootGlyph, isDelete ? "Delete at file root" : "Replace at file root"),
            MutationAction.DeleteSymbol => (DeleteSymbolGlyph, "Delete symbol"),
            _ when action.IsWholeSymbol() => (ReplaceSymbolGlyph, "Replace symbol"),
            MutationAction.DeleteBlock => (DeleteBlockGlyph, "Delete block"),
            _ => (ReplaceBlockGlyph, "Replace block")
        };

        return $"{glyph} {label}";
    }

    // Two letters each, so no two kinds read alike (Core vs Config, Test vs Helper); the tooltip names the kind in full.
    public static string FormatKindBadge(MutationKind? kind) => kind switch
    {
        MutationKind.CoreLogic => "✦ Co",
        MutationKind.Integration => "⇄ In",
        MutationKind.Presentation => "◎ Pr",
        MutationKind.Ui => "▣ Ui",
        MutationKind.Helper => "ƒ He",
        MutationKind.Test => "✓ Ts",
        MutationKind.Config => $"{SymbolGlyphs.Config} Cf",
        MutationKind.Boilerplate => "≡ Bp",
        _ => string.Empty
    };

    public static string FormatKindLabel(MutationKind? kind) => kind switch
    {
        MutationKind.CoreLogic => "Core Logic",
        MutationKind.Integration => "Integration",
        MutationKind.Presentation => "Presentation",
        MutationKind.Ui => "UI",
        MutationKind.Helper => "Helper",
        MutationKind.Test => "Test",
        MutationKind.Config => "Config",
        MutationKind.Boilerplate => "Boilerplate",
        _ => string.Empty
    };

    public static string FormatKindToolTip(MutationKind? kind) => kind is { } value
        ? $"{FormatKindLabel(value)} (rank {(int)value}/8)\n{KindDescription(value)}"
        : string.Empty;

    public static string KindColorHex(MutationKind? kind) => kind switch
    {
        MutationKind.CoreLogic => "#3B82D6",
        MutationKind.Integration => "#AE7224",
        MutationKind.Presentation => "#7C6BD6",
        MutationKind.Ui => "#268DA8",
        MutationKind.Helper => "#298C78",
        MutationKind.Test => "#568B3A",
        MutationKind.Config => "#6B7D93",
        MutationKind.Boilerplate => "#7A7D85",
        _ => "#7A7D85"
    };

    private static string KindDescription(MutationKind kind) => kind switch
    {
        MutationKind.CoreLogic => "Domain rules, algorithms, state transitions and core behavior.",
        MutationKind.Integration => "Persistence, serialization, IPC, HTTP and external I/O boundaries.",
        MutationKind.Presentation => "View models, controllers and UI state logic.",
        MutationKind.Ui => "Visual layout, markup, styles, themes and scenes.",
        MutationKind.Helper => "Small pure utilities, parsers, formatters and simple mappers.",
        MutationKind.Test => "Automated tests, assertions, fixtures and mocks.",
        MutationKind.Config => "Build files, manifests, settings, scripts and docs.",
        MutationKind.Boilerplate => "Wiring and ceremony: imports, DI, DTOs, interfaces and forwarding.",
        _ => string.Empty
    };

    public static string FormatAnchorPreview(string? anchor, MutationAction action)
    {
        if (string.IsNullOrWhiteSpace(anchor))
        {
            return action == MutationAction.CreateFile
                ? "[New File Creation]"
                : "[Whole Target Scope]";
        }

        var lines = anchor.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                return line.Trim();
            }
        }

        return string.Empty;
    }

    public static string FormatMultiLineAnchor(string? anchor, int maxLines = 2)
    {
        if (string.IsNullOrWhiteSpace(anchor))
        {
            return string.Empty;
        }

        var trimmed = anchor.Trim();
        var lines = trimmed.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
        if (lines.Length <= maxLines)
        {
            return trimmed;
        }

        return $"{lines[0]}\n{lines[1]}... (+{lines.Length - maxLines} lines)";
    }
}
