namespace WonderBuild.Hands.Host.Symbols;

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
