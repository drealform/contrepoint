import './setup';
import { describe, it, beforeEach } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import { tryResolveViaLsp } from '../locator/lspSymbolProvider';
import { resolveDeclarationLine } from '../core/locator/signatureDisambiguator';
import { locateSymbolAstRange } from '../locator/vscodeLocator';
import { languageServerWait, recordSymbolsReturned } from '../locator/symbolProviderRegistry';
import { createMockDocument } from './mockDocument';
import { snapshotOf } from '../adapters/vscodeAdapter';
import { stub, stubCommands, stubDocumentSymbols } from './stubs';

describe('lspSymbolProvider - Symbol Tree Lookup & Health Validation', () => {
  it('resolves healthy AST symbol aligning to col 0 and rejects unhealthy broken AST', async () => {
    // 1. Healthy AST
    const healthyDoc = createMockDocument('class Test {\n    public execute(): void {\n        return;\n    }\n}', '/test.ts', 'typescript');
    stubDocumentSymbols([{
      name: 'execute', detail: '', kind: vscode.SymbolKind.Method, range: new vscode.Range(1, 4, 3, 5), selectionRange: new vscode.Range(1, 11, 1, 18), children: []
    }]);

    const healthyRes = await tryResolveViaLsp(healthyDoc, 'execute', 0);
    assert.equal(healthyRes.source, 'AST');
    assert.ok(healthyRes.range);
    assert.equal(healthyRes.range.start.character, 0);
    assert.equal(healthyRes.range.start.line, 1);
    assert.equal(healthyRes.range.end.line, 3);

    // 2. Unbalanced / unhealthy AST
    const brokenDoc = createMockDocument('class Test {\n    public execute(): void {\n        if (x) {\n}', '/test.ts', 'typescript');
    stubDocumentSymbols([{
      name: 'execute', detail: '', kind: vscode.SymbolKind.Method, range: new vscode.Range(1, 4, 3, 1), selectionRange: new vscode.Range(1, 11, 1, 18), children: []
    }]);

    const brokenRes = await tryResolveViaLsp(brokenDoc, 'execute', 0);
    assert.equal(brokenRes.source, 'NONE');
  });
});

describe('lspSymbolProvider - Type/Constructor Scope Mismatch', () => {
  const lines = [
    'public sealed class Options',
    '{',
    '    public string Name { get; }',
    '',
    '    private Options(string name)',
    '    {',
    '        Name = name;',
    '    }',
    '',
    '    public static Options Parse(string[] args)',
    '    {',
    '        return new Options(args[0]);',
    '    }',
    '}'
  ];
  const ctorAnchor = 'private Options(string name)';
  const classAnchor = 'public sealed class Options';
  const wholeType = lines.filter((l) => !l.includes('Parse') && !l.includes('args[0]')).join('\n');
  const ctorOnly = '    private Options(string name, int level)\n    {\n        Name = name;\n    }';

  beforeEach(() => {
    stubDocumentSymbols([{
          name: 'Options',
          detail: '',
          kind: vscode.SymbolKind.Class,
          range: new vscode.Range(0, 0, 13, 1),
          selectionRange: new vscode.Range(0, 20, 0, 27),
          children: [
            { name: 'Options', detail: '', kind: vscode.SymbolKind.Constructor, range: new vscode.Range(4, 4, 7, 5), selectionRange: new vscode.Range(4, 12, 4, 19), children: [] },
            { name: 'Parse', detail: '', kind: vscode.SymbolKind.Method, range: new vscode.Range(9, 4, 12, 5), selectionRange: new vscode.Range(9, 26, 9, 31), children: [] }
          ]
        }]);
  });

  const doc = () => createMockDocument(lines.join('\n'), '/Options.cs', 'csharp');

  it('picks the type for whole-type code anchored on the constructor and requires its members to survive', async () => {
    const res = await locateSymbolAstRange(doc(), 'Options', 0, ctorAnchor, wholeType);
    assert.equal(res.source, 'AST');
    assert.deepEqual([res.range?.start.line, res.range?.end.line], [0, 13]);
    assert.equal(res.preserveMembers, true);
  });

  const unrestrictedCases: { name: string; anchor: string | undefined; code: string; lines: [number, number] }[] = [
    { name: 'constructor-sized code anchored on the constructor applies to the constructor', anchor: ctorAnchor, code: ctorOnly, lines: [4, 7] },
    { name: 'a whole-type rewrite anchored on the type header is unrestricted', anchor: classAnchor, code: wholeType, lines: [0, 13] },
    { name: 'the size-based pick is unrestricted when there is no anchor', anchor: undefined, code: wholeType, lines: [0, 13] }
  ];

  for (const tc of unrestrictedCases) {
    it(tc.name, async () => {
      const res = await tryResolveViaLsp(doc(), 'Options', 0, tc.anchor, tc.code);
      assert.deepEqual([res.range?.start.line, res.range?.end.line], tc.lines);
      assert.equal(res.preserveMembers, undefined);
    });
  }

  // A delete carries empty code: the anchor's declaration line names the symbol
  const deleteCases: { name: string; anchor: string; lines: [number, number] }[] = [
    { name: 'a delete anchored on the type header (the whole type verbatim) takes the type, not its constructor', anchor: lines.join('\n'), lines: [0, 13] },
    { name: 'a delete anchored on the constructor takes the constructor', anchor: ctorAnchor, lines: [4, 7] }
  ];

  for (const tc of deleteCases) {
    it(tc.name, async () => {
      const res = await tryResolveViaLsp(doc(), 'Options', 0, tc.anchor, '');
      assert.deepEqual([res.range?.start.line, res.range?.end.line], tc.lines);
    });
  }
});

