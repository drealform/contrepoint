import './setup';
import { describe, it, afterEach } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import fs = require('fs'); // real module object: a namespace import is a getter-only copy and cannot be stubbed

import { applyMutationDirectly, locateAndPrepareMutation } from '../commands/editorCommands';
import { saveDroppedEdit } from '../commands/editorDirectApply';
import { EditTicket } from '../commands/editQueue';
import { LocateMutationPayload } from '../ipc/types';
import { mutationTracker } from '../tracking/mutationTracker';
import { createMockDocument, createMockSnapshot } from './mockDocument';
import { stub, stubCommands } from './stubs';
import { assertFileUnchanged, assertNoDrift } from '../core/driftValidator';
import { BaselineComparison } from '../core/baselineDiff';

const FILE = '/workspace/src/A.ts';
const BASELINE = 'class A {\n  first() {\n    return 1;\n  }\n\n  second() {\n    return 2;\n  }\n}';

type EditableState = { text: string; dirty: boolean; saves: number; edits: number };

/**
 * A document whose text the editor's edits change, which saves and tracks unsaved state like VS Code.
 * `refuseSave` runs in place of a save, which then fails.
 */
function editableDocument(text: string, dirty = false, refuseSave?: (state: EditableState) => void, onSave?: (state: EditableState) => void) {
  const state: EditableState = { text, dirty, saves: 0, edits: 0 };
  const doc = new Proxy({} as vscode.TextDocument, {
    get: (_target, prop) => {
      if (prop === 'isDirty') return state.dirty;
      if (prop === 'save') {
        return async () => {
          state.saves++;
          if (refuseSave) { refuseSave(state); return false; }
          onSave?.(state);
          state.dirty = false;
          return true;
        };
      }
      return (createMockDocument(state.text, FILE) as any)[prop];
    }
  });
  const editor = {
    document: doc,
    viewColumn: 1,
    selection: undefined as unknown,
    revealRange: () => {},
    setDecorations: () => {},
    edit: async (build: (b: { replace: (r: vscode.Range, t: string) => void }) => void) => {
      build({
        replace: (range, replacement) => {
          const from = doc.offsetAt(range.start);
          const to = doc.offsetAt(range.end);
          state.text = state.text.slice(0, from) + replacement + state.text.slice(to);
          state.dirty = true;
          state.edits++;
        }
      });
      return true;
    }
  };
  stub(vscode.window, 'visibleTextEditors', []);
  stub(vscode.workspace, 'openTextDocument', async () => doc);
  stub(vscode.window, 'showTextDocument', async () => editor);
  return { doc, state };
}

const replaceReturn2 = (baselineText?: string | null): LocateMutationPayload => ({
  mutationId: 'mut-baseline-1', filePath: 'src/A.ts', action: 'ReplaceBlock', targetSymbol: 'second',
  anchor: 'return 2;', expectedReplacement: 'return 20;', baselineText
});

