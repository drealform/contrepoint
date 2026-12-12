import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import { EditorDocumentBridge, SAVE_AND_ADVANCE_COMMAND } from '../tracking/editorDocumentBridge';
import { MutationStateMachine } from '../tracking/mutationStateMachine';
import { MutationTracker } from '../tracking/mutationTracker';
import { MutationStatusEventPayload } from '../ipc/types';
import { stub, stubSettings } from './stubs';
import { mockVscode } from './setup';

type Listener = (event: any) => void;

let lastBridge: EditorDocumentBridge | undefined;

/** Registers a bridge on the vscode mock and returns the editor events it subscribed to, so tests can fire them. */
function registerBridge(sm: MutationStateMachine) {
  const listeners = stubEditorEvents();
  const bridge = new EditorDocumentBridge(sm);
  bridge.register({ subscriptions: [] } as unknown as vscode.ExtensionContext);
  lastBridge = bridge;
  return listeners;
}

/** Stubs the editor events a bridge subscribes to and returns them, so tests can fire them. */
function stubEditorEvents() {
  const listeners: Record<string, Listener> = {};
  const subscribe = (name: string) => (listener: Listener) => {
    listeners[name] = listener;
    return { dispose: () => {} };
  };
  stub(vscode.workspace, 'createFileSystemWatcher' as any, () => ({ onDidDelete: subscribe('watcherDelete'), dispose: () => {} }));
  stub(vscode.workspace, 'onDidChangeTextDocument', subscribe('change'));
  stub(vscode.workspace, 'onDidSaveTextDocument', subscribe('save'));
  stub(vscode.workspace, 'onDidDeleteFiles', subscribe('delete'));
  stub(vscode.workspace, 'onDidCloseTextDocument' as any, subscribe('close'));
  stub(vscode.window, 'onDidChangeTextEditorSelection', subscribe('selection'));
  const commands: Record<string, () => Promise<void>> = {};
  stub(vscode.commands, 'registerCommand', (id: string, handler: () => Promise<void>) => {
    commands[id] = handler;
    return { dispose: () => {} };
  });
  listeners.command = () => commands[SAVE_AND_ADVANCE_COMMAND]();
  return listeners;
}

const change = (document: Partial<vscode.TextDocument>, range: vscode.Range, text: string) =>
  ({ document, contentChanges: [{ range, rangeOffset: 0, rangeLength: 0, text }], reason: undefined });

