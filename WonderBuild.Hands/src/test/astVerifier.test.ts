import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import { verifyPostEditIntegrity } from '../core/astVerifier';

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