describe('change baseline: manual locate', () => {
  afterEach(() => mutationTracker.disarm());

  it('refuses to stage a change whose target line was edited after it was generated', async () => {
    stub(fs, 'existsSync', () => true);
    let clipboardWrites = 0;
    stub(vscode.env.clipboard, 'writeText', async () => { clipboardWrites++; });
    editableDocument(BASELINE.replace('return 2;', 'return 2; // user'));

    await assert.rejects(locateAndPrepareMutation(replaceReturn2(BASELINE)), /Conflict/);
    assert.equal(clipboardWrites, 0);
    assert.equal(mutationTracker.currentTarget, null);
  });

  it('arms an unchanged target with the baseline as it will be after the paste', async () => {
    stub(fs, 'existsSync', () => true);
    stub(vscode.env.clipboard, 'writeText', async () => undefined);
    editableDocument(BASELINE.replace('return 1;', 'return 1; // user edit elsewhere'));

    await locateAndPrepareMutation(replaceReturn2(BASELINE));

    assert.equal(mutationTracker.currentTarget?.nextBaselineText, BASELINE.replace('    return 2;', '    return 20;'));
  });

  it('warns that edits cannot be checked when the change carries no baseline', async () => {
    stub(fs, 'existsSync', () => true);
    stub(vscode.env.clipboard, 'writeText', async () => undefined);
    const warnings: string[] = [];
    stub(vscode.window, 'showWarningMessage', async (message: string) => { warnings.push(message); return undefined; });
    editableDocument(BASELINE);

    await locateAndPrepareMutation(replaceReturn2(undefined));

    assert.ok(warnings.some((w) => w.includes('cannot check')), warnings.join(' | '));
    assert.equal(mutationTracker.currentTarget?.nextBaselineText, undefined);
  });

  it('refuses to offer deleting a file edited after the change was generated', async () => {
    stub(fs, 'existsSync', () => true);
    stub(fs, 'readFileSync', () => BASELINE + '\n// user');
    editableDocument(BASELINE + '\n// user');
    await assert.rejects(
      locateAndPrepareMutation({ mutationId: 'mut-del-file', filePath: 'src/A.ts', action: 'DeleteFile', anchor: '', baselineText: BASELINE }),
      /Conflict: 'A.ts'/);
  });

  it('rechecks disk before trashing a file after confirmation', { timeout: 2000 }, async () => {
    stub(fs, 'existsSync', () => true);
    let diskText = BASELINE;
    stub(fs, 'readFileSync', () => diskText);
    stubCommands(() => undefined);
    let deletes = 0;
    stub(vscode.workspace.fs, 'delete', async () => { deletes++; });
    const error = new Promise<string>((resolve) => {
      stub(vscode.window, 'showErrorMessage', async (message: string) => { resolve(message); return undefined; });
    });
    stub(vscode.window, 'showWarningMessage', async () => {
      diskText += '\n// saved after the confirmation opened';
      return 'Move to Trash';
    });
    editableDocument(BASELINE);

    await locateAndPrepareMutation({ mutationId: 'mut-del-file', filePath: 'src/A.ts', action: 'DeleteFile', anchor: '' });

    assert.match(await error, /Conflict/);
    assert.equal(deletes, 0);
  });
});

