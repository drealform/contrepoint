import './setup';
import { describe, it, before, after, beforeEach } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import * as vscode from 'vscode';
import { isInsideFolder, isInsideWorkspace, resolveStrictWorkspacePath } from '../utils/pathUtils';
import { handleReadFile, handleReadFilesBatch } from '../commands/workspaceCommands';
import { stub } from './stubs';

describe('workspace guard', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-guard-'));
  const outside = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-outside-'));

  before(() => {
    fs.mkdirSync(path.join(root, 'src'));
    fs.writeFileSync(path.join(root, 'src', 'a.ts'), 'export const a = 1;');
    fs.writeFileSync(path.join(outside, 'secret.txt'), 'secret');
  });
  beforeEach(() => stub(vscode.workspace, 'workspaceFolders', [{ uri: vscode.Uri.file(root), name: 'ws', index: 0 }]));

  after(() => {
    fs.rmSync(root, { recursive: true, force: true });
    fs.rmSync(outside, { recursive: true, force: true });
  });

  it('accepts files inside the workspace, including ones that do not exist yet', () => {
    assert.ok(isInsideWorkspace(path.join(root, 'src', 'a.ts')));
    assert.ok(isInsideWorkspace(path.join(root, 'src', 'new', 'b.ts')));
  });

  it('refuses paths outside it, including ../ escapes and absolute paths elsewhere', () => {
    assert.ok(!isInsideWorkspace(path.join(outside, 'secret.txt')));
    assert.ok(!isInsideWorkspace(path.join(root, '..', path.basename(outside), 'secret.txt')));
    assert.ok(!isInsideWorkspace(root + '-sibling/x.ts'));
    assert.throws(() => resolveStrictWorkspacePath(path.join(outside, 'secret.txt')), /outside the open workspace/);
  });

  /** The editor shows one tab group with a tab for each input, for the current test. */
  const openTabs = (...inputs: unknown[]) => stub(vscode.window.tabGroups, 'all', [{ tabs: inputs.map((input) => ({ input })) }]);

  it('a file outside the workspace is allowed while it is open in an editor tab', () => {
    const file = path.join(outside, 'secret.txt');
    openTabs(new (vscode as any).TabInputText(vscode.Uri.file(file)));
    assert.doesNotThrow(() => resolveStrictWorkspacePath(file));
  });

  it('either side of an open diff tab counts as open', () => {
    const file = path.join(outside, 'secret.txt');
    const other = vscode.Uri.file(path.join(outside, 'other.txt'));
    openTabs(new (vscode as any).TabInputTextDiff(vscode.Uri.file(file), other));
    assert.doesNotThrow(() => resolveStrictWorkspacePath(file));
  });

  it('custom-editor, notebook and notebook diff tabs count as open', () => {
    const file = path.join(outside, 'secret.txt');
    const other = vscode.Uri.file(path.join(outside, 'other.txt'));
    for (const input of [
      new (vscode as any).TabInputCustom(vscode.Uri.file(file)),
      new (vscode as any).TabInputNotebook(vscode.Uri.file(file)),
      new (vscode as any).TabInputNotebookDiff(other, vscode.Uri.file(file))
    ]) {
      openTabs(input);
      assert.doesNotThrow(() => resolveStrictWorkspacePath(file));
    }
  });

  it('a document loaded in the background without a tab does not open the guard', () => {
    const file = path.join(outside, 'secret.txt');
    stub(vscode.workspace, 'textDocuments', [{ uri: vscode.Uri.file(file) }]);
    openTabs();
    assert.throws(() => resolveStrictWorkspacePath(file), /outside the open workspace/);
  });

  it('a read request for a file outside the workspace is refused', async () => {
    await assert.rejects(() => handleReadFile(path.join(outside, 'secret.txt')), /outside the open workspace/);
  });

  it('a workspace-relative path is read from the workspace folder, not from the drive root', async () => {
    // Quick Ask sends anchors as the architecture stores them: relative to the workspace ("src/a.ts").
    stub(vscode.workspace, 'fs', { readFile: async (uri: vscode.Uri) => fs.readFileSync(uri.fsPath) });
    const single = await handleReadFile('src/a.ts');
    assert.equal(single.content, 'export const a = 1;');

    const batch = await handleReadFilesBatch(['src/a.ts']);
    assert.deepEqual(batch.files, [{ filePath: 'src/a.ts', content: 'export const a = 1;' }]);
  });

  it('a relative path that escapes the workspace is still refused', async () => {
    const escape = path.join('..', path.basename(outside), 'secret.txt');
    await assert.rejects(() => handleReadFilesBatch([escape]), /outside the open workspace/);
  });
});

describe('isInsideFolder', () => {
  const parent = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-folder-'));
  const folder = path.join(parent, 'proj');

  before(() => {
    fs.mkdirSync(folder);
    fs.mkdirSync(path.join(parent, 'proj-secrets'));
  });
  after(() => fs.rmSync(parent, { recursive: true, force: true }));

  it('accepts the folder itself and paths below it, existing or not', () => {
    assert.ok(isInsideFolder(folder, folder));
    assert.ok(isInsideFolder(path.join(folder, 'a', 'b.md'), folder));
  });

  it('refuses a sibling whose name starts with the folder name, and ../ escapes', () => {
    assert.ok(!isInsideFolder(path.join(parent, 'proj-secrets', 'keys.md'), folder));
    assert.ok(!isInsideFolder(path.resolve(folder, '..', 'x.md'), folder));
  });
});
