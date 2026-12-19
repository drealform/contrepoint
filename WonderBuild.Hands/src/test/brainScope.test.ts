import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as os from 'os';
import * as path from 'path';
import * as vscode from 'vscode';
import { brainScopeArgs, DEFAULT_PIPE_NAME, resolveBrainScope } from '../ipc/brainScope';
import { DEFAULT_EDITOR_PIPE, editorPipeName, editorPipePath } from '../plugin/editorPipe';
import { stub } from './stubs';

describe('brainScope', () => {
  const useSettings = (values: Record<string, string>) => {
    stub(vscode.workspace, 'getConfiguration', () => ({ get: (key: string) => values[key] }));
  };

  it('defaults to the default profile\'s editor pipe with no extra app arguments', () => {
    useSettings({});

    const scope = resolveBrainScope();

    assert.equal(scope.pipeName, DEFAULT_PIPE_NAME);
    assert.equal(scope.editorPipeName, DEFAULT_EDITOR_PIPE);
    assert.equal(scope.editorPipePath, editorPipePath(DEFAULT_EDITOR_PIPE));
    assert.equal(scope.isIsolated, false);
    assert.deepEqual(brainScopeArgs(scope), []);
  });

  it('isolated scope passes pipe and profile to the Brain as arguments', () => {
    const profile = path.join(os.tmpdir(), 'WonderBuild-e2e.profile'); // absolute on every OS
    useSettings({ pipeName: 'WonderBuildBridge-e2e', brainProfileRoot: profile });

    const scope = resolveBrainScope();

    assert.equal(scope.isIsolated, true);
    assert.equal(scope.editorPipeName, 'WonderBuildBridge-e2e.editor');
    assert.deepEqual(brainScopeArgs(scope), ['--hands-pipe', 'WonderBuildBridge-e2e', '--profile-root', profile]);
  });

  it('rejects a custom pipe without its own profile and vice versa', () => {
    useSettings({ pipeName: 'Other' });
    assert.throws(() => resolveBrainScope());

    useSettings({ brainProfileRoot: 'C:\\p' });
    assert.throws(() => resolveBrainScope());
  });

  it('rejects invalid pipe names and relative profile roots', () => {
    useSettings({ pipeName: 'bad\\name', brainProfileRoot: 'C:\\p' });
    assert.throws(() => resolveBrainScope());

    useSettings({ pipeName: 'Ok', brainProfileRoot: 'relative' });
    assert.throws(() => resolveBrainScope());
  });

  it('puts the editor pipe where .NET serves it on each platform', () => {
    assert.equal(editorPipeName(null), 'ContrepointEditor');
    assert.equal(editorPipeName('WonderBuildConformance-1'), 'WonderBuildConformance-1.editor');
    assert.equal(editorPipePath('ContrepointEditor', 'win32'), '\\\\.\\pipe\\ContrepointEditor');
    assert.equal(editorPipePath('ContrepointEditor', 'linux', {}), '/tmp/CoreFxPipe_ContrepointEditor');
    assert.equal(editorPipePath('ContrepointEditor', 'darwin', { TMPDIR: '/var/folders/x/T/' }), '/var/folders/x/T/CoreFxPipe_ContrepointEditor');
  });
});
