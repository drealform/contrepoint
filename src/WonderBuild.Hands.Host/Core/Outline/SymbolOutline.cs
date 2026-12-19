using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editor;

namespace WonderBuild.Hands.Host.Core.Outline;

/// <summary>What <see cref="SymbolOutline.OutlineFile"/> answers: the outline, and the markup format (null: not markup).</summary>
public sealed record OutlineFileResult(IReadOnlyList<OutlineSymbol> Symbols, MarkupFormat? Markup);

/// <summary>
/// The prompt-facing outline of a file, built from the editor's document symbols (core/outline/symbolOutline.ts in
/// WonderBuild.Hands), so every editor builds the same outline from its own language service's symbols.
/// </summary>
public static class SymbolOutline
{
    /// <summary>SymbolKind names by number in lower case (VS Code's SymbolKind, LSP's minus one).</summary>
    private static readonly string[] KindNames =
    {
        "file", "module", "namespace", "package", "class", "method", "property", "field", "constructor", "enum",
        "interface", "function", "variable", "constant", "string", "number", "boolean", "array", "object", "key",
        "null", "enummember", "struct", "event", "operator", "typeparameter",
    };

    private static readonly HashSet<string> LocalKinds = new(StringComparer.Ordinal) { "variable", "constant" };
    private static readonly HashSet<string> BodyParentKinds = new(StringComparer.Ordinal) { "method", "function", "constructor", "variable", "constant" };
    private static readonly HashSet<string> TypeKinds = new(StringComparer.Ordinal) { "class", "struct", "interface" };
    private static readonly HashSet<string> CallableKinds = new(StringComparer.Ordinal) { "method", "function", "constructor", "operator" };

    private const RegexOptions Options = RegexOptions.CultureInvariant;
    private const string S = JsText.Space;
    private static readonly Regex PureAttributeLine = new("^" + S + @"*\[" + JsText.Dot + @"*\]" + S + @"*\z", Options);
    private static readonly Regex InlineAttribute = new(@"\]" + S + "*(?:private|public|internal|protected|static|readonly)" + JsText.Boundary, Options);
    private static readonly Regex AttributeStart = new("^" + S + @"*\[", Options);
    private static readonly Regex AccessorPrefix = new(@"^\((?:get|set)\)" + S + "+", Options);
    private static readonly Regex TestAttribute = new("^" + S + @"*\[" + S + "*(?:Fact|Theory|Test|TestMethod|TestCase|DataTestMethod)" + JsText.Boundary, Options);
    private static readonly Regex SignatureTail = new(S + @"*(?:\{|=>|;)" + JsText.Dot + @"*\z", Options);
    private static readonly Regex BlockComment = new(@"/\*[\s\S]*?\*/", Options);
    private static readonly Regex LineBlockComment = new(@"/\*" + JsText.Dot + @"*?\*/", Options);
    private static readonly Regex WhereClause = new(JsText.Boundary + "where" + JsText.Boundary + JsText.Dot + @"*\z", Options);
    private static readonly Regex LeadingAttributes = new("^" + S + @"*(?:\[[^\]]*\]" + S + "*)+", Options);

    /// <summary>
    /// <c>locator/outlineFile</c>: a file's outline for the symbol map. Markup (by extension, or a file whose root element
    /// is UI markup) from its text, other files from the editor's symbols (C# sources read for attributes, records and
    /// tests). No symbols, no outline.
    /// </summary>
    public static OutlineFileResult OutlineFile(string filePath, string? text, IReadOnlyList<DocumentSymbol>? symbols)
    {
        text ??= string.Empty;
        var markup = FileKinds.MarkupFormatOf(filePath, text);
        if (markup is { } format) return new OutlineFileResult(FileKinds.ExtractMarkupSkeleton(format, text), format);

        if (symbols == null || symbols.Count == 0) return new OutlineFileResult(Array.Empty<OutlineSymbol>(), null);
        string[]? lines = FileKinds.ExtensionOf(filePath) == ".cs" ? JsText.SplitLines(text) : null;
        return new OutlineFileResult(lines != null && IsTestSource(lines) ? BuildTestOutline(symbols, lines) : BuildOutline(symbols, lines), null);
    }

