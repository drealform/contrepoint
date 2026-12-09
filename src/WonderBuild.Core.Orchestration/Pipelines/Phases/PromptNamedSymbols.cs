using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

/// <summary>
/// The workspace types and members a task's prompt names, as usage-excerpt symbols ("Type" or "Type.Member"). Phase 0
/// asks for usages only when the model lists them; a prompt that changes a named type (adding a required field to a
/// request record) broke callers the model never asked about. These are added after the model's own symbols, so the
/// excerpt cap drops them first.
/// </summary>
public static partial class PromptNamedSymbols
{
    /// <summary>Shorter names (Add, Run, Get) match too many words of a prompt to be worth a lookup.</summary>
    public const int MinNameLength = 4;

    private static readonly HashSet<string> TypeKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "class", "struct", "interface", "enum", "record", "type", "trait", "protocol"
    };

    [GeneratedRegex(@"[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*")]
    private static partial Regex Identifier();

    /// <summary>
    /// The names in <paramref name="prompt"/> the outline declares, in prompt order. A dotted name is read from its end,
    /// so any namespace qualification is ignored ("WonderBuild.Core.Ipc.Bridge.Send" is Bridge.Send): its last two parts
    /// when that type declares that member, else its last part as a type, or as a member of the type before it. A bare
    /// name is a type, else "Type.Member" when exactly one type declares a member of that name (a name several types
    /// declare, such as Format, is too vague to look up).
    /// </summary>
    public static IReadOnlyList<string> Find(string? prompt, WorkspaceSymbolMapPayload? symbolMap)
    {
        if (string.IsNullOrWhiteSpace(prompt) || symbolMap?.Outlines is not { Count: > 0 } outlines) return Array.Empty<string>();

        var types = new HashSet<string>(StringComparer.Ordinal);
        var membersOf = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal); // type → its members
        var ownersOf = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);  // member → types declaring it
        foreach (var outline in outlines)
        {
            if (outline.IsGenerated) continue;
            foreach (var symbol in outline.Symbols) Collect(symbol, owner: null, types, membersOf, ownersOf);
        }

        var found = new List<string>();
        void Add(string name)
        {
            if (!found.Contains(name, StringComparer.Ordinal)) found.Add(name);
        }

        foreach (Match match in Identifier().Matches(prompt))
        {
            string token = match.Value.TrimEnd('.');
            var parts = token.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                string type = parts[^2], last = parts[^1];
                if (membersOf.TryGetValue(type, out var members) && members.Contains(last)) Add($"{type}.{last}");
                else if (types.Contains(last) && last.Length >= MinNameLength) Add(last);
                else if (types.Contains(type) && type.Length >= MinNameLength) Add(type); // Type.NewMember: the type's usages
                continue;
            }

            if (token.Length < MinNameLength) continue;
            if (types.Contains(token)) Add(token);
            else if (ownersOf.TryGetValue(token, out var owners) && owners.Count == 1) Add($"{owners.First()}.{token}");
        }

        return found;
    }

    private static void Collect(
        OutlineSymbol symbol,
        string? owner,
        HashSet<string> types,
        Dictionary<string, HashSet<string>> membersOf,
        Dictionary<string, HashSet<string>> ownersOf)
    {
        string name = PlainName(symbol.Name);
        if (name.Length == 0) return;

        bool isType = TypeKinds.Contains(symbol.Kind ?? string.Empty);
        if (isType) types.Add(name);
        else if (owner != null)
        {
            Get(membersOf, owner).Add(name);
            Get(ownersOf, name).Add(owner);
        }

        // Namespaces and modules pass their owner through; a type owns what it declares.
        string? childOwner = isType ? name : owner;
        foreach (var child in symbol.Children ?? Array.Empty<OutlineSymbol>()) Collect(child, childOwner, types, membersOf, ownersOf);
    }

    private static HashSet<string> Get(Dictionary<string, HashSet<string>> map, string key) =>
        map.TryGetValue(key, out var set) ? set : map[key] = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>A symbol's name without the parameters or type arguments an editor may add ("Apply(int)", "List&lt;T&gt;").</summary>
    internal static string PlainName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        int cut = name.IndexOfAny(new[] { '(', '<', ' ' });
        return (cut >= 0 ? name[..cut] : name).Trim();
    }
}
