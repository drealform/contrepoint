import './setup';
import { describe, it, before, after, beforeEach, afterEach } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import { execFileSync } from 'child_process';
import * as vscode from 'vscode';
import {
  REPOSITORY_WARNING_OFF_KEY,
  USE_REPOSITORY_KNOWLEDGE_KEY,
  findEnclosingRepoRoot,
  initRepositoryContext,
  isStrictAncestor,
  readRepositoryKnowledge
} from '../repoContext';
import { handleGetWorkspaceKnowledge, setRepositoryKnowledgeProvider } from '../commands/workspaceCommands';
import { stub } from './stubs';

/** A workspace memento kept in memory. */
function memento(initial: Record<string, unknown> = {}): vscode.Memento {
  const values = new Map<string, unknown>(Object.entries(initial));
  return {
    keys: () => [...values.keys()],
    get: (key: string, fallback?: unknown) => (values.has(key) ? values.get(key) : fallback),
    update: async (key: string, value: unknown) => { if (value === undefined) values.delete(key); else values.set(key, value); }
  } as unknown as vscode.Memento;
}

function hasGit(): boolean {
  try {
    execFileSync('git', ['--version'], { stdio: 'ignore' });
    return true;
  } catch {
    return false;
  }
}

describe('isStrictAncestor', () => {
  it('is true only for a parent folder, whatever the case and trailing separator on Windows', () => {
    assert.equal(isStrictAncestor('C:/Dev/Repo', 'C:\\Dev\\Repo\\src\\App', 'win32'), true);
    assert.equal(isStrictAncestor('c:\\dev\\repo\\', 'C:\\Dev\\Repo\\src', 'win32'), true);
    assert.equal(isStrictAncestor('C:\\Dev\\Repo', 'C:\\Dev\\Repo', 'win32'), false);
    assert.equal(isStrictAncestor('C:\\Dev\\Repo', 'C:\\Dev\\Repository', 'win32'), false);
    assert.equal(isStrictAncestor('C:\\Dev\\Repo\\src', 'C:\\Dev\\Repo', 'win32'), false);
    assert.equal(isStrictAncestor('/home/u/repo', '/home/u/repo/src', 'linux'), true);
    assert.equal(isStrictAncestor('/home/u/Repo', '/home/u/repo/src', 'linux'), false);
  });
});

describe('repository around the workspace folder', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-repo-'));
  const sub = path.join(root, 'src', 'App');
  const git = hasGit();

  before(() => {
    fs.mkdirSync(sub, { recursive: true });
    if (git) execFileSync('git', ['init', '-q'], { cwd: root });
    fs.writeFileSync(path.join(root, 'agents.md'), 'Repository rules.');
    fs.writeFileSync(path.join(root, 'CLAUDE.md'), 'Harness rules.');
    fs.writeFileSync(path.join(root, 'README.md'), 'Not knowledge.');
    fs.writeFileSync(path.join(root, 'src', 'agents.md'), 'Between root and folder: never read.');
  });
  after(() => fs.rmSync(root, { recursive: true, force: true }));
  afterEach(() => setRepositoryKnowledgeProvider(undefined));

  it('finds the repository root above a subfolder, and none at the root or outside a repository', { skip: !git && 'git not installed' }, async () => {
    assert.equal((await findEnclosingRepoRoot(sub))?.toLowerCase(), path.resolve(root).toLowerCase());
    assert.equal(await findEnclosingRepoRoot(root), undefined);
    const outside = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-norepo-'));
    try {
      assert.equal(await findEnclosingRepoRoot(outside), undefined);
    } finally {
      fs.rmSync(outside, { recursive: true, force: true });
    }
  });

  it('finds the real root when the folder itself is a link into the repository', { skip: !git && 'git not installed' }, async () => {
    // <tmp>/ws -> <root>/src/App: two levels up from the link would leave the repository.
    const linkParent = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-link-'));
    const link = path.join(linkParent, 'ws');
    try {
      fs.symlinkSync(sub, link, 'junction');
      const found = await findEnclosingRepoRoot(link);
      assert.equal(found?.toLowerCase(), fs.realpathSync.native(root).toLowerCase());
    } finally {
      fs.rmSync(linkParent, { recursive: true, force: true });
    }
  });

  it('reads only the knowledge files at the root, labelled from the folder; a harness file only when there are none', () => {
    assert.deepEqual(readRepositoryKnowledge(root, sub), [{ relativePath: '../../agents.md', content: 'Repository rules.' }]);

    const harnessOnly = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-repo-harness-'));
    try {
      fs.writeFileSync(path.join(harnessOnly, 'CLAUDE.md'), 'Harness rules.');
      assert.deepEqual(readRepositoryKnowledge(harnessOnly, path.join(harnessOnly, 'App')),
        [{ relativePath: '../CLAUDE.md', content: 'Harness rules.' }]);
    } finally {
      fs.rmSync(harnessOnly, { recursive: true, force: true });
    }
  });

  it('adds the repository files after the folder\'s own knowledge', async () => {
    fs.writeFileSync(path.join(sub, 'agents.md'), 'Folder rules.');
    stub(vscode.workspace, 'workspaceFolders', [{ uri: vscode.Uri.file(sub), name: 'App', index: 0 }]);
    setRepositoryKnowledgeProvider((folder) => readRepositoryKnowledge(root, folder));
    try {
      const { files } = await handleGetWorkspaceKnowledge();
      assert.deepEqual(files.map((f) => f.relativePath), ['agents.md', '../../agents.md']);
    } finally {
      fs.rmSync(path.join(sub, 'agents.md'));
    }
  });

  describe('warning and opt-in', { skip: !git && 'git not installed' }, () => {
    let warnings: string[] = [];
    let answer: string | undefined;

    beforeEach(() => {
      warnings = [];
      stub(vscode.workspace, 'workspaceFolders', [{ uri: vscode.Uri.file(sub), name: 'App', index: 0 }]);
      stub(vscode.window, 'showWarningMessage', async (message: string) => { warnings.push(message); return answer; });
    });

    const knowledge = async () => (await handleGetWorkspaceKnowledge()).files.map((f) => f.relativePath);
    const settle = () => new Promise((resolve) => setTimeout(resolve, 1500));

    it('warns once when the app connects, and sends nothing from outside until the user opts in', async () => {
      answer = undefined;
      const state = memento();
      const repo = initRepositoryContext(state, () => {});

      assert.deepEqual(await knowledge(), []);
      repo.onBridgeConnected();
      await settle();
      repo.onBridgeConnected();
      await settle();

      assert.equal(warnings.length, 1);
      assert.match(warnings[0], /part of the repository/);
      assert.deepEqual(await knowledge(), []);
    });

    it('sends the root\'s knowledge files after "Use repository knowledge files"', async () => {
      answer = 'Use repository knowledge files';
      const state = memento();
      const repo = initRepositoryContext(state, () => {});

      repo.onBridgeConnected();
      await settle();

      assert.equal(state.get(USE_REPOSITORY_KNOWLEDGE_KEY), true);
      assert.deepEqual(await knowledge(), ['../../agents.md']);
    });

    it('stays quiet after "Don\'t show again"', async () => {
      const state = memento({ [REPOSITORY_WARNING_OFF_KEY]: true });
      const repo = initRepositoryContext(state, () => {});

      repo.onBridgeConnected();
      await settle();

      assert.equal(warnings.length, 0);
    });
  });
});
