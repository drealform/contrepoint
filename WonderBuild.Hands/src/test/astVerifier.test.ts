import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import { computeDelimiterDelta, verifyPostEditIntegrity } from '../core/astVerifier';

function symbol(name: string, kind: vscode.SymbolKind, children: vscode.DocumentSymbol[] = []): vscode.DocumentSymbol {
  const range = new vscode.Range(0, 0, 0, 0);
  return { name, detail: '', kind, range, selectionRange: range, children };
}

function formatterTree(methodName: string, extra: vscode.DocumentSymbol[] = []): vscode.DocumentSymbol[] {
  return [
    symbol('SourceCodeFormatter', vscode.SymbolKind.Class, [
      symbol('FormatWithLineNumbers(string) : string', vscode.SymbolKind.Method),
      symbol(`${methodName}(string?) : string`, vscode.SymbolKind.Method),
      ...extra
    ])
  ];
}

function verify(afterSymbols: vscode.DocumentSymbol[]) {
  return verifyPostEditIntegrity({
    languageId: 'csharp',
    beforeText: 'class C { void A() { } }',
    afterText: 'class C { void A() { } }',
    beforeSymbols: formatterTree('NormalizeMethodHeaderIndentation'),
    afterSymbols,
    targetSymbol: 'NormalizeMethodHeaderIndentation',
    action: 'ReplaceBlock'
  });
}

describe('verifyPostEditIntegrity (Replace target survival)', () => {
  it('accepts a rename: the target is replaced by a new symbol of the same kind under the same parent', () => {
    assert.equal(verify(formatterTree('AlignMethodHeaderWithBrace')).valid, true);
  });

  it('rejects a Replace that removed the target without a same-kind replacement', () => {
    const after = [symbol('SourceCodeFormatter', vscode.SymbolKind.Class, [
      symbol('FormatWithLineNumbers(string) : string', vscode.SymbolKind.Method),
      symbol('_cache', vscode.SymbolKind.Field)
    ])];

    const result = verify(after);

    assert.equal(result.valid, false);
    assert.match(result.reason ?? '', /disappeared/);
  });

  it('still rejects a rename that removed a sibling', () => {
    const after = [symbol('SourceCodeFormatter', vscode.SymbolKind.Class, [
      symbol('AlignMethodHeaderWithBrace(string?) : string', vscode.SymbolKind.Method)
    ])];

    const result = verify(after);

    assert.equal(result.valid, false);
    assert.match(result.reason ?? '', /FormatWithLineNumbers/);
  });
});

describe('verifyPostEditIntegrity (type nested in a same-named type)', () => {
  const run = (before: vscode.DocumentSymbol[], after: vscode.DocumentSymbol[]) => verifyPostEditIntegrity({
    languageId: 'csharp', beforeText: 'x', afterText: 'x', beforeSymbols: before, afterSymbols: after, targetSymbol: 'Options', action: 'ReplaceBlock'
  });
  const options = (children: vscode.DocumentSymbol[] = []) => symbol('Options', vscode.SymbolKind.Class, children);
  const ctor = symbol('Options(string)', vscode.SymbolKind.Constructor);

  it('rejects an edit that nests a type inside a type of the same name', () => {
    const result = run([options([ctor])], [options([options([ctor])])]);

    assert.equal(result.valid, false);
    assert.match(result.reason ?? '', /same name/);
  });

  it('does not flag self-nesting that already existed before the edit', () => {
    const nested = [options([options([ctor])])];

    assert.equal(run(nested, nested).valid, true);
  });
});

describe('verifyPostEditIntegrity (type replaced although the anchor named its constructor)', () => {
  const parse = symbol('Parse(string[]) : Options', vscode.SymbolKind.Method);
  const name = symbol('Name', vscode.SymbolKind.Property);
  const options = (children: vscode.DocumentSymbol[]) => symbol('Options', vscode.SymbolKind.Class, children);
  const before = [options([name, symbol('Options(string)', vscode.SymbolKind.Constructor), parse])];
  const run = (after: vscode.DocumentSymbol[], preserveTargetMembers?: boolean) => verifyPostEditIntegrity({
    languageId: 'csharp', beforeText: 'x', afterText: 'x', beforeSymbols: before, afterSymbols: after,
    targetSymbol: 'Options', action: 'ReplaceBlock', preserveTargetMembers
  });

  it('rejects the replacement when it dropped a member', () => {
    const result = run([options([name, symbol('Options(string, int)', vscode.SymbolKind.Constructor)])], true);

    assert.equal(result.valid, false);
    assert.match(result.reason ?? '', /Parse\(string\[\]\)/);
  });

  it('accepts the replacement when every member survives and only the constructor changed', () => {
    assert.equal(run([options([name, symbol('Options(string, int)', vscode.SymbolKind.Constructor), parse])], true).valid, true);
  });

  it('allows dropping a member when the type itself was targeted', () => {
    assert.equal(run([options([name, symbol('Options(string)', vscode.SymbolKind.Constructor)])]).valid, true);
  });
});

