import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { mockVscode } from './setup';
import { stub, stubSettings } from './stubs';
import { HANDS_PROTOCOL_VERSION, handleGetHostInfo, hostKindOf, onAppDescribed } from '../commands/hostInfo';
import { HostInfoRequest } from '../ipc/types';
import { createConfiguredRouter } from '../commands/dispatcher';

describe('host/getInfo', () => {
  it('tells VS Code and its forks apart by application name', () => {
    assert.equal(hostKindOf('Visual Studio Code'), 'vscode');
    assert.equal(hostKindOf('Visual Studio Code - Insiders'), 'vscode');
    assert.equal(hostKindOf('Cursor'), 'cursor');
    assert.equal(hostKindOf('Windsurf'), 'windsurf');
    assert.equal(hostKindOf('VSCodium'), 'vscodium');
  });

  it('reports the editor, this process, the workspace and every VS Code feature', () => {
    stub(mockVscode, 'env' as keyof typeof mockVscode, { appName: 'Cursor', clipboard: mockVscode.env.clipboard });
    stub(mockVscode.extensions, 'getExtension', (id: string) =>
      id === 'drealform.contrepoint' ? { packageJSON: { version: '9.9.9' } } : undefined);

    const info = handleGetHostInfo(false);

    assert.equal(info.hostKind, 'cursor');
    assert.equal(info.hostName, 'Cursor');
    assert.equal(info.handsVersion, '9.9.9');
    assert.equal(info.protocolVersion, HANDS_PROTOCOL_VERSION);
    assert.equal(info.pid, process.pid);
    assert.deepEqual(info.workspaceRoots, ['/workspace']);
    assert.deepEqual(info.capabilities, {
      decorations: true,
      diffView: true,
      reliableSaveSignal: true,
      problemsPush: true,
      diagnosticsForUnopenedFiles: true,
      windowReload: false,
      clipboardPaste: true
    });
  });

  it('offers window reload only in an automation window, matching the router', async () => {
    stubSettings({ automationPipe: 'wb-test-driver' });
    const router = createConfiguredRouter();
    const res = await router.dispatch({ jsonrpc: '2.0', id: '1', method: 'host/getInfo' });
    assert.equal(res.error, undefined);
    assert.equal(res.result.capabilities.windowReload, true);
  });

  it('passes what the app says about itself to the listener, and null from an app that says nothing', async () => {
    const heard: (HostInfoRequest | null)[] = [];
    onAppDescribed((app) => heard.push(app));
    try {
      const router = createConfiguredRouter();
      await router.dispatch({ jsonrpc: '2.0', id: '1', method: 'host/getInfo', params: { appVersion: '0.9.1', protocolVersion: 1, appPid: 42 } });
      await router.dispatch({ jsonrpc: '2.0', id: '2', method: 'host/getInfo', params: null });
    } finally {
      onAppDescribed(null);
    }
    assert.deepEqual(heard, [{ appVersion: '0.9.1', protocolVersion: 1, appPid: 42 }, null]);
  });

  it('answers host/getInfo even when the listener throws', () => {
    onAppDescribed(() => { throw new Error('boom'); });
    try {
      assert.equal(handleGetHostInfo(false, {}).protocolVersion, HANDS_PROTOCOL_VERSION);
    } finally {
      onAppDescribed(null);
    }
  });

  it('disables foreground activation in automation and rejects malformed tokens', async () => {
    stubSettings({ automationPipe: 'wb-test-driver' });
    const router = createConfiguredRouter();
    const capability = await router.dispatch({ jsonrpc: '2.0', id: '1', method: 'editor/supportsWindowActivation' });
    assert.equal(capability.result, false);

    const request = { jsonrpc: '2.0' as const, id: '2', method: 'editor/activateWindow' };
    const valid = await router.dispatch({ ...request, params: { activationToken: 'startup-id' } });
    assert.equal(valid.result, false);
    const invalid = await router.dispatch({ ...request, params: { activationToken: 'invalid\nvalue' } });
    assert.equal(invalid.error?.code, -32602);
    const withDeadline = await router.dispatch({ ...request, params: { deadlineMs: 5000 } });
    assert.equal(withDeadline.result, false);
    for (const deadlineMs of [0, -1, 2.5, '5000', 600000]) {
      const badDeadline = await router.dispatch({ ...request, params: { deadlineMs } });
      assert.equal(badDeadline.error?.code, -32602, `deadlineMs ${JSON.stringify(deadlineMs)}`);
    }
  });
});
