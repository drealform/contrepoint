import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import { resolveTargetRange } from '../locator/vscodeLocator';
import { isFileLevelTarget, analyzeFileLevelConsistency } from '../core/locator/anchorMatcher';
import { LocateMutationPayload } from '../ipc/types';
import { traitsOf } from '../core/mutationActions';
import { createMockDocument } from './mockDocument';
import { stubDocumentSymbols } from './stubs';

type Span = [startLine: number, startChar: number, endLine: number, endChar: number];

/** A language-server symbol; the selection range defaults to the whole range. */
const sym = (name: string, kind: vscode.SymbolKind, range: Span, children: any[] = [], selection: Span = range): any =>
  ({ name, kind, range: new vscode.Range(...range), selectionRange: new vscode.Range(...selection), children });

/** The language server answers with this symbol tree for the current test. */
const lsp = (symbols: any[]) => stubDocumentSymbols(symbols);

/** Resolves a mutation against `source` (a C# file at /Options.cs, strict direct apply unless overridden). */
function resolve(
  source: string,
  request: Partial<LocateMutationPayload>,
  options: { filePath?: string; languageId?: string; strict?: boolean } = {}
) {
  const filePath = options.filePath ?? '/Options.cs';
  const doc = createMockDocument(source, filePath, options.languageId ?? 'csharp');
  return resolveTargetRange(doc, { mutationId: 'm', filePath, action: 'ReplaceBlock', anchor: '', ...request } as LocateMutationPayload,
    { strict: options.strict ?? true });
}

const lines = (resolution: { range?: { start: { line: number }; end: { line: number } } }) => [resolution.range?.start.line, resolution.range?.end.line];

describe('anchorMatcher - anchors without a target symbol', () => {
  const source = ['function handle() {', '    const oldVar = 1;', '    replaceMe();', '    keepThis();', '}'].join('\n');

  it('bounds single-line surgical and multi-line block replacements from column 0', async () => {
    const single = await resolve(source, { anchor: 'const oldVar = 1;' }, { filePath: '/test.ts', languageId: 'typescript', strict: false });
    assert.deepEqual(lines(single), [1, 1]);
    assert.equal(single.range?.start.character, 0);

    const multi = await resolve(source, { anchor: 'const oldVar = 1;\nreplaceMe();' }, { filePath: '/test.ts', languageId: 'typescript', strict: false });
    assert.deepEqual(lines(multi), [1, 2]);
  });
});

describe('anchorMatcher - file-level targets', () => {
  it('treats a symbol equal to the file name (or an empty symbol) as file level', () => {
    const cases: [targetSymbol: string | null, fileName: string, fileLevel: boolean][] = [
      ['CryptoAnalysis.cs', 'c:/workspace/CryptoAnalysis.cs', true],
      ['', 'a.cs', true],
      [null, 'a.cs', true],
      ['ProcessPayment', 'c:/workspace/OrderService.cs', false],
      ['Coordinator', 'Coordinator.cs', false] // a type named like its file is still a member, not the file
    ];
    for (const [targetSymbol, fileName, fileLevel] of cases) {
      assert.equal(isFileLevelTarget({ mutationId: 'm', filePath: fileName, action: 'ReplaceBlock', anchor: '', targetSymbol }, fileName), fileLevel, String(targetSymbol));
    }
    assert.equal(analyzeFileLevelConsistency({ mutationId: 'm', filePath: 'a.cs', action: 'ReplaceBlock', anchor: '', targetSymbol: 'a.cs' }, 'a.cs').warning, undefined);
  });

  it('locates file-scope code by its anchor and resolves the whole document only for ReplaceFile', async () => {
    const source = ['using System;', 'using System.Collections.Generic;', '', 'namespace Demo;', 'public class Test {}'].join('\n');
    const at = { filePath: '/test/CryptoAnalysis.cs', strict: false };

    const usings = await resolve(source, { targetSymbol: 'CryptoAnalysis.cs', anchor: 'using System;\nusing System.Collections.Generic;' }, at);
    assert.deepEqual(lines(usings), [0, 1]);
    assert.equal(usings.isDegradedSignatureOnly, false);

    const full = await resolve(source, { targetSymbol: 'CryptoAnalysis.cs', action: 'ReplaceFile' }, at);
    assert.deepEqual(lines(full), [0, 4]);
  });

  it('accepts only the current action names', () => {
    assert.equal(traitsOf('replacesymbol').action, 'ReplaceSymbol');
    for (const retired of ['Replace', undefined, 'Explode']) {
      assert.throws(() => traitsOf(retired), String(retired));
    }
  });
});

