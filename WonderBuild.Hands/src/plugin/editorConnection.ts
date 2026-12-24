import { Duplex } from 'stream';
import { PipeToken, pipeTokenMatches, UPDATE_OR_RESTART_MESSAGE } from './editorPipe';
import { DEFAULT_MAX_LINE_LENGTH } from '../ipc/streamReader';
import { DisconnectedError, JsonRpcPeer, Log, METHOD_NOT_FOUND, RpcError, RpcHandler, TimeoutError } from './jsonRpc';

/** The editor protocol's own version (EditorProtocol.Version), apart from the Hands protocol's. */
export const EDITOR_PROTOCOL_VERSION = 1;

export const REASON_STARTUP = 'startup';
export const REASON_COMMAND = 'command';
export type ConnectReason = typeof REASON_STARTUP | typeof REASON_COMMAND;

/**
 * Why the plugin closes its connection on purpose (`editor/leaving`): its folder closed or changed, its window is
 * closing, or the user disconnected. The app then knows the editor left and was not lost.
 */
export type LeavingReason = 'folderClosed' | 'windowClosing' | 'disconnect';

/** How long a leave waits for `editor/leaving` to be written before the connection closes anyway. */
export const LEAVE_TIMEOUT_MS = 1000;

/** What the app says about itself in `editor/hello`. */
export interface AppInfo {
  appVersion: string;
  appPid: number;
  protocolVersion: number;
}

/** The plugin's answer to `editor/hello` without `protocolVersion` and `reason`, which the connection adds. */
export interface HelloAnswer {
  workspace: { roots: string[]; name: string | null };
  [field: string]: unknown;
}

/** What the editor side of a connection supplies: the answers to the app's requests and its notifications. */
export interface EditorSide {
  /** The handler of an app request; undefined answers -32601. `editor/hello` is the connection's own. */
  handler(method: string): RpcHandler | undefined;
  /** The hello's answer, for this app. */
  hello(app: AppInfo): Promise<HelloAnswer>;
  /** A notification from the app (`editor/setArmedChange`). */
  notified?(method: string, params: any): void;
}

/** `window/closeBrain`'s outcome; null when the app was not asked (too old, or not working with this editor). */
export type CloseOutcome = 'closing' | 'cancelled' | 'noAnswer';

/** How long the app may take to answer `window/closeBrain`: its own 10 s for its user, and some to spare. */
export const CLOSE_APP_TIMEOUT_MS = 15_000;

/**
 * The editor's side of one editor-protocol connection (docs/editor-protocol.md): answers the app's requests from the
 * editor side, sends the editor's events once the app's hello is answered, and the editor's own requests (attach,
 * focus, close). Mirrors EditorPluginConnection (Visual Studio) and contrepoint.nvim.
 */
export class EditorConnection {
  private readonly peer: JsonRpcPeer;
  private helloFrom: AppInfo | null = null;
  private resolveReady!: (app: AppInfo) => void;
  private rejectReady!: (err: Error) => void;
  private appInfo: AppInfo | null = null;

  /** Completes once the app's `editor/hello` is answered; fails when the connection ends first. */
  public readonly ready: Promise<AppInfo>;

  /** The workspace roots the hello announced: the app keeps them for this connection. */
  public announcedRoots: string[] | null = null;

  /** `editor/attached`: the app's Hands client connected to this window's session (the app works with this window). */
  public onAttached: (() => void) | undefined;

  /** `editor/detached`: the app's Hands client left this window's session; the connection stays. */
  public onDetached: (() => void) | undefined;

  /** True between `editor/attached` and `editor/detached`. */
  public attached = false;

  /**
   * @param reason Why this connection was made, read when the hello is answered (the WSL listener learns it only then).
   */
  constructor(stream: Duplex, private readonly side: EditorSide, private reasonOf: ConnectReason | (() => ConnectReason), private readonly log: Log) {
    this.ready = new Promise<AppInfo>((resolve, reject) => {
      this.resolveReady = resolve;
      this.rejectReady = reject;
    });
    this.ready.catch(() => { /* observed: nobody may wait */ });
    this.peer = new JsonRpcPeer(stream, (method) => method === 'editor/hello' ? (p) => this.answerHello(p) : side.handler(method), log);
    this.peer.onAnswered = (method) => {
      if (method === 'editor/hello' && this.helloFrom) {
        this.appInfo = this.helloFrom;
        this.resolveReady(this.helloFrom);
      }
    };
    this.peer.onNotification = (method, params) => {
      if (method === 'editor/attached') {
        this.attached = true;
        this.onAttached?.();
      } else if (method === 'editor/detached') {
        this.attached = false;
        this.onDetached?.();
      } else {
        side.notified?.(method, params);
      }
    };
    this.peer.onClose(() => this.rejectReady(new DisconnectedError('The app disconnected before its hello.')));
  }