describe('EditorDocumentBridge (Change interception)', () => {
  it('ignores arbitrary edits that do not match expected staged payload', () => {
    const sm = new MutationStateMachine();
    const events: MutationStatusEventPayload[] = [];
    sm.setEmitter((event) => events.push(event));
    sm.arm({ mutationId: 'mut-bridge-1', filePath: 'C:/Dev/Test.ts', action: 'ReplaceBlock', expectedPayload: 'const clean = true;' });
    const on = registerBridge(sm);

    on.change(change({ uri: vscode.Uri.file('C:/Dev/Test.ts'), fileName: 'C:/Dev/Test.ts' }, new vscode.Range(0, 0, 0, 1), ';'));

    assert.deepEqual(events, [], 'unrelated edits must not trigger state machine notifications');
    assert.equal(sm.isMatchedEdit, false);
  });

  it('detects a semantic match upon paste and tracks the pasted range for undo detection', () => {
    const sm = new MutationStateMachine();
    sm.arm({ mutationId: 'mut-bridge-2', filePath: 'C:/Dev/Test.ts', action: 'ReplaceBlock', expectedPayload: 'const clean = true;\ndoNext();' });
    const on = registerBridge(sm);

    on.change(change({ uri: vscode.Uri.file('C:/Dev/Test.ts'), fileName: 'C:/Dev/Test.ts' }, new vscode.Range(5, 0, 5, 0), '    const clean = true;\n    doNext();'));
    assert.equal(sm.isMatchedEdit, true);

    // A later edit re-reads the pasted range to see whether the paste is still there.
    let reread: vscode.Range | undefined;
    const document = {
      uri: vscode.Uri.file('C:/Dev/Test.ts'),
      fileName: 'C:/Dev/Test.ts',
      getText: (range: vscode.Range) => { reread = range; return 'const clean = true;\ndoNext();'; }
    };
    on.change(change(document, new vscode.Range(9, 0, 9, 0), '// unrelated'));

    assert.deepEqual([reread?.start.line, reread?.end.line], [5, 6]);
    assert.equal(sm.isMatchedEdit, true);
  });

  it('completes a DeleteFile only when its own file is deleted', () => {
    const sm = new MutationStateMachine();
    const applied: string[] = [];
    sm.setEmitter((event) => { if (event.state === 'Applied') applied.push(event.mutationId); });
    const on = registerBridge(sm);

    sm.arm({ mutationId: 'mut-del-1', filePath: 'C:/Dev/OldFile.ts', action: 'DeleteFile', expectedPayload: '' });
    on.delete({ files: [vscode.Uri.file('C:/Dev/Unrelated.ts')] });
    assert.deepEqual(applied, []);

    on.delete({ files: [vscode.Uri.file('C:/Dev/OldFile.ts')] });
    assert.deepEqual(applied, ['mut-del-1']);
    assert.equal(sm.currentTarget, null);

    // Other actions ignore deletion of their file.
    sm.arm({ mutationId: 'mut-replace-1', filePath: 'C:/Dev/Existing.ts', action: 'ReplaceBlock', expectedPayload: 'const x = 1;' });
    on.delete({ files: [vscode.Uri.file('C:/Dev/Existing.ts')] });
    assert.deepEqual(applied, ['mut-del-1']);
    assert.notEqual(sm.currentTarget, null);
  });
});

describe('EditorDocumentBridge (advanceOnSave)', () => {
  const pasted = '    const clean = true;';

  /** Arms a change, registers the bridge and pastes the expected edit; returns the bridge events and applied ids. */
  function armAndPaste() {
    const sm = new MutationStateMachine();
    const applied: string[] = [];
    const nextBaselines: (string | null | undefined)[] = [];
    sm.setEmitter((event) => {
      if (event.state !== 'Applied') return;
      applied.push(event.mutationId);
      nextBaselines.push(event.nextBaselineText);
    });
    sm.arm({ mutationId: 'mut-save-1', filePath: 'C:/Dev/Test.ts', action: 'ReplaceBlock', expectedPayload: 'const clean = true;' });
    const on = registerBridge(sm);
    on.change(change({ uri: vscode.Uri.file('C:/Dev/Test.ts'), fileName: 'C:/Dev/Test.ts' }, new vscode.Range(5, 0, 5, 0), pasted));
    return { sm, on, applied, nextBaselines };
  }

  /** Makes the target file the active editor; its save() counts calls. */
  function activeTarget(save: () => Promise<boolean> = async () => true) {
    const saved = { count: 0 };
    const document = {
      uri: vscode.Uri.file('C:/Dev/Test.ts'), fileName: 'C:/Dev/Test.ts', getText: () => 'live\r\ntext',
      save: async () => { saved.count++; return save(); }
    };
    stub(vscode.window, 'activeTextEditor', { document });
    return { saved, document };
  }

  it('marks the change applied on save by default, sending the saved text as the next baseline', () => {
    stubSettings({});
    const { on, applied, nextBaselines } = armAndPaste();
    on.save({ uri: vscode.Uri.file('C:/Dev/Test.ts'), fileName: 'C:/Dev/Test.ts', getText: () => 'saved\r\ntext' });
    assert.deepEqual(applied, ['mut-save-1']);
    assert.deepEqual(nextBaselines, ['saved\ntext']);
  });

  it('ignores a plain save when advanceOnSave is off', () => {
    stubSettings({ advanceOnSave: false });
    const { on, applied } = armAndPaste();
    on.save({ uri: vscode.Uri.file('C:/Dev/Test.ts'), fileName: 'C:/Dev/Test.ts', getText: () => 'x' });
    assert.deepEqual(applied, []);
  });

  it('save-and-advance saves the target and marks the change applied when advanceOnSave is off', async () => {
    stubSettings({ advanceOnSave: false });
    const { on, applied, nextBaselines } = armAndPaste();
    const { saved } = activeTarget();
    await on.command(undefined);
    assert.equal(saved.count, 1);
    assert.deepEqual(applied, ['mut-save-1']);
    assert.deepEqual(nextBaselines, ['live\ntext']);
  });

  it('keeps the matched change armed when the save is refused', async () => {
    stubSettings({ advanceOnSave: false });
    const { sm, on, applied } = armAndPaste();
    const { saved } = activeTarget(async () => false);

    await on.command(undefined);

    assert.equal(saved.count, 1);
    assert.equal(sm.state, 'Edited');
    assert.deepEqual(applied, []);
  });

  it('leaves a newly armed change alone when the previous save completes', async () => {
    stubSettings({});
    const { sm, on, applied } = armAndPaste();
    const previous = sm.currentTarget!;
    const { document } = activeTarget(async () => {
      sm.arm({ ...previous });
      sm.notifyPastedOrModified();
      on.save(document);
      return true;
    });

    await on.command(undefined);

    assert.deepEqual(applied, []);
    assert.equal(sm.state, 'Edited');
    on.save(document);
    assert.deepEqual(applied, [previous.mutationId]);
  });

  it('save-and-advance only saves when the active editor is another file', async () => {
    stubSettings({ advanceOnSave: false });
    const { on, applied } = armAndPaste();
    let saved = 0;
    stub(vscode.window, 'activeTextEditor', { document: { uri: vscode.Uri.file('C:/Dev/Other.ts'), fileName: 'C:/Dev/Other.ts', save: async () => { saved++; return true; } } });
    await on.command(undefined);
    assert.equal(saved, 1);
    assert.deepEqual(applied, []);
  });
});