describe('signatureDisambiguator - Declaration Line & Overload Resolution', () => {
  it('disambiguates overloads by anchor proximity and duplicate names by parent qualifier', () => {
    // 1. Overload disambiguation
    const docOverloads = createMockDocument([
      'public class Calculator {',
      '    public int Add(int a, int b) {',
      '        return a + b;',
      '    }',
      '',
      '    public double Add(double a, double b) {',
      '        return a + b;',
      '    }',
      '}'
    ].join('\n'), '/Calculator.cs', 'csharp');

    const overloadMatch = resolveDeclarationLine(snapshotOf(docOverloads), 'Add', 'double a, double b');
    assert.ok(overloadMatch);
    assert.equal(overloadMatch.candidateCount, 2);
    assert.equal(overloadMatch.line, 5);

    // 2. Parent qualifier disambiguation
    const docParents = createMockDocument([
      'public class UserService {',
      '    public void Save() {',
      '        Db.SaveUser();',
      '    }',
      '}',
      '',
      'public class OrderService {',
      '    public void Save() {',
      '        Db.SaveOrder();',
      '    }',
      '}'
    ].join('\n'), '/Services.cs', 'csharp');

    const parentMatch = resolveDeclarationLine(snapshotOf(docParents), 'OrderService.Save');
    assert.ok(parentMatch);
    assert.equal(parentMatch.candidateCount, 2);
    assert.equal(parentMatch.line, 7);
  });
});

describe('symbolLocator - Fallback Strategies and Preserved Anchor Span', () => {
  it('selects the balanced brace block when the language server has no symbols', async () => {
    const fileContent = 'public class Service {\n    public void ExecuteJob() {\n        DoWork();\n    }\n}';
    const doc = createMockDocument(fileContent, '/Service.cs', 'csharp');
    stubCommands(() => []);

    const result = await locateSymbolAstRange(doc, 'ExecuteJob', 0);

    assert.equal(result.source, 'BRACE_HEURISTIC');
    assert.equal(result.isDegradedSignatureOnly, false);
    assert.equal(result.boundsGuessed, undefined);
    assert.deepEqual([result.range?.start.line, result.range?.end.line], [1, 3]);
  });

  it('marks the end as guessed when the closing brace is missing', async () => {
    const fileContent = 'public class Service {\n    public void ExecuteJob() {\n        DoWork();\n\n    public void Other() {\n    }\n}';
    const doc = createMockDocument(fileContent, '/Service.cs', 'csharp');
    stubCommands(() => []);

    const result = await locateSymbolAstRange(doc, 'ExecuteJob', 0);

    assert.equal(result.source, 'BRACE_HEURISTIC');
    assert.equal(result.boundsGuessed, true);
    assert.deepEqual([result.range?.start.line, result.range?.end.line], [1, 2]);
  });

  it('preserves multi-line anchor span fallback when symbol candidates count is 0', async () => {
    const fileContent = [
      'using System;',
      'using System.Collections;',
      'using System.IO;',
      '',
      'public class Worker {}'
    ].join('\n');

    const doc = createMockDocument(fileContent, '/Worker.cs', 'csharp');
    const anchor = 'using System;\nusing System.Collections;\nusing System.IO;';

    // Verify resolveDeclarationLine direct fallback
    const declResult = resolveDeclarationLine(snapshotOf(doc), 'NonExistentSymbol', anchor);
    assert.ok(declResult);
    assert.equal(declResult.disambiguatedBy, 'anchor-direct-fallback');
    assert.equal(declResult.matchedSpan?.startPos.line, 0);
    assert.equal(declResult.matchedSpan?.endPos.line, 2);

    // Verify locateSymbolAstRange span preservation. Scenario: the C# language server has answered before in this
    // session but returns nothing now, so the locator waits (shortened here), refuses the AST, and falls back to the
    // signature path, which must keep the whole multi-line anchor span.
    stubCommands(() => []);
    recordSymbolsReturned('/Other.cs', 3);
    stub(languageServerWait, 'delaysMs', [1]);
    const result = await locateSymbolAstRange(doc, 'NonExistentSymbol', 0, anchor);
    assert.equal(result.source, 'SIGNATURE_ONLY');
    assert.equal(result.isDegradedSignatureOnly, false);
    assert.ok(result.range);
    assert.equal(result.range.start.line, 0);
    assert.equal(result.range.end.line, 2);
  });
});
