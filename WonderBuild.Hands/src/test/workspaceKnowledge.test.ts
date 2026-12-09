import './setup';
import { describe, it, before, after, beforeEach, afterEach } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import * as vscode from 'vscode';
import { handleGetWorkspaceKnowledge, setHarnessFallbackHandler } from '../commands/workspaceCommands';
import { stub, stubSettings } from './stubs';

describe('workspace knowledge files', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-knowledge-'));

  before(() => {
    fs.writeFileSync(path.join(root, 'CONTREPOINT.md'), 'Always pass a CancellationToken.\r\n');
    fs.writeFileSync(path.join(root, 'agents.md'), 'Prefer records for DTOs.');
  });
  beforeEach(() => stub(vscode.workspace, 'workspaceFolders', [{ uri: vscode.Uri.file(root), name: 'ws', index: 0 }]));

  after(() => {
    fs.rmSync(root, { recursive: true, force: true });
  });

  it('sends the CONTREPOINT.md workspace rules along with agents.md, without any configuration', async () => {
    const { files } = await handleGetWorkspaceKnowledge();

    assert.deepEqual(files, [
      { relativePath: 'agents.md', content: 'Prefer records for DTOs.' },
      { relativePath: 'CONTREPOINT.md', content: 'Always pass a CancellationToken.\n' }
    ]);
  });
});

describe('workspace knowledge files in any case', () => {
  let root = '';

  beforeEach(() => {
    root = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-knowledge-case-'));
    stub(vscode.workspace, 'workspaceFolders', [{ uri: vscode.Uri.file(root), name: 'ws', index: 0 }]);
  });
  afterEach(() => fs.rmSync(root, { recursive: true, force: true }));

  it('finds them whatever their case, on every platform, and sends them under their own names', async () => {
    fs.writeFileSync(path.join(root, 'Contrepoint.md'), 'Rules.');
    fs.writeFileSync(path.join(root, 'AGENTS.md'), 'Agents.');
    fs.writeFileSync(path.join(root, 'CLAUDE.md'), 'Harness.');

    const { files } = await handleGetWorkspaceKnowledge();

    assert.deepEqual(files, [
      { relativePath: 'AGENTS.md', content: 'Agents.' },
      { relativePath: 'Contrepoint.md', content: 'Rules.' }
    ]);
  });
});

describe('workspace knowledge from an agent harness file', () => {
  let root = '';
  let reported: string[] = [];

  beforeEach(() => {
    root = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-harness-'));
    reported = [];
    setHarnessFallbackHandler((fileName) => reported.push(fileName));
    stub(vscode.workspace, 'workspaceFolders', [{ uri: vscode.Uri.file(root), name: 'ws', index: 0 }]);
  });
  afterEach(() => {
    setHarnessFallbackHandler(undefined);
    fs.rmSync(root, { recursive: true, force: true });
  });

  it('sends CLAUDE.md when the workspace has none of its own knowledge files, and reports it', async () => {
    fs.writeFileSync(path.join(root, 'CLAUDE.md'), 'Use tabs.');

    const { files } = await handleGetWorkspaceKnowledge();

    assert.deepEqual(files, [{ relativePath: 'CLAUDE.md', content: 'Use tabs.' }]);
    assert.deepEqual(reported, ['CLAUDE.md']);
  });

  it('sends only the first harness file found: CLAUDE.md before GEMINI.md', async () => {
    fs.writeFileSync(path.join(root, 'CLAUDE.md'), 'Use tabs.');
    fs.writeFileSync(path.join(root, 'GEMINI.md'), 'Use tabs too.');

    const { files } = await handleGetWorkspaceKnowledge();

    assert.deepEqual(files.map(f => f.relativePath), ['CLAUDE.md']);
  });

  it('finds a harness file whatever its case, under its own name', async () => {
    fs.writeFileSync(path.join(root, 'gemini.md'), 'Prefer early returns.');

    const { files } = await handleGetWorkspaceKnowledge();

    assert.deepEqual(files, [{ relativePath: 'gemini.md', content: 'Prefer early returns.' }]);
    assert.deepEqual(reported, ['gemini.md']);
  });

  it('leaves the harness file out when the workspace has a knowledge file of its own', async () => {
    fs.writeFileSync(path.join(root, 'agents.md'), 'Prefer records for DTOs.');
    fs.writeFileSync(path.join(root, 'CLAUDE.md'), 'Use tabs.');

    const { files } = await handleGetWorkspaceKnowledge();

    assert.deepEqual(files.map(f => f.relativePath), ['agents.md']);
    assert.deepEqual(reported, []);
  });
});

describe('workspace knowledge configured outside the root', () => {
  let parent = '';
  let root = '';
  let sibling = '';

  beforeEach(() => {
    parent = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-knowledge-parent-'));
    root = path.join(parent, 'proj');
    sibling = path.join(parent, 'proj-secrets');
    fs.mkdirSync(root);
    fs.mkdirSync(sibling);
    fs.writeFileSync(path.join(sibling, 'keys.md'), 'secret');
    fs.writeFileSync(path.join(root, 'notes.md'), 'inside');
    stub(vscode.workspace, 'workspaceFolders', [{ uri: vscode.Uri.file(root), name: 'ws', index: 0 }]);
  });
  afterEach(() => fs.rmSync(parent, { recursive: true, force: true }));

  it('does not send a configured file in a sibling folder whose name starts with the root name', async () => {
    stubSettings({ knowledgeFiles: ['../proj-secrets/keys.md', 'notes.md'] });

    const { files } = await handleGetWorkspaceKnowledge();

    assert.deepEqual(files.map(f => f.relativePath), ['notes.md']);
  });

  it('does not send a configured file that is a symlink pointing out of the root', async (t) => {
    try {
      fs.symlinkSync(path.join(sibling, 'keys.md'), path.join(root, 'link.md'), 'file');
    } catch {
      t.skip('cannot create symlinks here');
      return;
    }
    stubSettings({ knowledgeFiles: ['link.md', 'notes.md'] });

    const { files } = await handleGetWorkspaceKnowledge();

    assert.deepEqual(files.map(f => f.relativePath), ['notes.md']);
  });
});