describe('MutationTracker (a change Hands releases on its own)', () => {
  it('removes the highlight and tells the Brain when the armed file closes', () => {
    const on = stubEditorEvents();
    const tracker = new MutationTracker();
    const disarms: (string | undefined)[] = [];
    let cleared = 0;
    tracker.initialize({ subscriptions: [] } as unknown as vscode.ExtensionContext, () => {}, (p) => disarms.push(p.reason), () => cleared++);
    tracker.arm({ mutationId: 'mut-1', filePath: 'C:/Dev/Test.ts', action: 'ReplaceBlock', expectedPayload: 'const clean = true;' });

    on.close({ uri: vscode.Uri.file('C:/Dev/Test.ts'), fileName: 'C:/Dev/Test.ts' });

    assert.deepEqual(disarms, ['DocumentClosed']);
    assert.equal(cleared, 1);
    assert.equal(tracker.currentTarget, null);
  });
});

describe('EditorDocumentBridge (diff sides of the target file)', () => {
  /** A side of the commit view's diff: a `git:` document whose fileName is the target file's path. */
  const gitSide = (extra: object = {}) =>
    ({ uri: { scheme: 'git', fsPath: 'C:/Dev/Test.ts' }, fileName: 'C:/Dev/Test.ts', ...extra }) as unknown as Partial<vscode.TextDocument>;

  function arm() {
    const sm = new MutationStateMachine();
    const applied: string[] = [];
    sm.setEmitter((event) => { if (event.state === 'Applied') applied.push(event.mutationId); });
    sm.arm({ mutationId: 'mut-diff', filePath: 'C:/Dev/Test.ts', action: 'ReplaceBlock', expectedPayload: 'const clean = true;' });
    const disarms: string[] = [];
    const on = registerBridge(sm);
    lastBridge!.setDisarmEmitter((p) => disarms.push(p.reason));
    return { sm, on, applied, disarms };
  }

  it('closing a diff side keeps the change armed; closing the file itself disarms it', () => {
    const { sm, on, disarms } = arm();

    on.close(gitSide());
    assert.deepEqual(disarms, []);
    assert.notEqual(sm.currentTarget, null);

    on.close({ uri: vscode.Uri.file('C:/Dev/Test.ts'), fileName: 'C:/Dev/Test.ts' });
    assert.deepEqual(disarms, ['DocumentClosed']);
  });

  it('a diff side holding the expected code is neither an edit nor a save of the file', () => {
    stubSettings({});
    const { sm, on, applied } = arm();

    on.change(change(gitSide(), new vscode.Range(5, 0, 5, 0), '    const clean = true;'));
    on.save(gitSide({ getText: () => 'const clean = true;' }));

    assert.equal(sm.isMatchedEdit, false);
    assert.deepEqual(applied, []);
  });

  it('save-and-advance on a focused diff side does not mark the change applied', async () => {
    stubSettings({ advanceOnSave: false });
    const { on, applied } = arm();
    on.change(change({ uri: vscode.Uri.file('C:/Dev/Test.ts'), fileName: 'C:/Dev/Test.ts' }, new vscode.Range(5, 0, 5, 0), '    const clean = true;'));
    stub(vscode.window, 'activeTextEditor', { document: gitSide({ getText: () => 'parent commit text', save: async () => true }) });

    await on.command(undefined);

    assert.deepEqual(applied, []);
  });
});