    private static IReadOnlyList<DocumentSymbol> ChildrenOf(DocumentSymbol sym) => sym.Children ?? (IReadOnlyList<DocumentSymbol>)Array.Empty<DocumentSymbol>();

    private static string LineAt(IReadOnlyList<string> lines, int index) => index >= 0 && index < lines.Count ? lines[index] : string.Empty;

    /// <summary><c>name.split(/[&lt;(]/)[0].trim()</c>: the name before its type parameters or parameters.</summary>
    private static string BareName(string name)
    {
        int cut = name.IndexOfAny(new[] { '<', '(' });
        return JsText.Trim(cut < 0 ? name : name.Substring(0, cut));
    }

    /// <summary>Extracts a concise single-line declaration header for signature hashing without changing the prompt-facing name.</summary>
    private static string? ExtractSymbolSignature(DocumentSymbol sym, string kind, IReadOnlyList<string>? lines)
    {
        string detail = JsText.Trim(sym.Detail ?? string.Empty);
        if (detail.Length > 0) return JsText.CollapseSpaces(detail);

        if (lines == null || !CallableKinds.Contains(kind)) return null;

        int startLine = sym.SelectionRange.Start.Line;
        if (startLine < 0 || startLine >= lines.Count) return null;

        int endLine = Math.Min(Math.Min(sym.Range.End.Line, startLine + 3), lines.Count - 1);
        string combined = string.Empty;
        for (int i = startLine; i <= endLine; i++)
        {
            string line = JsText.Trim(JsText.CutFromLastLine(lines[i], "//"));
            if (line.Length == 0) continue;
            combined = combined.Length > 0 ? $"{combined} {line}" : line;
            if (line.Contains('{') || line.Contains("=>", StringComparison.Ordinal) || line.Contains(';')) break;
        }

        combined = JsText.Trim(JsText.CollapseSpaces(SignatureTail.Replace(combined, string.Empty, 1)));
        return combined.Length > 0 ? combined : null;
    }

    /// <summary>Extracts base class and implemented interfaces from class/interface declaration line(s).</summary>
    public static string? ExtractInheritance(DocumentSymbol sym, IReadOnlyList<string> lines)
    {
        int startLine = sym.SelectionRange.Start.Line;
        if (startLine < 0 || startLine >= lines.Count) return null;

        string symName = BareName(sym.Name);
        for (int i = startLine; i < Math.Min(startLine + 3, lines.Count); i++)
        {
            // Strip comments before scanning for ':' so "// Note: ..." doesn't corrupt inheritance.
            string line = BlockComment.Replace(JsText.CutFromLastLine(lines[i], "//"), string.Empty);
            int nameIdx = i == startLine ? line.IndexOf(symName, StringComparison.Ordinal) : -1;
            int scanStart = i == startLine && nameIdx != -1 ? nameIdx + symName.Length : 0;
            int colonIdx = -1;
            int pDepth = 0, bDepth = 0, aDepth = 0;
            for (int j = scanStart; j < line.Length; j++)
            {
                char ch = line[j];
                if (ch == '(') pDepth++;
                else if (ch == ')') pDepth = Math.Max(0, pDepth - 1);
                else if (ch == '[') bDepth++;
                else if (ch == ']') bDepth = Math.Max(0, bDepth - 1);
                else if (ch == '<') aDepth++;
                else if (ch == '>') aDepth = Math.Max(0, aDepth - 1);
                else if (ch == ':' && pDepth == 0 && bDepth == 0 && aDepth == 0
                    && (j + 1 >= line.Length || line[j + 1] != ':') && (j == 0 || line[j - 1] != ':'))
                {
                    colonIdx = j;
                    break;
                }
            }
            if (colonIdx == -1) continue;

            string part = JsText.Trim(CutDeclarationTail(line.Substring(colonIdx + 1)));

            int curIdx = i;
            while ((part.Length == 0 || part.EndsWith(',')) && curIdx + 1 < lines.Count && curIdx + 1 < startLine + 5)
            {
                curIdx++;
                string nextPart = JsText.Trim(JsText.CutFromLastLine(CutDeclarationTail(lines[curIdx]), "//"));
                if (nextPart.Length == 0 || nextPart == "{") break;
                part = part.Length == 0 ? nextPart : part + " " + nextPart;
            }

            string cleaned = TrimSpacesAndCommas(JsText.Trim(JsText.CollapseSpaces(part)));
            return cleaned.Length > 0 ? cleaned : null;
        }

        return null;
    }