describe('change baseline: direct apply', () => {
  afterEach(() => mutationTracker.disarm());

  it('applies nothing when locating outlasts the time limit', async () => {
    stub(fs, 'existsSync', () => false);
    const { state } = editableDocument(BASELINE);
    let clock = 0;
    const ticket = new EditTicket(1000, () => clock);
    stubCommands(() => { clock = 5000; return undefined; }); // the language server answers late

    const result = await applyMutationDirectly(replaceReturn2(BASELINE), ticket);

    assert.equal(result.failureStage, 'TimeLimit');
    assert.equal(result.wasReverted, false);
    assert.deepEqual([state.edits, state.saves], [0, 0]);
    assert.equal(mutationTracker.currentTarget, null);
  });

  /** The change the next queued command armed: an expired apply must leave it armed. */
  const armNext = () => mutationTracker.armFromPayload(
    { mutationId: 'mut-next', filePath: FILE, action: 'ReplaceBlock', anchor: 'return 1;' }, FILE, 'return 10;');

  it('an apply that starts past its time limit leaves the armed change and the editor alone', async () => {
    stub(fs, 'existsSync', () => false);
    const { state } = editableDocument(BASELINE);
    let shows = 0;
    stub(vscode.window, 'showTextDocument', async () => { shows++; return undefined; });
    armNext();

    const result = await applyMutationDirectly(replaceReturn2(BASELINE), new EditTicket(1000, () => 5000));

    assert.equal(result.failureStage, 'TimeLimit');
    assert.equal(mutationTracker.currentTarget?.mutationId, 'mut-next');
    assert.deepEqual([shows, state.edits, state.saves], [0, 0, 0]);
  });

  it('an apply whose time limit passes while the file opens neither shows nor reloads it', async () => {
    stub(fs, 'existsSync', () => true);
    stub(fs, 'readFileSync', () => BASELINE + '\n// changed on disk'); // a stale buffer the apply would reload
    const { doc, state } = editableDocument(BASELINE);
    let clock = 0;
    let shows = 0;
    const commands: string[] = [];
    stubCommands((command) => { commands.push(command); return undefined; });
    stub(vscode.workspace, 'openTextDocument', async () => { clock = 5000; armNext(); return doc; });
    stub(vscode.window, 'showTextDocument', async () => { shows++; return undefined; });

    const result = await applyMutationDirectly(replaceReturn2(BASELINE), new EditTicket(1000, () => clock));

    assert.equal(result.failureStage, 'TimeLimit');
    assert.equal(mutationTracker.currentTarget?.mutationId, 'mut-next');
    assert.deepEqual([shows, state.edits, state.saves], [0, 0, 0]);
    assert.deepEqual(commands, []);
  });

  it('an apply whose time limit passes while it reloads a stale buffer does not go on to revert it', async () => {
    stub(fs, 'existsSync', () => true);
    stub(fs, 'readFileSync', () => BASELINE + '\n// changed on disk');
    editableDocument(BASELINE);
    const editor = await (vscode.window.showTextDocument as any)();
    const edit = editor.edit;
    let clock = 0;
    editor.edit = async (build: any) => { const done = await edit(build); clock = 5000; return done; };
    const commands: string[] = [];
    stubCommands((command) => { commands.push(command); return undefined; });

    const result = await applyMutationDirectly(replaceReturn2(BASELINE), new EditTicket(1000, () => clock));

    assert.equal(result.failureStage, 'TimeLimit');
    assert.deepEqual(commands, []);
  });

  it('arms nothing when locating outlasts the time limit', async () => {
    stub(fs, 'existsSync', () => true);
    let clipboardWrites = 0;
    stub(vscode.env.clipboard, 'writeText', async () => { clipboardWrites++; });
    editableDocument(BASELINE);
    let clock = 0;
    stubCommands(() => { clock = 5000; return undefined; });

    await assert.rejects(locateAndPrepareMutation(replaceReturn2(BASELINE), new EditTicket(1000, () => clock)), /took longer than/);

    assert.equal(clipboardWrites, 0);
    assert.equal(mutationTracker.currentTarget, null);
  });

  it('a locate that runs out of time while arming shows no warning', async () => {
    stub(fs, 'existsSync', () => true);
    const warnings: string[] = [];
    stub(vscode.window, 'showWarningMessage', async (message: string) => { warnings.push(message); return undefined; });
    editableDocument(BASELINE);
    let clock = 0;
    stubCommands(() => { clock = 5000; return undefined; });

    // No baseline: the "cannot check for edits" warning would fire once the time limit allowed it.
    await assert.rejects(locateAndPrepareMutation(replaceReturn2(null), new EditTicket(1000, () => clock)), /took longer than/);

    assert.deepEqual(warnings, []);
  });

  it('a locate without a baseline shows the warning once it has committed', async () => {
    stub(fs, 'existsSync', () => true);
    const warnings: string[] = [];
    stub(vscode.window, 'showWarningMessage', async (message: string) => { warnings.push(message); return undefined; });
    editableDocument(BASELINE);
    stubCommands(() => undefined);

    await locateAndPrepareMutation(replaceReturn2(null), new EditTicket(1000, () => 0));

    assert.equal(warnings.length, 1);
    assert.match(warnings[0], /cannot check/);
  });

  it('a locate that starts past its time limit neither shows the file nor arms anything', async () => {
    stub(fs, 'existsSync', () => true);
    editableDocument(BASELINE);
    let shows = 0;
    stub(vscode.window, 'showTextDocument', async () => { shows++; return undefined; });

    await assert.rejects(locateAndPrepareMutation(replaceReturn2(BASELINE), new EditTicket(1000, () => 5000)), /took longer than/);

    assert.equal(shows, 0);
    assert.equal(mutationTracker.currentTarget, null);
  });

  it('refuses a file with unsaved changes without editing or saving it', async () => {
    stub(fs, 'existsSync', () => false);
    const { state } = editableDocument(BASELINE, true);

    const result = await applyMutationDirectly(replaceReturn2(BASELINE));

    assert.equal(result.success, false);
    assert.equal(result.failureStage, 'UnsavedChanges');
    assert.deepEqual([state.edits, state.saves], [0, 0]);
  });

  it('refuses a target edited after the change was generated, leaving the file as it is', async () => {
    stub(fs, 'existsSync', () => false);
    const { state } = editableDocument(BASELINE.replace('return 2;', 'return 2; // user'));

    const result = await applyMutationDirectly(replaceReturn2(BASELINE));

    assert.equal(result.failureStage, 'Drift');
    assert.match(result.reason ?? '', /Conflict/);
    assert.equal(state.edits, 0);
  });

  it('applies an unchanged target and returns the baseline with the edit, without the user edits elsewhere', async () => {
    stub(fs, 'existsSync', () => false);
    stubCommands(() => undefined);
    const { state } = editableDocument(BASELINE.replace('return 1;', 'return 1; // saved user edit'));

    const result = await applyMutationDirectly(replaceReturn2(BASELINE));

    assert.equal(result.success, true, result.reason ?? '');
    assert.equal(state.saves, 1);
    assert.equal(result.nextBaselineText, BASELINE.replace('    return 2;', '    return 20;'));
  });

  it('without a baseline returns the saved file text as the next baseline', async () => {
    stub(fs, 'existsSync', () => false);
    stubCommands(() => undefined);
    const { state } = editableDocument(BASELINE);

    const result = await applyMutationDirectly(replaceReturn2(null));

    assert.equal(result.success, true, result.reason ?? '');
    assert.equal(result.nextBaselineText, state.text);
  });

  /** Text arriving in the buffer during one of the apply's waits, as when the user types or another extension edits. */
  const typeMeanwhile = (state: EditableState) => { state.text += '\n// typed meanwhile'; state.dirty = true; };

  it('applies nothing when the buffer changes while the target is being located', async () => {
    stub(fs, 'existsSync', () => false);
    const { state } = editableDocument(BASELINE);
    let typed = false;
    stubCommands(() => { if (!typed) { typed = true; typeMeanwhile(state); } return undefined; });

    const result = await applyMutationDirectly(replaceReturn2(BASELINE));

    assert.equal(result.failureStage, 'Drift');
    assert.deepEqual([state.edits, state.saves], [0, 0]);
    assert.equal(state.text, BASELINE + '\n// typed meanwhile');
  });

  it('does not save a buffer that changed after the edit was verified', async () => {
    stub(fs, 'existsSync', () => false);
    const { state } = editableDocument(BASELINE);
    let typed = false;
    stubCommands(() => { if (state.edits === 1 && !typed) { typed = true; typeMeanwhile(state); } return undefined; });

    const result = await applyMutationDirectly(replaceReturn2(BASELINE));

    assert.equal(result.success, false);
    assert.equal(result.failureStage, 'UnsavedChanges');
    assert.equal(result.wasReverted, false);
    assert.equal(state.saves, 0);
    assert.equal(state.text, BASELINE.replace('    return 2;', '    return 20;') + '\n// typed meanwhile'); // both kept
    assert.equal(mutationTracker.currentTarget, null);
  });

  it('reverts a refused save only while the buffer still holds the applied text', async () => {
    stub(fs, 'existsSync', () => false);

    for (const typedDuringSave of [false, true]) {
      const { state } = editableDocument(BASELINE, false, typedDuringSave ? typeMeanwhile : () => undefined);
      let reverts = 0;
      stubCommands((command) => {
        if (command !== 'workbench.action.files.revert') return undefined;
        reverts++;
        state.text = BASELINE;
        state.dirty = false;
        return undefined;
      });

      const result = await applyMutationDirectly(replaceReturn2(BASELINE));

      assert.equal(result.success, false);
      assert.equal(result.wasReverted, !typedDuringSave);
      assert.equal(result.failureStage, typedDuringSave ? 'Revert' : 'Persist');
      assert.equal(reverts, typedDuringSave ? 0 : 1);
      assert.equal(state.text.includes('// typed meanwhile'), typedDuringSave); // never reverted away
    }
  });

  it('reports a change a save took back out as not applied, without arming or undoing anything', async () => {
    stub(fs, 'existsSync', () => false);
    stubCommands(() => undefined);
    const { state } = editableDocument(BASELINE, false, undefined, (s) => { s.text = BASELINE; });

    const result = await applyMutationDirectly(replaceReturn2(BASELINE));

    assert.equal(result.success, false);
    assert.equal(result.failureStage, 'Persist');
    assert.equal(result.wasReverted, true);
    assert.equal(result.nextBaselineText, undefined);
    assert.equal(state.saves, 1);
    assert.equal(mutationTracker.currentTarget, null);
  });

  it('a save that only reformats the edited text still applies the change', async () => {
    stub(fs, 'existsSync', () => false);
    stubCommands(() => undefined);
    editableDocument(BASELINE, false, undefined, (s) => { s.text = s.text.replace('    return 20;', '      return 20;'); });

    const result = await applyMutationDirectly(replaceReturn2(BASELINE));

    assert.equal(result.success, true, result.reason ?? '');
    assert.equal(result.nextBaselineText, BASELINE.replace('    return 2;', '    return 20;'));
  });

  it('reports a save that took the change back out and also changed something else as not applied', async () => {
    stub(fs, 'existsSync', () => false);
    stubCommands(() => undefined);
    const { state } = editableDocument(BASELINE, false, undefined, (s) => { s.text = '// formatted\n' + BASELINE; });

    const result = await applyMutationDirectly(replaceReturn2(BASELINE));

    assert.equal(result.success, false);
    assert.equal(result.failureStage, 'Persist');
    assert.equal(result.wasReverted, false); // the file is not the original: the hook changed more
    assert.equal(result.nextBaselineText, undefined);
    assert.equal(state.saves, 1);
  });

  it('CreateFile reports the written file as created when the editor cannot show it', async () => {
    stub(vscode.window, 'visibleTextEditors', []);
    stub(fs, 'existsSync', () => false);
    stub(vscode.workspace.fs, 'createDirectory', async () => undefined);
    let writes = 0;
    stub(vscode.workspace.fs, 'writeFile', async () => { writes++; });
    stub(vscode.workspace, 'openTextDocument', async () => { throw new Error('editor unavailable'); });

    const result = await applyMutationDirectly(
      { mutationId: 'mut-create-shown', filePath: 'src/New.ts', action: 'CreateFile', anchor: '', expectedReplacement: 'export {};' });

    assert.equal(result.success, true, result.reason ?? '');
    assert.equal(result.nextBaselineText, 'export {};');
    assert.equal(writes, 1);
  });

  it('CreateFile refuses to overwrite an existing file with content it was not made from', async () => {
    stub(vscode.window, 'visibleTextEditors', []);
    stub(fs, 'existsSync', () => true);
    stub(fs, 'readFileSync', () => 'export const userCode = 1;');
    let writes = 0;
    stub(vscode.workspace.fs, 'writeFile', async () => { writes++; });
    const create = (baselineText?: string | null): LocateMutationPayload =>
      ({ mutationId: 'mut-create', filePath: 'src/New.ts', action: 'CreateFile', anchor: '', expectedReplacement: 'export {};', baselineText });

    assert.equal((await applyMutationDirectly(create(undefined))).failureStage, 'Drift');
    assert.equal((await applyMutationDirectly(create('export const older = 0;'))).failureStage, 'Drift');
    assert.equal(writes, 0);
  });

  it('DeleteFile refuses a file edited after the change was generated', async () => {
    stub(vscode.window, 'visibleTextEditors', []);
    stub(fs, 'existsSync', () => true);
    stub(fs, 'readFileSync', () => BASELINE + '\n// user');
    let deletes = 0;
    stub(vscode.workspace.fs, 'delete', async () => { deletes++; });

    const result = await applyMutationDirectly({ mutationId: 'mut-del', filePath: 'src/A.ts', action: 'DeleteFile', anchor: '', baselineText: BASELINE });

    assert.equal(result.failureStage, 'Drift');
    assert.equal(deletes, 0);
  });

  it('checks fresh disk content for create and delete even while a clean editor holds the baseline', async () => {
    const { doc } = editableDocument(BASELINE);
    stub(vscode.workspace, 'textDocuments', [doc]);
    stub(fs, 'existsSync', () => true);
    stub(fs, 'readFileSync', () => BASELINE + '\n// changed on disk');
    let mutations = 0;
    stub(vscode.workspace.fs, 'writeFile', async () => { mutations++; });
    stub(vscode.workspace.fs, 'delete', async () => { mutations++; });

    for (const action of ['CreateFile', 'DeleteFile'] as const) {
      const result = await applyMutationDirectly({
        mutationId: 'mut-file', filePath: 'src/A.ts', action, anchor: '', expectedReplacement: 'export {};', baselineText: BASELINE
      });
      assert.equal(result.failureStage, 'Drift');
    }
    assert.equal(mutations, 0);
  });
});

