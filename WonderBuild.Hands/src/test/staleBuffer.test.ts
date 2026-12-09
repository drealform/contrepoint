import './setup';
import { describe, it, afterEach } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import { reloadIfStaleOnDisk } from '../commands/editorCommands';
import { tryReadDiskText } from '../commands/editorShared';
import { stubCommands } from './stubs';

/** Minimal editor whose buffer tracks dirty state like VS Code: edits dirty it, revert reloads disk text and cleans it. */
function editorFor(filePath: string, initialText: string, initiallyDirty: boolean) {
  const state = { text: initialText, dirty: initiallyDirty, edits: 0, reverts: 0 };
  const document = {
    uri: vscode.Uri.file(filePath),
    fileName: filePath,
    eol: vscode.EndOfLine.LF,
    get isDirty() { return state.dirty; },
    get lineCount() { return state.text.split('\n').length; },
    lineAt: (line: number) => ({ range: new vscode.Range(line, 0, line, state.text.split('\n')[line].length) }),
    getText: () => state.text
  } as unknown as vscode.TextDocument;
  const editor = {
    document,
    edit: async (build: (b: { replace: (r: vscode.Range, t: string) => void }) => void) => {
      build({ replace: (_r, t) => { state.text = t; state.dirty = true; state.edits++; } });
      return true;
    }
  } as unknown as vscode.TextEditor;
  stubCommands((command: string) => {
    if (command === 'workbench.action.files.revert' && state.dirty) {
      state.text = fs.readFileSync(filePath, 'utf8').replace(/\r\n/g, '\n');
      state.dirty = false;
      state.reverts++;
    }
  });
  return { editor, state };
}

describe('reloadIfStaleOnDisk', () => {
  const tempFile = path.join(os.tmpdir(), `wb-stale-${process.pid}.cs`);

  afterEach(() => fs.rmSync(tempFile, { force: true }));

  const cases: { name: string; disk: string; buffer: string; dirty: boolean; text: string; endsDirty: boolean; edits: number; reverts: number }[] = [
    {
      name: 'leaves a clean buffer that matches disk (ignoring CRLF and BOM) untouched',
      disk: '\uFEFFclass A\r\n{\r\n}\r\n', buffer: 'class A\n{\n}\n', dirty: false, text: 'class A\n{\n}\n', endsDirty: false, edits: 0, reverts: 0
    },
    {
      name: 'reloads a clean buffer holding old text (VS Code only reverts dirty models, so it takes the disk text first)',
      disk: 'class Reset {}\n', buffer: 'class FromPreviousRun {}\n', dirty: false, text: 'class Reset {}\n', endsDirty: false, edits: 1, reverts: 1
    },
    {
      name: 'reverts a dirty buffer whose text equals disk (e.g. a refused save restored by hot exit)',
      disk: 'class Same {}\n', buffer: 'class Same {}\n', dirty: true, text: 'class Same {}\n', endsDirty: false, edits: 0, reverts: 1
    },
    {
      name: 'leaves a dirty buffer with real unsaved changes alone',
      disk: 'class Disk {}\n', buffer: 'class Unsaved {}\n', dirty: true, text: 'class Unsaved {}\n', endsDirty: true, edits: 0, reverts: 0
    }
  ];

  for (const tc of cases) {
    it(tc.name, async () => {
      fs.writeFileSync(tempFile, tc.disk);
      const { editor, state } = editorFor(tempFile, tc.buffer, tc.dirty);

      assert.equal(await reloadIfStaleOnDisk(editor), true);
      assert.deepEqual(
        { text: state.text, dirty: state.dirty, edits: state.edits, reverts: state.reverts },
        { text: tc.text, dirty: tc.endsDirty, edits: tc.edits, reverts: tc.reverts }
      );
    });
  }

  it('reports a buffer that is still out of step after the reload', async () => {
    fs.writeFileSync(tempFile, 'class Reset {}\n');
    const { editor } = editorFor(tempFile, 'class Old {}\n', false);
    stubCommands(() => undefined);

    assert.equal(await reloadIfStaleOnDisk(editor), false);
  });

  it('decodes UTF-16LE and UTF-16BE BOM files without corrupting or rewriting matching buffers', async () => {
    const content = 'class Café {}\n';
    const utf16le = Buffer.concat([Buffer.from([0xFF, 0xFE]), Buffer.from(content, 'utf16le')]);
    fs.writeFileSync(tempFile, utf16le);
    assert.equal(tryReadDiskText(tempFile), content);

    const leEditor = editorFor(tempFile, content, false);
    assert.equal(await reloadIfStaleOnDisk(leEditor.editor), true);
    assert.equal(leEditor.state.edits, 0);
    assert.equal(leEditor.state.reverts, 0);

    const swapped = Buffer.from(content, 'utf16le');
    swapped.swap16();
    const utf16be = Buffer.concat([Buffer.from([0xFE, 0xFF]), swapped]);
    fs.writeFileSync(tempFile, utf16be);
    assert.equal(tryReadDiskText(tempFile), content);

    const beEditor = editorFor(tempFile, content, false);
    assert.equal(await reloadIfStaleOnDisk(beEditor.editor), true);
    assert.equal(beEditor.state.edits, 0);
    assert.equal(beEditor.state.reverts, 0);
  });

  it('treats non-UTF-8 files without a BOM as undecodable rather than overwriting the buffer with mojibake', async () => {
    // Windows-1252 "class Caf\xE9 {}\n" (invalid UTF-8 sequence)
    const win1252 = Buffer.from([0x63, 0x6C, 0x61, 0x73, 0x73, 0x20, 0x43, 0x61, 0x66, 0xE9, 0x20, 0x7B, 0x7D, 0x0A]);
    fs.writeFileSync(tempFile, win1252);

    assert.equal(tryReadDiskText(tempFile), undefined);
    const { editor, state } = editorFor(tempFile, 'class Café {}\n', false);
    assert.equal(await reloadIfStaleOnDisk(editor), true);
    assert.equal(state.text, 'class Café {}\n');
    assert.equal(state.edits, 0);
    assert.equal(state.reverts, 0);
  });
});