    /// <summary><c>.replace(/\{.*$/, '').replace(/\bwhere\b.*$/, '').replace(/;.*$/, '')</c>.</summary>
    private static string CutDeclarationTail(string s) =>
        JsText.CutFromLastLine(WhereClause.Replace(JsText.CutFromLastLine(s, "{"), string.Empty, 1), ";");

    /// <summary><c>.replace(/^[\s,]+|[\s,]+$/g, '')</c>.</summary>
    private static string TrimSpacesAndCommas(string s)
    {
        int start = 0, end = s.Length;
        while (start < end && (s[start] == ',' || JsText.IsSpace(s[start]))) start++;
        while (end > start && (s[end - 1] == ',' || JsText.IsSpace(s[end - 1]))) end--;
        return s.Substring(start, end - start);
    }

    /// <summary>Extracts positional record parameters as synthetic property symbols when a C# record has primary constructor parameters.</summary>
    public static IReadOnlyList<OutlineSymbol> ExtractRecordParameters(DocumentSymbol sym, IReadOnlyList<string> lines)
    {
        int startLine = sym.SelectionRange.Start.Line;
        int endLine = Math.Min(sym.Range.End.Line, lines.Count - 1);
        if (startLine < 0 || startLine >= lines.Count) return Array.Empty<OutlineSymbol>();

        string headerLine = lines[startLine];
        if (!IsRecordDeclaration(headerLine, sym.Name)) return Array.Empty<OutlineSymbol>();

        string symName = BareName(sym.Name);
        int nameIdx = headerLine.IndexOf(symName, StringComparison.Ordinal);
        if (nameIdx == -1) return Array.Empty<OutlineSymbol>();

        var combined = new StringBuilder();
        int scanDepth = 0;
        bool sawOpenParen = false;
        for (int i = startLine; i <= Math.Min(endLine, startLine + 25); i++)
        {
            string rawLine = i == startLine ? lines[i].Substring(nameIdx + symName.Length) : lines[i];
            string stripped = JsText.CutFromLastLine(rawLine, "//");
            if (combined.Length > 0) combined.Append('\n');
            combined.Append(stripped);
            for (int j = 0; j < stripped.Length; j++)
            {
                char ch = stripped[j];
                if (ch == '(')
                {
                    sawOpenParen = true;
                    scanDepth++;
                }
                else if (ch == ')' && sawOpenParen)
                {
                    scanDepth--;
                    if (scanDepth == 0) break;
                }
            }
            if (sawOpenParen && scanDepth == 0) break;
        }

        string text = combined.ToString();
        int openParen = text.IndexOf('(');
        if (openParen == -1) return Array.Empty<OutlineSymbol>();

        int depth = 0;
        int closeParen = -1;
        for (int i = openParen; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == '(') depth++;
            else if (ch == ')')
            {
                depth--;
                if (depth == 0)
                {
                    closeParen = i;
                    break;
                }
            }
        }

        if (closeParen <= openParen + 1) return Array.Empty<OutlineSymbol>();