describe('change baseline: reading files for the prompt', () => {
  // Windows paths ignore case and take either slash; Linux and macOS paths do not.
  it('returns the editor text, unsaved edits included, when the open document path differs only in case and slashes', { skip: process.platform !== 'win32' }, async () => {
    const { handleReadFilesBatch } = await import('../commands/workspaceCommands');
    stub(vscode.workspace, 'textDocuments', [{ uri: vscode.Uri.file('C:/Work/Src/A.ts'), getText: () => 'unsaved editor text' }]);
    stub(vscode.workspace.fs, 'readFile', async () => new TextEncoder().encode('disk text'));
    stub(vscode.workspace, 'workspaceFolders', [{ uri: vscode.Uri.file('C:/Work'), name: 'Work', index: 0 }]);

    const result = await handleReadFilesBatch(['c:\\work\\src\\a.ts']);

    assert.deepEqual(result.files.map((f: { content: string }) => f.content), ['unsaved editor text']);
  });

  /** A diff side from the commit view: a `git:` document whose fsPath is the real file's path. */
  const gitDocument = (fsPath: string, text: string) => ({ uri: { scheme: 'git', fsPath }, getText: () => text, isDirty: false });

  it('reads disk, not a commit diff side that shares the file path', async () => {
    const { handleReadFilesBatch } = await import('../commands/workspaceCommands');
    stub(vscode.workspace, 'textDocuments', [gitDocument('C:/Work/Src/A.ts', 'text at the parent commit')]);
    stub(vscode.workspace.fs, 'readFile', async () => new TextEncoder().encode('disk text'));
    stub(vscode.workspace, 'workspaceFolders', [{ uri: vscode.Uri.file('C:/Work'), name: 'Work', index: 0 }]);

    const result = await handleReadFilesBatch(['C:/Work/Src/A.ts']);

    assert.deepEqual(result.files.map((f: { content: string }) => f.content), ['disk text']);
  });

  it('takes the file document over a diff side loaded before it', async () => {
    const work = process.platform === 'win32' ? 'C:/Work' : '/Work'; // absolute on every OS
    const { handleReadFilesBatch } = await import('../commands/workspaceCommands');
    stub(vscode.workspace, 'textDocuments', [
      gitDocument(`${work}/Src/A.ts`, 'text at the parent commit'),
      { uri: vscode.Uri.file(`${work}/Src/A.ts`), getText: () => 'unsaved editor text', isDirty: true }
    ]);
    stub(vscode.workspace.fs, 'readFile', async () => new TextEncoder().encode('disk text'));
    stub(vscode.workspace, 'workspaceFolders', [{ uri: vscode.Uri.file(work), name: 'Work', index: 0 }]);

    const result = await handleReadFilesBatch([`${work}/Src/A.ts`]);

    assert.deepEqual(result.files.map((f: { content: string }) => f.content), ['unsaved editor text']);
  });

  it('grep searches unsaved editor text, not disk or a diff side', async () => {
    const { handleGrepSearch } = await import('../commands/workspaceCommands');
    const file = vscode.Uri.file('C:/Work/Src/A.ts');
    stub(vscode.workspace, 'findFiles', async () => [file]);
    stub(vscode.workspace, 'textDocuments', [
      gitDocument('C:/Work/Src/A.ts', 'old line\nneedle at the parent commit'),
      { uri: file, getText: () => 'first\nsecond\nneedle unsaved', isDirty: true }
    ]);
    stub(vscode.workspace.fs, 'readFile', async () => new TextEncoder().encode('needle on disk'));

    const result = await handleGrepSearch('needle');

    assert.deepEqual(result.matches, [{ file: file.fsPath, line: 3, text: 'needle unsaved' }]);
  });

  it('CreateFile does not take a diff side holding the baseline as the file', async () => {
    stub(vscode.window, 'visibleTextEditors', []);
    stub(vscode.workspace, 'textDocuments', [gitDocument('/workspace/src/New.ts', 'export const old = 0;')]);
    stub(fs, 'existsSync', () => true);
    stub(fs, 'readFileSync', () => 'export const userCode = 1;');
    let writes = 0;
    stub(vscode.workspace.fs, 'writeFile', async () => { writes++; });

    const result = await applyMutationDirectly({
      mutationId: 'mut-create-diff', filePath: 'src/New.ts', action: 'CreateFile', anchor: '',
      expectedReplacement: 'export {};', baselineText: 'export const old = 0;'
    });

    assert.equal(result.failureStage, 'Drift');
    assert.equal(writes, 0);
  });
});

