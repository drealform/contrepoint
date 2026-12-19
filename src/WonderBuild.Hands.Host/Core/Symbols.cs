using System.Collections.Generic;

namespace WonderBuild.Hands.Host.Core;

/// <summary>
/// Symbol kinds, numbered as in the Language Server Protocol minus one (the numbering VS Code's SymbolKind uses), so an
/// editor's own kinds pass through unchanged (core/symbols.ts). Any other number may arrive and is kept as it is.
/// </summary>
public enum SymbolKind
{
    File = 0,
    Module = 1,
    Namespace = 2,
    Package = 3,
    Class = 4,
    Method = 5,
    Property = 6,
    Field = 7,
    Constructor = 8,
    Enum = 9,
    Interface = 10,
    Function = 11,
    Variable = 12,
    Constant = 13,
    String = 14,
    Number = 15,
    Boolean = 16,
    Array = 17,
    Object = 18,
    Key = 19,
    Null = 20,
    EnumMember = 21,
    Struct = 22,
    Event = 23,
    Operator = 24,
    TypeParameter = 25,
}

/// <summary>
/// One node of a document's symbol tree, as an editor's language server reports it. Compared by reference where the
/// core keeps sets of symbols (two equal entries of a tree are still two symbols).
/// </summary>
/// <param name="Range">The whole declaration, including its body.</param>
/// <param name="SelectionRange">The symbol's name inside the declaration.</param>
public sealed record SymbolNode(
    string Name,
    SymbolKind Kind,
    Range Range,
    Range SelectionRange,
    IReadOnlyList<SymbolNode>? Children = null,
    string? Detail = null) : IPathSymbol<SymbolNode>;
