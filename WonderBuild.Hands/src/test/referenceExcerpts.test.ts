import './setup';
import { afterEach, beforeEach, describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import { declarationSettling, handleFindReferenceExcerpts, mergeWindows, staleIndex } from '../commands/referenceExcerpts';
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

  describe('a stale index (files moved since the language server loaded them)', () => {
    const oldPath = '/ws/src/Contracts/Ipc/IpcModels.cs';
    const newPath = '/ws/src/Core/Ipc/IpcModels.cs';
    const missing = new Set([oldPath]);
    const declarationAt = (path: string) => [{ name: 'GetExcerpts', containerName: 'Bridge', kind: vscode.SymbolKind.Method,
      location: { uri: vscode.Uri.file(path), range: new vscode.Range(3, 0, 6, 1) } }];
    const bridgeSymbols = [symbol('Bridge', vscode.SymbolKind.Class, 0, 39, [symbol('GetExcerpts()', vscode.SymbolKind.Method, 3, 6, [], 3)])];
    const saved = { ...staleIndex };

    beforeEach(() => {
      Object.assign(staleIndex, { maxWaitMs: 30, firstPauseMs: 1, maxPauseMs: 2 });
      stub(vscode.workspace.fs, 'stat', async (uri: vscode.Uri) => {
        if (missing.has(uri.fsPath)) throw new Error(`Unable to resolve nonexistent file '${uri.fsPath}'`);
        return { type: 1 };
      });
      stub(vscode.workspace, 'openTextDocument', async (uri: vscode.Uri) => {
        assert.ok(!missing.has(uri.fsPath), `a missing file is never opened: ${uri.fsPath}`);
        return createMockDocument(callerSource.join('\n'), uri.fsPath, 'csharp');
      });
    });
    afterEach(() => Object.assign(staleIndex, saved));

    it('asks again while the declaration is in a missing file, and uses the answer once the index caught up', async () => {
      let symbolQueries = 0;
      stubCommands((command: string) => {
        if (command === 'vscode.executeWorkspaceSymbolProvider') return declarationAt(++symbolQueries < 3 ? oldPath : newPath);
        if (command === 'vscode.executeDocumentSymbolProvider') return bridgeSymbols;
        if (command === 'vscode.executeReferenceProvider') return [{ uri: vscode.Uri.file(callerPath), range: new vscode.Range(11, 0, 11, 3) }];
        return [];
      });
      stub(vscode.workspace, 'findFiles', async () => assert.fail('nothing is looked up by name once the index caught up'));

      const result = await handleFindReferenceExcerpts({ symbols: ['Bridge.GetExcerpts'], contextLines: 0, maxPerSymbol: 5 });

      assert.equal(symbolQueries, 3);
      assert.deepEqual(result.unresolvedSymbols, []);
      assert.deepEqual(result.excerpts.map((e) => [e.filePath, e.startLine]), [[callerPath, 12]]);
    });

    it('finds a declaration the index still names at its old path in the one file of that name', async () => {
      let referencesAt: vscode.Location | undefined;
      stubCommands((command: string, ...args: any[]) => {
        if (command === 'vscode.executeWorkspaceSymbolProvider') return declarationAt(oldPath);
        if (command === 'vscode.executeDocumentSymbolProvider') return bridgeSymbols;
        if (command === 'vscode.executeReferenceProvider') {
          referencesAt = { uri: args[0], range: new vscode.Range(args[1], args[1]) } as vscode.Location;
          return [{ uri: vscode.Uri.file(callerPath), range: new vscode.Range(13, 0, 13, 3) }];
        }
        return [];
      });
      stub(vscode.workspace, 'findFiles', async (pattern: string) => {
        assert.equal(pattern, '**/IpcModels.cs');
        return [vscode.Uri.file(newPath)];
      });

      const result = await handleFindReferenceExcerpts({ symbols: ['Bridge.GetExcerpts'], contextLines: 0, maxPerSymbol: 5 });

      assert.deepEqual(result.unresolvedSymbols, []);
      assert.equal(referencesAt?.uri.fsPath, newPath, 'references are asked at the relocated declaration');
      assert.deepEqual(result.excerpts.map((e) => [e.filePath, e.startLine]), [[callerPath, 14]]);
    });

    it('spends one stale-index budget per request, not one per declaration', async () => {
      // Three declarations whose references stay stale: waited per declaration, this took three budgets.
      Object.assign(staleIndex, { maxWaitMs: 150, firstPauseMs: 10, maxPauseMs: 20 });
      stubCommands((command: string) => {
        if (command === 'vscode.executeWorkspaceSymbolProvider') {
          return ['A', 'B', 'C'].map((container) => ({ name: 'GetExcerpts', containerName: container, kind: vscode.SymbolKind.Method,
            location: { uri: vscode.Uri.file(`/ws/src/${container}.cs`), range: new vscode.Range(3, 0, 6, 1) } }));
        }
        if (command === 'vscode.executeDocumentSymbolProvider') return bridgeSymbols;
        if (command === 'vscode.executeReferenceProvider') return [{ uri: vscode.Uri.file(oldPath), range: new vscode.Range(2, 0, 2, 3) }];
        return [];
      });
      stub(vscode.workspace, 'findFiles', async () => []);

      const startedAt = Date.now();
      const result = await handleFindReferenceExcerpts({ symbols: ['GetExcerpts'], contextLines: 0, maxPerSymbol: 5 });
      const elapsed = Date.now() - startedAt;

      assert.ok(elapsed < 2 * 150, `the three lookups shared one 150 ms budget (took ${elapsed} ms)`);
      assert.deepEqual(result.skippedFiles, [oldPath]);
    });

    it('finds a moved file whose name holds glob characters by its exact name', async () => {
      const oldPage = '/ws/old/[id].tsx';
      const newPage = '/ws/app/[id].tsx';
      missing.add(oldPage);
      try {
        stubCommands((command: string) => {
          if (command === 'vscode.executeWorkspaceSymbolProvider') return declarationAt(formatterPath);
          if (command === 'vscode.executeDocumentSymbolProvider') return bridgeSymbols;
          if (command === 'vscode.executeReferenceProvider') return [{ uri: vscode.Uri.file(oldPage), range: new vscode.Range(2, 0, 2, 3) }];
          return [];
        });
        let pattern = '';
        stub(vscode.workspace, 'findFiles', async (glob: string) => {
          pattern = glob;
          return [vscode.Uri.file(newPage), vscode.Uri.file('/ws/app/xidy.tsx')]; // the wildcard also matches a look-alike
        });
        const opened: string[] = [];
        stub(vscode.workspace, 'openTextDocument', async (uri: vscode.Uri) => {
          opened.push(uri.fsPath);
          return createMockDocument(['export default function Page() {', '  return bridge.GetExcerpts();', '}'].join('\n'), uri.fsPath, 'typescript');
        });

        const result = await handleFindReferenceExcerpts({ symbols: ['Bridge.GetExcerpts'], contextLines: 0, maxPerSymbol: 5 });

        assert.equal(pattern, '**/?id?.tsx');
        assert.ok(!opened.includes('/ws/app/xidy.tsx'), 'a file whose name only looks alike is not read');
        assert.deepEqual(result.excerpts.map((e) => [e.filePath, e.startLine]), [[newPage, 2]]);
        assert.deepEqual(result.skippedFiles, []);
      } finally {
        missing.delete(oldPage);
      }
    });

    it('reads references in a file the index names at its old path by the identifier, keeping the others', async () => {
      let referenceQueries = 0;
      stubCommands((command: string) => {
        if (command === 'vscode.executeWorkspaceSymbolProvider') return declarationAt(formatterPath);
        if (command === 'vscode.executeDocumentSymbolProvider') return bridgeSymbols;
        if (command === 'vscode.executeReferenceProvider') {
          referenceQueries++;
          return [
            { uri: vscode.Uri.file(callerPath), range: new vscode.Range(30, 0, 30, 3) },
            { uri: vscode.Uri.file(oldPath), range: new vscode.Range(2, 0, 2, 3) }
          ];
        }
        return [];
      });
      stub(vscode.workspace, 'findFiles', async () => [vscode.Uri.file(newPath)]);
      const relocatedSource = ['class Uses', '{', '    void A() => bridge.GetExcerpts();', '    void B() { }', '    void C() => GetExcerptsCount();', '}'];
      stub(vscode.workspace, 'openTextDocument', async (uri: vscode.Uri) =>
        createMockDocument((uri.fsPath === newPath ? relocatedSource : callerSource).join('\n'), uri.fsPath, 'csharp'));

      const result = await handleFindReferenceExcerpts({ symbols: ['Bridge.GetExcerpts'], contextLines: 0, maxPerSymbol: 5 });

      assert.ok(referenceQueries > 1, 'the reference provider is asked again before falling back to text');
      assert.deepEqual(result.excerpts.map((e) => [e.filePath, e.startLine]), [[callerPath, 31], [newPath, 3]],
        'the whole-word match finds GetExcerpts, not GetExcerptsCount');
    });

    it('reads every file of the stale name when several exist, so no caller is missed', async () => {
      const first = '/ws/a/IpcModels.cs';
      const second = '/ws/b/IpcModels.cs';
      stubCommands((command: string) => {
        if (command === 'vscode.executeWorkspaceSymbolProvider') return declarationAt(formatterPath);
        if (command === 'vscode.executeDocumentSymbolProvider') return bridgeSymbols;
        if (command === 'vscode.executeReferenceProvider') return [{ uri: vscode.Uri.file(oldPath), range: new vscode.Range(2, 0, 2, 3) }];
        return [];
      });
      stub(vscode.workspace, 'findFiles', async () => [vscode.Uri.file(first), vscode.Uri.file(second)]);
      const sources: Record<string, string[]> = {
        [first]: ['class A', '{', '    void Unrelated() { }', '}'],
        [second]: ['class B', '{', '    void Call() => bridge.GetExcerpts();', '}']
      };
      stub(vscode.workspace, 'openTextDocument', async (uri: vscode.Uri) =>
        createMockDocument((sources[uri.fsPath] ?? callerSource).join('\n'), uri.fsPath, 'csharp'));

      const result = await handleFindReferenceExcerpts({ symbols: ['Bridge.GetExcerpts'], contextLines: 0, maxPerSymbol: 5 });

      assert.deepEqual(result.excerpts.map((e) => [e.filePath, e.startLine]), [[second, 3]]);
      assert.deepEqual(result.skippedFiles, []);
    });

    it('reports a file deleted since the index loaded it in skippedFiles, without failing the lookup', async () => {
      stubCommands((command: string) => {
        if (command === 'vscode.executeWorkspaceSymbolProvider') return declarationAt(formatterPath);
        if (command === 'vscode.executeDocumentSymbolProvider') return bridgeSymbols;
        if (command === 'vscode.executeReferenceProvider') {
          return [
            { uri: vscode.Uri.file(callerPath), range: new vscode.Range(11, 0, 11, 3) },
            { uri: vscode.Uri.file(oldPath), range: new vscode.Range(2, 0, 2, 3) }
          ];
        }
        return [];
      });
      stub(vscode.workspace, 'findFiles', async () => []);

      const result = await handleFindReferenceExcerpts({ symbols: ['Bridge.GetExcerpts'], contextLines: 0, maxPerSymbol: 5 });

      assert.deepEqual(result.excerpts.map((e) => [e.filePath, e.startLine]), [[callerPath, 12]]);
      assert.deepEqual(result.unresolvedSymbols, []);
      assert.deepEqual(result.skippedFiles, [oldPath]);
    });
  });
});
