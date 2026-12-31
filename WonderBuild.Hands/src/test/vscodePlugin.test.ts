import './setup';
import { describe, it, mock } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import { mockVscode } from './setup';
import { stub, stubCommands } from './stubs';
import { QUIET_INTERVAL_MS, QuietChanges, Throttle } from '../plugin/quiet';
import { findDeclarations, flattenAnswer, flattenSymbols, isDeclarationOf, parseSymbol } from '../plugin/symbolSearch';
import { ArmedChange, readArmedChange, shiftRange } from '../plugin/armedChange';
import { EditorEvents } from '../plugin/editorEvents';
import { defaultDiffFolder, hintKeys, VsCodeEditor } from '../plugin/vscodeEditor';
import { tryReadDiskText } from '../plugin/diskText';
import { arePathsEqual, normalizeFsPath, pathKey } from '../utils/pathUtils';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import { Highlights } from '../plugin/highlights';
import { createMockDocument } from './mockDocument';

/** Runs `test` with timers that fire only as it moves the time on (`tick`), however slow the machine is. */
async function withTimers(test: (tick: (ms: number) => void) => void | Promise<void>): Promise<void> {
  mock.timers.enable({ apis: ['setTimeout'] });
  try {
    await test((ms) => mock.timers.tick(ms));
  } finally {
    mock.timers.reset();
  }
}

function sym(name: string, line: number, children: any[] = [], endLine = line + 2): any {
  return {
    name, kind: 5, detail: '',
    range: new vscode.Range(line, 0, endLine, 1),
    selectionRange: new vscode.Range(line, 4, line, 4 + name.length),
    children
  };
}

function editor(options: { automationWindow?: boolean; appInTerminal?: boolean } = {}) {
  // The tests' files are under /w: the window's workspace folder.
  stub(mockVscode.workspace, 'workspaceFolders', [{ uri: vscode.Uri.file('/w'), name: 'w', index: 0 }]);
  const sent: [string, unknown][] = [];
  const events = new EditorEvents((m, p) => sent.push([m, p]));
  const armed = new ArmedChange();
  let shown = 0;
  const side = new VsCodeEditor({
    automationWindow: options.automationWindow ?? false,
    highlights: {} as Highlights,
    armed,
    events,
    appInTerminal: () => options.appInTerminal ?? false,
    showApp: () => { shown++; },
    log: () => {}
  });
  const call = (method: string, params: unknown) => side.handler(method)!(params);
  return { side, call, events, armed, sent, timesShown: () => shown };
}

describe('quiet notices', () => {
  it('sends one notice per file per interval, and none for a file watched meanwhile', () => withTimers((tick) => {
    const sent: string[] = [];
    let watched = new Set<string>();
    const quiet = new QuietChanges((f) => sent.push(f), (f) => watched.has(f), (f) => f, 30);
    quiet.changed('a');
    quiet.changed('a');
    quiet.changed('b');
    quiet.changed('c');
    watched = new Set(['c']);
    quiet.drop('b');
    tick(29);
    assert.deepEqual(sent, []);
    tick(1);
    assert.deepEqual(sent, ['a']);
    quiet.changed('a');
    tick(30);
    assert.deepEqual(sent, ['a', 'a']);
    quiet.dispose();
  }));

  it('throttles problems changes to one per interval', () => withTimers((tick) => {
    let fired = 0;
    const throttle = new Throttle(() => fired++, 30);
    for (let i = 0; i < 5; i++) throttle.trigger();
    tick(60);
    assert.equal(fired, 1);
  }));
});

describe('symbol search', () => {
  const tree = [sym('Ns', 0, [sym('OrderService', 1, [sym('Place(int)', 2), sym('Place(string)', 6), sym('Cancel', 10)]), sym('Other', 20, [sym('Place', 21)])], 30)];

  it('finds every overload of a dotted path, through a namespace, and only that type\'s', () => {
    const found = findDeclarations(flattenSymbols(tree), 'OrderService.Place');
    assert.deepEqual(found.map((f) => f.symbol.range.start.line), [2, 6]);
    assert.deepEqual(findDeclarations(flattenSymbols(tree), 'Ns.Other.Place').map((f) => f.symbol.range.start.line), [21]);
    assert.deepEqual(findDeclarations(flattenSymbols(tree), 'Cancel').map((f) => f.path), ['Ns.OrderService.Cancel']);
    assert.deepEqual(findDeclarations(flattenSymbols(tree), 'Missing.Place'), []);
  });

  it('reads Type.Member for the workspace symbol search and matches its container', () => {
    assert.deepEqual(parseSymbol('OrderService.Place(int)'), { memberQuery: 'Place', memberId: 'place', containerId: 'orderservice' });
    assert.deepEqual(parseSymbol('Repo<T>.Find'), { memberQuery: 'Find', memberId: 'find', containerId: 'repo' });
    assert.equal(isDeclarationOf('Place', 'App.Services.OrderService', 'place', 'orderservice'), true);
    assert.equal(isDeclarationOf('Place', 'Other', 'place', 'orderservice'), false);
    assert.equal(isDeclarationOf('Place(int)', undefined, 'place', ''), true);
  });
});