describe('change baseline: protect exact target text', () => {
  const doc = (text: string, path = FILE, languageId = 'typescript') => createMockSnapshot(text, path, languageId);
  const replace = (baselineText: string, targetSymbol = 'second') => ({ action: 'ReplaceSymbol', targetSymbol, baselineText });

  it('refuses a target the formatter re-indented, re-spaced and re-wrapped', () => {
    const formatted = 'class A {\n    first() {\n        return 1;\n    }\n\n    second()\n    {\n        return  2 ;\n    }\n}';
    assert.throws(() => assertNoDrift(doc(formatted), new vscode.Range(5, 0, 8, 5), replace(BASELINE)), /Conflict/);
  });

  it('refuses an added blank line inside the target', () => {
    const live = BASELINE.replace('  second() {\n', '  second() {\n\n');
    assert.throws(() => assertNoDrift(doc(live), new vscode.Range(5, 0, 8, 3), replace(BASELINE)), /Conflict/);
  });

  it('still refuses edits that only look like formatting: joined tokens and changed quotes', () => {
    const base = 'run() {\n  return x;\n}';
    assert.throws(() => assertNoDrift(doc('run() {\n  returnx;\n}'), new vscode.Range(0, 0, 2, 1), replace(base, 'run')), /Conflict/);
    const quoted = "run() {\n  return 'a';\n}";
    assert.throws(() => assertNoDrift(doc('run() {\n  return "a";\n}'), new vscode.Range(0, 0, 2, 1), replace(quoted, 'run')), /Conflict/);
  });

  it('preserves indentation and blank lines in the target', () => {
    const base = 'def run():\n    if ok:\n        a()\n    b()\n';
    const reindented = 'def run():\n    if ok:\n        a()\n        b()\n';
    assert.throws(() => assertNoDrift(doc(reindented, '/w/run.py', 'python'), new vscode.Range(0, 0, 3, 11), replace(base, 'run')), /Conflict/);
    const spaced = 'def run():\n\n    if ok:\n        a()\n    b()\n';
    assert.throws(() => assertNoDrift(doc(spaced, '/w/run.py', 'python'), new vscode.Range(0, 0, 4, 7), replace(base, 'run')), /Conflict/);
  });

  it('format-on-save inside the next target triggers a conflict', () => {
    // The baseline after the paste is computed at locate, before the formatter rewrites the pasted code on save.
    const afterPaste = new BaselineComparison(BASELINE, BASELINE)
      .applyEdit({ line: 5, character: 0 }, { line: 7, character: 3 }, '  second() { return 20; }');
    const formattedOnSave = 'class A {\n  first() {\n    return 1;\n  }\n\n  second() {\n    return 20;\n  }\n}';
    assert.throws(() => assertNoDrift(doc(formattedOnSave), new vscode.Range(5, 0, 7, 3), replace(afterPaste)), /Conflict/);
  });

  it('keeps formatting changes elsewhere out of the next baseline', () => {
    const live = BASELINE.replace('  first() {', '  first()\n  {');
    assert.doesNotThrow(() => assertNoDrift(doc(live), new vscode.Range(6, 0, 8, 3), replace(BASELINE)));
    const next = new BaselineComparison(BASELINE, live).applyEdit({ line: 7, character: 4 }, { line: 7, character: 13 }, 'return 20;');
    assert.equal(next, BASELINE.replace('return 2;', 'return 20;'));
  });

  it('rejects whitespace inside a string for both range and whole-file checks', () => {
    const baselineText = 'const label = "a b";';
    const live = 'const label = "a  b";';
    assert.throws(() => assertNoDrift(doc(live), new vscode.Range(0, 0, 0, live.length), replace(baselineText)), /Conflict/);
    assert.throws(() => assertFileUnchanged(live, { action: 'DeleteFile', baselineText }, 'A.ts'), /Conflict/);
  });
});

