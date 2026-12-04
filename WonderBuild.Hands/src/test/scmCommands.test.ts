import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as path from 'path';
import { mockVscode } from './setup';
import { stub, stubCommands } from './stubs';
import { handleListDirtyFiles, handleSaveAll, handleShowCommitChanges } from '../commands/scmCommands';

const root = path.resolve('/repo');
const sha = '0123456789abcdef0123456789abcdef01234567';
const parentSha = 'fedcba9876543210fedcba9876543210fedcba98';

function stubGitExtension(): void {
  stub(mockVscode as any, 'extensions', {
    getExtension: () => ({
      isActive: true,
      exports: { getAPI: () => ({ toGitUri: (uri: any, ref: string) => ({ fsPath: uri.fsPath, ref }) }) }
    })
  });
}

describe('scm commands', () => {
  it('lists only dirty file documents', () => {
    stub(mockVscode.workspace, 'textDocuments', [
      { isDirty: true, uri: { scheme: 'file' }, fileName: 'C:\\a.cs' },
      { isDirty: false, uri: { scheme: 'file' }, fileName: 'C:\\b.cs' },
      { isDirty: true, uri: { scheme: 'untitled' }, fileName: 'Untitled-1' }
    ]);

    assert.deepEqual(handleListDirtyFiles(), { files: ['C:\\a.cs'] });
  });

  it('saves all and reports what is still unsaved', async () => {
    const doc = { isDirty: true, uri: { scheme: 'file' }, fileName: 'C:\\a.cs' };
    stub(mockVscode.workspace, 'textDocuments', [doc]);
    stub(mockVscode.workspace as any, 'saveAll', async () => {
      doc.isDirty = false;
      return true;
    });

    assert.deepEqual(await handleSaveAll(), { saved: true, remainingDirty: [] });
  });

  it('opens the multi-file diff with parent and commit sides', async () => {
    stubGitExtension();
    let shown: any[] = [];
    stubCommands((command, ...args) => {
      if (command === 'vscode.changes') shown = args;
      return undefined;
    });

    const result = await handleShowCommitChanges({
      repositoryRoot: root, sha, parentSha, title: 'Add marker',
      files: [{ status: 'M', path: 'src/a.cs' }, { status: 'A', path: 'src/new.cs' }, { status: 'D', path: 'old.cs' }]
    });

    assert.equal(result.shown, 3);
    assert.equal(shown[0], 'Add marker');
    const [modified, added, deleted] = shown[1];
    assert.equal(modified[1].ref, parentSha);
    assert.equal(modified[2].ref, sha);
    assert.equal(added[1], undefined);
    assert.equal(deleted[2], undefined);
  });

  it('refuses paths outside the repository and bad SHAs', async () => {
    stubGitExtension();
    stubCommands(() => undefined);

    await assert.rejects(handleShowCommitChanges({
      repositoryRoot: root, sha, parentSha, title: 't', files: [{ status: 'M', path: '../outside.cs' }]
    }), /not inside the repository/);
    await assert.rejects(handleShowCommitChanges({
      repositoryRoot: root, sha, parentSha, title: 't', files: [{ status: 'M', path: '.' }]
    }), /not inside the repository/);
    await assert.rejects(handleShowCommitChanges({
      repositoryRoot: root, sha: 'HEAD', parentSha, title: 't', files: [{ status: 'M', path: 'a.cs' }]
    }), /sha/);
    await assert.rejects(handleShowCommitChanges({
      repositoryRoot: 'relative', sha, parentSha, title: 't', files: [{ status: 'M', path: 'a.cs' }]
    }), /repositoryRoot/);
  });

  it('accepts nested paths under a filesystem root repository', async () => {
    stubGitExtension();
    let shown: any[] = [];
    stubCommands((command, ...args) => {
      if (command === 'vscode.changes') shown = args;
      return undefined;
    });

    const fsRoot = path.parse(root).root;
    const result = await handleShowCommitChanges({
      repositoryRoot: fsRoot, sha, parentSha, title: 'Root commit',
      files: [{ status: 'M', path: 'src/a.cs' }]
    });

    assert.equal(result.shown, 1);
    assert.equal(shown[1][0][0].fsPath, path.resolve(fsRoot, 'src', 'a.cs'));
  });
});
