import './setup';
import { describe, it, beforeEach } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'node:fs';
import * as path from 'node:path';
import * as vscode from 'vscode';
import { isPathExcluded, scopePatternMatcher, selectOutlineFiles, workspaceRelativePath, zeroSymbolSummary } from '../commands/workspaceCommands';
import { stub } from './stubs';

const root = process.platform === 'win32' ? 'C:\\ws' : '/ws';
const file = (relative: string) => ({ fsPath: `${root}${process.platform === 'win32' ? '\\' : '/'}${relative.replace(/\//g, process.platform === 'win32' ? '\\' : '/')}` });
const names = (files: { fsPath: string }[]) => files.map(f => f.fsPath.replace(/\\/g, '/').substring(root.replace(/\\/g, '/').length + 1));

describe('scope patterns: matched like the Brain\'s scope filter', () => {
  it('a folder pattern takes the folder and everything under it, and no folder that only starts the same', () => {
    const core = scopePatternMatcher('src/WonderBuild.Core/**');
    assert.equal(core('src/WonderBuild.Core/Ipc/IpcModels.cs'), true);
    assert.equal(core('SRC/wonderbuild.core/A.cs'), true, 'case-insensitive');
    assert.equal(core('src/WonderBuild.Core.Llm/A.cs'), false);
    assert.equal(core('tests/src/WonderBuild.Core/A.cs'), false, 'anchored at the workspace root');
  });

  it('a pattern without a wildcard is a folder or a file, and **/ spans any leading folders', () => {
    assert.equal(scopePatternMatcher('WonderBuild.Hands')('WonderBuild.Hands/src/commands/workspaceCommands.ts'), true);
    assert.equal(scopePatternMatcher('src/App.cs')('src/App.cs'), true);
    const views = scopePatternMatcher('**/Views/**');
    assert.equal(views('src/Brain/Views/Main.xaml'), true);
    assert.equal(views('Views/Main.xaml'), true);
    assert.equal(scopePatternMatcher('src/*/Models/*.cs')('src/Core/Models/A.cs'), true);
    assert.equal(scopePatternMatcher('src/*/Models/*.cs')('src/Core/Sub/Models/A.cs'), false, '* stays within one folder');
  });

  it('agrees with the Brain and Visual Studio Hands on every shared case (tests/Shared/scope-patterns.json)', () => {
    const shared = path.resolve(__dirname, '../../../tests/Shared/scope-patterns.json');
    const cases: { pattern: string; path: string; match: boolean; why: string }[] = JSON.parse(fs.readFileSync(shared, 'utf8')).cases;
    assert.ok(cases.length > 0);
    for (const c of cases) {
      assert.equal(scopePatternMatcher(c.pattern)(c.path), c.match, `'${c.pattern}' on '${c.path}': ${c.why}`);
    }
  });
});

describe('outline file selection: the selected scopes survive the cut', () => {
  beforeEach(() => stub(vscode.workspace, 'workspaceFolders', [{ uri: vscode.Uri.file(root), name: 'ws', index: 0 }]));

  const files = [file('WonderBuild.Hands/src/b.ts'), file('src/A.cs'), file('src/B.cs'), file('WonderBuild.Hands/src/a.ts'), file('tests/T.cs')];

  it('without scopes it keeps the first files in path order', () => {
    assert.deepEqual(names(selectOutlineFiles(files, 3)), ['src/A.cs', 'src/B.cs', 'tests/T.cs']);
  });

  it('with scopes it keeps their files first, fills up with the rest, and returns path order', () => {
    assert.deepEqual(names(selectOutlineFiles(files, 3, ['WonderBuild.Hands/**'])), ['src/A.cs', 'WonderBuild.Hands/src/a.ts', 'WonderBuild.Hands/src/b.ts']);
  });

  it('keeps every file when they fit, whatever the scopes, and the warm-up\'s unlimited cut keeps them all', () => {
    assert.equal(selectOutlineFiles(files, 10, ['tests/**']).length, files.length);
    assert.equal(selectOutlineFiles(files, Number.POSITIVE_INFINITY).length, files.length);
  });
});

// A cold or missing language server answered every file with no symbols: one log line per request, not one per file.
describe('files without symbols: one log line per request', () => {
  it('names every file in path order with the count, and logs nothing when every file had symbols', () => {
    assert.equal(
      zeroSymbolSummary(['scripts/b.py', 'gateway/a.py']),
      'Language server returned 0 symbols for 2 file(s): gateway/a.py, scripts/b.py');
    assert.equal(zeroSymbolSummary([]), null);
  });
});

describe('exclude patterns: matched like the Brain\'s ExclusionPatternMatcher', () => {
  it('a plain name drops that file only, never a file whose name merely ends the same', () => {
    assert.equal(isPathExcluded('C:/ws/src/app.js', ['app.js']), true);
    assert.equal(isPathExcluded('C:/ws/src/MyApp.js', ['app.js']), false);
    assert.equal(isPathExcluded('C:\\ws\\src\\WebApp.cs', ['App.cs']), false);
    assert.equal(isPathExcluded('C:/ws/src/app.js', ['src/app.js']), true);
    assert.equal(isPathExcluded('C:/ws/mysrc/app.js', ['src/app.js']), false);
  });

  it('a pattern starting with a dot or a star is a suffix', () => {
    assert.equal(isPathExcluded('C:/ws/src/Model.g.cs', ['.g.cs']), true);
    assert.equal(isPathExcluded('C:/ws/src/Model.cs', ['.g.cs']), false);
    assert.equal(isPathExcluded('C:/ws/web/site.min.js', ['*.min.js']), true);
    assert.equal(isPathExcluded('C:/ws/web/site.js', ['*.min.js']), false);
  });

  it('a file-name glob with several wildcards matches the file name in any folder, ignoring case', () => {
    for (const pattern of ['*bundle*.js', '**/*bundle*.js']) {
      assert.equal(isPathExcluded('C:/ws/src/app.bundle.v2.js', [pattern]), true, pattern);
      assert.equal(isPathExcluded('C:/ws/APP.BUNDLE.JS', [pattern]), true, pattern);
      assert.equal(isPathExcluded('C:/ws/src/bundle/app.js', [pattern]), false, pattern);
    }
    assert.equal(isPathExcluded('C:/ws/src/app1.js', ['*app?.js']), true);
    assert.equal(isPathExcluded('C:/ws/src/app12.js', ['*app?.js']), false);
    assert.equal(isPathExcluded('C:/ws/web/SITE.MIN.JS', ['*.min.js']), true);
  });

  it('excludes test workspace-relative paths so a workspace under build/ or out/ is not emptied', () => {
    const original = vscode.workspace.workspaceFolders;
    try {
      (vscode.workspace as any).workspaceFolders = [{ uri: vscode.Uri.file('C:/projects/build/myrepo') }];
      const rel = workspaceRelativePath('C:\\projects\\build\\myrepo\\src\\App.cs');
      assert.equal(rel, 'src/App.cs');
      assert.equal(isPathExcluded(rel, ['**/build/**', '**/out/**']), false);
      assert.equal(isPathExcluded(workspaceRelativePath('C:\\projects\\build\\myrepo\\build\\gen.cs'), ['**/build/**']), true);
    } finally {
      (vscode.workspace as any).workspaceFolders = original;
    }
  });
});