describe('EditorDocumentBridge (same-named files)', () => {
  /** A `file:` document at the given path. */
  const fileDoc = (fsPath: string, extra: object = {}) =>
    ({ uri: { scheme: 'file', fsPath }, fileName: fsPath, ...extra }) as unknown as Partial<vscode.TextDocument>;

  function arm(action: 'ReplaceBlock' | 'DeleteFile' = 'ReplaceBlock') {
    stubSettings({});
    const sm = new MutationStateMachine();
    const applied: string[] = [];
    sm.setEmitter((event) => { if (event.state === 'Applied') applied.push(event.mutationId); });
    sm.arm({ mutationId: 'mut-same-name', filePath: 'C:\\Dev\\App\\src\\index.ts', action, expectedPayload: action === 'DeleteFile' ? '' : 'const clean = true;' });
    const disarms: string[] = [];
    const on = registerBridge(sm);
    lastBridge!.setDisarmEmitter((p) => disarms.push(p.reason));
    return { sm, on, applied, disarms };
  }

  it('closing, editing or saving a file of the same name in another folder leaves the change armed', () => {
    const { sm, on, applied, disarms } = arm();
    const other = 'C:\\Dev\\App\\test\\index.ts';
    const tempCopy = 'C:\\Temp\\copies\\index.ts';

    on.change(change(fileDoc(other), new vscode.Range(5, 0, 5, 0), '    const clean = true;'));
    on.save(fileDoc(other, { getText: () => 'const clean = true;' }));
    on.close(fileDoc(other));
    on.close(fileDoc(tempCopy));

    assert.deepEqual(disarms, []);
    assert.deepEqual(applied, []);
    assert.equal(sm.isMatchedEdit, false);
    assert.equal(sm.currentTarget?.mutationId, 'mut-same-name');
  });

  it('deleting a file of the same name in another folder does not complete a DeleteFile', () => {
    const { sm, on, applied } = arm('DeleteFile');

    on.delete({ files: [{ scheme: 'file', fsPath: 'C:\\Dev\\Other\\index.ts' }] });

    assert.deepEqual(applied, []);
    assert.notEqual(sm.currentTarget, null);
  });

  it('the armed file still matches under another drive-letter case and separators', () => {
    const { on, applied, disarms } = arm();
    const samePath = 'c:/Dev/App/src/index.ts';

    on.change(change(fileDoc(samePath), new vscode.Range(5, 0, 5, 0), '    const clean = true;'));
    on.save(fileDoc(samePath, { getText: () => 'const clean = true;' }));
    assert.deepEqual(applied, ['mut-same-name']);

    const second = arm();
    second.on.close(fileDoc('c:/dev/app/SRC/index.ts'));
    assert.deepEqual(second.disarms, ['DocumentClosed']);
    assert.deepEqual(disarms, []);
  });
});