  /** Why this connection was made: the hello says it. */
  public get reason(): ConnectReason {
    return typeof this.reasonOf === 'function' ? this.reasonOf() : this.reasonOf;
  }

  /** The underlying peer, for the WSL listener's token check before anything else is read. */
  public get rpc(): JsonRpcPeer {
    return this.peer;
  }

  public start(): void {
    this.peer.start();
  }

  public get isOpen(): boolean {
    return this.peer.isOpen;
  }

  /** The app, once its hello is answered. */
  public get app(): AppInfo | null {
    return this.appInfo;
  }

  /** Events go out only once the app has its session (after the hello): before it, it would not know them. */
  public get isLive(): boolean {
    return this.appInfo !== null && this.peer.isOpen;
  }

  public onClose(listener: () => void): void {
    this.peer.onClose(listener);
  }

  /** Sends an editor event; dropped before the hello and after the end. */
  public notify(method: string, params: unknown): void {
    if (this.isLive) this.peer.notify(method, params);
  }

  /** The user ran a Contrepoint command (`editor/attach`): the app connects to this editor, asking first when it is on another workspace. */
  public attach(): void {
    this.peer.notify('editor/attach', { reason: REASON_COMMAND });
  }

  /** Asks the app to come to the front (`window/focusBrain`); it does so when it works with this editor. */
  public focusApp(): void {
    this.notify('window/focusBrain', {});
  }

  /**
   * Asks the app to close (`window/closeBrain`). Null when the app does not work with this editor (nothing was asked)
   * or is too old to be asked; a connection that drops before the answer counts as closing.
   */
  public async closeApp(timeoutMs: number = CLOSE_APP_TIMEOUT_MS): Promise<CloseOutcome | null> {
    try {
      const answer = await this.peer.request('window/closeBrain', {}, timeoutMs);
      switch (answer?.outcome) {
        case 'closing': return 'closing';
        case 'cancelled': return 'cancelled';
        case 'noAnswer': return 'noAnswer';
        default: return null;
      }
    } catch (err) {
      if (err instanceof RpcError && err.code === METHOD_NOT_FOUND) {
        this.log('The app is too old to be closed from the editor.');
        return null;
      }
      if (err instanceof TimeoutError) return 'noAnswer';
      // The app went before it answered: it closed.
      return 'closing';
    }
  }

  public close(): void {
    this.peer.close();
  }

  /**
   * Ends the connection on purpose: `editor/leaving` `{ reason }` first, so the app knows the editor left and was not
   * lost, then the connection closes once it is written (at most `timeoutMs`). Best effort: before the hello (the app has
   * no session yet) it just closes, and a connection that closes without it counts as lost.
   */
  public leave(reason: LeavingReason, timeoutMs: number = LEAVE_TIMEOUT_MS): Promise<void> {
    if (!this.isLive) {
      this.peer.close();
      return Promise.resolve();
    }
    return this.peer.notifyAndClose('editor/leaving', { reason }, timeoutMs);
  }

  private async answerHello(params: any): Promise<object> {
    const app: AppInfo = {
      appVersion: typeof params?.appVersion === 'string' ? params.appVersion : '',
      appPid: typeof params?.appPid === 'number' ? params.appPid : 0,
      protocolVersion: typeof params?.protocolVersion === 'number' ? params.protocolVersion : 0
    };
    if (app.protocolVersion !== EDITOR_PROTOCOL_VERSION) {
      this.log(`The app speaks editor protocol ${app.protocolVersion}; this extension speaks ${EDITOR_PROTOCOL_VERSION}.`);
    }
    const answer = await this.side.hello(app);
    this.announcedRoots = answer.workspace.roots;
    // Ready (and the events) once the answer is written (onAnswered): sent before it, the app would not know them.
    this.helloFrom = app;
    const reason = this.reason;
    this.reasonOf = reason;
    return { protocolVersion: EDITOR_PROTOCOL_VERSION, ...answer, reason };
  }
}

