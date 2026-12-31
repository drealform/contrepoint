import './setup';
import { describe, it, afterEach, mock } from 'node:test';
import * as assert from 'node:assert/strict';
import * as net from 'net';
import * as os from 'os';
import * as path from 'path';
import * as fs from 'fs';
import { PassThrough } from 'stream';
import { JsonRpcPeer, METHOD_NOT_FOUND, RpcError, invalidParams } from '../plugin/jsonRpc';
import { EditorConnection, EditorSide, PipeEditorClient, PRE_AUTH_MAX_LINE_LENGTH, REASON_COMMAND, REASON_STARTUP, sameRoots } from '../plugin/editorConnection';
import { PipeToken, connectPipe, editorPipePath, pipeTokenFile, pipeTokenMatches, readPipeToken, UPDATE_OR_RESTART_MESSAGE } from '../plugin/editorPipe';
import { WslEditorListener, discoveryFileName, isWsl } from '../plugin/wslListener';
import { DEFAULT_MAX_LINE_LENGTH, JsonRpcStreamReader } from '../ipc/streamReader';

/**
 * A fake app serving the editor pipe (as tests/fake_app.py does for contrepoint.nvim): it says hello to each plugin
 * that connects, records what the plugin sends, and can ask it things.
 */
class FakeApp {
  public readonly path: string;
  public readonly received: any[] = [];
  private readonly server: net.Server;
  private readonly sockets: net.Socket[] = [];
  private nextId = 100;
  private readonly answers = new Map<number, (message: any) => void>();
  public onRequest: (method: string, params: any) => unknown = () => null;
  /** The token the app's hello carries (pipeToken); none when undefined. */
  public pipeToken: string | undefined;
  /** Sent to each plugin before the hello (a program that is not the app asking first); a string goes as it is. */
  public before: object | string | undefined;

  constructor() {
    const name = `ContrepointEditorTest-${process.pid}-${Math.random().toString(16).slice(2, 10)}`;
    this.path = process.platform === 'win32' ? editorPipePath(name, 'win32') : path.join(os.tmpdir(), `CoreFxPipe_${name}`);
    this.server = net.createServer((socket) => this.serve(socket));
  }

  public listen(): Promise<void> {
    return new Promise((resolve) => this.server.listen(this.path, () => resolve()));
  }

  public async close(): Promise<void> {
    for (const s of this.sockets) s.destroy();
    await new Promise<void>((resolve) => this.server.close(() => resolve()));
  }

  public get last(): net.Socket {
    return this.sockets[this.sockets.length - 1];
  }

  public request(method: string, params: unknown, socket: net.Socket = this.last): Promise<any> {
    const id = this.nextId++;
    return new Promise((resolve) => {
      this.answers.set(id, resolve);
      socket.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
    });
  }

  public notify(method: string, params: unknown, socket: net.Socket = this.last): void {
    socket.write(JSON.stringify({ jsonrpc: '2.0', method, params }) + '\n');
  }

  public async waitFor(predicate: (m: any) => boolean, ms = 30_000): Promise<any> {
    const deadline = Date.now() + ms;
    for (;;) {
      const found = this.received.find(predicate);
      if (found) return found;
      if (Date.now() > deadline) throw new Error('Timed out waiting for a message from the plugin.');
      await new Promise((r) => setTimeout(r, 10));
    }
  }

  private serve(socket: net.Socket): void {
    this.sockets.push(socket);
    const reader = new JsonRpcStreamReader();
    socket.on('error', () => undefined);
    socket.on('data', (chunk) => {
      for (const line of reader.append(chunk)) {
        const message = JSON.parse(line);
        this.received.push(message);
        if (message.method === undefined && this.answers.has(message.id)) {
          this.answers.get(message.id)!(message);
        } else if (message.method !== undefined && message.id !== undefined) {
          const result = this.onRequest(message.method, message.params);
          socket.write(JSON.stringify({ jsonrpc: '2.0', id: message.id, result }) + '\n');
        }
      }
    });
    if (this.before) socket.write((typeof this.before === 'string' ? this.before : JSON.stringify(this.before)) + '\n');
    const hello: Record<string, unknown> = { appVersion: '9.9.9', protocolVersion: 1, appPid: 4242 };
    if (this.pipeToken !== undefined) hello.pipeToken = this.pipeToken;
    void this.request('editor/hello', hello, socket)
      .then((answer) => this.received.push({ hello: answer.result }));
  }
}

function side(overrides: Partial<EditorSide> = {}, roots: string[] = ['/work/app']): EditorSide {
  return {
    handler: (method) => method === 'editor/getWorkspace' ? () => ({ roots, name: 'app' }) : undefined,
    hello: async () => ({ workspace: { roots, name: 'app' }, hostKind: 'vscode' }),
    ...overrides
  };
}

const cleanups: (() => unknown)[] = [];
afterEach(async () => {
  for (const c of cleanups.splice(0).reverse()) await c();
});

async function startApp(): Promise<FakeApp> {
  const app = new FakeApp();
  await app.listen();
  cleanups.push(() => app.close());
  return app;
}