describe('saveDroppedEdit', () => {
  const original = "import { a } from './a';\nconst label = 'old label';\nrun(label);\n";
  const edited = original.replace("'old label'", "'new label'");

  it('is true when the replaced lines are back and the written ones gone, whatever else the save changed', () => {
    assert.equal(saveDroppedEdit(original, edited, '// header\n' + original), true);
  });

  it('is false when a formatter only rewrote the new lines', () => {
    assert.equal(saveDroppedEdit(original, edited, edited.replace("'new label'", '"new label"')), false);
  });

  it('is false when a hook brought the old lines back next to the new ones', () => {
    // The exact old line, next to the new one that is still there.
    const both = edited.replace('run(label);', "const label = 'old label';\nrun(label);");
    assert.ok(both.includes("const label = 'old label';") && both.includes("const label = 'new label';"));
    assert.equal(saveDroppedEdit(original, edited, both), false);
  });

  it('is true when a deleted line comes back', () => {
    const deleted = original.replace("const label = 'old label';\n", '');
    assert.equal(saveDroppedEdit(original, deleted, '// header\n' + original), true);
  });

  it('a short change counts with the lines around it, and with none only the whole file tells', () => {
    const short = 'x = 1;\ny = 2;\n';
    const changed = short.replace('x = 1;', 'x = 3;');
    assert.equal(saveDroppedEdit(short, changed, '// c\n' + short), true); // with 'y = 2;' it is long enough

    const alone = 'a();';
    assert.equal(saveDroppedEdit(alone, 'b();', '// c\na();'), false);
    assert.equal(saveDroppedEdit(alone, 'b();', alone), true);
  });

  it('is true when a short change was taken back out and a comment added (the lines around it count too)', () => {
    const text = 'function f() {\n  a();\n}\n';
    const changed = text.replace('a();', 'b();');
    assert.equal(saveDroppedEdit(text, changed, '// note\n' + text), true);
    assert.equal(saveDroppedEdit(text, changed, '// note\n' + changed), false);
  });

  it('is true when the original came back with its quotes reformatted', () => {
    const reformatted = original.replace("'old label'", '"old label"');
    assert.equal(saveDroppedEdit(original, edited, '// header\n' + reformatted), true);
  });

  it('is false for an edit that saved as written', () => {
    assert.equal(saveDroppedEdit(original, edited, edited), false);
  });
});