describe('computeDelimiterDelta & verifyPostEditIntegrity (language-aware lexical balance)', () => {
  it('ignores Rust lifetimes and raw strings when checking delimiter balance', () => {
    const before = "fn first(s: &str) -> &str {\n    let raw = r#\"{ not a brace\"#;\n    s\n}";
    const after = "fn first<'a>(s: &'a str) -> &'a str {\n    let raw = r#\"{ not a brace\"#;\n    s\n}";

    assert.deepEqual(computeDelimiterDelta(after, 'rust'), { braceDelta: 0, parenDelta: 0, bracketDelta: 0 });
    const res = verifyPostEditIntegrity({
      languageId: 'rust',
      beforeText: before,
      afterText: after,
      beforeSymbols: undefined,
      afterSymbols: undefined,
      targetSymbol: 'first',
      action: 'ReplaceSymbol'
    });
    assert.equal(res.valid, true, res.reason);
  });

  it('handles C# verbatim and raw strings with trailing backslashes and escaped quotes', () => {
    const before = 'class C { string A() => "ok"; }';
    const after = 'class C { string A() => @"C:\\" + @"say ""{hi}""" + """\n{raw}\n"""; }';

    assert.deepEqual(computeDelimiterDelta(after, 'csharp'), { braceDelta: 0, parenDelta: 0, bracketDelta: 0 });
    const res = verifyPostEditIntegrity({
      languageId: 'csharp',
      beforeText: before,
      afterText: after,
      beforeSymbols: undefined,
      afterSymbols: undefined,
      targetSymbol: 'A',
      action: 'ReplaceSymbol'
    });
    assert.equal(res.valid, true, res.reason);
  });

  it('handles Go backtick raw strings with backslashes and C++ digit separators', () => {
    const goCode = 'func f() string { return `C:\\{path}\\` }';
    assert.deepEqual(computeDelimiterDelta(goCode, 'go'), { braceDelta: 0, parenDelta: 0, bracketDelta: 0 });

    const cppCode = "int f() { return 1'000'000 + 0xFF'FF; }";
    assert.deepEqual(computeDelimiterDelta(cppCode, 'cpp'), { braceDelta: 0, parenDelta: 0, bracketDelta: 0 });
  });

  it('handles JSX apostrophes, JS/TS regex literals, CSS/SCSS url(//...), and C# @""""', () => {
    const jsx = "export function Banner() { const s = 'ok'; return <p>Don't panic, users' data</p>; }";
    assert.deepEqual(computeDelimiterDelta(jsx, 'typescriptreact'), { braceDelta: 0, parenDelta: 0, bracketDelta: 0 });

    const tsRegex = 'function f(x: string) { const r = /\\{|\\(/g; return /\\[/i.test(x) ? a / b : 0; }';
    assert.deepEqual(computeDelimiterDelta(tsRegex, 'typescript'), { braceDelta: 0, parenDelta: 0, bracketDelta: 0 });

    const css = '.hero { background: url(https://cdn.example.com/a.png); color: red; }';
    assert.deepEqual(computeDelimiterDelta(css, 'css'), { braceDelta: 0, parenDelta: 0, bracketDelta: 0 });

    const scss = '.hero { background: url(//cdn.example.com/a.png); } // trailing comment (';
    assert.deepEqual(computeDelimiterDelta(scss, 'scss'), { braceDelta: 0, parenDelta: 0, bracketDelta: 0 });

    const csharpQuote = 'class C { const string Quote = @""""; void Run() { } }';
    assert.deepEqual(computeDelimiterDelta(csharpQuote, 'csharp'), { braceDelta: 0, parenDelta: 0, bracketDelta: 0 });
  });

  it('does not read a JSX closing tag or a division after ++ as a regex literal', () => {
    const balanced = { braceDelta: 0, parenDelta: 0, bracketDelta: 0 };

    // Two closing tags on one line: the slash of the first is not a regex that runs to the slash of the second.
    const list = 'const List = () => <ul>{items.map(i => <li key={i}>{i}</li>)}</ul>;';
    assert.deepEqual(computeDelimiterDelta(list, 'typescriptreact'), balanced);
    assert.deepEqual(computeDelimiterDelta(list, 'javascriptreact'), balanced);

    const conditional = 'const Box = () => <div><span>x</span>{cond ? <b>y</b> : null}</div>;';
    assert.deepEqual(computeDelimiterDelta(conditional, 'typescriptreact'), balanced);

    const selfClosing = 'const Row = () => <tr><td>{a}</td><Cell value={b} /><td>{c}</td></tr>;';
    assert.deepEqual(computeDelimiterDelta(selfClosing, 'typescriptreact'), balanced);

    const pathText = 'const Nav = () => <Link to={home}>/home/{id}</Link>;';
    assert.deepEqual(computeDelimiterDelta(pathText, 'typescriptreact'), balanced);

    const postfix = 'function half(a: number) { const x = a++ / 2; // half (rounded\n return x-- / 2; // again [\n}';
    assert.deepEqual(computeDelimiterDelta(postfix, 'typescript'), balanced);

    // Still regex literals: after '=>', after a single '+', and as a call argument.
    const regexes = 'const f = (s: string) => /\\(/.test(s) ? 1 + /\\[/.exec(s)!.index : s.split(/\\{/).length;';
    assert.deepEqual(computeDelimiterDelta(regexes, 'typescript'), balanced);
  });
});
