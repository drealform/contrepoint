using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using WonderBuild.Hands.Host.Editor;

namespace WonderBuild.Hands.Host.Symbols;

/// <summary>
/// A C# file's document symbols from Roslyn's syntax tree alone (no project or compilation needed), shaped as VS Code's
/// C# language server reports them, so the core locates and outlines the same way in every editor:
/// types by name (<c>Box&lt;T&gt;</c>), methods as <c>Execute(CitadelChassis) : void</c>, constructors as
/// <c>Box(int)</c>, properties, fields and events as <c>Size : int</c>. A symbol's range is its declaration (attributes
/// included, comments before it not), its selection range is its name.
/// </summary>
public static class CSharpSymbols
{
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    public static bool Handles(string filePath) =>
        filePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || filePath.EndsWith(".csx", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<DocumentSymbol> Of(string text)
    {
        var tree = CSharpSyntaxTree.ParseText(SourceText.From(text));
        var root = (CompilationUnitSyntax)tree.GetRoot();
        return Members(root.Members, tree).ToList();
    }

    private static IEnumerable<DocumentSymbol> Members(SyntaxList<MemberDeclarationSyntax> members, SyntaxTree tree)
    {
        foreach (var member in members)
        {
            foreach (var symbol in Member(member, tree)) yield return symbol;
        }
    }

    private static IEnumerable<DocumentSymbol> Member(MemberDeclarationSyntax member, SyntaxTree tree)
    {
        switch (member)
        {
            case BaseNamespaceDeclarationSyntax ns:
                yield return Symbol(ns.Name.ToString(), SymbolKinds.Namespace, ns, ns.Name, tree, Members(ns.Members, tree));
                break;

            case EnumDeclarationSyntax e:
                yield return Symbol(e.Identifier.Text, SymbolKinds.Enum, e, e.Identifier, tree,
                    e.Members.Select(m => Symbol(m.Identifier.Text, SymbolKinds.EnumMember, m, m.Identifier, tree)));
                break;

            case TypeDeclarationSyntax type:
                yield return Symbol(type.Identifier.Text + type.TypeParameterList, KindOf(type), type, type.Identifier, tree, Members(type.Members, tree));
                break;

            case DelegateDeclarationSyntax d:
                yield return Symbol($"{d.Identifier.Text}{d.TypeParameterList}({ParameterTypes(d.ParameterList)}) : {Clean(d.ReturnType)}", SymbolKinds.Method, d, d.Identifier, tree);
                break;

            case MethodDeclarationSyntax m:
                yield return Symbol($"{m.Identifier.Text}{m.TypeParameterList}({ParameterTypes(m.ParameterList)}) : {Clean(m.ReturnType)}", SymbolKinds.Method, m, m.Identifier, tree);
                break;

            case ConstructorDeclarationSyntax c:
                yield return Symbol($"{c.Identifier.Text}({ParameterTypes(c.ParameterList)})", SymbolKinds.Constructor, c, c.Identifier, tree);
                break;

            case DestructorDeclarationSyntax d:
                yield return Symbol($"~{d.Identifier.Text}()", SymbolKinds.Method, d, d.Identifier, tree);
                break;

            case PropertyDeclarationSyntax p:
                yield return Symbol($"{p.Identifier.Text} : {Clean(p.Type)}", SymbolKinds.Property, p, p.Identifier, tree);
                break;

            case IndexerDeclarationSyntax i:
                yield return Symbol($"this[{ParameterTypes(i.ParameterList)}] : {Clean(i.Type)}", SymbolKinds.Property, i, i.ThisKeyword, tree);
                break;

            case EventDeclarationSyntax ev:
                yield return Symbol($"{ev.Identifier.Text} : {Clean(ev.Type)}", SymbolKinds.Event, ev, ev.Identifier, tree);
                break;

            case EventFieldDeclarationSyntax ef:
                foreach (var v in ef.Declaration.Variables)
                {
                    yield return Symbol($"{v.Identifier.Text} : {Clean(ef.Declaration.Type)}", SymbolKinds.Event, Single(ef, v), v.Identifier, tree);
                }
                break;

            case FieldDeclarationSyntax f:
                int kind = f.Modifiers.Any(SyntaxKind.ConstKeyword) ? SymbolKinds.Constant : SymbolKinds.Field;
                foreach (var v in f.Declaration.Variables)
                {
                    yield return Symbol($"{v.Identifier.Text} : {Clean(f.Declaration.Type)}", kind, Single(f, v), v.Identifier, tree);
                }
                break;

            case OperatorDeclarationSyntax op:
                yield return Symbol($"operator {op.OperatorToken.Text}({ParameterTypes(op.ParameterList)}) : {Clean(op.ReturnType)}", SymbolKinds.Operator, op, op.OperatorToken, tree);
                break;

            case ConversionOperatorDeclarationSyntax conv:
                yield return Symbol($"{conv.ImplicitOrExplicitKeyword.Text} operator {Clean(conv.Type)}({ParameterTypes(conv.ParameterList)})", SymbolKinds.Operator, conv, conv.OperatorKeyword, tree);
                break;
        }
    }

    private static int KindOf(TypeDeclarationSyntax type) => type switch
    {
        InterfaceDeclarationSyntax => SymbolKinds.Interface,
        StructDeclarationSyntax => SymbolKinds.Struct,
        RecordDeclarationSyntax r when r.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) => SymbolKinds.Struct,
        _ => SymbolKinds.Class,
    };

