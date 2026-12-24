import * as crypto from 'crypto';
import * as fs from 'fs';
import * as net from 'net';
import * as path from 'path';
import { execFile } from 'child_process';
import { ConnectReason, EditorConnection, EditorLink, EditorSide, EDITOR_PROTOCOL_VERSION, PRE_AUTH_MAX_LINE_LENGTH, REASON_COMMAND, REASON_STARTUP, sameRoots } from './editorConnection';
import { Log } from './jsonRpc';
import { DEFAULT_MAX_LINE_LENGTH } from '../ipc/streamReader';

export { PRE_AUTH_MAX_LINE_LENGTH };

/** True when the extension runs inside WSL (Remote - WSL): the Windows app then reaches it over TCP. */
export function isWsl(platform: NodeJS.Platform = process.platform, env: NodeJS.ProcessEnv = process.env): boolean {
  return platform === 'linux' && (env.WSL_DISTRO_NAME ?? '').trim().length > 0;
}

/** The discovery file's name: one per VS Code window (its extension host's process). */
export function discoveryFileName(distro: string, pid: number): string {
  return `vscode-${distro.replace(/[^\w.-]/g, '_') || 'linux'}-${pid}.json`;
}

/**
 * The Windows user's %LOCALAPPDATA% as a WSL path, asked once through cmd.exe and wslpath (as contrepoint.nvim does);
 * null when Windows cannot be asked (interop off).
 */
export async function windowsLocalAppData(): Promise<string | null> {
  const run = (file: string, args: string[], cwd?: string) => new Promise<string | null>((resolve) => {
    execFile(file, args, { cwd, timeout: 10_000, windowsHide: true }, (err, stdout) => resolve(err ? null : String(stdout).trim()));
  });
  // /d: no AutoRun command of the user's, whose output would land in front of the path.
  const win = await run('cmd.exe', ['/d', '/c', 'echo %LOCALAPPDATA%'], fs.existsSync('/mnt/c') ? '/mnt/c' : undefined);
  if (!win || win.includes('%')) return null;
  return await run('wslpath', ['-u', win]) || null;
}

export interface WslListenerOptions {
  side: EditorSide;
  roots(): string[];
  /** The folder the discovery file goes in (%LOCALAPPDATA%\Contrepoint\wsl as a WSL path), or null when unknown. */
  discoveryDir(): Promise<string | null>;
  log: Log;
  distro?: string;
  pid?: number;
  /** How long a connection may take to send its token. */
  authTimeoutMs?: number;
  /** How long an authenticated connection may take to finish the app's hello. */
  helloTimeoutMs?: number;
}

/**
 * Inside WSL the Windows app cannot reach a Unix socket of the distribution, so the roles turn (docs/editor-protocol.md,
 * Transport): the extension listens on 127.0.0.1 and writes a discovery file into the Windows user's profile; the app
 * watches that folder, connects, and sends the file's token first. A connection that sends no right token within 10 s is
 * closed; a newer connection replaces an older one only once it has sent the right token.
 */
export class WslEditorListener implements EditorLink {
  public onConnected: ((connection: EditorConnection) => void) | undefined;
  private server: net.Server | null = null;
  private token = '';
  private discoveryFile: string | null = null;
  private current: EditorConnection | null = null;
  /** The reason the next connection's hello gives: a command waits for the app it asked for. */
  private pendingReason: ConnectReason = REASON_STARTUP;
  private waiters: ((connection: EditorConnection | null) => void)[] = [];
  private disposed = false;
  private starting: Promise<void> | null = null;
  /** The leave dispose started: a second dispose waits for the same one. */
  private leaving: Promise<void> = Promise.resolve();
  /** Every socket accepted and not yet closed, the ones still before their token or hello included. */
  private readonly sockets = new Set<net.Socket>();

  constructor(private readonly options: WslListenerOptions) {}

  public get connection(): EditorConnection | null {
    return this.current?.isLive ? this.current : null;
  }

