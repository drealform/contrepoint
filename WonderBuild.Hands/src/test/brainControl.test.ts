import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as net from 'net';
import * as os from 'os';
import * as path from 'path';
import {
  BRAIN_ATTACH_METHOD,
  DEFAULT_CONTROL_PIPE_NAME,
  buildAttachRequest,
  controlPipeNameFor,
  parseControlAnswer,
  requestBrainControl
} from '../ipc/brainControl';
import { NamedPipeServer } from '../ipc/pipeServer';
import { CommandRouter } from '../ipc/commandRouter';

function pipePath(): string {
  const name = `wb-test-${process.pid}-${Date.now()}-${Math.random().toString(36).slice(2)}`;
  return process.platform === 'win32' ? `\\\\.\\pipe\\${name}` : path.join(os.tmpdir(), `${name}.sock`);
}

/** A control pipe that records one request line and answers with `reply`. */
function fakeBrain(pipe: string, reply: (request: any) => string): Promise<{ server: net.Server; requests: any[] }> {
  const requests: any[] = [];
  const server = net.createServer((socket) => {
    let buffer = '';
    socket.setEncoding('utf8');
    socket.on('data', (chunk: string) => {
      buffer += chunk;
      const end = buffer.indexOf('\n');
      if (end < 0) return;
      const request = JSON.parse(buffer.slice(0, end));
      requests.push(request);
      socket.end(reply(request) + '\n');
    });
  });
  return new Promise((resolve) => server.listen(pipe, () => resolve({ server, requests })));
}

describe('brain control pipe', () => {
  it('names the default profile\'s pipe for default and fallback windows, and its own for an isolated one', () => {
    // Pinned to BrainControlProtocol.ControlPipeName (src/WonderBuild.Contracts/Ipc/BrainControlModels.cs).
    assert.equal(DEFAULT_CONTROL_PIPE_NAME, 'WonderBuildBridge.control');
    assert.equal(controlPipeNameFor({ isIsolated: false, pipeName: 'WonderBuildBridge' }), 'WonderBuildBridge.control');
    assert.equal(controlPipeNameFor({ isIsolated: false, pipeName: 'WonderBuildBridge-vscode-4242' }), 'WonderBuildBridge.control');
    assert.equal(controlPipeNameFor({ isIsolated: true, pipeName: 'wb-e2e' }), 'wb-e2e.control');
  });

  it('answers none when no Brain listens', async () => {
    assert.deepEqual(await requestBrainControl(pipePath(), 'brain/status', undefined, 500), { kind: 'none' });
  });

  it('sends the attach request and reads the status', async () => {
    const pipe = pipePath();
    const { server, requests } = await fakeBrain(pipe, (r) =>
      JSON.stringify({ jsonrpc: '2.0', id: r.id, result: { connected: false, connectedPipeName: null, workspaceName: 'FolderA' } }));
    try {
      const request = buildAttachRequest('WonderBuildBridge', 'C:\\Dev\\FolderB', 'FolderB', 'command');
      const answer = await requestBrainControl(pipe, BRAIN_ATTACH_METHOD, request);

      assert.deepEqual(answer, { kind: 'status', status: { connected: false, connectedPipeName: null, workspaceName: 'FolderA' } });
      assert.equal(requests[0].method, 'brain/attach');
      assert.deepEqual(requests[0].params, { pipeName: 'WonderBuildBridge', workspaceRoot: 'C:\\Dev\\FolderB', workspaceName: 'FolderB', reason: 'command' });
    } finally {
      server.close();
    }
  });

  it('passes a Brain\'s error on, so the caller does not start a second Brain', () => {
    assert.deepEqual(parseControlAnswer('{"jsonrpc":"2.0","id":"1","error":{"code":-32602,"message":"bad pipe"}}'), { kind: 'error', message: 'bad pipe' });
    assert.equal(parseControlAnswer('not json').kind, 'error');
    assert.equal(parseControlAnswer('{"result":{}}').kind, 'error');
  });
});

describe('NamedPipeServer.detach', () => {
  it('tells the connected Brain this window is leaving, closes its connection and stops listening', async () => {
    const pipe = pipePath();
    const server = new NamedPipeServer(pipe, new CommandRouter(), () => {});
    await server.listen();
    const brain = await new Promise<net.Socket>((resolve, reject) => {
      const socket = net.connect(pipe, () => resolve(socket));
      socket.once('error', reject);
    });
    let received = '';
    brain.setEncoding('utf8');
    brain.on('data', (chunk: string) => { received += chunk; });
    const ended = new Promise<void>((resolve) => brain.once('end', () => resolve()));
    await new Promise<void>((resolve) => { const t = setInterval(() => { if (server.isConnected) { clearInterval(t); resolve(); } }, 5); });

    await server.detach();
    await ended;

    assert.deepEqual(JSON.parse(received.trim()), { jsonrpc: '2.0', method: 'window/hostDetaching', params: {} });
    assert.equal(server.isConnected, false);
    await assert.rejects(new Promise((resolve, reject) => {
      const probe = net.connect(pipe, () => { probe.destroy(); resolve(undefined); });
      probe.once('error', reject);
    }));
    brain.destroy();
  });
});