/** Two workspaces are the same when their roots are, in order (paths compared without case on Windows). */
export function sameRoots(a: readonly string[], b: readonly string[], platform: NodeJS.Platform = process.platform): boolean {
  const key = (p: string) => platform === 'win32' ? p.toLowerCase() : p;
  return a.length === b.length && a.every((root, i) => key(root) === key(b[i]));
}

/** How the extension reaches the app: the app's pipe (native), or the app reaching the extension (WSL). */
export interface EditorLink {
  /** The open connection whose hello is done, or null. */
  readonly connection: EditorConnection | null;
  /** Called for each connection once its hello is answered. */
  onConnected: ((connection: EditorConnection) => void) | undefined;
  /** Starts connecting in the background (reason startup) while a folder is open. */
  start(): void;
  /**
   * Connects now with this reason, waiting up to `waitMs` for an app (0: one try). When connected already, a command
   * sends `editor/attach` instead. Null when no app answered.
   */
  connect(reason: ConnectReason, waitMs: number): Promise<EditorConnection | null>;
  /**
   * The window's folders changed: no folder ends the connection; another folder reconnects (reason startup; the app
   * asks before it switches); a folder while not connected connects now. True when it connected again.
   */
  followWorkspace(): Promise<boolean>;
  /**
   * The window closes (or reloads): the open connection leaves the app (`editor/leaving` `windowClosing`), and nothing
   * connects again. Resolves once the connection has ended.
   */
  dispose(): Promise<void>;
}

export interface PipeClientOptions {
  /** Opens the stream to the app, or null when nothing answers. */
  connect(): Promise<Duplex | null>;
  side: EditorSide;
  /** The window's workspace roots now: nothing connects without one. */
  roots(): string[];
  log: Log;
  retryMs?: number;
  helloTimeoutMs?: number;
  /** How long a command waits between tries for an app it started. */
  pollMs?: number;
  /**
   * Windows: the app's token file for the pipe, read for each connection (readPipeToken). Only the app's hello that
   * carries its token is answered; anything else first closes the connection, and without a token nothing is answered.
   */
  pipeToken?(): PipeToken;
  /**
   * Told once (until a connection succeeds) when the pipe is served but no token proves it the app's: no token file,
   * one that cannot be read, or a hello without a token. Its message asks the user to update or restart the app.
   */
  onAppTooOld?(message: string): void;
  /**
   * How long a refusal for the pipe's token stays quiet (default TOKEN_REFUSAL_GRACE_MS): logged, and told through
   * onAppTooOld, only when attempts meet it again this long after the first.
   */
  refusalGraceMs?: number;
}

/**
 * A refusal for the pipe's token is logged and told only when attempts meet it again this long after the first (the
 * background loop's next try, 2 s later, does): on Windows a plugin can connect to the app's pipe before the app has
 * written its token, and read the old token or none. The next try is answered (EditorPluginClient.TokenRefusalGrace).
 */
export const TOKEN_REFUSAL_GRACE_MS = 1500;

/**
 * The longest line read before the app has proved itself (its token), in characters: `editor/auth` and the hello fit
 * many times over, and a local program that is not the app cannot fill the extension's memory.
 */
export const PRE_AUTH_MAX_LINE_LENGTH = 4096;

/**
 * Keeps the window connected to the app's editor pipe, as EditorPluginClient does for Visual Studio: while not connected
 * and a folder is open it tries every 2 s (reason startup); a command connects at once and may wait for an app it just
 * started.
 */
export class PipeEditorClient implements EditorLink {
  public onConnected: ((connection: EditorConnection) => void) | undefined;
  private current: EditorConnection | null = null;
  private busy: Promise<unknown> = Promise.resolve();
  private timer: ReturnType<typeof setInterval> | undefined;
  private disposed = false;
  private trying = false;
  /** The leave dispose started: a second dispose waits for the same one. */
  private leaving: Promise<void> = Promise.resolve();
  /** The connection waiting for the app's hello: dispose ends it too. */
  private connecting: EditorConnection | null = null;
  /** The last refusal for the pipe's token: logged once, not on every 2 s retry. */
  private lastTokenRefusal: string | null = null;
  /** The user heard onAppTooOld: once until a connection succeeds. */
  private toldAppTooOld = false;
  /** The refusal the last attempt met, and when it was first met: quiet until it lasts refusalGraceMs. */
  private pendingRefusal: { line: string; since: number } | null = null;

