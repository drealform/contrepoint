import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import { EditorDocumentBridge, SAVE_AND_ADVANCE_COMMAND } from '../tracking/editorDocumentBridge';
import { MutationStateMachine } from '../tracking/mutationStateMachine';
import { MutationTracker } from '../tracking/mutationTracker';
import { MutationStatusEventPayload } from '../ipc/types';
import { stub, stubSettings } from './stubs';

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