/** A client of `app`. A refusal for the pipe's token is told at its second attempt (refusalGraceMs 0) unless `refusalGraceMs` says otherwise. */
function client(app: FakeApp, editorSide: EditorSide, roots: () => string[] = () => ['/work/app'], retryMs = 50,
  pipeToken?: () => PipeToken, log: (message: string) => void = () => {}, onAppTooOld?: (message: string) => void,
  refusalGraceMs = 0): PipeEditorClient {
  const c = new PipeEditorClient({ connect: () => connectPipe(app.path, 500), side: editorSide, roots, log, retryMs, pollMs: 20, pipeToken, onAppTooOld, refusalGraceMs });
  cleanups.push(() => c.dispose());
  return c;
}

describe('JSON-RPC peer', () => {
  function pair(handlers: Record<string, (p: any) => unknown>) {
    const toPeer = new PassThrough();
    const fromPeer = new PassThrough();
    const duplex = Object.assign(new PassThrough(), {});
    // A duplex whose writes go to fromPeer and whose reads come from toPeer.
    const stream = require('stream').Duplex.from({ readable: toPeer, writable: fromPeer });
    const peer = new JsonRpcPeer(stream, (m) => handlers[m]);
    peer.start();
    const lines: any[] = [];
    const reader = new JsonRpcStreamReader();
    fromPeer.on('data', (c) => reader.append(c).forEach((l) => lines.push(JSON.parse(l))));
    void duplex;
    return { peer, send: (m: object | string) => toPeer.write((typeof m === 'string' ? m : JSON.stringify(m)) + '\n'), lines };
  }
  const tick = () => new Promise((r) => setTimeout(r, 20));

  it('answers requests, null for undefined, -32601 for unknown methods, the code of an RpcError', async () => {
    const { send, lines } = pair({
      'a/ok': () => ({ x: 1 }),
      'a/none': () => undefined,
      'a/bad': () => { throw invalidParams('filePath'); },
      'a/fail': async () => { throw new Error('boom'); }
    });
    send({ jsonrpc: '2.0', id: 1, method: 'a/ok', params: {} });
    send({ jsonrpc: '2.0', id: 2, method: 'a/none' });
    send({ jsonrpc: '2.0', id: 3, method: 'a/missing' });
    send({ jsonrpc: '2.0', id: 4, method: 'a/bad' });
    send({ jsonrpc: '2.0', id: 5, method: 'a/fail' });
    await tick();
    const byId = (id: number) => lines.find((l) => l.id === id);
    assert.deepEqual(byId(1).result, { x: 1 });
    assert.equal(byId(2).result, null);
    assert.ok('result' in byId(2));
    assert.equal(byId(3).error.code, METHOD_NOT_FOUND);
    assert.equal(byId(4).error.code, -32602);
    assert.equal(byId(5).error.code, -32603);
    assert.equal(byId(5).error.message, 'boom');
  });

  it('skips blank lines and lines that are not JSON, and keeps reading', async () => {
    const { send, lines } = pair({ 'a/ok': () => true });
    send('');
    send('not json');
    send({ jsonrpc: '2.0', id: 7, method: 'a/ok' });
    await tick();
    assert.equal(lines.length, 1);
    assert.equal(lines[0].result, true);
  });

  it('matches answers to its own requests and fails them on an error or the end of the connection', async () => {
    const { peer, send, lines } = pair({});
    const ok = peer.request('b/ok', {}, 1000);
    const bad = peer.request('b/bad', {}, 1000);
    const pending = peer.request('b/never', {}, 1000);
    await tick();
    send({ jsonrpc: '2.0', id: lines[1].id, error: { code: -32601, message: 'nope' } });
    send({ jsonrpc: '2.0', id: lines[0].id, result: { outcome: 'closing' } });
    assert.deepEqual(await ok, { outcome: 'closing' });
    await assert.rejects(bad, (err: unknown) => err instanceof RpcError && err.code === -32601);
    peer.close();
    await assert.rejects(pending);
  });

  it('reads nothing after the line that closed it, even in the same chunk', async () => {
    const seen: string[] = [];
    const { peer, send } = pair({ 'a/ok': () => { seen.push('request'); return true; } });
    peer.gate = (message) => {
      if (message.method === 'x/close') {
        peer.close();
        return true;
      }
      return false;
    };
    send(JSON.stringify({ jsonrpc: '2.0', method: 'x/close' }) + '\n' + JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'a/ok' }));
    await tick();
    assert.equal(peer.isOpen, false);
    assert.deepEqual(seen, []);
  });

  it('closes on a line longer than its limit', async () => {
    const { peer, send, lines } = pair({ 'a/ok': () => true });
    peer.maxLineLength = 100;
    send('x'.repeat(50));
    await tick();
    assert.equal(peer.isOpen, true);
    send('y'.repeat(200));
    await tick();
    assert.equal(peer.isOpen, false);
    assert.equal(lines.length, 0);
  });

  it('hands notifications to its listener, params null when absent', async () => {
    const { peer, send } = pair({});
    const seen: any[] = [];
    peer.onNotification = (m, p) => seen.push([m, p]);
    send({ jsonrpc: '2.0', method: 'editor/setArmedChange' });
    send({ jsonrpc: '2.0', method: 'editor/setArmedChange', params: { filePath: 'a' } });
    await tick();
    assert.deepEqual(seen, [['editor/setArmedChange', null], ['editor/setArmedChange', { filePath: 'a' }]]);
  });

  it('writes a last notification and then closes; one the other side never takes closes after the timeout', async () => {
    const { peer, lines } = pair({});
    let closed = false;
    peer.onClose(() => { closed = true; });
    await peer.notifyAndClose('editor/leaving', { reason: 'folderClosed' }, 2000);
    assert.equal(closed, true);
    assert.equal(peer.isOpen, false);
    await tick();
    assert.deepEqual(lines, [{ jsonrpc: '2.0', method: 'editor/leaving', params: { reason: 'folderClosed' } }]);

    // A stream that never finishes a write: the connection still ends, after the timeout.
    const { Duplex } = require('stream');
    const stuck = new Duplex({ read: () => undefined, write: () => undefined });
    const blocked = new JsonRpcPeer(stuck, () => undefined);
    blocked.start();
    const started = Date.now();
    await blocked.notifyAndClose('editor/leaving', { reason: 'windowClosing' }, 100);
    assert.equal(blocked.isOpen, false);
    assert.ok(Date.now() - started >= 90);
  });
});