describe('EditorDocumentBridge (paste location)', () => {
  const payload = 'const clean = true;';

  function armAt(range: vscode.Range, action: 'ReplaceBlock' | 'DeleteBlock' = 'ReplaceBlock') {
    const sm = new MutationStateMachine();
    sm.arm({ mutationId: 'mut-at', filePath: 'C:/Dev/Test.ts', action, expectedPayload: action === 'DeleteBlock' ? '' : payload });
    const on = registerBridge(sm);
    lastBridge!.setArmedRange(range);
    return { sm, on };
  }

  it('does not count the expected code pasted outside the highlighted code', () => {
    const { sm, on } = armAt(new vscode.Range(10, 0, 12, 1));
    on.change(change({ uri: vscode.Uri.file('C:/Dev/Test.ts'), fileName: 'C:/Dev/Test.ts' }, new vscode.Range(30, 0, 30, 0), payload));
    assert.equal(sm.isMatchedEdit, false);
  });

  it('counts the paste over the highlighted code, also after lines were added above it', () => {
    const { sm, on } = armAt(new vscode.Range(10, 0, 12, 1));
    on.change(change({ uri: vscode.Uri.file('C:/Dev/Test.ts'), fileName: 'C:/Dev/Test.ts' }, new vscode.Range(2, 0, 2, 0), '// a\n// b\n'));
    on.change(change({ uri: vscode.Uri.file('C:/Dev/Test.ts'), fileName: 'C:/Dev/Test.ts' }, new vscode.Range(12, 0, 14, 1), payload));
    assert.equal(sm.isMatchedEdit, true);
  });

  it('a delete counts only when it touches the highlighted code', () => {
    const { sm, on } = armAt(new vscode.Range(10, 0, 12, 1), 'DeleteBlock');
    on.change(change({ uri: vscode.Uri.file('C:/Dev/Test.ts'), fileName: 'C:/Dev/Test.ts' }, new vscode.Range(30, 0, 31, 0), ''));
    assert.equal(sm.isMatchedEdit, false);
    on.change(change({ uri: vscode.Uri.file('C:/Dev/Test.ts'), fileName: 'C:/Dev/Test.ts' }, new vscode.Range(10, 0, 13, 0), ''));
    assert.equal(sm.isMatchedEdit, true);
  });
});