describe('armed change', () => {
  it('reads the app\'s notification, and clears on null', () => {
    const state = readArmedChange({ filePath: 'C:\\a.cs', range: { start: { line: 1, character: 0 }, end: { line: 3, character: 2 } }, expectedText: 'x' });
    assert.equal(state?.range?.end.line, 3);
    assert.equal(readArmedChange(null), null);
    assert.equal(readArmedChange({ filePath: 'a' }), null);
    assert.equal(readArmedChange({ filePath: 'a', expectedText: 'x' })?.range, null);
    assert.equal(readArmedChange({ filePath: 'a', expectedText: 'x', range: { start: { line: 1 } } }), null, 'a malformed range clears it');
    assert.equal(readArmedChange({ filePath: 'a', expectedText: 'x', range: { start: { line: -1, character: 0 }, end: { line: 0, character: 0 } } }), null);
  });

  it('keeps its range in step with several changes of one event, each named in the text before it', () => {
    const r = new vscode.Range(10, 0, 12, 5);
    // VS Code lists a multi-cursor edit's changes in any order; all name the text before the event.
    const twoAbove = [
      { range: new vscode.Range(2, 0, 2, 0), text: 'a\n' },
      { range: new vscode.Range(5, 0, 5, 0), text: 'b\n' }
    ];
    for (const changes of [twoAbove, [...twoAbove].reverse()]) {
      const shifted = shiftRange(r, changes);
      assert.deepEqual([shifted.start.line, shifted.end.line], [12, 14]);
    }
    // One line added above the range and one removed inside it.
    const mixed = shiftRange(r, [{ range: new vscode.Range(11, 0, 12, 0), text: '' }, { range: new vscode.Range(1, 0, 1, 0), text: 'x\n' }]);
    assert.deepEqual([mixed.start.line, mixed.end.line], [11, 12]);
  });

  it('starts the range where a deletion reaching into it from above starts', () => {
    const r = new vscode.Range(10, 0, 12, 5);
    const shifted = shiftRange(r, [{ range: new vscode.Range(8, 0, 11, 0), text: '' }]);
    assert.deepEqual([shifted.start.line, shifted.end.line], [8, 9]);
    const swallowed = shiftRange(r, [{ range: new vscode.Range(8, 0, 14, 0), text: 'one\n' }]);
    assert.deepEqual([swallowed.start.line, swallowed.end.line], [8, 9]);
  });

  it('keeps its range in step with lines added above and inside it', () => {
    const r = new vscode.Range(10, 0, 12, 5);
    const above = shiftRange(r, [{ range: new vscode.Range(2, 0, 2, 0), text: 'a\nb\n' }]);
    assert.deepEqual([above.start.line, above.end.line], [12, 14]);
    const inside = shiftRange(r, [{ range: new vscode.Range(11, 0, 11, 0), text: '\n' }]);
    assert.deepEqual([inside.start.line, inside.end.line], [10, 13]);
    const below = shiftRange(r, [{ range: new vscode.Range(20, 0, 20, 0), text: '\n\n' }]);
    assert.deepEqual([below.start.line, below.end.line], [10, 12]);
  });

  it('pastes the armed text over its range when the clipboard differs only in whitespace', () => {
    const armed = new ArmedChange();
    const document = createMockDocument('a\nb\nc\n', '/w/x.ts');
    armed.set({ filePath: '/w/x.ts', range: { start: { line: 1, character: 0 }, end: { line: 1, character: 1 } }, expectedText: '    foo();\n    bar();' });
    const at = [new vscode.Range(1, 0, 1, 1)];
    assert.equal(armed.pasteText(document, at, 'foo();\nbar();'), '    foo();\n    bar();');
    assert.equal(armed.pasteText(document, at, '    foo();\n    bar();'), undefined, 'the armed text already');
    assert.equal(armed.pasteText(document, at, 'other();'), undefined, 'something else');
    assert.equal(armed.pasteText(document, [new vscode.Range(2, 0, 2, 0)], 'foo();bar();'), undefined, 'away from the change');
    assert.equal(armed.pasteText(createMockDocument('a', '/w/y.ts'), at, 'foo();bar();'), undefined, 'another file');
    armed.set(null);
    assert.equal(armed.pasteText(document, at, 'foo();bar();'), undefined, 'disarmed');
  });
});

