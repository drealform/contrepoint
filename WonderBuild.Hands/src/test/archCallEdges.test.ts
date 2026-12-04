import './setup';
import { describe, it, afterEach, mock } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import * as vscode from 'vscode';
import { DEFAULT_CALL_EDGES_BUDGET_MS, handleGetSymbolCallEdges } from '../commands/archCallEdges';
import { stub, stubCommands } from './stubs';

function sym(
  name: string,
  kind: vscode.SymbolKind,
  startLine: number,
  endLine: number,
  children: vscode.DocumentSymbol[] = [],
  nameLine = startLine
): vscode.DocumentSymbol {
  return {
    name,
    detail: '',
    kind,
    range: new vscode.Range(startLine, 0, endLine, 1),
    selectionRange: new vscode.Range(nameLine, 4, nameLine, 16),
    children
  } as vscode.DocumentSymbol;
}

describe('arch call edges (L1-Exact)', () => {
  it('detects intra-class MethodA -> MethodB and cross-file call edges while caching document symbols', async () => {
    const orderFile = '/workspace/src/Core/OrderService.cs';
    const cacheFile = '/workspace/src/Core/LocalCache.cs';
    let docSymbolCalls = 0;

    stubCommands((command: string, ...args: any[]) => {
      if (command === 'vscode.executeDocumentSymbolProvider') {
        docSymbolCalls++;
        const fsPath: string = args[0].fsPath.replace(/\\/g, '/');
        if (fsPath.endsWith('src/Core/OrderService.cs')) {
          return [
            sym('OrderService', vscode.SymbolKind.Class, 0, 50, [
              sym('ValidateAsync(string token)', vscode.SymbolKind.Method, 5, 22, [], 6),
              sym('ApplyDiscount(int amount)', vscode.SymbolKind.Method, 25, 45, [], 26)
            ])
          ];
        }
        if (fsPath.endsWith('src/Core/LocalCache.cs')) {
          return [
            sym('LocalCache', vscode.SymbolKind.Class, 0, 20, [
              sym('Clear()', vscode.SymbolKind.Method, 4, 15, [], 5)
            ])
          ];
        }
        return [];
      }

      if (command === 'vscode.executeReferenceProvider') {
        const uri: vscode.Uri = args[0];
        const pos: vscode.Position = args[1];
        const fsPath = uri.fsPath.replace(/\\/g, '/');

        // Intra-class call: ValidateAsync (line 14) calls ApplyDiscount (declared at line 26)
        if (fsPath.endsWith('src/Core/OrderService.cs') && pos.line === 26) {
          return [
            { uri: vscode.Uri.file(orderFile), range: new vscode.Range(26, 16, 26, 29) }, // declaration (skipped)
            { uri: vscode.Uri.file(orderFile), range: new vscode.Range(14, 8, 14, 21) },  // inside ValidateAsync
            { uri: vscode.Uri.file(orderFile), range: new vscode.Range(30, 8, 30, 21) }   // self-recursion (skipped)
          ];
        }

        // Cross-file call: ValidateAsync (line 18) calls LocalCache.Clear (declared at line 5)
        if (fsPath.endsWith('src/Core/LocalCache.cs') && pos.line === 5) {
          return [
            { uri: vscode.Uri.file(cacheFile), range: new vscode.Range(5, 16, 5, 21) },
            { uri: vscode.Uri.file(orderFile), range: new vscode.Range(18, 12, 18, 28) }
          ];
        }

        return [];
      }

      return undefined;
    });

    const result = await handleGetSymbolCallEdges({
      targets: [
        { filePath: 'src/Core/OrderService.cs', symbolPath: 'OrderService.ApplyDiscount' },
        { filePath: 'src/Core/LocalCache.cs', symbolPath: 'LocalCache.Clear' },
        { filePath: 'src/Core/LocalCache.cs', symbolPath: 'LocalCache.NonExistent' }
      ],
      maxReferencesPerTarget: 25
    });

    assert.deepEqual(result.unresolvedTargets, ['src/Core/LocalCache.cs:LocalCache.NonExistent']);
    assert.equal(result.edges.length, 2);

    // Intra-class edge
    assert.deepEqual(result.edges[0], {
      callerFile: 'src/Core/OrderService.cs',
      callerSymbol: 'OrderService.ValidateAsync',
      targetFile: 'src/Core/OrderService.cs',
      targetSymbol: 'OrderService.ApplyDiscount',
      line: 15
    });

    // Cross-file edge
    assert.deepEqual(result.edges[1], {
      callerFile: 'src/Core/OrderService.cs',
      callerSymbol: 'OrderService.ValidateAsync',
      targetFile: 'src/Core/LocalCache.cs',
      targetSymbol: 'LocalCache.Clear',
      line: 19
    });

    // Each unique file's DocumentSymbols were fetched only once across the batch
    assert.equal(docSymbolCalls, 2);
  });

  it('caps collected references at maxReferencesPerTarget', async () => {
    const targetFile = '/workspace/src/Svc.cs';
    stubCommands((command: string) => {
      if (command === 'vscode.executeDocumentSymbolProvider') {
        return [
          sym('Svc', vscode.SymbolKind.Class, 0, 40, [
            sym('CallerA()', vscode.SymbolKind.Method, 2, 10, [], 2),
            sym('CallerB()', vscode.SymbolKind.Method, 12, 20, [], 12),
            sym('CallerC()', vscode.SymbolKind.Method, 22, 30, [], 22),
            sym('Target()', vscode.SymbolKind.Method, 32, 38, [], 32)
          ])
        ];
      }
      if (command === 'vscode.executeReferenceProvider') {
        return [
          { uri: vscode.Uri.file(targetFile), range: new vscode.Range(5, 4, 5, 10) },
          { uri: vscode.Uri.file(targetFile), range: new vscode.Range(15, 4, 15, 10) },
          { uri: vscode.Uri.file(targetFile), range: new vscode.Range(25, 4, 25, 10) }
        ];
      }
      return undefined;
    });

    const result = await handleGetSymbolCallEdges({
      targets: [{ filePath: 'src/Svc.cs', symbolPath: 'Svc.Target' }],
      maxReferencesPerTarget: 2
    });

    assert.equal(result.edges.length, 2);
    assert.deepEqual(result.edges.map((e) => e.callerSymbol), ['Svc.CallerA', 'Svc.CallerB']);
  });

  it('resolves a member of a generic type and reports both ends without type parameters', async () => {
    stubCommands((command: string, ...args: any[]) => {
      if (command === 'vscode.executeDocumentSymbolProvider') {
        return [
          sym('Repository<T>', vscode.SymbolKind.Class, 0, 20, [
            sym('Find(System.String id)', vscode.SymbolKind.Method, 2, 4, [], 2),
            sym('Load()', vscode.SymbolKind.Method, 6, 10, [], 6)
          ])
        ];
      }
      if (command === 'vscode.executeReferenceProvider') {
        return [{ uri: vscode.Uri.file(args[0].fsPath), range: new vscode.Range(8, 8, 8, 12) }];
      }
      return undefined;
    });

    const result = await handleGetSymbolCallEdges({
      targets: [{ filePath: 'src/Repository.cs', symbolPath: 'Repository<T>.Find(System.String)' }],
      maxReferencesPerTarget: 10
    });

    assert.deepEqual(result.unresolvedTargets, []);
    assert.deepEqual(result.edges, [
      { callerFile: 'src/Repository.cs', callerSymbol: 'Repository.Load', targetFile: 'src/Repository.cs', targetSymbol: 'Repository.Find', line: 9 }
    ]);
  });

  it('resolves the target in its own file only: a same-named member in another file is never queried or reported', async () => {
    const svcTree = () => [
      sym('Svc', vscode.SymbolKind.Class, 0, 20, [
        sym('Run()', vscode.SymbolKind.Method, 2, 4, [], 2),
        sym('Caller()', vscode.SymbolKind.Method, 6, 10, [], 6)
      ])
    ];
    const queried: string[] = [];
    stubCommands((command: string, ...args: any[]) => {
      const fsPath: string = args[0].fsPath.replace(/\\/g, '/');
      if (command === 'vscode.executeDocumentSymbolProvider') return svcTree();
      if (command === 'vscode.executeReferenceProvider') {
        queried.push(fsPath);
        return [{ uri: vscode.Uri.file(args[0].fsPath), range: new vscode.Range(8, 8, 8, 11) }];
      }
      return undefined;
    });

    const result = await handleGetSymbolCallEdges({
      targets: [{ filePath: 'src/A/Svc.cs', symbolPath: 'Svc.Run' }],
      maxReferencesPerTarget: 10
    });

    assert.equal(queried.length, 1);
    assert.ok(queried[0].endsWith('src/A/Svc.cs'));
    assert.deepEqual(result.edges, [
      { callerFile: 'src/A/Svc.cs', callerSymbol: 'Svc.Caller', targetFile: 'src/A/Svc.cs', targetSymbol: 'Svc.Run', line: 9 }
    ]);
    assert.deepEqual(result.unresolvedTargets, []);
  });

  it('isolates failures per target: a rejecting provider leaves the other targets their edges', async () => {
    stubCommands((command: string, ...args: any[]) => {
      const fsPath: string = args[0].fsPath.replace(/\\/g, '/');
      if (command === 'vscode.executeDocumentSymbolProvider') {
        if (fsPath.endsWith('src/Renamed.cs')) throw new Error('file not found');
        if (fsPath.endsWith('src/Deleted.cs')) return Promise.reject(new Error('cannot open document'));
        return [
          sym('Svc', vscode.SymbolKind.Class, 0, 30, [
            sym('Work()', vscode.SymbolKind.Method, 2, 4, [], 2),
            sym('Broken()', vscode.SymbolKind.Method, 6, 8, [], 6),
            sym('Caller()', vscode.SymbolKind.Method, 10, 20, [], 10)
          ])
        ];
      }
      if (command === 'vscode.executeReferenceProvider') {
        const pos: vscode.Position = args[1];
        if (pos.line === 6) throw new Error('language server crashed');
        return [
          { uri: vscode.Uri.file('/workspace/src/Svc.cs'), range: new vscode.Range(12, 8, 12, 12) },
          // A caller in a file deleted since indexing: skipped, not fatal for the target
          { uri: vscode.Uri.file('/workspace/src/Deleted.cs'), range: new vscode.Range(3, 0, 3, 4) }
        ];
      }
      return undefined;
    });

    const result = await handleGetSymbolCallEdges({
      targets: [
        { filePath: 'src/Renamed.cs', symbolPath: 'Old.Gone' },
        { filePath: 'src/Svc.cs', symbolPath: 'Svc.Broken' },
        { filePath: 'src/Svc.cs', symbolPath: 'Svc.Work' }
      ],
      maxReferencesPerTarget: 10
    });

    assert.deepEqual(result.unresolvedTargets, ['src/Renamed.cs:Old.Gone', 'src/Svc.cs:Svc.Broken']);
    assert.deepEqual(result.edges, [
      { callerFile: 'src/Svc.cs', callerSymbol: 'Svc.Caller', targetFile: 'src/Svc.cs', targetSymbol: 'Svc.Work', line: 13 }
    ]);
  });

  it('unions the references of every overload and keeps calls between overloads out', async () => {
    const queriedLines: number[] = [];
    stubCommands((command: string, ...args: any[]) => {
      if (command === 'vscode.executeDocumentSymbolProvider') {
        return [
          sym('Calc', vscode.SymbolKind.Class, 0, 30, [
            sym('Add(int a)', vscode.SymbolKind.Method, 2, 2, [], 2),
            sym('Add(int a, int b)', vscode.SymbolKind.Method, 3, 6, [], 3),
            sym('Use()', vscode.SymbolKind.Method, 8, 12, [], 8),
            sym('Other()', vscode.SymbolKind.Method, 14, 16, [], 14)
          ])
        ];
      }
      if (command === 'vscode.executeReferenceProvider') {
        const file = vscode.Uri.file('/workspace/src/Calc.cs');
        const pos: vscode.Position = args[1];
        queriedLines.push(pos.line);
        if (pos.line === 2) {
          return [
            { uri: file, range: new vscode.Range(5, 15, 5, 18) }, // Add(a, b) calls Add(a): same target
            { uri: file, range: new vscode.Range(10, 15, 10, 18) } // Use
          ];
        }
        if (pos.line === 3) {
          return [
            { uri: file, range: new vscode.Range(10, 25, 10, 28) }, // Use again, same line: one edge
            { uri: file, range: new vscode.Range(15, 8, 15, 11) } // Other
          ];
        }
      }
      return undefined;
    });

    const result = await handleGetSymbolCallEdges({
      targets: [{ filePath: 'src/Calc.cs', symbolPath: 'Calc.Add(int a, int b)' }],
      maxReferencesPerTarget: 10
    });

    assert.deepEqual(queriedLines, [2, 3]);
    assert.deepEqual(result.edges.map((e) => [e.callerSymbol, e.targetSymbol, e.line]), [
      ['Calc.Use', 'Calc.Add', 11],
      ['Calc.Other', 'Calc.Add', 16]
    ]);
  });

  it('resolves a relative target in whichever workspace folder holds it', async () => {
    const first = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-arch-a-'));
    const second = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-arch-b-'));
    try {
      fs.mkdirSync(path.join(second, 'lib'));
      const util = path.join(second, 'lib', 'Util.cs');
      fs.writeFileSync(util, 'class Util { }');
      stub(vscode.workspace, 'workspaceFolders', [
        { uri: vscode.Uri.file(first), name: 'a', index: 0 },
        { uri: vscode.Uri.file(second), name: 'b', index: 1 }
      ]);
      const symbolQueries: string[] = [];
      stubCommands((command: string, ...args: any[]) => {
        const fsPath: string = args[0].fsPath;
        if (command === 'vscode.executeDocumentSymbolProvider') {
          symbolQueries.push(fsPath);
          if (fsPath !== util) return [];
          return [
            sym('Util', vscode.SymbolKind.Class, 0, 20, [
              sym('Help()', vscode.SymbolKind.Method, 2, 3, [], 2),
              sym('Caller()', vscode.SymbolKind.Method, 5, 9, [], 5)
            ])
          ];
        }
        if (command === 'vscode.executeReferenceProvider') {
          return [{ uri: vscode.Uri.file(util), range: new vscode.Range(7, 8, 7, 12) }];
        }
        return undefined;
      });

      const result = await handleGetSymbolCallEdges({
        targets: [{ filePath: 'lib/Util.cs', symbolPath: 'Util.Help' }],
        maxReferencesPerTarget: 10
      });

      assert.deepEqual(symbolQueries, [util]);
      assert.deepEqual(result.unresolvedTargets, []);
      assert.deepEqual(result.edges, [
        { callerFile: 'lib/Util.cs', callerSymbol: 'Util.Caller', targetFile: 'lib/Util.cs', targetSymbol: 'Util.Help', line: 8 }
      ]);
    } finally {
      fs.rmSync(first, { recursive: true, force: true });
      fs.rmSync(second, { recursive: true, force: true });
    }
  });

  it('emits no self-edge for recursion when the document symbols carry a namespace the target path omits', async () => {
    stubCommands((command: string) => {
      if (command === 'vscode.executeDocumentSymbolProvider') {
        return [
          sym('App.Core', vscode.SymbolKind.Namespace, 0, 30, [
            sym('OrderService', vscode.SymbolKind.Class, 2, 28, [
              sym('ApplyDiscount(int amount)', vscode.SymbolKind.Method, 4, 8, [], 4),
              sym('Validate()', vscode.SymbolKind.Method, 10, 14, [], 10)
            ])
          ])
        ];
      }
      if (command === 'vscode.executeReferenceProvider') {
        const file = vscode.Uri.file('/workspace/src/OrderService.cs');
        return [
          { uri: file, range: new vscode.Range(6, 28, 6, 41) }, // recursion inside ApplyDiscount
          { uri: file, range: new vscode.Range(12, 12, 12, 25) } // Validate
        ];
      }
      return undefined;
    });

    const result = await handleGetSymbolCallEdges({
      targets: [{ filePath: 'src/OrderService.cs', symbolPath: 'OrderService.ApplyDiscount' }],
      maxReferencesPerTarget: 10
    });

    assert.deepEqual(result.edges, [
      {
        callerFile: 'src/OrderService.cs',
        callerSymbol: 'App.Core.OrderService.Validate',
        targetFile: 'src/OrderService.cs',
        targetSymbol: 'OrderService.ApplyDiscount',
        line: 13
      }
    ]);
  });
});

