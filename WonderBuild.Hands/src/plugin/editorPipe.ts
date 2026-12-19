import * as crypto from 'crypto';
import * as fs from 'fs';
import * as net from 'net';
import * as path from 'path';

/** The editor pipe the app serves for the default profile (EditorProtocol.DefaultPipeName). */
export const DEFAULT_EDITOR_PIPE = 'ContrepointEditor';

/**
 * The app's editor pipe for this window (EditorProtocol.PipeName): the default one, or for an isolated profile
 * (wb.pipeName with wb.brainProfileRoot, the app started with --hands-pipe and --profile-root) that Hands pipe name
 * plus ".editor".
 */
export function editorPipeName(isolatedPipeName: string | null): string {
  return isolatedPipeName ? `${isolatedPipeName}.editor` : DEFAULT_EDITOR_PIPE;
}

/**
 * Where a pipe of this name lives, as .NET serves it: a Windows named pipe, or on Linux and macOS the Unix socket
 * CoreFxPipe_<name> in TMPDIR, else /tmp (Path.GetTempPath).
 */
export function editorPipePath(name: string, platform: NodeJS.Platform = process.platform, env: NodeJS.ProcessEnv = process.env): string {
  if (platform === 'win32') return `\\\\.\\pipe\\${name}`;
  const tmp = (env.TMPDIR ?? '').replace(/\/+$/, '') || '/tmp';
  return path.posix.join(tmp, `CoreFxPipe_${name}`);
}

/**
 * Why the socket at `socketPath` is not the app's own, or null when it may be: in a shared /tmp anyone can create the
 * socket's name first, and whatever serves it would get the editor's text. Only a socket of this user's is used. Windows
 * is checked by the app's token in the hello (pipeTokenFile).
 */
export function socketRefusal(socketPath: string, platform: NodeJS.Platform = process.platform, uid: number | undefined = process.getuid?.()): string | null {
  if (platform === 'win32') return null;
  let stat: fs.Stats;
  try {
    stat = fs.lstatSync(socketPath);
  } catch {
    return null; // nothing there: connecting fails on its own
  }
  if (!stat.isSocket()) return `${socketPath} is not a socket`;
  if (uid !== undefined && stat.uid !== uid) return `${socketPath} belongs to another user`;
  return null;
}

/**
 * Windows: the file where the app keeps its editor pipe's token (EditorPipeToken.FileFor): `Contrepoint\pipe\<pipe>.token`
 * under %LOCALAPPDATA%, or under the isolated profile's root (wb.brainProfileRoot). Another local user could create the
 * pipe's name before the app; only the user, SYSTEM and Administrators can read this file, and the app sends its token
 * in its hello. Null elsewhere (a Unix socket's owner is checked instead, socketRefusal) or when %LOCALAPPDATA% is unset
 * (readPipeToken then refuses the pipe).
 */
export function pipeTokenFile(editorPipeName: string, profileRoot: string | null, platform: NodeJS.Platform = process.platform,
  env: NodeJS.ProcessEnv = process.env): string | null {
  if (platform !== 'win32') return null;
  const base = profileRoot ?? env.LOCALAPPDATA;
  if (!base) return null;
  return path.win32.join(base, 'Contrepoint', 'pipe', `${editorPipeName}.token`);
}

/**
 * What the token file says for one connection: no check (not Windows), its token, no file (an app older than the
 * plugin, or none started for this profile), or a file that cannot be read (%LOCALAPPDATA% unset too). Only `token`
 * lets the pipe be answered on Windows.
 */
export type PipeToken = { kind: 'none' } | { kind: 'token'; token: string } | { kind: 'missing'; reason: string } | { kind: 'unreadable'; reason: string };

/** Reads the token file (again for each connection: the app writes a new token each time it starts). */
export function readPipeToken(file: string | null, platform: NodeJS.Platform = process.platform): PipeToken {
  if (platform !== 'win32') return { kind: 'none' };
  if (!file) return { kind: 'unreadable', reason: '%LOCALAPPDATA% is not set, so the app\'s token file is not known' };
  try {
    return { kind: 'token', token: fs.readFileSync(file, 'utf8').trim() };
  } catch (err) {
    const code = (err as NodeJS.ErrnoException).code;
    if (code === 'ENOENT' || code === 'ENOTDIR') return { kind: 'missing', reason: `there is no token file '${file}'` };
    return { kind: 'unreadable', reason: `the token file '${file}' cannot be read (${String((err as Error).message ?? err)})` };
  }
}

/**
 * What the extension tells its user, once, when it does not answer the pipe for want of a token (EditorPipeToken.
 * UpdateOrRestartMessage).
 */
export const UPDATE_OR_RESTART_MESSAGE =
  'The Contrepoint app on the editor pipe is older than this plugin, or was not started for this profile: update or restart the Contrepoint app.';

/** True when the hello's `given` token is `expected`, compared in constant time; an empty expected token matches nothing. */
export function pipeTokenMatches(expected: string, given: unknown): boolean {
  if (expected.length === 0 || typeof given !== 'string') return false;
  const a = Buffer.from(expected);
  const b = Buffer.from(given);
  return a.length === b.length && crypto.timingSafeEqual(a, b);
}

/** The last refusal of a Unix socket connectPipe logged (another user's, or not a socket): logged once, not on every 2 s retry. */
let lastRefusalLine: string | null = null;

/**
 * Connects to the app's pipe; null when nothing answers within the timeout. On Linux and macOS a socket of another user
 * is never used. On Windows the pipe is the app's when its hello carries the token of pipeTokenFile (PipeEditorClient).
 */
export function connectPipe(pipePath: string, timeoutMs: number, log: (message: string) => void = () => {}): Promise<net.Socket | null> {
  const refusal = socketRefusal(pipePath);
  if (refusal) {
    // Logged once, not on every 2 s retry.
    const line = `Not connecting: ${refusal}.`;
    if (line !== lastRefusalLine) log(line);
    lastRefusalLine = line;
    return Promise.resolve(null);
  }
  lastRefusalLine = null;
  return new Promise<net.Socket | null>((resolve) => {
    const socket = net.connect(pipePath);
    let done = false;
    const finish = (result: net.Socket | null) => {
      if (done) return;
      done = true;
      clearTimeout(timer);
      socket.removeListener('error', onError);
      if (!result) socket.destroy();
      resolve(result);
    };
    const onError = () => finish(null);
    const timer = setTimeout(() => finish(null), timeoutMs);
    socket.once('connect', () => finish(socket));
    socket.once('error', onError);
  });
}
