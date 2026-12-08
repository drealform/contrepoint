import './setup';
import { describe, it, afterEach } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import fs = require('fs'); // real module object: a namespace import is a getter-only copy and cannot be stubbed

import { handleJumpAndPaste, handleNavigateAndSelect, locateAndPrepareMutation } from '../commands/editorCommands';
import { handleReadFilesBatch } from '../commands/workspaceCommands';
import { mutationTracker } from '../tracking/mutationTracker';
import { createMockDocument } from './mockDocument';
import { stub, stubCommands } from './stubs';

/** Opens `doc` in `editor` for every openTextDocument/showTextDocument call of the current test. */
function openIn(doc: vscode.TextDocument, editor: object): void {
  stub(vscode.workspace, 'openTextDocument', async () => doc);
  stub(vscode.window, 'showTextDocument', async () => editor);
}

/** An editor that records the selection it is given. */
function selectingEditor(doc?: vscode.TextDocument) {
  const seen: { selection?: vscode.Selection } = {};
  const editor = {
    document: doc,
    viewColumn: 1,
    get selection() { return seen.selection as vscode.Selection; },
    set selection(sel: vscode.Selection) { seen.selection = sel; },
    revealRange: () => {},
    setDecorations: () => {}
  };
  return { editor, seen };
}

/** Records what is staged on the clipboard. */
function captureClipboard(): { text: string } {
  const staged = { text: '' };
  stub(vscode.env.clipboard, 'writeText', async (text: string) => { staged.text = text; });
  return staged;
}

