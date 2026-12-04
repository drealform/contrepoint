import './setup';
import { describe, it, beforeEach } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'node:fs';
import * as path from 'node:path';
import * as vscode from 'vscode';
import { scopePatternMatcher, selectOutlineFiles, zeroSymbolSummary } from '../commands/workspaceCommands';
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