  constructor(private readonly options: PipeClientOptions) {}

  public get connection(): EditorConnection | null {
    return this.current?.isLive ? this.current : null;
  }

  public start(): void {
    if (this.timer || this.disposed) return;
    const tick = () => {
      if (this.connection || this.trying || this.options.roots().length === 0) return;
      this.trying = true;
      void this.serially(() => this.connection ? Promise.resolve(this.connection) : this.tryOnce(REASON_STARTUP))
        .catch((err) => this.options.log(`Connecting to the app failed: ${String(err)}`))
        .finally(() => { this.trying = false; });
    };
    this.timer = setInterval(tick, this.options.retryMs ?? 2000);
    tick();
  }

  public async connect(reason: ConnectReason, waitMs: number): Promise<EditorConnection | null> {
    const deadline = Date.now() + waitMs;
    for (;;) {
      const made = await this.serially(async () => {
        // The background loop may have connected meanwhile (reason startup): a command still asks for the app.
        const live = this.connection;
        if (live) {
          if (reason === REASON_COMMAND) live.attach();
          return live;
        }
        return this.tryOnce(reason);
      });
      if (made || this.disposed || Date.now() >= deadline) return made;
      await delay(this.options.pollMs ?? 500);
    }
  }

  public async followWorkspace(): Promise<boolean> {
    let connected = await this.followOnce();
    // A hello answered just before this change announced the old folders, and the connection it made was taken as it is:
    // followed once more, so the app learns the folders the window has now (as EditorPluginClient does).
    const announced = this.connection?.announcedRoots;
    if (announced && !sameRoots(this.options.roots(), announced)) connected = await this.followOnce();
    return connected;
  }

  private async followOnce(): Promise<boolean> {
    const roots = this.options.roots();
    const current = this.connection;
    if (!current || !current.announcedRoots) {
      if (roots.length === 0) return false;
      return (await this.connect(REASON_STARTUP, 0)) !== null;
    }
    if (sameRoots(roots, current.announcedRoots)) return false;
    this.current = null;
    // On purpose: the app hears the editor left (editor/leaving), not that it was lost.
    await current.leave('folderClosed');
    if (roots.length === 0) {
      this.options.log(`The workspace closed (was ${current.announcedRoots[0] ?? 'none'}); left the app.`);
      return false;
    }
    this.options.log(`The workspace is now ${roots[0]} (was ${current.announcedRoots[0] ?? 'none'}); reconnecting to the app.`);
    return (await this.connect(REASON_STARTUP, 0)) !== null;
  }

  public dispose(): Promise<void> {
    if (this.disposed) return this.leaving;
    this.disposed = true;
    if (this.timer) clearInterval(this.timer);
    this.timer = undefined;
    const current = this.current;
    this.current = null;
    this.connecting?.close();
    this.connecting = null;
    this.leaving = current ? current.leave('windowClosing') : Promise.resolve();
    return this.leaving;
  }

  /**
   * A refusal for the pipe's token. Quiet the first time, and while attempts meet it for less than refusalGraceMs; then
   * logged once until it changes, and one that says the app is too old told the user once.
   */
  private refuse(line: string, appTooOld: boolean): void {
    const now = Date.now();
    if (!this.pendingRefusal || this.pendingRefusal.line !== line) {
      this.pendingRefusal = { line, since: now };
      return;
    }
    if (now - this.pendingRefusal.since < (this.options.refusalGraceMs ?? TOKEN_REFUSAL_GRACE_MS)) return;
    if (line !== this.lastTokenRefusal) this.options.log(line);
    this.lastTokenRefusal = line;
    if (!appTooOld || this.toldAppTooOld) return;
    this.toldAppTooOld = true;
    try {
      this.options.onAppTooOld?.(UPDATE_OR_RESTART_MESSAGE);
    } catch (err) {
      this.options.log(`Telling the user about the app's token failed: ${String(err)}`);
    }
  }