describe('disk text', () => {
  it('gives undefined for UTF-16BE with an odd byte count, instead of throwing', () => {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-disk-'));
    try {
      const file = path.join(dir, 'a.txt');
      fs.writeFileSync(file, Buffer.from([0xfe, 0xff, 0x00, 0x41, 0x00]));
      assert.equal(tryReadDiskText(file), undefined);
      fs.writeFileSync(file, Buffer.from([0xfe, 0xff, 0x00, 0x41]));
      assert.equal(tryReadDiskText(file), 'A');
    } finally {
      fs.rmSync(dir, { recursive: true, force: true });
    }
  });
});

describe('path keys', () => {
  it('tell paths apart by case on Linux only', () => {
    assert.equal(pathKey('/w/A.cs', 'linux') === pathKey('/w/a.cs', 'linux'), false);
    assert.equal(pathKey('C:\\W\\A.cs', 'win32'), pathKey('c:/w/a.cs', 'win32'));
  });
});

describe('VS Code editor side: the keyboard', () => {
  it('stays in the terminal for a request that keeps it, only when the app runs in one', async () => {
    const range = { start: { line: 0, character: 0 }, end: { line: 0, character: 0 } };
    stub(mockVscode.workspace, 'openTextDocument', async (uri: any) => createMockDocument('x', uri.fsPath));
    stub(mockVscode.window, 'visibleTextEditors' as any, []);
    const kept: boolean[] = [];
    stub(mockVscode.window, 'showTextDocument', async (doc: any, options: any) => {
      kept.push(options.preserveFocus);
      return { document: { ...doc, validateRange: (r: any) => r }, selection: null, revealRange: () => {} };
    });
    for (const appInTerminal of [true, false]) {
      const { call } = editor({ appInTerminal });
      for (const keepFocus of [true, undefined]) {
        await call('editor/showDocument', { filePath: '/w/a.ts', keepFocus });
        await call('editor/select', { filePath: '/w/a.ts', range, keepFocus });
      }
    }
    assert.deepEqual(kept, [true, true, false, false, false, false, false, false]);
  });
});