describe('editor connection against a fake app', () => {
  it('answers the hello with the protocol version and reason, then sends events only after it', async () => {
    const app = await startApp();
    const c = client(app, side());
    const connection = await c.connect(REASON_COMMAND, 0);
    assert.ok(connection);
    const hello = (await app.waitFor((m) => m.hello)).hello;
    assert.equal(hello.protocolVersion, 1);
    assert.equal(hello.reason, 'command');
    assert.deepEqual(hello.workspace.roots, ['/work/app']);
    assert.equal(hello.hostKind, 'vscode');
    assert.deepEqual(connection!.app, { appVersion: '9.9.9', appPid: 4242, protocolVersion: 1 });

    connection!.notify('editor/documentSaved', { filePath: 'x', text: 'y' });
    const saved = await app.waitFor((m) => m.method === 'editor/documentSaved');
    assert.deepEqual(saved.params, { filePath: 'x', text: 'y' });
    assert.deepEqual((await app.request('editor/getWorkspace', null)).result, { roots: ['/work/app'], name: 'app' });
    assert.equal((await app.request('editor/unknown', {})).error.code, METHOD_NOT_FOUND);
  });

  it('drops events before the hello is answered', async () => {
    let release: () => void = () => {};
    const gate = new Promise<void>((r) => { release = r; });
    const app = await startApp();
    const c = client(app, side({ hello: async () => { await gate; return { workspace: { roots: ['/w'], name: 'w' } }; } }));
    const connecting = c.connect(REASON_STARTUP, 0);
    await new Promise((r) => setTimeout(r, 100));
    assert.equal(c.connection, null);
    release();
    const connection = await connecting;
    assert.ok(connection?.isLive);
    assert.equal(app.received.filter((m) => m.method === 'editor/documentSaved').length, 0);
  });

  it('connects in the background while a folder is open, and not without one', async () => {
    const app = await startApp();
    let roots: string[] = [];
    const c = client(app, side(), () => roots);
    let connected = 0;
    c.onConnected = () => connected++;
    c.start();
    await new Promise((r) => setTimeout(r, 200));
    assert.equal(connected, 0);
    roots = ['/work/app'];
    const deadline = Date.now() + 30_000;
    while (!c.connection && Date.now() < deadline) await new Promise((r) => setTimeout(r, 20));
    assert.ok(c.connection);
    assert.equal(connected, 1);
    assert.equal((await app.waitFor((m) => m.hello)).hello.reason, 'startup');
  });

  it('a command on a live connection sends editor/attach instead of connecting again', async () => {
    const app = await startApp();
    const c = client(app, side());
    const first = await c.connect(REASON_STARTUP, 0);
    const again = await c.connect(REASON_COMMAND, 0);
    assert.equal(again, first);
    const attach = await app.waitFor((m) => m.method === 'editor/attach');
    assert.deepEqual(attach.params, { reason: 'command' });
  });

  it('waits for an app that starts later, and gives up when none comes', async () => {
    const name = `ContrepointEditorTest-none-${process.pid}`;
    const nowhere = new PipeEditorClient({
      connect: () => connectPipe(editorPipePath(name), 100), side: side(), roots: () => ['/w'], log: () => {}, pollMs: 20
    });
    cleanups.push(() => nowhere.dispose());
    const started = Date.now();
    assert.equal(await nowhere.connect(REASON_COMMAND, 300), null);
    assert.ok(Date.now() - started >= 250);
  });

  it('asks the app to close and reads its outcome; a dropped connection counts as closing', async () => {
    const app = await startApp();
    app.onRequest = (method) => method === 'window/closeBrain' ? { outcome: 'cancelled' } : null;
    const connection = (await client(app, side()).connect(REASON_STARTUP, 0))!;
    assert.equal(await connection.closeApp(), 'cancelled');
    app.onRequest = (method) => method === 'window/closeBrain' ? { outcome: 'notAttached' } : null;
    assert.equal(await connection.closeApp(), null);
    app.onRequest = () => { app.last.destroy(); return null; };
    assert.equal(await connection.closeApp(), 'closing');
  });

  it('leaves the app when the folder closes and reconnects when another opens', async () => {
    const app = await startApp();
    let roots = ['/work/app'];
    const editorSide = side({ hello: async () => ({ workspace: { roots, name: 'w' } }) });
    const c = client(app, editorSide, () => roots);
    const first = await c.connect(REASON_STARTUP, 0);
    assert.equal(await c.followWorkspace(), false, 'same folder: nothing to do');
    assert.equal(c.connection, first);

    roots = ['/work/other'];
    assert.equal(await c.followWorkspace(), true);
    assert.notEqual(c.connection, first);
    assert.equal(first!.isOpen, false);
    const hellos = app.received.filter((m) => m.hello);
    await app.waitFor(() => app.received.filter((m) => m.hello).length >= 2);
    assert.deepEqual(app.received.filter((m) => m.hello)[1].hello.workspace.roots, ['/work/other']);
    void hellos;

    roots = [];
    const second = c.connection!;
    assert.equal(await c.followWorkspace(), false);
    assert.equal(c.connection, null);
    assert.equal(second.isOpen, false);

    // Both ends were on purpose: the app heard the editor leave each time, before the connection closed.
    await app.waitFor(() => app.received.filter((m) => m.method === 'editor/leaving').length >= 2);
    assert.deepEqual(app.received.filter((m) => m.method === 'editor/leaving').map((m) => m.params), [{ reason: 'folderClosed' }, { reason: 'folderClosed' }]);
  });

  it('a folder change while it reconnects for the one before still reaches the app', async () => {
    const app = await startApp();
    let roots = ['/work/app'];
    let helloRead: () => void = () => undefined;
    // The hello takes a while after it read the folders: the second change lands in between.
    const editorSide = side({
      hello: async () => {
        const read = roots;
        helloRead();
        await new Promise((r) => setTimeout(r, 50));
        return { workspace: { roots: read, name: 'w' } };
      }
    });
    const c = client(app, editorSide, () => roots);
    await c.connect(REASON_STARTUP, 0);

    const reading = new Promise<void>((resolve) => { helloRead = resolve; });
    roots = ['/work/app', '/work/b'];
    const first = c.followWorkspace();
    await reading;
    roots = ['/work/app', '/work/b', '/work/c'];
    await Promise.all([first, c.followWorkspace()]);
    assert.deepEqual(c.connection?.announcedRoots, ['/work/app', '/work/b', '/work/c']);
  });

  it('dispose leaves the app (windowClosing); a dropped connection or one before the hello says nothing', async () => {
    const app = await startApp();
    const c = client(app, side());
    const connection = (await c.connect(REASON_STARTUP, 0))!;
    await c.dispose();
    assert.equal(connection.isOpen, false);
    assert.equal(c.connection, null);
    await app.waitFor((m) => m.method === 'editor/leaving');
    assert.deepEqual(app.received.filter((m) => m.method === 'editor/leaving').map((m) => m.params), [{ reason: 'windowClosing' }]);
    await c.dispose(); // a second dispose (VS Code's subscription after deactivate) sends nothing more

    // A connection that ends otherwise (an error, a crash) sends no editor/leaving: the app takes it as lost.
    const other = client(app, side());
    const dropped = (await other.connect(REASON_STARTUP, 0))!;
    dropped.close();
    await new Promise((r) => setTimeout(r, 100));
    assert.equal(app.received.filter((m) => m.method === 'editor/leaving').length, 1);

    // Before its hello the app has no session to leave: the connection just closes.
    const early = new EditorConnection(new PassThrough(), side(), REASON_STARTUP, () => {});
    await early.leave('windowClosing');
    assert.equal(early.isOpen, false);
  });

  it('forgets a connection the app closed, so the next try connects again', async () => {
    const app = await startApp();
    const c = client(app, side());
    const first = await c.connect(REASON_STARTUP, 0);
    app.last.destroy();
    const deadline = Date.now() + 30_000;
    while (c.connection && Date.now() < deadline) await new Promise((r) => setTimeout(r, 10));
    assert.equal(c.connection, null);
    const second = await c.connect(REASON_STARTUP, 0);
    assert.ok(second && second !== first);
  });

  it('dispose ends a connection still waiting for the app\'s hello', async () => {
    const app = new FakeApp();
    // An app that accepts but never says hello.
    (app as any).serve = (socket: net.Socket) => { (app as any).sockets.push(socket); socket.on('error', () => undefined); };
    await app.listen();
    cleanups.push(() => app.close());
    const c = client(app, side());
    const connecting = c.connect(REASON_STARTUP, 0);
    const deadline = Date.now() + 30_000;
    while (!app.last && Date.now() < deadline) await new Promise((r) => setTimeout(r, 10));
    const closed = new Promise<void>((resolve) => app.last.once('close', () => resolve()));
    c.dispose();
    await closed;
    assert.equal(await connecting, null);
  });

  it("with the app's token file, connects only to a hello that carries its token, and logs a refusal once", async () => {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'cp-pipe-token-'));
    cleanups.push(() => fs.rmSync(dir, { recursive: true, force: true }));
    const file = path.join(dir, 'ContrepointEditor.token');
    const token = 'a'.repeat(64);
    fs.writeFileSync(file, token + '\r\n');
    const app = await startApp();
    const lines: string[] = [];
    const told: string[] = [];
    const c = client(app, side(), undefined, 50, () => readPipeToken(file, 'win32'), (m) => lines.push(m), (m) => told.push(m));

    // Another token, twice: refused, logged once, nothing answered, and no word to the user (no old app).
    app.pipeToken = 'b'.repeat(64);
    assert.equal(await c.connect(REASON_STARTUP, 0), null);
    assert.equal(await c.connect(REASON_STARTUP, 0), null);
    assert.equal(lines.filter((l) => l.includes('Not connecting to the pipe')).length, 1, lines.join('\n'));
    assert.deepEqual(told, []);
    // None at all (an app older than the extension): refused too, and the user told once.
    app.pipeToken = undefined;
    assert.equal(await c.connect(REASON_STARTUP, 0), null);
    assert.equal(await c.connect(REASON_STARTUP, 0), null);
    assert.ok(lines.some((l) => l.includes('its hello carries no token')), lines.join('\n'));
    assert.deepEqual(told, [UPDATE_OR_RESTART_MESSAGE]);
    assert.equal(app.received.filter((m) => m.hello).length, 0);

    // The app's token: connected (read again for this connection).
    app.pipeToken = token;
    assert.ok(await c.connect(REASON_STARTUP, 0));
    assert.equal(c.connection?.app?.appPid, 4242);
  });

  it('with a token file, closes a connection that sends anything before the hello, a line that is not JSON too', async () => {
    const cases: [object | string, string][] = [
      [{ jsonrpc: '2.0', id: 1, method: 'editor/getWorkspace', params: {} }, "sent 'editor/getWorkspace' before the app's hello"],
      [{ jsonrpc: '2.0', method: 'editor/attach', params: {} }, "sent 'editor/attach' before the app's hello"],
      ['not json', 'its first line was not a JSON object']
    ];
    for (const [before, why] of cases) {
      const app = await startApp();
      app.pipeToken = 'c'.repeat(64);
      app.before = before;
      const lines: string[] = [];
      const c = client(app, side(), undefined, 50, () => ({ kind: 'token', token: 'c'.repeat(64) }), (m) => lines.push(m));
      // Quiet the first time (the app may still be writing its token), logged when the next attempt meets it again.
      assert.equal(await c.connect(REASON_STARTUP, 0), null);
      assert.ok(!lines.some((l) => l.includes(why)), lines.join('\n'));
      assert.equal(await c.connect(REASON_STARTUP, 0), null);
      assert.ok(lines.some((l) => l.includes(why)), lines.join('\n'));
      assert.equal(app.received.length, 0, JSON.stringify(app.received));
    }
  });

  it('reads only short lines before the hello with the token, then long ones', async () => {
    const app = await startApp();
    app.pipeToken = 'e'.repeat(64);
    app.before = { jsonrpc: '2.0', method: 'x/pad', params: { pad: 'p'.repeat(PRE_AUTH_MAX_LINE_LENGTH) } };
    const c = client(app, side(), undefined, 50, () => ({ kind: 'token', token: 'e'.repeat(64) }));
    assert.equal(await c.connect(REASON_STARTUP, 0), null);

    app.before = undefined;
    const ok = await c.connect(REASON_STARTUP, 0);
    assert.ok(ok);
    assert.equal(ok.rpc.maxLineLength, DEFAULT_MAX_LINE_LENGTH);
  });

  it('with no token file, one that cannot be read, or no %LOCALAPPDATA%, answers nothing, tells the user once, and connects once the app writes it', async () => {
    const app = await startApp();
    app.pipeToken = 'd'.repeat(64);
    let expected: PipeToken = { kind: 'missing', reason: "there is no token file 'x'" };
    const lines: string[] = [];
    const told: string[] = [];
    const c = client(app, side(), undefined, 50, () => expected, (m) => lines.push(m), (m) => told.push(m));
    assert.equal(await c.connect(REASON_STARTUP, 0), null);
    assert.equal(await c.connect(REASON_STARTUP, 0), null);
    expected = { kind: 'unreadable', reason: 'cannot be read (EACCES)' };
    assert.equal(await c.connect(REASON_STARTUP, 0), null);
    assert.equal(await c.connect(REASON_STARTUP, 0), null);
    assert.ok(lines.some((l) => l.includes("there is no token file 'x'")), lines.join('\n'));
    assert.equal(lines.filter((l) => l.includes('cannot be read (EACCES)')).length, 1, lines.join('\n'));
    assert.deepEqual(told, [UPDATE_OR_RESTART_MESSAGE]);
    assert.equal(app.received.length, 0);

    expected = { kind: 'token', token: 'd'.repeat(64) };
    assert.ok(await c.connect(REASON_STARTUP, 0));
    assert.deepEqual(told, [UPDATE_OR_RESTART_MESSAGE]);

    // Not Windows: no token file at all, and none checked.
    assert.ok(await client(app, side(), undefined, 50, () => ({ kind: 'none' })).connect(REASON_STARTUP, 0));
  });

  it('keeps a refusal for the token quiet until attempts meet it for the grace time: a token the app writes meanwhile is no notice', async () => {
    const app = await startApp();
    app.pipeToken = 'f'.repeat(64);
    let expected: PipeToken = { kind: 'missing', reason: "there is no token file 'y'" };
    const lines: string[] = [];
    const told: string[] = [];
    const c = client(app, side(), undefined, 50, () => expected, (m) => lines.push(m), (m) => told.push(m), 300);
    // The grace time runs on Date, which only the test moves here.
    mock.timers.enable({ apis: ['Date'] });
    cleanups.push(() => mock.timers.reset());

    // Connected while the app was still writing its token: no file, then the old token, then the new one.
    assert.equal(await c.connect(REASON_STARTUP, 0), null);
    assert.equal(await c.connect(REASON_STARTUP, 0), null);
    expected = { kind: 'token', token: 'o'.repeat(64) };
    assert.equal(await c.connect(REASON_STARTUP, 0), null);
    expected = { kind: 'token', token: 'f'.repeat(64) };
    assert.ok(await c.connect(REASON_STARTUP, 0));
    assert.deepEqual(told, []);
    assert.ok(!lines.some((l) => l.includes('Not answering') || l.includes('Not connecting')), lines.join('\n'));
    c.connection?.close();

    // No file however long it is tried: told once the next attempt meets it again after the grace time.
    expected = { kind: 'missing', reason: "there is no token file 'y'" };
    assert.equal(await c.connect(REASON_STARTUP, 0), null);
    assert.deepEqual(told, []);
    mock.timers.tick(300);
    assert.equal(await c.connect(REASON_STARTUP, 0), null);
    assert.deepEqual(told, [UPDATE_OR_RESTART_MESSAGE]);
    assert.equal(lines.filter((l) => l.includes("there is no token file 'y'")).length, 1, lines.join('\n'));
  });

  it("finds the token file under %LOCALAPPDATA% or the isolated profile, on Windows only, and reads it", () => {
    assert.equal(pipeTokenFile('ContrepointEditor', null, 'win32', { LOCALAPPDATA: 'C:\\Users\\u\\AppData\\Local' }),
      'C:\\Users\\u\\AppData\\Local\\Contrepoint\\pipe\\ContrepointEditor.token');
    assert.equal(pipeTokenFile('X.editor', 'D:\\profile', 'win32', { LOCALAPPDATA: 'C:\\L' }), 'D:\\profile\\Contrepoint\\pipe\\X.editor.token');
    assert.equal(pipeTokenFile('ContrepointEditor', null, 'win32', {}), null);
    assert.equal(pipeTokenFile('ContrepointEditor', null, 'linux', { LOCALAPPDATA: '/x' }), null);

    assert.deepEqual(readPipeToken(null, 'linux'), { kind: 'none' });
    assert.deepEqual(readPipeToken('/any', 'darwin'), { kind: 'none' });
    assert.equal(readPipeToken(null, 'win32').kind, 'unreadable');
    const missing = path.join(os.tmpdir(), `cp-missing-${process.pid}`, 'x.token');
    assert.equal(readPipeToken(missing, 'win32').kind, 'missing');
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'cp-pipe-token-read-'));
    cleanups.push(() => fs.rmSync(dir, { recursive: true, force: true }));
    // A folder where the file should be: it is there but cannot be read.
    assert.equal(readPipeToken(dir, 'win32').kind, 'unreadable');
    fs.writeFileSync(path.join(dir, 't.token'), ' abc \r\n');
    assert.deepEqual(readPipeToken(path.join(dir, 't.token'), 'win32'), { kind: 'token', token: 'abc' });
    assert.equal(pipeTokenMatches('abc', 'abc'), true);
    assert.equal(pipeTokenMatches('abc', 'abd'), false);
    assert.equal(pipeTokenMatches('abc', 'abcd'), false);
    assert.equal(pipeTokenMatches('abc', undefined), false);
    assert.equal(pipeTokenMatches('', ''), false);
  });

  it('compares workspace roots without case on Windows only', () => {
    assert.equal(sameRoots(['C:\\A'], ['c:\\a'], 'win32'), true);
    assert.equal(sameRoots(['/a'], ['/A'], 'linux'), false);
    assert.equal(sameRoots(['/a'], ['/a', '/b'], 'linux'), false);
  });
});