describe('EditorDocumentBridge (armed in-file deletion)', () => {
  const FILE = 'C:/Dev/Test.ts';
  const code = ['  old() {', '    return 1;', '  }'];

  /** A document over editable lines that fires each edit as VS Code does: the text changes, then the event comes. */
  function deletionAt(
    lines: string[] = ['class A {', ...code, '', '  keep() {}', '}'],
    armed: vscode.Range = new vscode.Range(1, 0, 4, 0)
  ) {
    const document: any = {
      uri: vscode.Uri.file(FILE), fileName: FILE, isDirty: false,
      get lineCount() { return lines.length; },
      lineAt: (l: number) => ({ text: lines[l], range: new vscode.Range(l, 0, l, lines[l].length) }),
      getText: (range?: vscode.Range) => {
        if (!range) return lines.join('\n');
        const picked = lines.slice(range.start.line, range.end.line + 1);
        picked[picked.length - 1] = picked[picked.length - 1].slice(0, range.end.character);
        picked[0] = picked[0].slice(range.start.character);
        return picked.join('\n');
      }
    };
    const sm = new MutationStateMachine();
    const applied: string[] = [];
    sm.setEmitter((event) => { if (event.state === 'Applied') applied.push(event.mutationId); });
    sm.arm({ mutationId: 'mut-del-code', filePath: FILE, action: 'DeleteBlock', expectedPayload: '' });
    const on = registerBridge(sm);
    lastBridge!.setArmedRange(armed, document);

    /** Replaces lines [from, to) with the given ones and fires the edit. */
    const edit = (from: number, to: number, replacement: string[], range: vscode.Range, text: string) => {
      lines.splice(from, to - from, ...replacement);
      on.change(change(document, range, text));
    };
    return { sm, on, document, lines, applied, edit };
  }

  it('whitespace typed into the highlighted code is not the deletion, and its save does not apply it', () => {
    stubSettings({});
    const { sm, on, document, applied, edit } = deletionAt();

    edit(2, 3, ['     return 1;'], new vscode.Range(2, 0, 2, 0), ' ');
    assert.equal(sm.isMatchedEdit, false);
    on.save(document);

    assert.deepEqual(applied, []);
    assert.ok(sm.currentTarget, 'still armed');
  });

  it('removing the highlighted code counts, and the save applies it', () => {
    stubSettings({});
    const { sm, on, document, applied, edit } = deletionAt();

    edit(1, 4, [], new vscode.Range(1, 0, 4, 0), '');
    assert.equal(sm.isMatchedEdit, true);
    on.save(document);

    assert.deepEqual(applied, ['mut-del-code']);
  });

  it('an undone deletion is not done any more, so its save does not apply it', () => {
    stubSettings({});
    const { sm, on, document, applied, edit } = deletionAt();

    edit(1, 4, [], new vscode.Range(1, 0, 4, 0), '');
    assert.equal(sm.isMatchedEdit, true);
    edit(1, 1, code, new vscode.Range(1, 0, 1, 0), code.join('\n') + '\n');
    assert.equal(sm.isMatchedEdit, false);
    on.save(document);

    assert.deepEqual(applied, []);
  });

  it('deleting a line whose code also stands on the next line counts, and the save applies it', () => {
    stubSettings({});
    const { sm, on, document, applied, edit } = deletionAt(['f() {', '  step();', '  step();', '}'], new vscode.Range(2, 0, 3, 0));

    edit(2, 3, [], new vscode.Range(2, 0, 3, 0), '');
    assert.equal(sm.isMatchedEdit, true);
    on.save(document);

    assert.deepEqual(applied, ['mut-del-code']);
  });

  it('deleting a call that a nearby line also contains counts', () => {
    const { sm, edit } = deletionAt(['f() {', '  foobar();', '  bar();', '}'], new vscode.Range(2, 0, 3, 0));

    edit(2, 3, [], new vscode.Range(2, 0, 3, 0), '');

    assert.equal(sm.isMatchedEdit, true);
  });

  it('deleting only the first line of the highlighted code is not the deletion, and its save does not apply it', () => {
    stubSettings({});
    const { sm, on, document, applied, edit } = deletionAt();

    edit(1, 2, [], new vscode.Range(1, 0, 2, 0), ''); // '  old() {' only; the other two lines stay
    assert.equal(sm.isMatchedEdit, false);
    on.save(document);

    assert.deepEqual(applied, []);
  });

  it('a character typed into the highlighted code is not the deletion', () => {
    stubSettings({});
    const { sm, on, document, applied, edit } = deletionAt();

    edit(2, 3, ['    return 1; x'], new vscode.Range(2, 13, 2, 13), ' x');
    assert.equal(sm.isMatchedEdit, false);
    on.save(document);

    assert.deepEqual(applied, []);
  });

  it('a delete that starts above the code, then its undo, never applies it', () => {
    stubSettings({});
    const { sm, on, document, lines, applied, edit } = deletionAt();
    const original = [...lines];

    edit(0, 4, [], new vscode.Range(0, 0, 4, 0), ''); // the class line went too
    edit(0, 0, original.slice(0, 4), new vscode.Range(0, 0, 0, 0), original.slice(0, 4).join('\n') + '\n'); // Ctrl+Z
    assert.equal(sm.isMatchedEdit, false);
    on.save(document);

    assert.deepEqual(applied, []);
  });

  it('a full deletion still applies when format on save then changes quotes on the next line', () => {
    stubSettings({});
    const { sm, on, document, applied, edit } = deletionAt(['f() {', "  log('a');", '  old();', "  log('b');", '}'], new vscode.Range(2, 0, 3, 0));

    edit(2, 3, [], new vscode.Range(2, 0, 3, 0), '');
    assert.equal(sm.isMatchedEdit, true);
    edit(2, 3, ['  log("b");'], new vscode.Range(2, 6, 2, 9), '"b"'); // the formatter, on save
    assert.equal(sm.isMatchedEdit, true);
    on.save(document);

    assert.deepEqual(applied, ['mut-del-code']);
  });

  it('with two identical lines at the end, a one-character change to the armed one is not the deletion', () => {
    stubSettings({});
    const { sm, on, document, applied, edit } = deletionAt(['f() {', '  x();', '  return;', '  return;', '}'], new vscode.Range(3, 0, 4, 0));

    edit(3, 4, ['  returx;'], new vscode.Range(3, 7, 3, 8), 'x');
    assert.equal(sm.isMatchedEdit, false);
    on.save(document);

    assert.deepEqual(applied, []);
  });

  it('with two identical lines at the end, deleting the armed one applies it', () => {
    stubSettings({});
    const { sm, on, document, applied, edit } = deletionAt(['f() {', '  x();', '  return;', '  return;', '}'], new vscode.Range(3, 0, 4, 0));

    edit(3, 4, [], new vscode.Range(3, 0, 4, 0), '');
    assert.equal(sm.isMatchedEdit, true);
    on.save(document);

    assert.deepEqual(applied, ['mut-del-code']);
  });

  it('joining the line above onto the highlighted code is not the deletion', () => {
    const { sm, edit } = deletionAt();

    edit(0, 2, ['class A {  old() {'], new vscode.Range(0, 9, 1, 0), '');

    assert.equal(sm.isMatchedEdit, false);
  });
});