    /// <summary>One variable of a multi-variable field spans just itself; a single one spans the whole declaration.</summary>
    private static SyntaxNode Single(BaseFieldDeclarationSyntax field, VariableDeclaratorSyntax variable) =>
        field.Declaration.Variables.Count == 1 ? field : variable;

    private static string ParameterTypes(BaseParameterListSyntax? parameters) =>
        parameters == null ? "" : string.Join(", ", parameters.Parameters.Select(p => p.Type == null ? p.Identifier.Text : Prefix(p) + Clean(p.Type)));

    private static string Prefix(ParameterSyntax p)
    {
        var modifiers = p.Modifiers.Where(m => m.IsKind(SyntaxKind.RefKeyword) || m.IsKind(SyntaxKind.OutKeyword) || m.IsKind(SyntaxKind.InKeyword) || m.IsKind(SyntaxKind.ParamsKeyword));
        string text = string.Join(" ", modifiers.Select(m => m.Text));
        return text.Length > 0 ? text + " " : "";
    }

    private static string Clean(SyntaxNode node) => Spaces.Replace(node.ToString(), " ").Trim();

    private static DocumentSymbol Symbol(string name, int kind, SyntaxNode node, SyntaxNodeOrToken nameNode, SyntaxTree tree, IEnumerable<DocumentSymbol>? children = null) =>
        new(name, "", kind, RangeOf(node.Span, tree), RangeOf(nameNode.Span, tree), (children ?? Enumerable.Empty<DocumentSymbol>()).ToList());

    private static TextRange RangeOf(TextSpan span, SyntaxTree tree)
    {
        var lines = tree.GetLineSpan(span);
        return new TextRange(
            new TextPosition(lines.StartLinePosition.Line, lines.StartLinePosition.Character),
            new TextPosition(lines.EndLinePosition.Line, lines.EndLinePosition.Character));
    }
}

/// <summary>Symbol kinds numbered as VS Code numbers them: LSP's SymbolKind minus one (core/symbols.ts).</summary>
public static class SymbolKinds
{
    public const int Namespace = 2;
    public const int Class = 4;
    public const int Method = 5;
    public const int Property = 6;
    public const int Field = 7;
    public const int Constructor = 8;
    public const int Enum = 9;
    public const int Interface = 10;
    public const int Function = 11;
    public const int Variable = 12;
    public const int Constant = 13;
    public const int EnumMember = 21;
    public const int Struct = 22;
    public const int Event = 23;
    public const int Operator = 24;
}