describe('VS Code editor side: the workspace boundary', () => {
  const outside = path.join(os.tmpdir(), 'wb-not-the-workspace', 'secret.txt');

  it('refuses files outside the workspace unless open in a tab', async () => {
    const { call } = editor();
    let shown = 0;
    stub(mockVscode.window, 'showTextDocument', async (doc: any) => { shown++; return { document: doc, selection: null, revealRange: () => {} }; });
    stub(mockVscode.workspace, 'openTextDocument', async (uri: any) => createMockDocument('x', uri.fsPath));
    stub(mockVscode.window, 'visibleTextEditors' as any, []);
    const range = { start: { line: 0, character: 0 }, end: { line: 0, character: 0 } };
    for (const [method, params] of [
      ['editor/showDocument', { filePath: outside }],
      ['editor/select', { filePath: outside, range }],
      ['editor/applyEdit', { filePath: outside, range, text: 'x', expectedVersion: 1 }],
      ['editor/saveDocument', { filePath: outside }],
      ['editor/reloadFromDisk', { filePath: outside }],
      ['editor/moveToTrash', { filePath: outside }],
      ['editor/getFileDiagnostics', { filePath: outside }],
      ['editor/getDocumentSymbols', { filePath: outside }],
      ['editor/findReferencesInFile', { filePath: outside, symbolPath: 'A' }],
      ['editor/showDiff', { leftPath: outside, rightPath: '/w/a.ts' }],
      ['editor/showDiffs', { pairs: [{ left: '/w/a.ts', right: outside }] }]
    ] as [string, unknown][]) {
      await assert.rejects(Promise.resolve().then(() => call(method, params)), /outside the open workspace/, method);
    }
    assert.equal(shown, 0);

    // Open in a tab: the user chose it.
    stub(mockVscode.window, 'tabGroups', { all: [{ tabs: [{ input: new mockVscode.TabInputText(vscode.Uri.file(outside)) }] }] });
    await call('editor/showDocument', { filePath: outside });
    assert.equal(shown, 1);
  });

  it('gives no background document outside the workspace', async () => {
    const { call } = editor();
    stub(mockVscode.workspace, 'textDocuments', [createMockDocument('secret', outside), createMockDocument('mine', '/w/a.ts')]);
    assert.equal(await call('editor/getOpenDocument', { filePath: outside }), null);
    assert.equal((await call('editor/getOpenDocument', { filePath: '/w/a.ts' }) as any).text, 'mine');
  });

  it('shows the diff of a commit from the app\'s temp folder', async () => {
    const { call } = editor();
    const shown: any[] = [];
    stubCommands((command, ...args) => { shown.push([command, ...args]); return undefined; });
    const before = path.join(defaultDiffFolder(), 'abc', 'before', 'a.ts');
    const after = path.join(defaultDiffFolder(), 'abc', 'after', 'a.ts');
    await call('editor/showDiff', { leftPath: before, rightPath: after });
    await call('editor/showDiffs', { pairs: [{ left: before, right: after }] });
    assert.deepEqual(shown.map((s) => s[0]), ['vscode.diff', 'vscode.changes']);
  });

  it('opens only the git repository the workspace is part of', async () => {
    const repo = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-repo-'));
    try {
      fs.mkdirSync(path.join(repo, '.git'));
      fs.mkdirSync(path.join(repo, 'app'));
      fs.mkdirSync(path.join(repo, 'other'));
      const { call } = editor();
      stub(mockVscode.workspace, 'workspaceFolders', [{ uri: vscode.Uri.file(path.join(repo, 'app')), name: 'app', index: 0 }]);
      let switched: () => void;
      const folderSwitch = new Promise<void>((r) => { switched = r; });
      stubCommands((command) => { if (command === 'vscode.openFolder') switched(); return undefined; });
      assert.equal(await call('editor/openFolder', { path: path.join(repo, 'other') }), false, 'a folder beside the workspace');
      assert.equal(await call('editor/openFolder', { path: os.tmpdir() }), false, 'a parent without .git');
      assert.equal(await call('editor/openFolder', { path: repo }), true);
      await folderSwitch; // scheduled after the answer
    } finally {
      fs.rmSync(repo, { recursive: true, force: true });
    }
  });

  it('finds references from symbols that have only a location (SymbolInformation)', async () => {
    const { call } = editor();
    const file = vscode.Uri.file('/w/A.cs');
    const other = vscode.Uri.file('/w/B.cs');
    stubCommands((command, _uri, at) => {
      if (command === 'vscode.executeDocumentSymbolProvider') return [{ name: 'Run', kind: 5, location: new vscode.Location(file, new vscode.Range(3, 0, 5, 1)) }];
      if (command === 'vscode.executeReferenceProvider') return [new vscode.Location(other, new vscode.Position(at.line + 10, 0))];
      return undefined;
    });
    assert.deepEqual(await call('editor/findReferencesInFile', { filePath: file.fsPath, symbolPath: 'Run', maxSites: 5 }), [{ filePath: other.fsPath, line: 13 }]);
  });
});