describe('EditorDocumentBridge (indentation of the pasted change)', () => {
  const expected = ['    /// <summary>', '    /// Gets the name.', '    /// </summary>'].join('\n');
  const lost = ['/// <summary>', '    /// Gets the name.', '    /// </summary>'];
  const file = 'C:/Dev/Test.cs';

  /** A document whose lines from line 114 on are the given ones, shown in an editor that records its edits. */
  function shownDocument(lines: string[]) {
    const all = [...Array(114).fill('// above'), ...lines];
    const document = { uri: vscode.Uri.file(file), fileName: file, lineCount: all.length, lineAt: (i: number) => ({ text: all[i] }), getText: () => all.join('\n') } as unknown as vscode.TextDocument;
    const edits: { range: vscode.Range; text: string; undoStopBefore?: boolean }[] = [];
    const editor = {
      document,
      edit: async (build: (b: { replace: (r: vscode.Range, t: string) => void }) => void, options?: { undoStopBefore: boolean }) => {
        build({ replace: (range, text) => edits.push({ range, text, undoStopBefore: options?.undoStopBefore }) });
        return true;
      }
    };
    stub(vscode.window, 'visibleTextEditors', [editor]);
    return { document, edits };
  }

  function arm(settings: Record<string, unknown> = {}) {
    stubSettings(settings);
    const sm = new MutationStateMachine();
    sm.arm({ mutationId: 'mut-indent', filePath: file, action: 'ReplaceBlock', expectedPayload: expected });
    return { sm, on: registerBridge(sm) };
  }

  const settle = () => new Promise((resolve) => setImmediate(resolve));

  it('a paste whose first line lost its indent counts, and gets the armed indent back in the paste\'s undo step', async () => {
    const { sm, on } = arm();
    const { document, edits } = shownDocument(lost);
    on.change(change(document, new vscode.Range(114, 0, 116, 18), lost.join('\n')));
    await settle();
    assert.equal(sm.isMatchedEdit, true);
    assert.equal(edits.length, 1);
    assert.deepEqual([edits[0].range.start.line, edits[0].range.start.character, edits[0].range.end.character], [114, 0, 0]);
    assert.equal(edits[0].text, '    ');
    assert.equal(edits[0].undoStopBefore, false);
  });

  it('a paste with edited code is the user\'s: nothing is re-indented', async () => {
    const { on } = arm();
    const edited = ['/// <summary>', '    /// Gets another name.', '    /// </summary>'];
    const { document, edits } = shownDocument(edited);
    on.change(change(document, new vscode.Range(114, 0, 116, 18), edited.join('\n')));
    await settle();
    assert.equal(edits.length, 0);
  });

  it('nothing is re-indented when the user formats on paste', async () => {
    const { on } = arm({ formatOnPaste: true });
    const { document, edits } = shownDocument(lost);
    on.change(change(document, new vscode.Range(114, 0, 116, 18), lost.join('\n')));
    await settle();
    assert.equal(edits.length, 0);
  });

  it('lines typed over since the paste are left alone', async () => {
    const { on } = arm();
    const { document, edits } = shownDocument(['/// <summary> typed', ...lost.slice(1)]);
    on.change(change(document, new vscode.Range(114, 0, 116, 18), lost.join('\n')));
    await settle();
    assert.equal(edits.length, 0);
  });

  it('a correct paste is not touched', async () => {
    const { on } = arm();
    const { document, edits } = shownDocument(expected.split('\n'));
    on.change(change(document, new vscode.Range(114, 0, 116, 18), expected.replace(/\n/g, '\r\n')));
    await settle();
    assert.equal(edits.length, 0);
  });
});