  /** One attempt at a time: the background loop and a command never open two connections. */
  private serially<T>(work: () => Promise<T>): Promise<T> {
    const run = this.busy.then(work, work);
    this.busy = run.catch(() => undefined);
    return run;
  }

  /** One attempt: the pipe, then the app's hello. The connection, or null when no app answered. */
  private async tryOnce(reason: ConnectReason): Promise<EditorConnection | null> {
    if (this.disposed) return null;
    const stream = await this.options.connect();
    if (!stream) {
      this.pendingRefusal = null; // no refusal this time: the next one starts quiet again
      return null;
    }
    if (this.disposed) {
      stream.destroy();
      return null;
    }
    // Read once connected, for each connection: the app writes a new token each time it starts. On Windows nothing is
    // answered without one (an app older than the extension, or none started for this profile); tried again later.
    const expected = this.options.pipeToken?.() ?? { kind: 'none' };
    if (expected.kind === 'missing' || expected.kind === 'unreadable') {
      stream.destroy();
      this.refuse(`Not answering the editor pipe: ${expected.reason}.`, true);
      return null;
    }
    const connection = new EditorConnection(stream, this.options.side, reason, this.options.log);
    let refused: { why: string; appTooOld: boolean } | null = null;
    if (expected.kind === 'token') {
      // Nothing is answered before the app's hello with the token: whatever serves the pipe may be another user's
      // program that took its name first. Until then only short lines are read.
      connection.rpc.maxLineLength = PRE_AUTH_MAX_LINE_LENGTH;
      let admitted = false;
      connection.rpc.gate = (message) => {
        if (admitted) return false;
        const hello = message?.method === 'editor/hello' && message.id !== undefined && message.id !== null;
        const given = message?.params?.pipeToken;
        if (hello && pipeTokenMatches(expected.token, given)) {
          admitted = true;
          connection.rpc.maxLineLength = DEFAULT_MAX_LINE_LENGTH;
          return false;
        }
        refused = !message ? { why: 'its first line was not a JSON object', appTooOld: false }
          : !hello ? { why: `it sent '${String(message.method ?? 'an answer')}' before the app's hello`, appTooOld: false }
            : typeof given !== 'string' ? { why: 'its hello carries no token (an app older than this extension)', appTooOld: true }
              : { why: "its hello does not carry the token of the app's token file", appTooOld: false };
        connection.close();
        return true;
      };
    }
    this.connecting = connection;
    connection.start();
    try {
      await withTimeout(connection.ready, this.options.helloTimeoutMs ?? 10_000, 'The app did not say hello in time.');
    } catch (err) {
      connection.close();
      const why = refused as { why: string; appTooOld: boolean } | null;
      if (why) this.refuse(why.appTooOld ? `Not connecting to the pipe: ${why.why}.` : `Not connecting to the pipe: ${why.why}; it may be another user's program.`, why.appTooOld);
      else {
        this.pendingRefusal = null;
        if (!this.disposed) this.options.log(`The app did not start a session: ${err instanceof Error ? err.message : String(err)}`);
      }
      return null;
    } finally {
      if (this.connecting === connection) this.connecting = null;
    }
    if (this.disposed) {
      connection.close();
      return null;
    }
    this.current?.close();
    this.current = connection;
    connection.onClose(() => {
      if (this.current === connection) this.current = null;
      this.options.log('The app disconnected.');
    });
    const app = connection.app!;
    this.pendingRefusal = null;
    this.lastTokenRefusal = null;
    this.toldAppTooOld = false;
    this.options.log(`Connected to the app ${app.appVersion} (pid ${app.appPid}) (${reason}).`);
    try {
      this.onConnected?.(connection);
    } catch (err) {
      this.options.log(`Handling the app's connection failed: ${String(err)}`);
    }
    return connection.isOpen ? connection : null;
  }
}

export function delay(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

export function withTimeout<T>(work: Promise<T>, ms: number, message: string): Promise<T> {
  return new Promise<T>((resolve, reject) => {
    const timer = setTimeout(() => reject(new TimeoutError(message)), ms);
    work.then(
      (value) => { clearTimeout(timer); resolve(value); },
      (err) => { clearTimeout(timer); reject(err); }
    );
  });
}