describe('VS Code editor side', () => {
  it('names the keys of this system in the hello', () => {
    assert.deepEqual(hintKeys('win32'), { paste: 'Ctrl+V', save: 'Ctrl+S', delete: 'Delete' });
    assert.deepEqual(hintKeys('darwin'), { paste: 'Cmd+V', save: 'Cmd+S', delete: 'Delete' });
  });

  it('answers window/reload only in an automation window', () => {
    assert.equal(editor().side.handler('window/reload'), undefined);
    assert.ok(editor({ automationWindow: true }).side.handler('window/reload'));
  });

  it('answers every request of the protocol', () => {
    const methods = editor().side.methods();
    for (const method of ['editor/getWorkspace', 'editor/getOpenDocument', 'editor/isOpen', 'editor/getActiveEditor', 'editor/showDocument',
      'editor/select', 'editor/getDirtyFiles', 'editor/saveAll', 'editor/applyEdit', 'editor/saveDocument', 'editor/reloadFromDisk',
      'editor/replaceSelection', 'editor/setHighlight', 'editor/clearHighlights', 'editor/setClipboard', 'editor/showMessage',
      'editor/confirm', 'editor/moveToTrash', 'editor/getDocumentSymbols', 'editor/findReferences', 'editor/findReferencesInFile',
      'editor/getProblems', 'editor/getFileDiagnostics', 'editor/findDeclarationFiles', 'editor/showDiff', 'editor/watchDocuments',
      'editor/reveal', 'editor/showDiffs', 'editor/choose', 'editor/openFolder', 'editor/closeDocument', 'editor/restartLanguageServer']) {
      assert.ok(methods.includes(method), method);
    }
  });

  it('restarts the C# language server, offered only while the C# extension is on', async () => {
    const { side, call } = editor();
    const offered = async () => (await side.hello({ appVersion: '1.1.3', appPid: 1 } as any) as any).capabilities.restartLanguageServer;
    const ran: string[] = [];
    stubCommands((command) => { ran.push(command); return undefined; });
    stub(mockVscode.extensions, 'getExtension', () => undefined);
    assert.equal(await offered(), false);
    assert.equal(await call('editor/restartLanguageServer', {}), false);
    assert.ok(!ran.includes('dotnet.restartServer'));

    stub(mockVscode.extensions, 'getExtension', (id: string) => id === 'ms-dotnettools.csharp' ? {} : undefined);
    assert.equal(await offered(), true);
    assert.equal(await call('editor/restartLanguageServer', {}), true);
    assert.ok(ran.includes('dotnet.restartServer'));

    stubCommands(() => { throw new Error('command not found'); });
    assert.equal(await call('editor/restartLanguageServer', {}), false);
  });

  it('says notReady for an empty symbol answer, and gives the symbols in the protocol\'s shape', async () => {
    const { call } = editor();
    stubCommands(() => []);
    assert.deepEqual(await call('editor/getDocumentSymbols', { filePath: '/w/a.ts' }), { notReady: true });
    stubCommands(() => [sym('A', 0, [sym('b', 1)])]);
    const [a] = await call('editor/getDocumentSymbols', { filePath: '/w/a.ts' }) as any[];
    assert.equal(a.name, 'A');
    assert.deepEqual(a.selectionRange, { start: { line: 0, character: 4 }, end: { line: 0, character: 5 } });
    assert.equal(a.children[0].name, 'b');
    stubCommands(() => { throw new Error('no such file'); });
    assert.equal(await call('editor/getDocumentSymbols', { filePath: '/w/a.ts' }), null);
  });

  it('finds references of a declaration in a file, every overload, declarations left out', async () => {
    const { call } = editor();
    const file = vscode.Uri.file('/w/OrderService.cs');
    const other = vscode.Uri.file('/w/Caller.cs');
    stubCommands((command, _uri, at) => {
      if (command === 'vscode.executeDocumentSymbolProvider') return [sym('OrderService', 0, [sym('Place(int)', 2), sym('Place(string)', 6)], 20)];
      if (command === 'vscode.executeReferenceProvider') {
        return [
          new vscode.Location(file, new vscode.Position(at.line, at.character)),
          new vscode.Location(other, new vscode.Position(at.line + 40, 3)),
          new vscode.Location(other, new vscode.Position(at.line + 40, 9))
        ];
      }
      return undefined;
    });
    const sites = await call('editor/findReferencesInFile', { filePath: file.fsPath, symbolPath: 'OrderService.Place', maxSites: 10 });
    assert.deepEqual(sites, [{ filePath: other.fsPath, line: 42 }, { filePath: other.fsPath, line: 46 }]);
    assert.equal(await call('editor/findReferencesInFile', { filePath: file.fsPath, symbolPath: 'Nope.Place', maxSites: 10 }), null);
  });

  it('finds the uses of a member only a source generator declares, not those of the field it is named after', async () => {
    const { call } = editor();
    const field = vscode.Uri.file('/w/BoardViewModel.cs');
    const usage = vscode.Uri.file('/w/Usage.cs');
    // As the C# extension names it (checked live, 11.10.7): its own scheme, the name's range, "in Type (project ...)".
    const generated = { ...vscode.Uri.file('/Demo.BoardViewModel.g.cs'), scheme: 'roslyn-source-generated' } as vscode.Uri;
    const container = 'in BoardViewModel (project app (net8.0))';
    const symbols = [
      { name: 'title', containerName: container, location: new vscode.Location(field, new vscode.Position(8, 40)) },
      { name: 'Title', containerName: container, location: new vscode.Location(generated, new vscode.Position(3, 18)) },
      { name: 'SaveCommand', containerName: container, location: new vscode.Location(generated, new vscode.Position(8, 25)) }
    ];
    stubCommands((command, arg, at) => {
      if (command === 'vscode.executeWorkspaceSymbolProvider') return symbols.filter((s) => s.name.toLowerCase() === String(arg).toLowerCase());
      if (command === 'vscode.executeDocumentSymbolProvider') return [];
      if (command === 'vscode.executeReferenceProvider') {
        return arg.scheme === 'file'
          ? [new vscode.Location(field, new vscode.Position(11, 27))]
          : [new vscode.Location(usage, new vscode.Position(at.line + 2, 11)), new vscode.Location(generated, at)];
      }
      return undefined;
    });
    const find = (symbol: string) => call('editor/findReferences', { symbol, maxSites: 10 });
    assert.deepEqual(await find('BoardViewModel.SaveCommand'), [{ filePath: usage.fsPath, line: 10 }]);
    assert.deepEqual(await find('BoardViewModel.Title'), [{ filePath: usage.fsPath, line: 5 }]);
    assert.deepEqual(await find('BoardViewModel.title'), [{ filePath: field.fsPath, line: 11 }], 'the field itself');
    assert.deepEqual(await find('boardviewmodel.TITLE'), [{ filePath: field.fsPath, line: 11 }, { filePath: usage.fsPath, line: 5 }], 'no exact match: any case');
    assert.equal(await call('editor/findDeclarationFiles', { name: 'SaveCommand' }), null, 'no file on disk to name');
  });

  it('asks for every overload\'s references at once, and keeps their order', async () => {
    const { call } = editor();
    const file = vscode.Uri.file('/w/OrderService.cs');
    const other = vscode.Uri.file('/w/Caller.cs');
    let asked = 0;
    let bothAsked: () => void;
    const both = new Promise<void>((r) => { bothAsked = r; });
    stubCommands(async (command, _uri, at) => {
      if (command === 'vscode.executeDocumentSymbolProvider') return [sym('OrderService', 0, [sym('Place(int)', 2), sym('Place(string)', 6)], 20)];
      if (command !== 'vscode.executeReferenceProvider') return undefined;
      if (++asked === 2) bothAsked();
      // The limit only ends a hang; it does not keep the test run alive.
      await Promise.race([both, new Promise((r) => setTimeout(r, 30_000).unref())]);
      assert.equal(asked, 2, 'the second overload is asked before the first is answered');
      return [new vscode.Location(other, new vscode.Position(at.line + 40, 3))];
    });
    const find = (maxSites: number) => call('editor/findReferencesInFile', { filePath: file.fsPath, symbolPath: 'OrderService.Place', maxSites });
    assert.deepEqual(await find(10), [{ filePath: other.fsPath, line: 42 }, { filePath: other.fsPath, line: 46 }]);
  });

  it('gives the index\'s declaration files as they are, a file no longer on disk included, and null for an unknown name', async () => {
    const { call } = editor();
    stubCommands((command) => command === 'vscode.executeWorkspaceSymbolProvider'
      ? [
        { name: 'OrderService', containerName: 'App', location: new vscode.Location(vscode.Uri.file('/gone/OrderService.cs'), new vscode.Position(3, 0)) },
        { name: 'OrderServiceTests', containerName: 'App', location: new vscode.Location(vscode.Uri.file('/w/T.cs'), new vscode.Position(3, 0)) }
      ]
      : undefined);
    assert.deepEqual(await call('editor/findDeclarationFiles', { name: 'OrderService' }), [vscode.Uri.file('/gone/OrderService.cs').fsPath]);
    stubCommands(() => []);
    assert.equal(await call('editor/findDeclarationFiles', { name: 'Unknown' }), null);
  });

  it('applies an edit only at the expected version, and null for a file no editor holds', async () => {
    const { call } = editor();
    const document = createMockDocument('abc', '/w/a.ts') as any;
    stub(mockVscode.workspace, 'textDocuments', [document]);
    let applied = 0;
    stub(mockVscode.workspace, 'applyEdit' as any, async () => { applied++; return true; });
    const range = { start: { line: 0, character: 0 }, end: { line: 0, character: 1 } };
    assert.equal(await call('editor/applyEdit', { filePath: '/w/a.ts', range, text: 'x', expectedVersion: document.version + 1 }), null);
    assert.equal(applied, 0);
    assert.equal(await call('editor/applyEdit', { filePath: '/w/a.ts', range, text: 'x', expectedVersion: document.version }), document.version);
    assert.equal(applied, 1);
    assert.equal(await call('editor/applyEdit', { filePath: '/w/none.ts', range, text: 'x', expectedVersion: 1 }), null);
    await assert.rejects(Promise.resolve().then(() => call('editor/applyEdit', { filePath: '/w/a.ts', range, text: 'x' })));
  });

  it('closes a file\'s tabs only when unmodified, never asking, and says why it kept them', async () => {
    const { call } = editor();
    const document = createMockDocument('old', '/w/Gone.cs') as any;
    stub(mockVscode.workspace, 'textDocuments', [document]);
    const tab = { input: new mockVscode.TabInputText(vscode.Uri.file('/w/Gone.cs')) };
    const closes: [any[], boolean][] = [];
    const groups = { all: [{ tabs: [tab] as any[] }], close: async (tabs: any[], preserveFocus: boolean) => { closes.push([tabs, preserveFocus]); groups.all[0].tabs = []; return true; } };
    stub(mockVscode.window, 'tabGroups', groups);

    await assert.rejects(Promise.resolve().then(() => call('editor/closeDocument', { filePath: '/w/Gone.cs' })), 'only the unmodified close exists');
    document.isDirty = true;
    assert.deepEqual(await call('editor/closeDocument', { filePath: '/w/Gone.cs', onlyIfUnmodified: true }), { closed: false, reason: 'unsaved' });
    assert.equal(closes.length, 0, 'a dirty tab is never closed (closing it would ask)');
    document.isDirty = false;
    assert.deepEqual(await call('editor/closeDocument', { filePath: '/w/Gone.cs', onlyIfUnmodified: true }), { closed: true });
    assert.deepEqual(closes, [[[tab], true]]);
    assert.deepEqual(await call('editor/closeDocument', { filePath: '/w/Gone.cs', onlyIfUnmodified: true }), { closed: false, reason: 'notOpen' });
  });

  it('answers a choice with the index picked, null when dismissed', async () => {
    const { call } = editor();
    stub(mockVscode.window, 'showInformationMessage', async (_q: string, ...options: string[]) => options[2]);
    assert.equal(await call('editor/choose', { question: 'Which?', options: ['a', 'b', 'c'] }), 2);
    stub(mockVscode.window, 'showInformationMessage', async () => undefined);
    assert.equal(await call('editor/choose', { question: 'Which?', options: ['a', 'b'] }), null);
  });

  it('hands the armed change to the paste provider', () => {
    const { side, armed } = editor();
    side.notified('editor/setArmedChange', { filePath: '/w/a.ts', range: null, expectedText: 'x' });
    assert.equal(armed.state?.filePath, '/w/a.ts');
    side.notified('editor/setArmedChange', null);
    assert.equal(armed.state, null);
  });

  it('shows the terminal the app runs in when the app is next', () => {
    const { side, timesShown } = editor({ appInTerminal: true });
    side.notified('editor/setArmedChange', null);
    assert.equal(timesShown(), 0);
    side.notified('editor/showApp', {});
    assert.equal(timesShown(), 1);
  });
});

