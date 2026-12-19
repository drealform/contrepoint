import './setup';
import { after, afterEach, before, describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import { execFileSync } from 'child_process';
import * as vscode from 'vscode';
import { findWorkspaceFiles, GitRunner, listGitFiles, setGitRunnerForTests } from '../plugin/workspaceFiles';
import { stub } from './stubs';

function hasGit(): boolean {
  try {
    execFileSync('git', ['--version'], { stdio: 'ignore' });
    return true;
  } catch {
    return false;
  }
}

function write(file: string, text = ''): void {
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, text);
}

function git(cwd: string, ...args: string[]): void {
  execFileSync('git', ['-c', 'user.name=t', '-c', 'user.email=t@t', '-c', 'protocol.file.allow=always', ...args], { cwd, stdio: 'ignore' });
}

/** The workspace is these folders; files.exclude is this setting. */
function workspaceOf(folders: string[], filesExclude: Record<string, unknown> = {}): void {
  const workspaceFolders = folders.map((folder, index) => ({ uri: vscode.Uri.file(folder), name: path.basename(folder), index }));
  stub(vscode.workspace, 'workspaceFolders', workspaceFolders);
  stub(vscode.workspace, 'getConfiguration', (section: string) => ({
    get: (key: string, fallback: unknown) => (section === 'files' && key === 'exclude' ? filesExclude : fallback),
    inspect: () => undefined
  }));
  stub(vscode.workspace, 'getWorkspaceFolder', (uri: vscode.Uri) =>
    workspaceFolders.find((f) => uri.fsPath.toLowerCase().startsWith(f.uri.fsPath.toLowerCase() + path.sep)));
}

function relative(root: string, uris: vscode.Uri[]): string[] {
  return uris.map((uri) => path.relative(root, uri.fsPath).replace(/\\/g, '/')).sort();
}

afterEach(() => setGitRunnerForTests(undefined));

describe('git\'s list of a repository', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-gitlist-'));
  before(() => write(path.join(root, 'libs', 'Sub', '.git'), 'gitdir: elsewhere'));
  after(() => fs.rmSync(root, { recursive: true, force: true }));

  it('is the tracked files still on disk and the untracked ones git keeps, with checked-out submodules followed', async () => {
    const sub = path.join(root, 'libs', 'Sub');
    const answers: Record<string, string> = {
      [`${root}|--stage`]: ['100644 a1 0\tsrc/A.cs', '100644 a2 0\tsrc/Gone.cs', '100644 c1 1\tsrc/C.cs', '100644 c2 2\tsrc/C.cs',
        '160000 s1 0\tlibs/Sub', '160000 s2 0\tlibs/NotCheckedOut'].join('\0') + '\0',
      [`${root}|--deleted`]: 'src/Gone.cs\0',
      [`${root}|--others`]: 'src/New.cs\0nested-clone/\0',
      [`${sub}|--stage`]: '100644 d1 0\tLib.cs\0',
      [`${sub}|--deleted`]: '',
      [`${sub}|--others`]: 'Draft.cs\0'
    };
    const asked: string[] = [];
    const run: GitRunner = async (args, cwd) => {
      asked.push(`${path.relative(root, cwd) || '.'} ${args.join(' ')}`);
      return answers[`${cwd}|${args[2]}`] ?? null;
    };

    const files = await listGitFiles(root, run);

    assert.deepEqual(files?.sort(), ['libs/Sub/Draft.cs', 'libs/Sub/Lib.cs', 'src/A.cs', 'src/C.cs', 'src/New.cs']);
    assert.ok(asked.includes('. ls-files -z --others --exclude-standard'));
    assert.ok(!asked.some((a) => a.includes('NotCheckedOut')));
  });

  it('follows a submodule in a merge conflict once, though it has a record per stage', async () => {
    const sub = path.join(root, 'libs', 'Sub');
    let subListings = 0;
    const run: GitRunner = async (args, cwd) => {
      if (cwd === sub) {
        if (args[2] === '--stage') subListings++;
        return args[2] === '--stage' ? '100644 d1 0\tLib.cs\0' : '';
      }
      return args[2] === '--stage'
        ? ['100644 a1 0\tsrc/A.cs', '160000 s1 1\tlibs/Sub', '160000 s2 2\tlibs/Sub', '160000 s3 3\tlibs/Sub'].join('\0') + '\0'
        : '';
    };

    assert.deepEqual((await listGitFiles(root, run))?.sort(), ['libs/Sub/Lib.cs', 'src/A.cs']);
    assert.equal(subListings, 1);
  });

  it('is null when git cannot list the folder, or lists nothing', async () => {
    assert.equal(await listGitFiles(root, async () => null), null);
    assert.equal(await listGitFiles(root, async () => ''), null);
  });
});