        string paramBlock = text.Substring(openParen + 1, closeParen - openParen - 1);
        var parameters = new List<string>();
        var current = new StringBuilder();
        int angleDepth = 0, parenDepth = 0, bracketDepth = 0;
        foreach (char ch in paramBlock)
        {
            if (ch == '<') angleDepth++;
            else if (ch == '>') angleDepth = Math.Max(0, angleDepth - 1);
            else if (ch == '(') parenDepth++;
            else if (ch == ')') parenDepth = Math.Max(0, parenDepth - 1);
            else if (ch == '[') bracketDepth++;
            else if (ch == ']') bracketDepth = Math.Max(0, bracketDepth - 1);
            else if (ch == ',' && angleDepth == 0 && parenDepth == 0 && bracketDepth == 0)
            {
                parameters.Add(JsText.Trim(current.ToString()));
                current.Clear();
                continue;
            }
            current.Append(ch);
        }
        string last = JsText.Trim(current.ToString());
        if (last.Length > 0) parameters.Add(last);

        var properties = new List<OutlineSymbol>();
        foreach (string rawParam in parameters)
        {
            // Strip leading attributes like [property: JsonPropertyName("...")]
            string cleaned = JsText.Trim(LeadingAttributes.Replace(rawParam, string.Empty, 1));
            // Strip default value (= ...)
            int eqIdx = cleaned.IndexOf('=');
            if (eqIdx != -1) cleaned = JsText.Trim(cleaned.Substring(0, eqIdx));

            // Trimmed, so a space found is inside: neither the type before it nor the name after it is empty.
            int lastSpace = cleaned.LastIndexOf(' ');
            if (lastSpace == -1) continue;

            string propType = JsText.Trim(JsText.CollapseSpaces(cleaned.Substring(0, lastSpace)));
            string propName = JsText.Trim(cleaned.Substring(lastSpace + 1));

            properties.Add(new OutlineSymbol($"{propName} : {propType}", "property", startLine + 1, startLine + 1));
        }