describe('editor events', () => {
  function change(path: string, version: number) {
    const document = { uri: vscode.Uri.file(path), version, getText: () => 'after' };
    return { document, contentChanges: [{ range: new vscode.Range(0, 1, 0, 2), text: 'X' }] };
  }

  it('sends a watched file\'s changes in full and others quietly, without edits or text', () => withTimers((tick) => {
    const sent: [string, any][] = [];
    const events = new EditorEvents((m, p) => sent.push([m, p]));
    // The same case: off Windows and macOS a name in another case is another file ('path case' tests).
    events.watch(['/w/Watched.cs']);
    (events as any).onChanged(change('/w/Watched.cs', 7));
    assert.deepEqual(sent[0], ['editor/documentChanged', {
      filePath: vscode.Uri.file('/w/Watched.cs').fsPath, version: 7,
      edits: [{ range: { start: { line: 0, character: 1 }, end: { line: 0, character: 2 } }, text: 'X' }],
      text: 'after'
    }]);

    const other = createMockDocument('x', '/w/other.cs') as any;
    stub(mockVscode.workspace, 'textDocuments', [other]);
    (events as any).onChanged(change('/w/other.cs', 3));
    (events as any).onChanged(change('/w/other.cs', 4));
    assert.equal(sent.length, 1);
    tick(QUIET_INTERVAL_MS);
    assert.equal(sent.length, 2);
    assert.deepEqual(Object.keys(sent[1][1]).sort(), ['filePath', 'version']);
    events.dispose();
  }));
});