describe('editorCommands orchestration', () => {
  it('handleJumpAndPaste clamps negative and out-of-bound line numbers safely', async () => {
    const inserted: { line: number; snippet: string }[] = [];
    openIn(createMockDocument('line 1\nline 2\nline 3'), {
      edit: async (callback: (builder: any) => void) => {
        callback({ insert: (pos: vscode.Position, snippet: string) => inserted.push({ line: pos.line, snippet }) });
      }
    });

    await handleJumpAndPaste({ filePath: '/workspace/test.ts', targetLine: 999, codeSnippet: '// clamped to eof' });
    await handleJumpAndPaste({ filePath: '/workspace/test.ts', targetLine: -5, codeSnippet: '// clamped to top' });

    assert.deepEqual(inserted, [{ line: 2, snippet: '// clamped to eof' }, { line: 0, snippet: '// clamped to top' }]);
  });

  it('handleJumpAndPaste resolves a workspace-relative path inside the workspace folder', async () => {
    stub(vscode.workspace, 'workspaceFolders', [{ uri: vscode.Uri.file('/workspace'), name: 'ws', index: 0 }]);
    const opened: string[] = [];
    stub(vscode.workspace, 'openTextDocument', async (uri: vscode.Uri) => { opened.push(uri.fsPath); return createMockDocument('a'); });
    stub(vscode.window, 'showTextDocument', async () => ({ edit: async () => true }));

    await handleJumpAndPaste({ filePath: 'src/test.ts', targetLine: 1, codeSnippet: '// x' });

    assert.equal(opened.length, 1);
    assert.equal(opened[0].replace(/\\/g, '/').replace(/^[A-Za-z]:/, ''), '/workspace/src/test.ts');
  });

  it('handleNavigateAndSelect locates a normalized anchor and reports a 1-based navigatedLine', async () => {
    const doc = createMockDocument('class App {\n    public start(): void {\n        run();\n    }\n}');
    const { editor, seen } = selectingEditor();
    openIn(doc, editor);

    const res = await handleNavigateAndSelect({ filePath: '/workspace/test.ts', searchAnchor: '  public start(): void {' });

    assert.equal(res.success, true);
    assert.equal(res.navigatedLine, 2);
    assert.equal(seen.selection?.start.line, 1);
  });

  it('handleNavigateAndSelect with action resolves target range without writing clipboard or arming tracker', async () => {
    const doc = createMockDocument('class App {\n  public start(): void {\n    run();\n  }\n}', '/workspace/test.ts');
    const { editor, seen } = selectingEditor(doc);
    openIn(doc, editor);
    const staged = captureClipboard();
    staged.text = 'untouched';

    const res = await handleNavigateAndSelect({
      filePath: '/workspace/test.ts',
      action: 'ReplaceBlock',
      targetSymbol: 'start',
      searchAnchor: 'run();'
    });

    assert.equal(res.success, true);
    assert.equal(res.navigatedLine, 3);
    assert.equal(seen.selection?.start.line, 2);
    assert.equal(staged.text, 'untouched');
    assert.equal(mutationTracker.disarm('peek'), false);
  });

  it('handleNavigateAndSelect with Locate goes to a dotted symbol path through namespaces and reports a miss', async () => {
    const doc = createMockDocument('namespace Game {\n  class RunChannels {\n    void BroadcastMapGenerated(Map m) {}\n  }\n}', '/workspace/RunChannels.cs');
    const { editor, seen } = selectingEditor(doc);
    openIn(doc, editor);
    const method = { name: 'BroadcastMapGenerated(Map m)', detail: '', kind: vscode.SymbolKind.Method, range: new vscode.Range(2, 4, 2, 40), selectionRange: new vscode.Range(2, 9, 2, 30), children: [] };
    const cls = { name: 'RunChannels', detail: '', kind: vscode.SymbolKind.Class, range: new vscode.Range(1, 2, 3, 3), selectionRange: new vscode.Range(1, 8, 1, 19), children: [method] };
    const ns = { name: 'Game', detail: '', kind: vscode.SymbolKind.Namespace, range: new vscode.Range(0, 0, 4, 1), selectionRange: new vscode.Range(0, 10, 0, 14), children: [cls] };
    stubCommands((command: string) => (command === 'vscode.executeDocumentSymbolProvider' ? [ns] : undefined));

    const hit = await handleNavigateAndSelect({ filePath: '/workspace/RunChannels.cs', action: 'Locate', targetSymbol: 'RunChannels.BroadcastMapGenerated' });
    assert.equal(hit.success, true);
    assert.equal(hit.navigatedLine, 3);
    assert.equal(seen.selection?.start.character, 9);

    const miss = await handleNavigateAndSelect({ filePath: '/workspace/RunChannels.cs', action: 'Locate', targetSymbol: 'RunChannels.Missing' });
    assert.equal(miss.success, false);
    assert.match(miss.reason ?? '', /did not find 'RunChannels.Missing'/);

    const file = await handleNavigateAndSelect({ filePath: '/workspace/RunChannels.cs', action: 'Locate' });
    assert.equal(file.success, true);
    assert.equal(file.navigatedLine, 1);
  });

  it('rejects requests without their required paths', async () => {
    await assert.rejects(handleNavigateAndSelect({}));
    await assert.rejects(handleReadFilesBatch(undefined as any));
    await assert.rejects(handleReadFilesBatch('invalid-string' as any));
  });
});

