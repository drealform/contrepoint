import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import { declarationSettling, handleFindReferenceExcerpts, mergeWindows } from '../commands/referenceExcerpts';
import { createMockDocument } from './mockDocument';
import { stub, stubCommands } from './stubs';

const formatterPath = '/ws/src/Core/SourceCodeFormatter.cs';
const callerPath = '/ws/src/Staging/Coordinator.cs';

const callerSource = Array.from({ length: 40 }, (_, i) => `        // line ${i + 1}`);
callerSource[0] = 'public sealed class Coordinator';
callerSource[1] = '{';
callerSource[9] = '    private void Stage()';
callerSource[10] = '    {';
callerSource[11] = '        var code = SourceCodeFormatter.NormalizeMethodHeaderIndentation(raw);';
callerSource[13] = '        var again = SourceCodeFormatter.NormalizeMethodHeaderIndentation(other);';
callerSource[14] = '    }';
callerSource[30] = '        Log(SourceCodeFormatter.NormalizeMethodHeaderIndentation(x));';
callerSource[39] = '}';

function symbol(name: string, kind: vscode.SymbolKind, startLine: number, endLine: number, children: vscode.DocumentSymbol[] = [], nameLine = startLine) {
  return { name, detail: '', kind, range: new vscode.Range(startLine, 0, endLine, 1), selectionRange: new vscode.Range(nameLine, 4, nameLine, 10), children } as vscode.DocumentSymbol;
}

describe('reference excerpts', () => {
  // These tests run long after "activation": an unknown symbol is reported at once unless a test opens the window.
  declarationSettling.windowMs = 0;

  it('merges overlapping or touching context windows and clamps them to the file', () => {
    assert.deepEqual(mergeWindows([13, 11, 30], 2, 39), [
      { start: 9, end: 15, firstReference: 11 },
      { start: 28, end: 32, firstReference: 30 }
    ]);
    assert.deepEqual(mergeWindows([1], 3, 2), [{ start: 0, end: 2, firstReference: 1 }]);
  });

  it('resolves Type.Member through the language server and returns merged excerpts with the enclosing member', async () => {
    const queries: string[] = [];
    stubCommands((command: string, ...args: any[]) => {
      if (command === 'vscode.executeWorkspaceSymbolProvider') {
        queries.push(args[0]);
        return [
          { name: 'NormalizeMethodHeaderIndentation(string?)', containerName: 'WonderBuild.Core.Context.SourceCodeFormatter', kind: vscode.SymbolKind.Method,
            location: { uri: vscode.Uri.file(formatterPath), range: new vscode.Range(30, 0, 50, 5) } },
          { name: 'NormalizeMethodHeaderIndentation', containerName: 'OtherType', kind: vscode.SymbolKind.Method,
            location: { uri: vscode.Uri.file('/ws/Other.cs'), range: new vscode.Range(1, 0, 2, 0) } }
        ];
      }
      if (command === 'vscode.executeDocumentSymbolProvider') {
        return args[0].fsPath === formatterPath
          ? [symbol('SourceCodeFormatter', vscode.SymbolKind.Class, 5, 60, [symbol('NormalizeMethodHeaderIndentation(string?)', vscode.SymbolKind.Method, 30, 50, [], 33)])]
          : [symbol('Coordinator', vscode.SymbolKind.Class, 0, 39, [symbol('Stage()', vscode.SymbolKind.Method, 9, 14)])];
      }
      if (command === 'vscode.executeReferenceProvider') {
        assert.equal(args[1].line, 33, 'references are requested at the identifier, not the declaration start');
        return [
          { uri: vscode.Uri.file(formatterPath), range: new vscode.Range(33, 25, 33, 57) },
          { uri: vscode.Uri.file(callerPath), range: new vscode.Range(11, 40, 11, 72) },
          { uri: vscode.Uri.file(callerPath), range: new vscode.Range(13, 40, 13, 72) },
          { uri: vscode.Uri.file(callerPath), range: new vscode.Range(30, 30, 30, 62) }
        ];
      }
      return undefined;
    });
    stub(vscode.workspace, 'openTextDocument', async (uri: vscode.Uri) => createMockDocument(callerSource.join('\n'), uri.fsPath, 'csharp'));

    const result = await handleFindReferenceExcerpts({
      symbols: ['SourceCodeFormatter.NormalizeMethodHeaderIndentation', 'Missing.Member'], contextLines: 2, maxPerSymbol: 8
    });

    assert.deepEqual(queries, ['NormalizeMethodHeaderIndentation', 'Member']);
    assert.deepEqual(result.unresolvedSymbols, ['Missing.Member']);
    assert.equal(result.excerpts.length, 2);
    assert.deepEqual(
      result.excerpts.map((e) => [e.startLine, e.endLine, e.enclosingSymbol]),
      [[10, 16, 'Coordinator.Stage'], [29, 33, 'Coordinator']]
    );
    assert.match(result.excerpts[0].text, /NormalizeMethodHeaderIndentation\(raw\)[\s\S]*NormalizeMethodHeaderIndentation\(other\)/);
  });

  it('stops collecting references at maxPerSymbol', async () => {
    stubCommands((command: string) => {
      if (command === 'vscode.executeWorkspaceSymbolProvider') {
        return [{ name: 'Run', containerName: 'Job', kind: vscode.SymbolKind.Method, location: { uri: vscode.Uri.file(formatterPath), range: new vscode.Range(0, 0, 0, 3) } }];
      }
      if (command === 'vscode.executeReferenceProvider') {
        return [11, 13, 30].map((line) => ({ uri: vscode.Uri.file(callerPath), range: new vscode.Range(line, 0, line, 3) }));
      }
      return [];
    });
    stub(vscode.workspace, 'openTextDocument', async (uri: vscode.Uri) => createMockDocument(callerSource.join('\n'), uri.fsPath, 'csharp'));

    const result = await handleFindReferenceExcerpts({ symbols: ['Job.Run'], contextLines: 0, maxPerSymbol: 2 });

    assert.deepEqual(result.excerpts.map((e) => e.startLine), [12, 14]);
  });

  it('looks a symbol up again while the language server is still settling, and resolves it once the server knows it', async () => {
    let workspaceQueries = 0;
    stubCommands((command: string) => {
      if (command === 'vscode.executeWorkspaceSymbolProvider') {
        workspaceQueries++;
        return workspaceQueries < 3
          ? []
          : [{ name: 'Run', containerName: 'Job', kind: vscode.SymbolKind.Method, location: { uri: vscode.Uri.file(formatterPath), range: new vscode.Range(0, 0, 0, 3) } }];
      }
      if (command === 'vscode.executeReferenceProvider') {
        return [{ uri: vscode.Uri.file(callerPath), range: new vscode.Range(11, 0, 11, 3) }];
      }
      return [];
    });
    stub(vscode.workspace, 'openTextDocument', async (uri: vscode.Uri) => createMockDocument(callerSource.join('\n'), uri.fsPath, 'csharp'));
    const saved = { ...declarationSettling };
    Object.assign(declarationSettling, { windowMs: 60_000, pollMs: 1 });
    try {
      const result = await handleFindReferenceExcerpts({ symbols: ['Job.Run'], contextLines: 0, maxPerSymbol: 5 });

      assert.equal(workspaceQueries, 3);
      assert.deepEqual(result.unresolvedSymbols, []);
      assert.deepEqual(result.excerpts.map((e) => e.startLine), [12]);
    } finally {
      Object.assign(declarationSettling, saved);
    }
  });
});
