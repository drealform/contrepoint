import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as os from 'os';
import * as path from 'path';
import * as vscode from 'vscode';
import { brainScopeArgs, buildScopeProcessFilter, DEFAULT_PIPE_NAME, fallbackBrainScope, pipePathFor, resolveBrainScope } from '../ipc/brainScope';
import { stub } from './stubs';

describe('brainScope', () => {
  const useSettings = (values: Record<string, string>) => {
    stub(vscode.workspace, 'getConfiguration', () => ({ get: (key: string) => values[key] }));
  };

  it('defaults to the shared bridge with no extra Brain arguments', () => {
    useSettings({});

    const scope = resolveBrainScope();

    assert.equal(scope.pipeName, DEFAULT_PIPE_NAME);
    assert.equal(scope.pipePath, pipePathFor(DEFAULT_PIPE_NAME));
    assert.equal(scope.isIsolated, false);
    assert.deepEqual(brainScopeArgs(scope), []);
  });

  it('isolated scope passes pipe and profile to the Brain as arguments', () => {
    const profile = path.join(os.tmpdir(), 'WonderBuild-e2e.profile'); // absolute on every OS
    useSettings({ pipeName: 'WonderBuildBridge-e2e', brainProfileRoot: profile });

    const scope = resolveBrainScope();

    assert.equal(scope.isIsolated, true);
    assert.equal(scope.pipePath, pipePathFor('WonderBuildBridge-e2e'));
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

  it('puts the pipe where .NET looks for it on each platform', () => {
    assert.equal(pipePathFor('WonderBuildBridge', 'win32'), '\\\\.\\pipe\\WonderBuildBridge');
    assert.equal(pipePathFor('WonderBuildBridge', 'linux', '/tmp'), '/tmp/CoreFxPipe_WonderBuildBridge');
    assert.equal(pipePathFor('WonderBuildBridge', 'darwin', '/var/folders/x/T'), '/var/folders/x/T/CoreFxPipe_WonderBuildBridge');
  });

  it('a fallback scope has its own pipe, named after the editor and process, and keeps the default profile', () => {
    const scope = fallbackBrainScope('cursor', 4242);

    assert.equal(scope.kind, 'fallback');
    assert.equal(scope.pipeName, 'WonderBuildBridge-cursor-4242');
    assert.equal(scope.isIsolated, false);
    assert.deepEqual(brainScopeArgs(scope), ['--hands-pipe', 'WonderBuildBridge-cursor-4242']);
    assert.equal(fallbackBrainScope('weird kind/!', 1).pipeName, 'WonderBuildBridge-weirdkind-1');
  });

  it('a fallback window manages only Brains started with its own pipe; the default window leaves them alone', () => {
    const fallback = buildScopeProcessFilter(fallbackBrainScope('vscode', 12));
    assert.equal(fallback, "($_.CommandLine -and $_.CommandLine -match '--hands-pipe\\s+\\x22?WonderBuildBridge-vscode-12\\x22?(\\s|$)')");

    useSettings({});
    assert.match(buildScopeProcessFilter(resolveBrainScope()), /Contains\('--hands-pipe'\)/);
  });

  it('default scope never matches isolated Brains; isolated scope matches only its own profile', () => {
    useSettings({});
    assert.match(buildScopeProcessFilter(resolveBrainScope()), /-not .*--profile-root/);

    const profile = path.join(os.tmpdir(), "it's", 'profile'); // absolute on every OS
    useSettings({ pipeName: 'P', brainProfileRoot: profile });
    assert.equal(buildScopeProcessFilter(resolveBrainScope()), `($_.CommandLine -and $_.CommandLine.Contains('${profile.replace("'", "''")}'))`);
  });
});