describe('WSL listener', () => {
  async function listener(dir: string, reason: () => void = () => {}, helloTimeoutMs = 300) {
    const l = new WslEditorListener({ side: side(), roots: () => ['/home/me/app'], discoveryDir: async () => dir, log: () => {}, distro: 'Ubuntu', pid: 77, authTimeoutMs: 300, helloTimeoutMs });
    cleanups.push(() => l.dispose());
    void reason;
    return l;
  }

  function appConnects(file: string, token?: string, hello = true): Promise<{ socket: net.Socket; lines: any[] }> {
    const info = JSON.parse(fs.readFileSync(file, 'utf8'));
    return new Promise((resolve) => {
      const socket = net.connect(info.port, '127.0.0.1', () => {
        const lines: any[] = [];
        const reader = new JsonRpcStreamReader();
        socket.on('data', (c) => reader.append(c).forEach((l) => lines.push(JSON.parse(l))));
        socket.on('error', () => undefined);
        socket.write(JSON.stringify({ jsonrpc: '2.0', method: 'editor/auth', params: { token: token ?? info.token } }) + '\n');
        if (hello) socket.write(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'editor/hello', params: { appVersion: '1.0.3', protocolVersion: 1, appPid: 5 } }) + '\n');
        cleanups.push(() => socket.destroy());
        resolve({ socket, lines });
      });
    });
  }

  it('knows WSL by its distribution name, on Linux only', () => {
    assert.equal(isWsl('linux', { WSL_DISTRO_NAME: 'Ubuntu' }), true);
    assert.equal(isWsl('linux', {}), false);
    assert.equal(isWsl('win32', { WSL_DISTRO_NAME: 'Ubuntu' }), false);
    assert.equal(discoveryFileName('Ubuntu 24.04', 9), 'vscode-Ubuntu_24.04-9.json');
  });

  it('writes the discovery file, takes the app with the right token, and a command connection says so', async () => {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-wsl-'));
    cleanups.push(() => fs.rmSync(dir, { recursive: true, force: true }));
    const l = await listener(dir);
    const waiting = l.connect(REASON_COMMAND, 30_000);
    const file = path.join(dir, 'vscode-Ubuntu-77.json');
    const deadline = Date.now() + 30_000;
    while (!fs.existsSync(file) && Date.now() < deadline) await new Promise((r) => setTimeout(r, 10));
    const info = JSON.parse(fs.readFileSync(file, 'utf8'));
    assert.equal(info.distro, 'Ubuntu');
    assert.equal(info.pid, 77);
    assert.equal(info.protocolVersion, 1);
    assert.match(info.token, /^[0-9a-f]{64}$/);

    const { lines } = await appConnects(file);
    const connection = await waiting;
    assert.ok(connection?.isLive);
    const until = Date.now() + 30_000;
    while (!lines.some((m) => m.id === 1) && Date.now() < until) await new Promise((r) => setTimeout(r, 10));
    const hello = lines.find((m) => m.id === 1);
    assert.equal(hello.result.reason, 'command');

    await l.dispose();
    assert.equal(fs.existsSync(file), false, 'the discovery file goes with the listener');
    // The window closing is a leave: the app heard it before the connection ended.
    const left = Date.now() + 30_000;
    while (!lines.some((m) => m.method === 'editor/leaving') && Date.now() < left) await new Promise((r) => setTimeout(r, 10));
    assert.deepEqual(lines.filter((m) => m.method === 'editor/leaving').map((m) => m.params), [{ reason: 'windowClosing' }]);
  });

  it('closes a connection with the wrong token and keeps the one it has', async () => {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-wsl-'));
    cleanups.push(() => fs.rmSync(dir, { recursive: true, force: true }));
    const l = await listener(dir);
    await l.connect(REASON_STARTUP, 0);
    const file = path.join(dir, 'vscode-Ubuntu-77.json');
    const good = await appConnects(file);
    const deadline = Date.now() + 30_000;
    while (!l.connection && Date.now() < deadline) await new Promise((r) => setTimeout(r, 10));
    const kept = l.connection;
    assert.ok(kept);

    const bad = await appConnects(file, 'f'.repeat(64));
    await new Promise<void>((resolve) => bad.socket.once('close', () => resolve()));
    assert.equal(bad.lines.length, 0, 'nothing answered to a wrong token');
    assert.equal(l.connection, kept);
    void good;
  });
});