describe('anchorMatcher - language-server ranges for members and types', () => {
  const classSource = [
    'public sealed class Options',
    '{',
    '    private Foo? _bar;',
    '    public void Run()',
    '    {',
    '        if (_bar != null) { Stop(); }',
    '    }',
    '}'
  ].join('\n');
  // The field range covers only the declarator `_bar`, as Roslyn reports it.
  const optionsTree = () => [sym('Options', vscode.SymbolKind.Class, [0, 0, 7, 1], [
    sym('_bar', vscode.SymbolKind.Field, [2, 17, 2, 21]),
    sym('Run', vscode.SymbolKind.Method, [3, 4, 6, 5], [], [3, 16, 3, 19])
  ], [0, 20, 0, 27])];

  it('extends a declarator-only field range to its statement so strict delete can use it', async () => {
    lsp(optionsTree());
    const resolution = await resolve(classSource, { targetSymbol: '_bar', action: 'DeleteSymbol' });

    assert.equal(resolution.source, 'AST');
    assert.deepEqual([resolution.range?.start.character, resolution.range?.end.character], [0, 22]);
    assert.deepEqual(lines(resolution), [2, 2]);
  });

  it('refuses a direct apply when the language server does not know the symbol', async () => {
    lsp(optionsTree());
    await assert.rejects(resolve(classSource, { targetSymbol: 'TryParse', anchor: 'if (_bar != null) { Stop(); }' }), /could not be resolved|not found in AST/);
  });

  it('locates an InsertBefore for a symbol not in the AST yet by its unique anchor', async () => {
    lsp(optionsTree());
    const resolution = await resolve(classSource, { targetSymbol: 'TryParse', action: 'InsertBefore', anchor: 'public void Run()' });
    assert.equal(resolution.range?.start.line, 3);
  });

  const methodSource = [
    'public sealed class Options',
    '{',
    '    private Foo? _bar;',
    '    public void Run()',
    '    {',
    '        if (_bar != null)',
    '        {',
    '            Stop();',
    '        }',
    '    }',
    '}'
  ].join('\n');
  const twoTypes = ['public class A', '{', '    public int X { get; }', '}', 'public class B', '{', '    public int Y { get; }', '}'].join('\n');
  const closingBraceCases: { name: string; source: string; symbols: () => any[]; targetSymbol: string; expected: { line: number; container?: string } | 'ambiguous' }[] = [
    { name: 'a type resolves to its own closing brace, not inner braces', source: classSource, symbols: optionsTree, targetSymbol: 'Options', expected: { line: 7 } },
    {
      name: 'an absent member is appended before the closing brace of the only type in the file',
      source: classSource, symbols: optionsTree, targetSymbol: 'NewTest', expected: { line: 7, container: 'Options' }
    },
    {
      name: 'a "}" inside a method is still ambiguous',
      source: methodSource,
      symbols: () => [sym('Options', vscode.SymbolKind.Class, [0, 0, 10, 1], [sym('Run', vscode.SymbolKind.Method, [3, 4, 9, 5], [], [3, 16, 3, 19])], [0, 20, 0, 27])],
      targetSymbol: 'Run', expected: 'ambiguous'
    },
    {
      name: 'an absent member is still refused when the file declares several types',
      source: twoTypes,
      symbols: () => [sym('A', vscode.SymbolKind.Class, [0, 0, 3, 1], [], [0, 13, 0, 14]), sym('B', vscode.SymbolKind.Class, [4, 0, 7, 1], [], [4, 13, 4, 14])],
      targetSymbol: 'TryParse', expected: 'ambiguous'
    }
  ];

  for (const tc of closingBraceCases) {
    it(`InsertBefore "}": ${tc.name}`, async () => {
      lsp(tc.symbols());
      const resolving = resolve(tc.source, { targetSymbol: tc.targetSymbol, action: 'InsertBefore', anchor: '}' });

      if (tc.expected === 'ambiguous') {
        await assert.rejects(resolving, /Ambiguous/);
        return;
      }
      const resolution = await resolving;
      assert.deepEqual([resolution.range?.start.line, resolution.range?.start.character], [tc.expected.line, 0]);
      if (tc.expected.container) {
        assert.equal(resolution.documentSymbol?.name, tc.expected.container);
      }
    });
  }
});

describe('anchorMatcher - anchors outside the named symbol', () => {
  const source = ['using System;', '', 'namespace Demo;', '', 'public sealed class Options', '{', '    public int X { get; }', '}'].join('\n');
  const tree = () => [sym('Options', vscode.SymbolKind.Class, [4, 0, 7, 1], [sym('X', vscode.SymbolKind.Property, [6, 4, 6, 25], [], [6, 15, 6, 16])], [4, 20, 4, 27])];

  it('inserts at file level before a unique anchor outside the symbol (new usings before the namespace)', async () => {
    lsp(tree());
    const resolution = await resolve(source, { targetSymbol: 'Options', action: 'InsertBefore', anchor: 'namespace Demo;' });

    assert.equal(resolution.range?.start.line, 2);
    assert.equal(resolution.documentSymbol, undefined);
  });

  it('still refuses a Replace whose anchor is outside the symbol, in strict and manual mode (no fallback to line 0)', async () => {
    lsp(tree());
    for (const strict of [true, false]) {
      await assert.rejects(resolve(source, { targetSymbol: 'Options', anchor: 'namespace Demo;' }, { strict }), /not found inside target symbol/, `strict: ${strict}`);
    }
  });
});

