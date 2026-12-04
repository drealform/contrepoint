import './setup';
import { mockVscode } from './setup';
import { describe, it, before, after, beforeEach } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import * as vscode from 'vscode';
import {
  handleGetWorkspaceSymbolMap,
  languageServerReadiness,
  rememberScopePatterns,
  resetLanguageServerReadiness,
  setScopeMemory,
  warmWorkspaceSymbolCache,
  warmupLimits
} from '../commands/workspaceCommands';
import { stub, stubCommands } from './stubs';

function classSymbol(name: string): any {
  return {
    name,
    kind: (mockVscode.SymbolKind as any).Class,
    range: new mockVscode.Range(0, 0, 2, 1),
    selectionRange: new mockVscode.Range(0, 13, 0, 13 + name.length),
    children: []
  };
}

describe('workspace symbol map: warm-up reuse and language-server readiness', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-symbolmap-'));
  let fileIndex = 0;

  before(() => {
    fs.mkdirSync(path.join(root, '.contrepoint'));
    fs.writeFileSync(path.join(root, '.contrepoint', 'references.json'), JSON.stringify({
      rules: [
        { id: 'xaml-bindings', glob: '**/*.xaml', kind: 'member', pattern: '\{Binding\s+([\w.]+)', label: 'vm' },
        { id: 'xaml-types', glob: '**/*.xaml', kind: 'type', pattern: '<\w+:(\w+)[\s/>]', label: 'views' }
      ]
    }));
  });
  after(() => fs.rmSync(root, { recursive: true, force: true }));

  /** A fresh C# file per test (the outline cache lives for the whole session) served by findFiles. */
  function workspaceWithOneCsFile(): string {
    const file = path.join(root, `Service${++fileIndex}.cs`);
    fs.writeFileSync(file, `public class Service${fileIndex}\n{\n}\n`);
    stub(vscode.workspace, 'workspaceFolders', [{ uri: vscode.Uri.file(root), name: 'ws', index: 0 }]);
    stub(vscode.workspace, 'findFiles', async (pattern: string) => (pattern.includes('.ts') && !pattern.includes('{') ? [] : [vscode.Uri.file(file)]));
    stub(mockVscode.workspace.fs as any, 'stat', async (uri: vscode.Uri) => {
      const s = fs.statSync(uri.fsPath);
      return { mtime: s.mtimeMs, size: s.size };
    });
    stub(mockVscode.workspace.fs, 'readFile', async (uri: vscode.Uri) => fs.readFileSync(uri.fsPath));
    return file;
  }

  beforeEach(() => {
    resetLanguageServerReadiness();
    stub(languageServerReadiness, 'capMs', 2_000);
    stub(languageServerReadiness, 'pollMs', 5);
  });

  it('reuses a C# outline built under one reference-rule set for a request with another', async () => {
    const file = workspaceWithOneCsFile();
    let symbolQueries = 0;
    stubCommands((command) => {
      if (command !== 'vscode.executeDocumentSymbolProvider') return undefined;
      symbolQueries++;
      return [classSymbol(`Service${fileIndex}`)];
    });

    const warm = await handleGetWorkspaceSymbolMap();                                  // the warm-up: every rule
    const brain = await handleGetWorkspaceSymbolMap(1000, [], ['xaml-bindings']);       // the Brain: a subset

    assert.equal(warm.outlines.length, 1);
    assert.deepEqual(brain.outlines.map((o: any) => o.filePath), [file]);
    assert.equal(symbolQueries, 2, 'one readiness probe plus one outline build; the second request rebuilt nothing');
  });

  it('waits for a cold language server instead of outlining the workspace as empty', async () => {
    workspaceWithOneCsFile();
    let symbolQueries = 0;
    stubCommands((command) => {
      if (command !== 'vscode.executeDocumentSymbolProvider') return undefined;
      return ++symbolQueries <= 3 ? [] : [classSymbol(`Service${fileIndex}`)];
    });

    const map = await handleGetWorkspaceSymbolMap();

    assert.equal(map.outlines.length, 1, 'the outline is built once the server answers');
    assert.equal(map.matchedFileCount, 1);
    assert.equal(symbolQueries, 5, 'three empty probes, the ready probe, then the build');
  });

  it('outlines anyway once the readiness cap passes', async () => {
    workspaceWithOneCsFile();
    stub(languageServerReadiness, 'capMs', 50);
    stubCommands((command) => (command === 'vscode.executeDocumentSymbolProvider' ? [] : undefined));

    const startedAt = Date.now();
    const map = await handleGetWorkspaceSymbolMap();

    assert.equal(map.outlines.length, 1, 'a file without symbols is still listed');
    assert.deepEqual(map.outlines[0].symbols, []);
    assert.equal(map.matchedFileCount, 1);
    assert.ok(Date.now() - startedAt < 1_000, 'gave up at the cap');
  });

  it('reports no matched files for a workspace with no source files', async () => {
    workspaceWithOneCsFile();
    stub(vscode.workspace, 'findFiles', async () => []);
    stubCommands(() => undefined);

    const map = await handleGetWorkspaceSymbolMap();

    assert.equal(map.outlines.length, 0);
    assert.equal(map.matchedFileCount, 0);
  });

  it('still serves the map when the readiness probe itself fails', async () => {
    const file = workspaceWithOneCsFile();
    let first = true;
    stub(vscode.workspace, 'findFiles', async () => {
      if (first) { first = false; throw new Error('search unavailable'); }
      return [vscode.Uri.file(file)];
    });
    stubCommands((command) => (command === 'vscode.executeDocumentSymbolProvider' ? [classSymbol(`Service${fileIndex}`)] : undefined));

    const map = await handleGetWorkspaceSymbolMap();

    assert.deepEqual(map.outlines.map((o: any) => o.filePath), [file]);
  });

  it('keeps the selected scopes\' files when the outline is cut, and reports every file found', async () => {
    const early = path.join(root, 'aaa', `Early${++fileIndex}.cs`);
    const scoped = path.join(root, 'zzz', `Scoped${fileIndex}.cs`);
    for (const file of [early, scoped]) {
      fs.mkdirSync(path.dirname(file), { recursive: true });
      fs.writeFileSync(file, `public class ${path.basename(file, '.cs')}\n{\n}\n`);
    }
    workspaceWithOneCsFile();
    stub(vscode.workspace, 'findFiles', async (pattern: string) => (pattern.includes('.ts') && !pattern.includes('{') ? [] : [vscode.Uri.file(scoped), vscode.Uri.file(early)]));
    stubCommands((command, uri: any) => (command === 'vscode.executeDocumentSymbolProvider' ? [classSymbol(path.basename(uri?.fsPath ?? 'Probe.cs', '.cs'))] : undefined));

    const plain = await handleGetWorkspaceSymbolMap(1, [], undefined);
    const scopedFirst = await handleGetWorkspaceSymbolMap(1, [], undefined, ['zzz/**']);

    assert.deepEqual(plain.outlines.map((o: any) => o.filePath), [early], 'path order without scopes');
    assert.deepEqual(scopedFirst.outlines.map((o: any) => o.filePath), [scoped], 'the scoped file survives the cut');
    assert.equal(scopedFirst.matchedFileCount, 2, 'the count of files found tells the Brain the outline was cut');
  });

  it('warms the Brain\'s last scopes first when the warm-up cannot take every file', async () => {
    const early = path.join(root, 'aab', `Early${++fileIndex}.cs`);
    const scoped = path.join(root, 'zzy', `Scoped${fileIndex}.cs`);
    for (const file of [early, scoped]) {
      fs.mkdirSync(path.dirname(file), { recursive: true });
      fs.writeFileSync(file, `public class ${path.basename(file, '.cs')}\n{\n}\n`);
    }
    workspaceWithOneCsFile();
    // Only the outline search finds files; the readiness probes find none and do not outline anything.
    stub(vscode.workspace, 'findFiles', async (pattern: string) => (pattern.includes('{') ? [vscode.Uri.file(early), vscode.Uri.file(scoped)] : []));
    const outlined: string[] = [];
    stubCommands((command, uri: any) => {
      if (command !== 'vscode.executeDocumentSymbolProvider') return undefined;
      outlined.push(uri.fsPath);
      return [classSymbol(path.basename(uri.fsPath, '.cs'))];
    });
    stub(warmupLimits, 'maxFiles', 1);
    const stored: string[][] = [];
    setScopeMemory({ get: () => stored[stored.length - 1], update: (patterns) => { stored.push([...patterns]); } });

    try {
      rememberScopePatterns(['zzy/**']);   // what the Brain's last request selected
      await warmWorkspaceSymbolCache();

      assert.deepEqual(outlined, [scoped], 'the remembered scope took the warm-up\'s only slot');
      assert.deepEqual(stored, [['zzy/**']], 'kept for the next VS Code start');
    } finally {
      setScopeMemory(undefined);
    }
  });

  it('checks readiness once per session, not on every request', async () => {
    workspaceWithOneCsFile();
    let symbolQueries = 0;
    stubCommands((command) => {
      if (command !== 'vscode.executeDocumentSymbolProvider') return undefined;
      symbolQueries++;
      return [classSymbol(`Service${fileIndex}`)];
    });

    await handleGetWorkspaceSymbolMap();
    await handleGetWorkspaceSymbolMap();

    assert.equal(symbolQueries, 2, 'one probe and one build across both requests');
  });
});
