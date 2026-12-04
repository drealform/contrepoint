import './setup';
import { describe, it, beforeEach, afterEach } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import * as vscode from 'vscode';
import {
  HARNESS_NOTICE_DISMISSED_KEY,
  resetHarnessKnowledgeNotice,
  showHarnessKnowledgeNotice
} from '../harnessKnowledgeNotice';
import { stub } from './stubs';

/** A workspaceState that keeps what is stored in memory. */
function memento(): vscode.Memento {
  const values = new Map<string, unknown>();
  return {
    keys: () => [...values.keys()],
    get: <T>(key: string, fallback?: T) => (values.has(key) ? values.get(key) as T : fallback),
    update: async (key: string, value: unknown) => { values.set(key, value); }
  } as vscode.Memento;
}

describe('the notice that a harness file stands in for CONTREPOINT.md', () => {
  let root = '';
  let shown: string[] = [];
  let opened: string[] = [];

  function answer(choice: string | undefined): void {
    stub(vscode.window, 'showWarningMessage', async (message: string) => { shown.push(message); return choice; });
  }

  beforeEach(() => {
    root = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-notice-'));
    fs.writeFileSync(path.join(root, 'CLAUDE.md'), 'Use tabs.');
    shown = [];
    opened = [];
    resetHarnessKnowledgeNotice();
    stub(vscode.window, 'showTextDocument', async (uri: vscode.Uri) => { opened.push(uri.fsPath); return undefined; });
  });
  afterEach(() => fs.rmSync(root, { recursive: true, force: true }));

  it('names the file and says only its code conventions are used, once per session', async () => {
    answer(undefined);
    const state = memento();

    await showHarnessKnowledgeNotice('CLAUDE.md', root, state);
    await showHarnessKnowledgeNotice('CLAUDE.md', root, state);

    assert.equal(shown.length, 1);
    assert.match(shown[0], /CLAUDE\.md/);
    assert.match(shown[0], /agent harness/);
    assert.match(shown[0], /CONTREPOINT\.md/);
  });

  it('is not shown again once dismissed, in a later session either', async () => {
    answer("Don't show again");
    const state = memento();

    await showHarnessKnowledgeNotice('CLAUDE.md', root, state);
    resetHarnessKnowledgeNotice();
    await showHarnessKnowledgeNotice('CLAUDE.md', root, state);

    assert.equal(shown.length, 1);
    assert.equal(state.get(HARNESS_NOTICE_DISMISSED_KEY), true);
  });

  it('copies the harness file to CONTREPOINT.md and opens it to tune', async () => {
    answer('Create CONTREPOINT.md');

    await showHarnessKnowledgeNotice('CLAUDE.md', root, memento());

    const target = path.join(root, 'CONTREPOINT.md');
    assert.equal(fs.readFileSync(target, 'utf8'), 'Use tabs.');
    assert.deepEqual(opened, [target]);
  });

  it('never overwrites a CONTREPOINT.md that exists by then', async () => {
    answer('Create CONTREPOINT.md');
    const target = path.join(root, 'CONTREPOINT.md');
    fs.writeFileSync(target, 'My own rules.');

    await showHarnessKnowledgeNotice('CLAUDE.md', root, memento());

    assert.equal(fs.readFileSync(target, 'utf8'), 'My own rules.');
    assert.deepEqual(opened, [target]);
  });
});