  /** Where the app looks for this window (for the log and tests). */
  public get discoveryPath(): string | null {
    return this.discoveryFile;
  }

  public start(): void {
    if (this.options.roots().length === 0) return;
    void this.listen();
  }

  public async connect(reason: ConnectReason, waitMs: number): Promise<EditorConnection | null> {
    const live = this.connection;
    if (live) {
      if (reason === REASON_COMMAND) live.attach();
      return live;
    }
    await this.listen();
    // The app may have connected while the listener started: nothing would wake a waiter for it.
    if (this.connection) return this.connect(reason, 0);
    if (waitMs <= 0 || this.disposed) return null;
    // A background connect does not take the reason from a command that still waits.
    if (reason === REASON_COMMAND || this.waiters.length === 0) this.pendingReason = reason;
    return await new Promise<EditorConnection | null>((resolve) => {
      const done = (connection: EditorConnection | null) => {
        clearTimeout(timer);
        this.waiters = this.waiters.filter((w) => w !== done);
        // Nobody waits any more: a connection that comes later is the background's, and asks first.
        if (!connection && this.waiters.length === 0) this.pendingReason = REASON_STARTUP;
        resolve(connection);
      };
      const timer = setTimeout(() => done(null), waitMs);
      this.waiters.push(done);
    });
  }

  public async followWorkspace(): Promise<boolean> {
    const roots = this.options.roots();
    const current = this.connection;
    if (current?.announcedRoots && sameRoots(roots, current.announcedRoots)) return false;
    if (current) {
      this.current = null;
      // On purpose: the app hears the editor left (editor/leaving), not that it was lost.
      await current.leave('folderClosed');
    }
    // A new discovery file (new port and token): the app connects again, and asks before it switches.
    await this.stopListening();
    if (roots.length === 0) return false;
    await this.listen();
    return false;
  }

  public dispose(): Promise<void> {
    if (this.disposed) return this.leaving;
    this.disposed = true;
    const current = this.current;
    this.current = null;
    for (const waiter of [...this.waiters]) waiter(null);
    // Stopped after the leave: stopping destroys every socket, the connection's too, which would drop its last line.
    const left = current ? current.leave('windowClosing') : Promise.resolve();
    this.leaving = left.then(() => this.stopListening());
    return this.leaving;
  }

  private listen(): Promise<void> {
    if (this.server || this.disposed) return Promise.resolve();
    this.starting ??= this.startListening().finally(() => { this.starting = null; });
    return this.starting;
  }

  private async startListening(): Promise<void> {
    const dir = await this.options.discoveryDir();
    // The folder may have closed (or the window gone) while Windows was asked.
    if (this.disposed || this.options.roots().length === 0) return;
    if (!dir) {
      this.options.log('WSL: the Windows %LOCALAPPDATA% folder was not found (is WSL interop on?); the Windows app cannot find this window.');
      return;
    }
    const server: net.Server = net.createServer((socket) => this.accept(socket, server));
    try {
      await new Promise<void>((resolve, reject) => {
        server.once('error', reject);
        server.listen(0, '127.0.0.1', () => resolve());
      });
    } catch (err) {
      this.options.log(`WSL: could not listen on 127.0.0.1: ${String(err)}`);
      return;
    }
    if (this.disposed || this.options.roots().length === 0) {
      server.close();
      return;
    }
    // Without a listener, a later error (none is expected once listening) would end the extension host.
    server.on('error', (err) => this.options.log(`WSL: the listener failed: ${String(err)}`));
    this.server = server;
    this.token = crypto.randomBytes(32).toString('hex');
    const port = (server.address() as net.AddressInfo).port;
    const distro = this.options.distro ?? process.env.WSL_DISTRO_NAME ?? '';
    const pid = this.options.pid ?? process.pid;
    const file = path.posix.join(dir, discoveryFileName(distro, pid));
    const tmp = `${file}.tmp`;
    try {
      // Only this user reads the token (where the file system keeps modes: Windows' own folder ignores them).
      fs.mkdirSync(dir, { recursive: true, mode: 0o700 });
      fs.writeFileSync(tmp, JSON.stringify({ port, token: this.token, distro, pid, protocolVersion: EDITOR_PROTOCOL_VERSION }), { mode: 0o600 });
      fs.renameSync(tmp, file);
      this.discoveryFile = file;
      this.options.log(`WSL: listening on 127.0.0.1:${port}; discovery file ${file}.`);
    } catch (err) {
      // A listener without a discovery file looks ready, yet the app can never find it.
      this.options.log(`WSL: could not write the discovery file in ${dir}: ${String(err)}`);
      try {
        fs.rmSync(tmp, { force: true });
      } catch {
        // Never written.
      }
      await this.stopListening();
    }
  }

