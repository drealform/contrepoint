import './setup';
import { describe, it, beforeEach } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import { locateSymbolAstRange } from '../locator/vscodeLocator';
import { languageServerWait, recordSymbolsReturned } from '../locator/symbolProviderRegistry';
import { createMockDocument } from './mockDocument';
import { stub, stubCommands } from './stubs';

const tscn = [
  '[node name="Root" type="Control"]',
  '',
  '[node name="OuterMargin" type="MarginContainer" parent="."]',
  'theme_override_constants/margin_top = 8',
  'theme_override_constants/margin_left = 8',
  '',
  '[node name="ModalCard" type="PanelContainer" parent="OuterMargin"]'
].join('\n');
const anchor = '[node name="OuterMargin" type="MarginContainer" parent="."]\ntheme_override_constants/margin_top = 8';

const csharp = ['public class Widget', '{', '    public void Run()', '    {', '    }', '}'].join('\n');
const runSymbol = (): vscode.DocumentSymbol => {
  const range = new vscode.Range(2, 4, 4, 5);
  return { name: 'Run', detail: '', kind: vscode.SymbolKind.Method, range, selectionRange: range, children: [] } as unknown as vscode.DocumentSymbol;
};

describe('symbol-free file kinds and language-server readiness', () => {
  let symbolAnswers: (vscode.DocumentSymbol[] | undefined)[];

  beforeEach(() => {
    // setup.ts resets the registry before each test.
    stub(languageServerWait, 'delaysMs', [1, 1, 1]);
    symbolAnswers = [];
    stubCommands(() => symbolAnswers.shift() ?? []);
  });

  it('locates a partial edit by its unique anchor in a file kind that never returned symbols', async () => {
    const result = await locateSymbolAstRange(createMockDocument(tscn, '/Scenes/Modal.tscn', 'plaintext'), 'OuterMargin', 0, anchor);
    assert.equal(result.source, 'ANCHOR');
    assert.deepEqual([result.range?.start.line, result.range?.end.line], [2, 3]);
  });

  it('does not use the anchor for whole-symbol replacements or anchors that match more than once', async () => {
    const doc = createMockDocument(tscn, '/Scenes/Modal.tscn', 'plaintext');
    assert.notEqual((await locateSymbolAstRange(doc, 'OuterMargin', 0, anchor, '[node name="OuterMargin"]')).source, 'ANCHOR');
    assert.notEqual((await locateSymbolAstRange(doc, 'OuterMargin', 0, '')).source, 'ANCHOR');
  });

  it('waits instead of guessing when the file kind has returned symbols before, and refuses if the server stays silent', async () => {
    recordSymbolsReturned('/Other.cs', 3);
    const result = await locateSymbolAstRange(createMockDocument(csharp, '/Widget.cs', 'csharp'), 'Run', 0, '    public void Run()');
    assert.ok(result.source !== 'ANCHOR' && result.source !== 'AST', result.source);
    assert.match(result.astFailureReason ?? result.reason, /still loading/);
  });

  it('resolves through the AST once a loading language server starts answering', async () => {
    recordSymbolsReturned('/Other.cs', 3);
    symbolAnswers = [[], [runSymbol()], [runSymbol()]];
    const result = await locateSymbolAstRange(createMockDocument(csharp, '/Widget.cs', 'csharp'), 'Run', 0, '    public void Run()');
    assert.equal(result.source, 'AST');
  });
});