        return properties;
    }

    private static string KindName(DocumentSymbol sym) => sym.Kind >= 0 && sym.Kind < KindNames.Length ? KindNames[sym.Kind] : "symbol";

    private static bool IsPrivateBackingField(DocumentSymbol sym) => KindName(sym) == "field" && sym.Name.StartsWith('_');

    /// <summary>True when the tree contains a '_'-prefixed field, i.e. the source text is needed for the attribute probe.</summary>
    public static bool ContainsPrivateField(IReadOnlyList<DocumentSymbol> symbols)
    {
        foreach (var sym in symbols)
        {
            if (IsPrivateBackingField(sym) || ContainsPrivateField(ChildrenOf(sym))) return true;
        }
        return false;
    }

    /// <summary><c>_count : int</c> → <c>Count : int</c> (the property a source generator emits for an attributed backing field).</summary>
    public static string ToGeneratedPropertyName(string fieldName)
    {
        string stripped = fieldName.TrimStart('_');
        return stripped.Length == 0 ? fieldName : JsText.ToUpper(stripped[0]) + stripped.Substring(1);
    }

    private static bool HasAttribute(DocumentSymbol sym, IReadOnlyList<string> lines)
    {
        int selectionLine = sym.SelectionRange.Start.Line;
        if (InlineAttribute.IsMatch(LineAt(lines, selectionLine))) return true;

        int firstLine = Math.Min(sym.Range.Start.Line, selectionLine);
        for (int i = firstLine; i < selectionLine; i++)
        {
            if (AttributeStart.IsMatch(LineAt(lines, i))) return true;
        }

        return selectionLine > 0 && PureAttributeLine.IsMatch(LineAt(lines, selectionLine - 1));
    }

    private static List<OutlineSymbol> MergeAccessors(List<OutlineSymbol> symbols)
    {
        var merged = new List<OutlineSymbol>(symbols.Count);
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var sym in symbols)
        {
            string name = AccessorPrefix.Replace(sym.Name, string.Empty, 1);
            string key = $"{sym.Kind}:{name}";
            if (index.TryGetValue(key, out int at))
            {
                var existing = merged[at];
                merged[at] = existing with { StartLine = Math.Min(existing.StartLine, sym.StartLine), EndLine = Math.Max(existing.EndLine, sym.EndLine) };
            }
            else
            {
                index[key] = merged.Count;
                merged.Add(sym with { Name = name });
            }
        }
        return merged;
    }

    /// <summary>
    /// True when the declaration line declares <paramref name="typeName"/> as a record: <c>record</c>, optionally
    /// followed by <c>class</c>/<c>struct</c>, directly before the type's own name, outside comments. A comment mentioning
    /// "record" or a primary-constructor parameter named <c>record</c> does not count.
    /// </summary>
    public static bool IsRecordDeclaration(string line, string typeName)
    {
        string code = JsText.CutFromLastLine(LineBlockComment.Replace(line, " "), "//");
        int cut = typeName.IndexOfAny(new[] { '<', '(', ':' });
        string bare = JsText.Trim(cut < 0 ? typeName : typeName.Substring(0, cut));
        if (bare.Length == 0) return false;

        // /\brecord(?:\s+(?:class|struct))?\s+<bare>\b/
        for (int at = code.IndexOf("record", StringComparison.Ordinal); at >= 0; at = code.IndexOf("record", at + 1, StringComparison.Ordinal))
        {
            if (!IsBoundary(code, at)) continue;
            int afterRecord = SkipSpaces(code, at + 6);
            if (afterRecord == at + 6) continue;
            foreach (string modifier in new[] { "class", "struct" })
            {
                if (string.CompareOrdinal(code, afterRecord, modifier, 0, modifier.Length) != 0) continue;
                int afterModifier = SkipSpaces(code, afterRecord + modifier.Length);
                if (afterModifier > afterRecord + modifier.Length && NameAt(code, afterModifier, bare)) return true;
            }
            if (NameAt(code, afterRecord, bare)) return true;
        }
        return false;
    }

    private static bool NameAt(string code, int at, string name) =>
        string.CompareOrdinal(code, at, name, 0, name.Length) == 0 && at + name.Length <= code.Length && IsBoundary(code, at + name.Length);

    private static int SkipSpaces(string s, int at)
    {
        while (at < s.Length && JsText.IsSpace(s[at])) at++;
        return at;
    }

    private static bool IsWordChar(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_';

    /// <summary>JavaScript's <c>\b</c> at <paramref name="at"/>.</summary>
    private static bool IsBoundary(string s, int at) =>
        (at > 0 && IsWordChar(s[at - 1])) != (at < s.Length && IsWordChar(s[at]));

    /// <summary>
    /// Builds the prompt-facing outline: drops body-local variables, hoists namespace members, drops private backing
    /// fields (keeping attributed ones as their generated property) and merges accessors. <paramref name="lines"/> is the
    /// source text of the file, or null when attribute probing is not applicable.
    /// </summary>
    public static IReadOnlyList<OutlineSymbol> BuildOutline(IReadOnlyList<DocumentSymbol> symbols, IReadOnlyList<string>? lines, string? parentKind = null) =>
        BuildOutlineList(symbols, lines, parentKind);

    private static List<OutlineSymbol> BuildOutlineList(IReadOnlyList<DocumentSymbol> symbols, IReadOnlyList<string>? lines, string? parentKind)
    {
        var result = new List<OutlineSymbol>();

        foreach (var sym in symbols)
        {
            string kind = KindName(sym);
            if (kind == "namespace")
            {
                result.AddRange(BuildOutlineList(ChildrenOf(sym), lines, parentKind));
                continue;
            }

            if (LocalKinds.Contains(kind) && parentKind != null && BodyParentKinds.Contains(parentKind)) continue;

            string outKind = kind;
            string name = sym.Name;
            if (IsPrivateBackingField(sym))
            {
                if (lines == null || !HasAttribute(sym, lines)) continue;
                outKind = "property";
                name = ToGeneratedPropertyName(name);
            }
            else if (TypeKinds.Contains(kind) && lines != null)
            {
                int selLine = sym.SelectionRange.Start.Line;
                if ((kind == "class" || kind == "struct") && selLine >= 0 && selLine < lines.Count && IsRecordDeclaration(lines[selLine], name))
                {
                    outKind = "record";
                }
                string? inheritance = ExtractInheritance(sym, lines);
                if (!string.IsNullOrEmpty(inheritance) && !name.Contains(':')) name = $"{name} : {inheritance}";
            }

            var childSymbols = ChildrenOf(sym);
            var children = childSymbols.Count > 0 ? BuildOutlineList(childSymbols, lines, kind) : new List<OutlineSymbol>();

            if (TypeKinds.Contains(kind) && lines != null)
            {
                var recordProps = ExtractRecordParameters(sym, lines);
                if (recordProps.Count > 0)
                {
                    var existingNames = new HashSet<string>(children.Select(c => NameBeforeColon(c.Name)), StringComparer.Ordinal);
                    children.InsertRange(0, recordProps.Where(rp => !existingNames.Contains(NameBeforeColon(rp.Name))));
                }
            }

            string? signature = ExtractSymbolSignature(sym, outKind, lines);

            result.Add(new OutlineSymbol(name, outKind, sym.Range.Start.Line + 1, sym.Range.End.Line + 1, children.Count > 0 ? children : null, signature));
        }

        return MergeAccessors(result);
    }

    /// <summary><c>name.split(':')[0].trim()</c>.</summary>
    private static string NameBeforeColon(string name)
    {
        int colon = name.IndexOf(':');
        return JsText.Trim(colon < 0 ? name : name.Substring(0, colon));
    }

    /// <summary>True when the C# source declares at least one test method attribute.</summary>
    public static bool IsTestSource(IReadOnlyList<string> lines)
    {
        foreach (string line in lines)
        {
            if (TestAttribute.IsMatch(line)) return true;
        }
        return false;
    }

    private static bool HasTestAttribute(DocumentSymbol sym, IReadOnlyList<string> lines)
    {
        int selectionLine = sym.SelectionRange.Start.Line;
        int firstLine = Math.Min(sym.Range.Start.Line, selectionLine);
        for (int i = firstLine; i <= selectionLine; i++)
        {
            if (TestAttribute.IsMatch(LineAt(lines, i))) return true;
        }

        for (int i = selectionLine - 1; i >= 0 && PureAttributeLine.IsMatch(LineAt(lines, i)); i--)
        {
            if (TestAttribute.IsMatch(lines[i])) return true;
        }

        return false;
    }

    /// <summary>
    /// Compact outline for test sources: top-level test classes and their attributed test methods only. Fixtures,
    /// fields, helpers and nested types are dropped.
    /// </summary>
    public static IReadOnlyList<OutlineSymbol> BuildTestOutline(IReadOnlyList<DocumentSymbol> symbols, IReadOnlyList<string> lines)
    {
        var result = new List<OutlineSymbol>();

        foreach (var sym in symbols)
        {
            string kind = KindName(sym);
            if (kind == "namespace")
            {
                result.AddRange(BuildTestOutline(ChildrenOf(sym), lines));
                continue;
            }

            if (!TypeKinds.Contains(kind)) continue;

            var tests = ChildrenOf(sym)
                .Where(child => KindName(child) == "method" && HasTestAttribute(child, lines))
                .Select(child => new OutlineSymbol(child.Name, "method", child.Range.Start.Line + 1, child.Range.End.Line + 1))
                .ToList();

            if (tests.Count > 0)
            {
                result.Add(new OutlineSymbol(sym.Name, kind, sym.Range.Start.Line + 1, sym.Range.End.Line + 1, tests));
            }
        }

        return result;
    }
}