  private async stopListening(): Promise<void> {
    if (this.discoveryFile) {
      try {
        fs.rmSync(this.discoveryFile, { force: true });
      } catch {
        // Gone already.
      }
      this.discoveryFile = null;
    }
    const server = this.server;
    this.server = null;
    // close() waits for every accepted socket: one still before its token or hello would hold it up to 10 s.
    for (const socket of [...this.sockets]) socket.destroy();
    this.sockets.clear();
    if (server) await new Promise<void>((resolve) => server.close(() => resolve()));
  }

  private accept(socket: net.Socket, server: net.Server): void {
    // A listener stopped (or not yet published) takes nobody.
    if (this.disposed || this.server !== server) {
      socket.destroy();
      return;
    }
    this.sockets.add(socket);
    socket.once('close', () => this.sockets.delete(socket));
    const token = this.token;
    // The hello's reason: a command that waits for an app says so; the background otherwise.
    const connection = new EditorConnection(socket, this.options.side, () => this.pendingReason, this.options.log);
    // Until the token, any local program may be on the other end: it is read in small lines only.
    connection.rpc.maxLineLength = PRE_AUTH_MAX_LINE_LENGTH;
    let authenticated = false;
    let timer = setTimeout(() => {
      if (!authenticated) {
        this.options.log('WSL: a connection sent no token within 10 s; closed.');
        connection.close();
      }
    }, this.options.authTimeoutMs ?? 10_000);
    connection.rpc.gate = (message) => {
      if (authenticated) return false;
      if (message?.method === 'editor/auth' && typeof message?.params?.token === 'string' && safeEqual(message.params.token, token)) {
        authenticated = true;
        connection.rpc.maxLineLength = DEFAULT_MAX_LINE_LENGTH;
        clearTimeout(timer);
        timer = setTimeout(() => {
          if (!connection.app) {
            this.options.log('WSL: the app sent its token but no hello within 10 s; closed.');
            connection.close();
          }
        }, this.options.helloTimeoutMs ?? 10_000);
        return true;
      }
      this.options.log('WSL: a connection did not send the right token first; closed.');
      connection.close();
      return true;
    };
    connection.onClose(() => {
      clearTimeout(timer);
      if (this.current === connection) {
        this.current = null;
        this.options.log('WSL: the app disconnected.');
      }
    });
    connection.start();
    void connection.ready.then((app) => {
      clearTimeout(timer);
      // The window went, or its folder changed, during the hello: this connection is not for it any more.
      if (this.disposed || !connection.isOpen) {
        connection.close();
        return;
      }
      // Only an authenticated connection whose hello is done replaces the one before.
      if (this.current && this.current !== connection) this.current.close();
      this.current = connection;
      this.pendingReason = REASON_STARTUP;
      this.options.log(`WSL: connected to the app ${app.appVersion} (pid ${app.appPid}) (${connection.reason}).`);
      try {
        this.onConnected?.(connection);
      } catch (err) {
        this.options.log(`Handling the app's connection failed: ${String(err)}`);
      }
      for (const waiter of this.waiters.splice(0)) waiter(connection);
    }, () => undefined);
  }
}

function safeEqual(a: string, b: string): boolean {
  const x = Buffer.from(a);
  const y = Buffer.from(b);
  return x.length === y.length && crypto.timingSafeEqual(x, y);
}