describe('WSL listener lifecycle', () => {
  function tempDir(): string {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-wsl-'));
    cleanups.push(() => fs.rmSync(dir, { recursive: true, force: true }));
    return dir;
  }

  function make(dir: string, options: Partial<{ helloTimeoutMs: number; roots: () => string[] }> = {}) {
    const l = new WslEditorListener({
      side: side(), roots: options.roots ?? (() => ['/home/me/app']), discoveryDir: async () => dir, log: () => {}, distro: 'Ubuntu', pid: 77,
      authTimeoutMs: 2000, helloTimeoutMs: options.helloTimeoutMs ?? 2000
    });
    cleanups.push(() => l.dispose());
    return l;
  }

  function info(dir: string): { port: number; token: string } {
    return JSON.parse(fs.readFileSync(path.join(dir, 'vscode-Ubuntu-77.json'), 'utf8'));
  }

  function open(port: number): Promise<net.Socket> {
    return new Promise((resolve) => {
      const socket = net.connect(port, '127.0.0.1', () => resolve(socket));
      socket.on('error', () => undefined);
      cleanups.push(() => socket.destroy());
    });
  }

  const closed = (socket: net.Socket) => new Promise<void>((resolve) => socket.once('close', () => resolve()));

  it('closes a connection that sends a long line before its token', async () => {
    const dir = tempDir();
    const l = make(dir);
    await l.connect(REASON_STARTUP, 0);
    const socket = await open(info(dir).port);
    const gone = closed(socket);
    socket.write('x'.repeat(10_000));
    await gone;
  });

  it('closes a connection that sends its token but no hello in time', async () => {
    const dir = tempDir();
    const l = make(dir, { helloTimeoutMs: 200 });
    await l.connect(REASON_STARTUP, 0);
    const { port, token } = info(dir);
    const socket = await open(port);
    const gone = closed(socket);
    socket.write(JSON.stringify({ jsonrpc: '2.0', method: 'editor/auth', params: { token } }) + '\n');
    const started = Date.now();
    await gone;
    assert.ok(Date.now() - started >= 150);
    assert.equal(l.connection, null);
  });

  it('a command that gave up leaves later connections to the background (reason startup)', async () => {
    const dir = tempDir();
    const l = make(dir);
    assert.equal(await l.connect(REASON_COMMAND, 100), null);
    const { port, token } = info(dir);
    const socket = await open(port);
    const lines: any[] = [];
    const reader = new JsonRpcStreamReader();
    socket.on('data', (c) => reader.append(c).forEach((line) => lines.push(JSON.parse(line))));
    socket.write(JSON.stringify({ jsonrpc: '2.0', method: 'editor/auth', params: { token } }) + '\n');
    socket.write(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'editor/hello', params: { appVersion: '1', protocolVersion: 1, appPid: 5 } }) + '\n');
    const deadline = Date.now() + 30_000;
    while (!lines.some((m) => m.id === 1) && Date.now() < deadline) await new Promise((r) => setTimeout(r, 10));
    assert.equal(lines.find((m) => m.id === 1).result.reason, 'startup');
  });

  it('a background connect does not take the reason from a command that waits', async () => {
    const dir = tempDir();
    const l = make(dir);
    await l.connect(REASON_STARTUP, 0);
    const command = l.connect(REASON_COMMAND, 30_000);
    const background = l.connect(REASON_STARTUP, 30_000);
    const { port, token } = info(dir);
    const socket = await open(port);
    const lines: any[] = [];
    const reader = new JsonRpcStreamReader();
    socket.on('data', (c) => reader.append(c).forEach((line) => lines.push(JSON.parse(line))));
    socket.write(JSON.stringify({ jsonrpc: '2.0', method: 'editor/auth', params: { token } }) + '\n');
    socket.write(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'editor/hello', params: { appVersion: '1', protocolVersion: 1, appPid: 5 } }) + '\n');
    const connection = await command;
    assert.ok(connection?.isLive);
    assert.equal(await background, connection);
    const deadline = Date.now() + 30_000;
    while (!lines.some((m) => m.id === 1) && Date.now() < deadline) await new Promise((r) => setTimeout(r, 10));
    assert.equal(lines.find((m) => m.id === 1).result.reason, 'command');
  });

  it('dispose answers a waiting command at once, and ends a connection still before its token', async () => {
    const dir = tempDir();
    const l = make(dir);
    const waiting = l.connect(REASON_COMMAND, 3_600_000); // an hour: that it ends at all is dispose's doing
    const deadline = Date.now() + 30_000;
    while (!fs.existsSync(path.join(dir, 'vscode-Ubuntu-77.json')) && Date.now() < deadline) await new Promise((r) => setTimeout(r, 10));
    const socket = await open(info(dir).port);
    await new Promise((r) => setTimeout(r, 50));
    const gone = closed(socket);
    l.dispose();
    assert.equal(await waiting, null);
    await gone;
  });

  it('does not listen when the folder closed while Windows was asked', async () => {
    const dir = tempDir();
    let roots = ['/home/me/app'];
    const l = new WslEditorListener({
      side: side(), roots: () => roots, log: () => {}, distro: 'Ubuntu', pid: 77,
      discoveryDir: async () => { roots = []; return dir; }
    });
    cleanups.push(() => l.dispose());
    await l.connect(REASON_STARTUP, 0);
    assert.equal(l.discoveryPath, null);
    assert.equal(fs.existsSync(path.join(dir, 'vscode-Ubuntu-77.json')), false);
  });
});