describe('locateAndPrepareMutation for whole-file actions', () => {
  afterEach(() => mutationTracker.disarm('mut-replace-file-1'));

  it('CreateFile: creates missing folder and file, sets caret at (0,0), and stages clipboard', async () => {
    const written: { dir?: unknown; file?: unknown } = {};
    stub(fs, 'existsSync', () => false); // file & dir do not exist
    stub(vscode.workspace.fs, 'createDirectory', async (uri: unknown) => { written.dir = uri; });
    stub(vscode.workspace.fs, 'writeFile', async (uri: unknown) => { written.file = uri; });
    const staged = captureClipboard();
    const { editor, seen } = selectingEditor();
    openIn(createMockDocument('', '/workspace/src/NewService.ts'), editor);

    await locateAndPrepareMutation({
      mutationId: 'mut-create-1', filePath: 'src/NewService.ts', action: 'CreateFile', anchor: '', expectedReplacement: 'export class NewService {}'
    });

    assert.ok(written.dir, 'parent directory is created');
    assert.ok(written.file, 'empty file is written to disk');
    assert.equal(staged.text, 'export class NewService {}');
    assert.deepEqual([seen.selection?.start.line, seen.selection?.start.character], [0, 0]);
  });

  it('CreateFile with nothing to paste: leaves the clipboard alone', async () => {
    stub(fs, 'existsSync', () => false);
    stub(vscode.workspace.fs, 'createDirectory', async () => undefined);
    stub(vscode.workspace.fs, 'writeFile', async () => undefined);
    let writes = 0;
    stub(vscode.env.clipboard, 'writeText', async () => { writes++; });
    const { editor } = selectingEditor();
    openIn(createMockDocument('', '/workspace/src/Empty.ts'), editor);

    await locateAndPrepareMutation({ mutationId: 'mut-create-empty', filePath: 'src/Empty.ts', action: 'CreateFile', anchor: '', expectedReplacement: '  \n' });

    assert.equal(writes, 0);
  });

  it('DeleteFile: selects entire document, presents action prompt, and triggers trash delete upon confirmation', async () => {
    stub(fs, 'existsSync', () => true);
    const doc = createMockDocument('line 1\nline 2\nline 3', '/workspace/src/OldService.ts');
    stub(fs, 'readFileSync', () => doc.getText());
    const { editor, seen } = selectingEditor();
    openIn(doc, editor);
    stub(vscode.window, 'showWarningMessage', async (_prompt: string, ...choices: string[]) => {
      assert.ok(choices.includes('Move to Trash'));
      return 'Move to Trash';
    });
    let deleted!: (options: any) => void;
    const deleteCalled = new Promise<any>((resolve) => (deleted = resolve));
    stub(vscode.workspace.fs, 'delete', async (_uri: unknown, options: unknown) => deleted(options));

    await locateAndPrepareMutation({ mutationId: 'mut-del-doc-1', filePath: 'src/OldService.ts', action: 'DeleteFile', anchor: '', expectedReplacement: '' });

    assert.deepEqual([seen.selection?.start.line, seen.selection?.end.line], [0, 2]);
    // The delete runs in the prompt's continuation; wait for it rather than for a fixed delay (bounded so a regression fails, not hangs).
    const options = await Promise.race([
      deleteCalled,
      new Promise((_, reject) => setTimeout(() => reject(new Error('the file was not deleted')), 2000).unref())
    ]);
    assert.equal(options?.useTrash, true);
  });

  it('DeleteBlock: leaves the clipboard alone and says plainly that it is a delete', async () => {
    stub(fs, 'existsSync', () => true);
    let writes = 0;
    stub(vscode.env.clipboard, 'writeText', async () => { writes++; });
    const warnings: string[] = [];
    stub(vscode.window, 'showWarningMessage', async (message: string) => { warnings.push(message); return undefined; });
    const doc = createMockDocument('class A {\n  void Old() {}\n  void Keep() {}\n}', '/workspace/src/A.cs');
    const { editor } = selectingEditor(doc);
    openIn(doc, editor);

    const replaced = await locateAndPrepareMutation({
      mutationId: 'mut-delete-block-1', filePath: 'src/A.cs', action: 'DeleteBlock', targetSymbol: 'Old', anchor: 'void Old() {}', expectedReplacement: ''
    });

    // The code it deletes goes back to the Brain (Inspection Focus's Before/After).
    assert.ok(replaced?.includes('void Old() {}'));
    assert.ok(!replaced?.includes('Keep'));
    assert.equal(writes, 0);
    assert.ok(warnings.some((w) => w.includes('DELETE') && w.includes('Do not paste')));
  });

  it('ReplaceFile: selects the whole document and stages the code without re-indentation', async () => {
    stub(fs, 'existsSync', () => true);
    const staged = captureClipboard();
    const doc = createMockDocument('    // indented header\nclass Old {}\nexport {};', '/workspace/src/Old.ts');
    stub(fs, 'readFileSync', () => doc.getText());
    const { editor, seen } = selectingEditor(doc);
    openIn(doc, editor);

    const newFile = 'import { a } from "./a";\nclass New {}\nexport {};';
    const replaced = await locateAndPrepareMutation({
      mutationId: 'mut-replace-file-1', filePath: 'src/Old.ts', action: 'ReplaceFile', targetSymbol: 'Old.ts', anchor: '', expectedReplacement: newFile
    });

    assert.deepEqual([seen.selection?.start.line, seen.selection?.start.character, seen.selection?.end.line], [0, 0, 2]);
    assert.equal(staged.text, newFile);
    assert.equal(replaced, doc.getText()); // the whole old file is what it replaces
  });
});