describe('review fixes', () => {
  it('does not read a UTF-32LE or odd-length UTF-16LE file as UTF-16LE', () => {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-disk-'));
    try {
      const file = path.join(dir, 'a.txt');
      fs.writeFileSync(file, Buffer.from([0xff, 0xfe, 0x00, 0x00, 0x41, 0x00, 0x00, 0x00]));
      assert.equal(tryReadDiskText(file), undefined, 'UTF-32LE');
      fs.writeFileSync(file, Buffer.from([0xff, 0xfe, 0x41, 0x00, 0x42]));
      assert.equal(tryReadDiskText(file), undefined, 'odd length');
      fs.writeFileSync(file, Buffer.from([0xff, 0xfe, 0x41, 0x00]));
      assert.equal(tryReadDiskText(file), 'A');
    } finally {
      fs.rmSync(dir, { recursive: true, force: true });
    }
  });

  it('refuses a relative path', async () => {
    const { call } = editor();
    await assert.rejects(Promise.resolve().then(() => call('editor/saveDocument', { filePath: 'a.ts' })), /not an absolute path/);
  });

  it('treats a workspace symbol provider that throws as no results', async () => {
    const { call } = editor();
    stubCommands((command) => {
      if (command === 'vscode.executeWorkspaceSymbolProvider') throw new Error('provider broke');
      return undefined;
    });
    assert.equal(await call('editor/findReferences', { symbol: 'Order.Place' }), null);
  });

  it('says when VS Code saved by itself, and never for the next save of the user', () => {
    const sent: any[] = [];
    let willSave: (e: any) => void = () => {};
    let didSave: (document: any) => void = () => {};
    stub(mockVscode.workspace, 'onWillSaveTextDocument' as any, (l: any) => { willSave = l; return { dispose: () => {} }; });
    stub(mockVscode.workspace, 'onDidSaveTextDocument' as any, (l: any) => { didSave = l; return { dispose: () => {} }; });
    const events = new EditorEvents((_method, params) => sent.push(params));
    events.register();
    const document = createMockDocument('x', '/w/a.ts') as any;
    const save = (reason?: vscode.TextDocumentSaveReason) => {
      if (reason !== undefined) willSave({ document, reason });
      didSave(document);
    };
    save(vscode.TextDocumentSaveReason.AfterDelay);
    save(vscode.TextDocumentSaveReason.FocusOut);
    save(vscode.TextDocumentSaveReason.Manual);
    save(vscode.TextDocumentSaveReason.AfterDelay);
    save(); // Ctrl+S with nothing to write may come without the first event
    assert.deepEqual(sent.map((p) => p.automatic), [true, true, undefined, true, undefined]);
    events.dispose();
  });

  it('clears the armed advance when save() rejects', async () => {
    const events = new EditorEvents(() => {});
    const document = createMockDocument('x', '/w/a.ts') as any;
    document.isDirty = true;
    document.save = async () => { throw new Error('disk full'); };
    stub(mockVscode.window, 'activeTextEditor' as any, { document });
    await assert.rejects(events.saveAndAdvance(), /disk full/);
    assert.equal((events as any).advanceNextSave.has(document), false);
    events.dispose();
  });
});