describe('EditorConnection attached', () => {
  it('reads editor/attached and editor/detached itself, and passes other notifications on', async () => {
    const toPeer = new PassThrough();
    const fromPeer = new PassThrough();
    const stream = require('stream').Duplex.from({ readable: toPeer, writable: fromPeer });
    const notified: string[] = [];
    const connection = new EditorConnection(stream, side({ notified: (m) => notified.push(m) }), 'startup', () => {});
    const seen: string[] = [];
    connection.onAttached = () => seen.push('attached');
    connection.onDetached = () => seen.push('detached');
    connection.start();
    const send = (method: string) => toPeer.write(JSON.stringify({ jsonrpc: '2.0', method }) + '\n');
    send('editor/attached');
    await new Promise((r) => setTimeout(r, 20));
    assert.equal(connection.attached, true);
    send('editor/detached');
    send('editor/setArmedChange');
    await new Promise((r) => setTimeout(r, 20));
    assert.equal(connection.attached, false);
    assert.deepEqual(seen, ['attached', 'detached']);
    assert.deepEqual(notified, ['editor/setArmedChange']);
    connection.close();
  });
});

describe('EditorConnection reason', () => {
  it('reads a reason given as a function when the hello is answered', async () => {
    const toPeer = new PassThrough();
    const fromPeer = new PassThrough();
    const stream = require('stream').Duplex.from({ readable: toPeer, writable: fromPeer });
    let reason: 'startup' | 'command' = 'startup';
    const connection = new EditorConnection(stream, side(), () => reason, () => {});
    connection.start();
    reason = 'command';
    const lines: any[] = [];
    const reader = new JsonRpcStreamReader();
    fromPeer.on('data', (c) => reader.append(c).forEach((l) => lines.push(JSON.parse(l))));
    toPeer.write(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'editor/hello', params: { appVersion: '1', protocolVersion: 1, appPid: 1 } }) + '\n');
    await connection.ready;
    assert.equal(lines[0].result.reason, 'command');
    assert.equal(connection.reason, 'command');
    connection.close();
  });
});