describe('arch call edges time budget', () => {
  afterEach(() => mock.timers.reset());

  const flush = async () => {
    for (let i = 0; i < 20; i++) await new Promise((resolve) => setImmediate(resolve));
  };

  /**
   * Svc.Fast (line 2) has one caller; Svc.Slow (line 6) never answers its reference query until `releaseSlow` is called;
   * Svc.Last (line 10) would answer at once. `referenceQueries` lists the declaration lines asked about.
   */
  const stubSlowWorkspace = () => {
    const file = vscode.Uri.file('/workspace/src/Svc.cs');
    const referenceQueries: number[] = [];
    let releaseSlow: (value: unknown) => void = () => undefined;
    stubCommands((command: string, ...args: any[]) => {
      if (command === 'vscode.executeDocumentSymbolProvider') {
        return [
          sym('Svc', vscode.SymbolKind.Class, 0, 30, [
            sym('Fast()', vscode.SymbolKind.Method, 2, 3, [], 2),
            sym('Slow()', vscode.SymbolKind.Method, 6, 7, [], 6),
            sym('Last()', vscode.SymbolKind.Method, 10, 11, [], 10),
            sym('Caller()', vscode.SymbolKind.Method, 14, 20, [], 14)
          ])
        ];
      }
      if (command === 'vscode.executeReferenceProvider') {
        const line = (args[1] as vscode.Position).line;
        referenceQueries.push(line);
        if (line === 6) {
          return new Promise((resolve) => {
            releaseSlow = resolve;
          });
        }
        return [{ uri: file, range: new vscode.Range(16, 8, 16, 12) }];
      }
      return undefined;
    });
    const targets = [
      { filePath: 'src/Svc.cs', symbolPath: 'Svc.Fast' },
      { filePath: 'src/Svc.cs', symbolPath: 'Svc.Slow' },
      { filePath: 'src/Svc.cs', symbolPath: 'Svc.Last' }
    ];
    return { file, targets, referenceQueries, releaseSlow: (value: unknown) => releaseSlow(value) };
  };

  it('returns the edges found before the budget ran out and skips the slow target and the ones after it', async () => {
    mock.timers.enable({ apis: ['setTimeout', 'Date'] });
    const ws = stubSlowWorkspace();

    let settled = false;
    const pending = handleGetSymbolCallEdges({ targets: ws.targets, maxReferencesPerTarget: 10, budgetMs: 1000 }).then((r) => {
      settled = true;
      return r;
    });
    await flush();
    assert.deepEqual(ws.referenceQueries, [2, 6], 'the slow target is in flight');

    mock.timers.tick(999);
    await flush();
    assert.equal(settled, false, 'the budget is not spent yet');

    mock.timers.tick(1);
    const result = await pending;

    assert.equal(result.truncated, true);
    assert.deepEqual(result.skippedTargets, ['src/Svc.cs:Svc.Slow', 'src/Svc.cs:Svc.Last']);
    assert.deepEqual(result.unresolvedTargets, []);
    assert.deepEqual(result.edges, [
      { callerFile: 'src/Svc.cs', callerSymbol: 'Svc.Caller', targetFile: 'src/Svc.cs', targetSymbol: 'Svc.Fast', line: 17 }
    ]);
    assert.deepEqual(ws.referenceQueries, [2, 6], 'no target starts after the budget is spent');

    // The abandoned lookup answering late changes nothing and starts no further query.
    ws.releaseSlow([{ uri: ws.file, range: new vscode.Range(18, 8, 18, 12) }]);
    await flush();
    assert.equal(result.edges.length, 1);
    assert.deepEqual(ws.referenceQueries, [2, 6]);
  });

  it('a request without budgetMs gets the default budget', async () => {
    mock.timers.enable({ apis: ['setTimeout', 'Date'] });
    const ws = stubSlowWorkspace();

    let settled = false;
    const pending = handleGetSymbolCallEdges({ targets: ws.targets, maxReferencesPerTarget: 10 }).then((r) => {
      settled = true;
      return r;
    });
    await flush();
    mock.timers.tick(DEFAULT_CALL_EDGES_BUDGET_MS - 1);
    await flush();
    assert.equal(settled, false);

    mock.timers.tick(1);
    const result = await pending;
    assert.equal(result.truncated, true);
    assert.deepEqual(result.skippedTargets, ['src/Svc.cs:Svc.Slow', 'src/Svc.cs:Svc.Last']);
    assert.equal(result.edges.length, 1);
  });

  it('a batch that finishes within the budget is complete', async () => {
    const ws = stubSlowWorkspace();
    const result = await handleGetSymbolCallEdges({ targets: [ws.targets[0], ws.targets[2]], maxReferencesPerTarget: 10 });

    assert.equal(result.truncated, false);
    assert.deepEqual(result.skippedTargets, []);
    assert.equal(result.edges.length, 2);
  });
});