describe('EditorDocumentBridge (paste over the armed change)', () => {
  const armed = ['    /// <summary>', '    /// Gets the name.', '    /// </summary>'].join('\n');
  const file = 'C:/Dev/Test.cs';

  /** Registers a bridge with the paste-provider API stubbed; returns the provider it registered. */
  function armWithPasteProvider() {
    let provider: any;
    stub(mockVscode.languages, 'registerDocumentPasteEditProvider', (_s: unknown, p: unknown) => { provider = p; return { dispose: () => {} }; });
    stubSettings({});
    const sm = new MutationStateMachine();
    sm.arm({ mutationId: 'mut-paste', filePath: file, action: 'ReplaceBlock', expectedPayload: armed });
    registerBridge(sm);
    lastBridge!.setArmedRange(new vscode.Range(114, 0, 116, 18));
    return provider;
  }

  const paste = (provider: any, path: string, range: vscode.Range, clipboard: string) => provider.provideDocumentPasteEdits(
    { uri: vscode.Uri.file(path), fileName: path },
    [range],
    { get: (mime: string) => (mime === 'text/plain' ? { asString: async () => clipboard } : undefined) });

  it('inserts the armed text when the clipboard holds the change unindented', async () => {
    const provider = armWithPasteProvider();
    const edits = await paste(provider, file, new vscode.Range(114, 0, 116, 18), ['/// <summary>', '    /// Gets the name.', '    /// </summary>'].join('\n'));
    assert.equal(edits?.length, 1);
    assert.equal(edits[0].insertText, armed);
  });

  it('pastes as usual when the clipboard holds the armed text already, other text, or the paste is elsewhere', async () => {
    const provider = armWithPasteProvider();
    assert.equal(await paste(provider, file, new vscode.Range(114, 0, 116, 18), armed), undefined);
    assert.equal(await paste(provider, file, new vscode.Range(114, 0, 116, 18), 'copied by the user'), undefined);
    assert.equal(await paste(provider, file, new vscode.Range(40, 0, 40, 0), '/// <summary>\n    /// Gets the name.\n    /// </summary>'), undefined);
    assert.equal(await paste(provider, 'C:/Dev/Other.cs', new vscode.Range(114, 0, 116, 18), '/// <summary>\n    /// Gets the name.\n    /// </summary>'), undefined);
  });
});