describe('workspace files', () => {
  it('come from findFiles outside git, without what files.exclude hides', async () => {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-nogit-'));
    try {
      workspaceOf([root], { '**/generated': true, '**/off': false });
      setGitRunnerForTests(async () => null);
      const asked: unknown[] = [];
      stub(vscode.workspace, 'findFiles', async (include: unknown, exclude: unknown) => {
        asked.push(include, exclude);
        return [vscode.Uri.file(path.join(root, 'src', 'A.cs')), vscode.Uri.file(path.join(root, 'generated', 'B.cs')),
          vscode.Uri.file(path.join(root, 'off', 'C.cs'))];
      });

      const found = await findWorkspaceFiles('**/*.cs', '**/bin/**', 10);

      assert.deepEqual(asked, ['**/*.cs', '**/bin/**']);
      assert.deepEqual(relative(root, found), ['off/C.cs', 'src/A.cs']);
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  });

  it('are not cut short outside git when files.exclude drops files the cap counted', async () => {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-nogit-cap-'));
    try {
      workspaceOf([root], { '**/generated': true });
      setGitRunnerForTests(async () => null);
      const all = [path.join(root, 'generated', 'A.cs'), path.join(root, 'generated', 'B.cs'), path.join(root, 'src', 'C.cs')]
        .map((file) => vscode.Uri.file(file));
      const caps: unknown[] = [];
      stub(vscode.workspace, 'findFiles', async (_include: unknown, _exclude: unknown, maxResults?: number) => {
        caps.push(maxResults);
        return maxResults === undefined ? all : all.slice(0, maxResults);
      });

      const found = await findWorkspaceFiles('**/*.cs', '**/bin/**', 2);

      assert.deepEqual(relative(root, found), ['src/C.cs']);
      assert.deepEqual(caps, [2, undefined]);
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  });

  // Real git repositories take seconds: on demand only (WB_GIT_TESTS=1 npm test), as the .NET Category=Git tests.
  describe('in a git repository', { skip: process.env.WB_GIT_TESTS !== '1' || !hasGit() }, () => {
    const base = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-gitws-'));
    const root = path.join(base, 'repo');
    const library = path.join(base, 'library');

    before(() => {
      write(path.join(library, 'Lib.cs'));
      git(library, 'init', '-q');
      git(library, 'add', '.');
      git(library, 'commit', '-q', '-m', 'lib');

      write(path.join(root, '.gitignore'), '.claude/worktrees/\nbin/\n');
      write(path.join(root, 'src', 'App', 'App.csproj'));
      write(path.join(root, 'src', 'App', 'A.cs'));
      git(root, 'init', '-q');
      git(root, 'add', '.');
      git(root, 'commit', '-q', '-m', 'app');
      git(root, 'submodule', 'add', '-q', library, 'libs/library');
      git(root, 'commit', '-q', '-m', 'submodule');

      write(path.join(root, 'src', 'App', 'Untracked.cs'));
      write(path.join(root, 'src', 'App', 'bin', 'Debug', 'Out.cs'));
      write(path.join(root, 'libs', 'library', 'Draft.cs'));
      // An ignored full copy of the repository, as an agent worktree is, and a clone git does not ignore.
      write(path.join(root, '.claude', 'worktrees', 'agent-1', 'src', 'App', 'App.csproj'));
      write(path.join(root, '.claude', 'worktrees', 'agent-1', 'src', 'App', 'A.cs'));
      write(path.join(root, 'vendor', 'clone', 'V.cs'));
      git(path.join(root, 'vendor', 'clone'), 'init', '-q');
    });
    after(() => fs.rmSync(base, { recursive: true, force: true }));

    it('leave out what .gitignore ignores and untracked clones, and keep untracked files and submodules', async () => {
      workspaceOf([root]);
      stub(vscode.workspace, 'findFiles', async () => assert.fail('a git workspace is listed by git'));

      assert.deepEqual(relative(root, await findWorkspaceFiles('**/*.cs', '**/{bin,obj}/**')),
        ['libs/library/Draft.cs', 'libs/library/Lib.cs', 'src/App/A.cs', 'src/App/Untracked.cs']);
      assert.deepEqual(relative(root, await findWorkspaceFiles('**/*.csproj')), ['src/App/App.csproj']);
    });

    it('leave out what files.exclude hides, and stop at the limit', async () => {
      workspaceOf([root], { '**/libs': true });
      setGitRunnerForTests(undefined); // a fresh list for the new settings

      assert.deepEqual(relative(root, await findWorkspaceFiles('**/*.cs')), ['src/App/A.cs', 'src/App/Untracked.cs']);
      assert.equal((await findWorkspaceFiles('**/*.cs', undefined, 1)).length, 1);
    });
  });
});