describe('path case and flat symbol answers', () => {
  it('compares with case off Windows and macOS, without case on them', () => {
    assert.equal(arePathsEqual('/w/Makefile', '/w/makefile', 'linux'), false);
    assert.equal(arePathsEqual('/w/Makefile', '/w/Makefile', 'linux'), true);
    assert.equal(arePathsEqual('C:\\w\\Makefile', 'c:\\w\\makefile', 'win32'), true);
    assert.equal(arePathsEqual('/w/Makefile', '/w/makefile', 'darwin'), true);
    assert.notEqual(normalizeFsPath('/w/A', 'linux'), normalizeFsPath('/w/a', 'linux'));
    assert.equal(normalizeFsPath(''), '');
  });

  it('keeps the paths of a tree answer and prefixes a flat answer with its container', () => {
    const tree = [sym('Ns', 0, [sym('OrderService', 1, [sym('Place(int)', 2)])], 30)];
    assert.deepEqual(flattenAnswer(tree).map((s) => s.path), flattenSymbols(tree).map((s) => s.path));
    assert.deepEqual(flattenAnswer(tree).map((s) => s.path), ['Ns', 'Ns.OrderService', 'Ns.OrderService.Place']);
    const loc = { range: new vscode.Range(2, 0, 4, 1) };
    const flat = [
      { name: 'Place(int)', containerName: 'OrderService', location: loc },
      { name: 'Cancel', containerName: '', location: loc },
      { name: 'Free', location: loc }
    ] as any[];
    assert.deepEqual(flattenAnswer(flat).map((s) => s.path), ['OrderService.Place', 'Cancel', 'Free']);
    assert.equal(findDeclarations(flattenAnswer(flat), 'OrderService.Place').length, 1);
    // Mixed shapes are never treated as flat.
    const mixed = [flat[0], sym('X', 0)];
    assert.deepEqual(flattenAnswer(mixed).map((s) => s.path), ['Place', 'X']);
  });
});