describe('anchorMatcher - Replace naming a symbol that does not exist (rename planned with the new name)', () => {
  const source = [
    'public static class Formatter',
    '{',
    '    public static string Normalize(string? code)',
    '    {',
    '        return code ?? string.Empty;',
    '    }',
    '}'
  ].join('\n');
  const tree = () => [sym('Formatter', vscode.SymbolKind.Class, [0, 0, 6, 1],
    [sym('Normalize(string?) : string', vscode.SymbolKind.Method, [2, 4, 5, 5], [], [2, 25, 2, 34])], [0, 20, 0, 29])];
  const rename = (anchor: string) => resolve(source, { targetSymbol: 'AlignHeader', action: 'ReplaceSymbol', anchor }, { filePath: '/Formatter.cs' });

  it('resolves the existing declaration whose header holds the anchor and reports it as the edited symbol', async () => {
    lsp(tree());
    const resolution = await rename('public static string Normalize(string? code)');

    assert.deepEqual(lines(resolution), [2, 5]);
    assert.equal(resolution.resolvedTargetSymbol, 'Normalize(string?) : string');
  });

  it('still refuses when the anchor is inside a body rather than a declaration header', async () => {
    lsp(tree());
    await assert.rejects(rename('return code ?? string.Empty;'), /could not be resolved|no language-server range/);
  });

  // Roslyn starts a member's range below its doc comment; an anchor copied from the file often starts above it.
  it('resolves the declaration when the anchor starts at its doc comment', async () => {
    const documented = [
      'public static class Formatter',
      '{',
      '    /// <summary>',
      '    /// Normalizes.',
      '    /// </summary>',
      '    public static string Normalize(string? code)',
      '    {',
      '        return code ?? string.Empty;',
      '    }',
      '}'
    ].join('\n');
    lsp([sym('Formatter', vscode.SymbolKind.Class, [0, 0, 9, 1],
      [sym('Normalize(string?) : string', vscode.SymbolKind.Method, [5, 4, 8, 5], [], [5, 25, 5, 34])], [0, 20, 0, 29])]);
    const anchor = documented.split('\n').slice(2, 8).join('\n');

    const resolution = await resolve(documented, { targetSymbol: 'AlignHeader', action: 'ReplaceSymbol', anchor }, { filePath: '/Formatter.cs' });

    assert.equal(resolution.resolvedTargetSymbol, 'Normalize(string?) : string');
    assert.deepEqual(lines(resolution), [5, 8]); // the server's range; the edit plan adds the doc comment above it
  });
});

describe('anchorMatcher - same-name symbols are told apart by the anchor', () => {
  const source = [
    'public sealed class Options',
    '{',
    '    public Options(string name)',
    '    {',
    '        Name = name;',
    '    }',
    '    public void Run(int count) { }',
    '    public void Run(string label) { }',
    '}'
  ].join('\n');
  const member = (name: string, kind: vscode.SymbolKind, start: number, end: number) => sym(name, kind, [start, 4, end, 40], [], [start, 16, start, 19]);
  const tree = () => [sym('Options', vscode.SymbolKind.Class, [0, 0, 8, 1], [
    member('Options(string)', vscode.SymbolKind.Constructor, 2, 5),
    member('Run(int) : void', vscode.SymbolKind.Method, 6, 6),
    member('Run(string) : void', vscode.SymbolKind.Method, 7, 7)
  ], [0, 20, 0, 27])];

  const cases: { name: string; targetSymbol: string; anchor: string; expectedReplacement?: string; lines: [number, number] }[] = [
    { name: 'keeps the class for a class/constructor name clash (not overloads; the plan is ambiguous)', targetSymbol: 'Options', anchor: 'public Options(string name)', lines: [0, 8] },
    {
      name: 'picks the constructor for a full-symbol replacement sized like the constructor', targetSymbol: 'Options', anchor: 'public Options(string name)',
      expectedReplacement: 'public Options(string name, int level)\n{\n    Name = name;\n    Level = level;\n}', lines: [2, 5]
    },
    {
      name: 'keeps the class for a full-symbol replacement sized like the class', targetSymbol: 'Options', anchor: 'public Options(string name)',
      expectedReplacement: source.replace('Name = name;', 'Name = name.Trim();'), lines: [0, 8]
    },
    { name: 'picks the overload that contains the anchor', targetSymbol: 'Run', anchor: 'public void Run(string label) { }', lines: [7, 7] }
  ];

  for (const tc of cases) {
    it(tc.name, async () => {
      lsp(tree());
      const resolution = await resolve(source, { targetSymbol: tc.targetSymbol, action: 'ReplaceSymbol', anchor: tc.anchor, expectedReplacement: tc.expectedReplacement });
      assert.deepEqual(lines(resolution), tc.lines);
    });
  }
});
