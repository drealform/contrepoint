import { coalesceOpen } from './utils/openCoalescer';
import * as vscode from 'vscode';
import { contributedCommandIds, startWhenTrusted } from './restrictedMode';
import { logger } from './core/logger';
import { getHandsVersionAndBuildInfo } from './utils/version';
import { readSetting } from './utils/settings';
import { BrainScope, resolveBrainScope } from './ipc/brainScope';
import { HANDS_PROTOCOL_VERSION, handsVersion } from './commands/hostInfo';
import {
  GRACEFUL_CLOSE_TIMEOUT_MS, hasBrainEverConnected, killBrainProcess, launchBrainApp, findBrainTerminal, markBrainConnected, runsInTerminal, showBrainTerminal, usesUserSetApp,
  waitForGracefulClose, waitForProcessExit
} from './launcher/brainlauncher';
import { REOPEN_ACTION, StaleAppNotice, userSetAppWarning } from './launcher/appVersionCheck';
import { findWindowsApp, startWindowsApp } from './launcher/wslApp';
import { EditorConnection, EditorLink, PipeEditorClient, REASON_COMMAND, REASON_STARTUP } from './plugin/editorConnection';
import { connectPipe, readPipeToken } from './plugin/editorPipe';
import { isWsl, windowsLocalAppData, WslEditorListener } from './plugin/wslListener';
import { Highlights } from './plugin/highlights';
import { ArmedChange } from './plugin/armedChange';
import { EditorEvents } from './plugin/editorEvents';
import { currentWorkspace, defaultDiffFolder, VsCodeEditor } from './plugin/vscodeEditor';
import { BRAIN_USED_KEY, shouldWarmUpOnStartup, STARTUP_WARMUP_CONCURRENCY, vscodeWarmupDeps, warmLanguageServers } from './plugin/startupWarmup';

/** How long Open App waits for an app it started to connect. */
const APP_START_WAIT_MS = 60_000;

/** How long one try at the app's pipe may take. */
const PIPE_CONNECT_TIMEOUT_MS = 500;

/**
 * Inside WSL the app connects to the window, not the other way round: how long Open App gives an app that is running
 * already to find the window's discovery file and connect before it starts another.
 */
const WSL_RUNNING_APP_WAIT_MS = 2_000;

let link: EditorLink | null = null;
let logChannel: vscode.OutputChannel;

function log(message: string): void {
  const timestamp = new Date().toISOString().substring(11, 23);
  logChannel.appendLine(`[${timestamp}] ${message}`);
}

/** A test window (wb.automationPipe set): window reload is offered, the stale-app warning is not. */
function isAutomationWindow(): boolean {
  return (vscode.workspace.getConfiguration('wb').get<string>('automationPipe', '') ?? '').trim().length > 0;
}

export function activate(context: vscode.ExtensionContext): void {
  // In Restricted Mode only placeholders that explain why; the extension starts fully once the folder is trusted.
  startWhenTrusted(contributedCommandIds(context.extension.packageJSON), context.subscriptions, () => activateTrusted(context));
}

/**
 * The extension is a thin plugin of the app (docs/editor-protocol.md, VS Code): the app runs the only Hands host, and
 * this window answers its editor requests and reports its events. It connects at start and every 2 s while a folder is
 * open and no app is connected; inside WSL the Windows app connects to it instead.
 */
function activateTrusted(context: vscode.ExtensionContext): void {
  logChannel = vscode.window.createOutputChannel('Contrepoint');
  logger.init(logChannel);
  context.subscriptions.push(logChannel);
  const buildInfo = getHandsVersionAndBuildInfo(context);
  log(`=== ${buildInfo} activated ===`);

  const automationWindow = isAutomationWindow();
  const wsl = isWsl();
  let scope: BrainScope | null = null;
  try {
    scope = resolveBrainScope();
  } catch (err) {
    const message = err instanceof Error ? err.message : String(err);
    log(`Contrepoint does not connect to an app: ${message}`);
    void vscode.window.showErrorMessage(`Contrepoint: ${message}`);
  }

  const highlights = new Highlights();
  const armed = new ArmedChange();
  armed.register();
  const events = new EditorEvents((method, params) => link?.connection?.notify(method, params));
  events.register();
  // Inside WSL the app's commit diffs are in the Windows temp folder (%LOCALAPPDATA%\Temp), known once Windows answered.
  let windowsDiffFolder: string | null = null;
  const diffFolders = () => windowsDiffFolder ? [defaultDiffFolder(), windowsDiffFolder] : [defaultDiffFolder()];
  findBrainTerminal(log);
  const editor = new VsCodeEditor({ automationWindow, highlights, armed, events, appInTerminal: runsInTerminal, showApp: showBrainTerminal, log, diffFolders });
  context.subscriptions.push(highlights, armed, events);

  const roots = () => currentWorkspace().roots;
  if (scope && wsl) {
    let localAppData: Promise<string | null> | null = null;
    link = new WslEditorListener({
      side: editor,
      roots,
      discoveryDir: async () => {
        localAppData ??= windowsLocalAppData();
        const lad = await localAppData;
        // Not found (interop off, or Windows slow to answer): asked again the next time.
        if (!lad) localAppData = null;
        else windowsDiffFolder = defaultDiffFolder(`${lad}/Temp`);
        return lad ? `${lad}/Contrepoint/wsl` : null;
      },
      log
    });
  } else if (scope) {
    const pipePath = scope.editorPipePath;
    const tokenFile = scope.editorPipeTokenFile;
    link = new PipeEditorClient({
      connect: () => connectPipe(pipePath, PIPE_CONNECT_TIMEOUT_MS, log), pipeToken: () => readPipeToken(tokenFile), side: editor, roots, log,
      // Windows: the pipe is served but no token proves it the app's (an app older than the extension): said once.
      onAppTooOld: (message) => { if (!automationWindow) void vscode.window.showWarningMessage(`Contrepoint: ${message}`); }
    });
    log(`Connecting to the app's editor pipe '${scope.editorPipeName}' (${scope.kind}) whenever a folder is open.`);
  }

  // Shown once per connection, and never in automation windows.
  const staleAppNotice = new StaleAppNotice(handsVersion, HANDS_PROTOCOL_VERSION, (message, app) => {
    if (automationWindow) return;
    log(message);
    // An app the user set by path is theirs to update: reopening would start the same one, and the warning come back.
    if (usesUserSetApp()) {
      log('Not shown: the app is set by path in the settings.');
      const protocolWarning = userSetAppWarning(HANDS_PROTOCOL_VERSION, app);
      if (protocolWarning) void vscode.window.showWarningMessage(`Contrepoint: ${protocolWarning}`);
      return;
    }
    void vscode.window.showWarningMessage(message, REOPEN_ACTION).then((choice) => {
      if (choice === REOPEN_ACTION) void closeAndReopen(app?.appPid);
    });
  });

  let shownLog = false;
  if (link) {
    /** The app works with this window: the log panel comes forward (once), and an old app is named (once per connection). */
    let inUse: EditorConnection | null = null;
    const appInUse = (connection: EditorConnection) => {
      if (inUse === connection) return;
      inUse = connection;
      if (!shownLog) {
        // The log panel comes forward once the app is in use, not in every window at startup, and never over the
        // terminal the app itself runs in.
        shownLog = true;
        if (!showBrainTerminal(true)) logChannel.show(true);
      }
      staleAppNotice.connected();
      // The hello names the app's version, not its Hands protocol: only the version is compared.
      const app = connection.app;
      if (app) staleAppNotice.appDescribed({ appVersion: app.appVersion, appPid: app.appPid });
    };
    link.onConnected = (connection: EditorConnection) => {
      markBrainConnected();
      // What the app set for its session ends with it: no frozen highlights, no stale paste, no full-text changes for
      // the files it watched, sent to the next app.
      const clearSessionState = () => {
        highlights.clear();
        armed.set(null);
        events.watch([]);
      };
      connection.onClose(() => {
        if (link?.connection) return; // another connection took over (and sets its own)
        clearSessionState();
      });
      // Another editor took the app over (editor/detached): this window keeps its connection but not the app's state.
      connection.onDetached = clearSessionState;
      // Every window connects in the background; the app works with one (editor/attached). Only that one, or the one the
      // user asked for, brings the log panel forward and is remembered.
      connection.onAttached = () => {
        // Remembered per workspace: the next VS Code start warms this workspace's language servers right away.
        void context.workspaceState.update(BRAIN_USED_KEY, true);
        appInUse(connection);
      };
      if (connection.attached) connection.onAttached();
      else if (connection.reason === REASON_COMMAND) appInUse(connection);
    };
    link.start();
    const current = link;
    context.subscriptions.push(
      vscode.workspace.onDidChangeWorkspaceFolders(() => void current.followWorkspace()),
      { dispose: () => current.dispose() }
    );
  }

  /** Starts the app of this window's scope; false when none could be started (the user was told). */
  const startApp = async (): Promise<boolean> => {
    if (!scope) return false;
    if (wsl) {
      const lad = await windowsLocalAppData();
      const program = lad ? findWindowsApp(lad, handsVersion() || '0.0.0') : null;
      if (!program) {
        void vscode.window.showWarningMessage(
          'Contrepoint: open the Contrepoint app in Windows; it connects to this WSL window. No Windows app of this version was found to start.');
        return false;
      }
      return startWindowsApp(program, log);
    }
    return await launchBrainApp(context, log, scope);
  };

  /**
   * Show or Open App / Open App (reason command), and wb.autoLaunchApp at start (reason startup, so opening a window
   * never takes the app from another one): a connected app comes to this window (editor/attach), a running one is
   * asked to connect, else one is started and waited for.
   */
  const openAppOnce = async (reason: typeof REASON_COMMAND | typeof REASON_STARTUP): Promise<void> => {
    if (!link) {
      void vscode.window.showErrorMessage('Contrepoint: wb.pipeName and wb.brainProfileRoot are not valid; see the Contrepoint log.');
      return;
    }
    if (roots().length === 0) {
      void vscode.window.showInformationMessage('Contrepoint works on a folder: open one, and this window connects to the app.');
      return;
    }
    if (await link.connect(reason, wsl ? WSL_RUNNING_APP_WAIT_MS : 0)) {
      // The apps raise their own window; the terminal cannot, so its tab is shown from here.
      if (reason === REASON_COMMAND) showBrainTerminal();
      return;
    }
    if (!(await startApp())) return;
    if (!(await link.connect(reason, APP_START_WAIT_MS))) {
      log(`The app did not connect within ${APP_START_WAIT_MS / 1000} s.`);
      void vscode.window.showWarningMessage(
        `Contrepoint: the app did not connect within ${APP_START_WAIT_MS / 1000} s. This extension needs a Contrepoint app of its version or newer.`);
    }
  };

  // Concurrent calls (autoLaunchApp over Open App, a double invoke) share one start: under WSL a second start shows
  // "Instance Already Running". A command call during a startup one attaches once that ends.
  const openAppCoalesced = coalesceOpen<typeof REASON_COMMAND | typeof REASON_STARTUP>(
    REASON_COMMAND,
    openAppOnce,
    async (reason) => { if (link) await link.connect(reason, 0); });
  const openApp = (reason: typeof REASON_COMMAND | typeof REASON_STARTUP = REASON_COMMAND): Promise<void> => openAppCoalesced(reason);

  /**
   * Close App (Ctrl+Alt+Q): the connected app is asked to close (`window/closeBrain`); it asks its own user first when
   * there is work to lose. Only the app this window started is ended if it then hangs.
   */
  const closeApp = async (): Promise<'closed' | 'kept'> => {
    const connection = link?.connection;
    if (!connection) {
      // Only an app this window started that never connected is ended: one that connected may work with another window.
      if (!hasBrainEverConnected()) {
        killBrainProcess();
        void vscode.window.showInformationMessage('Contrepoint: no app is connected to this window.');
      } else {
        void vscode.window.showInformationMessage('Contrepoint: the app is not connected to this window and was left running.');
      }
      return 'kept';
    }
    const outcome = await connection.closeApp();
    switch (outcome) {
      case 'cancelled':
        void vscode.window.showInformationMessage('Contrepoint stays open: closing was cancelled in the app.');
        return 'kept';
      case 'noAnswer':
        void vscode.window.showWarningMessage('Contrepoint: the app did not answer within 10 s, so it was left running.');
        return 'kept';
      case null:
        void vscode.window.showInformationMessage('Contrepoint: the app works with another window (or is too old to be closed from here); it was left running.');
        return 'kept';
      case 'closing':
        if (!(await waitForGracefulClose(() => connection.isOpen, GRACEFUL_CLOSE_TIMEOUT_MS))) {
          log(`The app did not close within ${GRACEFUL_CLOSE_TIMEOUT_MS / 1000} s; ending the one this window started, if any.`);
          killBrainProcess();
        }
        return 'closed';
    }
  };

  /** The stale-app warning's Close and reopen: closes the app the normal way, waits until it is gone, opens it again. */
  const closeAndReopen = async (appPid: number | null | undefined): Promise<void> => {
    log('Close and reopen: asking the running app to close.');
    if ((await closeApp()) !== 'closed') return;
    // Inside WSL the pid is a Windows process's, which cannot be looked up from here: the closed connection is all there is.
    if (!wsl && !(await waitForProcessExit(appPid, GRACEFUL_CLOSE_TIMEOUT_MS))) log(`The app (PID ${appPid}) has not exited yet; opening it anyway.`);
    await openApp();
  };

  context.subscriptions.push(
    vscode.commands.registerCommand('wb.ping', () => {
      const app = link?.connection?.app;
      void vscode.window.showInformationMessage(app
        ? `The Contrepoint extension is active and connected to the app ${app.appVersion}.`
        : 'The Contrepoint extension is active; no app is connected to this window.');
    }),
    vscode.commands.registerCommand('wb.launchBrain', () => openApp()),
    vscode.commands.registerCommand('wb.focusBrain', () => openApp()),
    vscode.commands.registerCommand('wb.closeBrain', async () => { await closeApp(); })
  );

  const wbConfig = vscode.workspace.getConfiguration('wb');
  if (readSetting<boolean>(wbConfig, 'autoLaunchApp') === true) {
    void openApp(REASON_STARTUP);
  }

  // Restricted Mode never gets here (startWhenTrusted). No pipe and no log panel: a quiet, low-concurrency pass so the
  // language servers are warm when the app's host first asks this window for symbols.
  if (shouldWarmUpOnStartup(readSetting<string>(wbConfig, 'warmupOnStartup'), context.workspaceState.get<boolean>(BRAIN_USED_KEY, false), roots().length > 0)) {
    log(`Warming the language servers at startup (concurrency ${STARTUP_WARMUP_CONCURRENCY}).`);
    const warmup = warmLanguageServers(vscodeWarmupDeps(log), STARTUP_WARMUP_CONCURRENCY);
    context.subscriptions.push({ dispose: () => warmup.cancel() });
  }
}

/**
 * The window closes, reloads or changes its folder: the connection leaves the app (`editor/leaving`, waited for here so
 * VS Code keeps the extension host until it is written); the app stays open and waits.
 */
export function deactivate(): Promise<void> | undefined {
  const leaving = link?.dispose();
  link = null;
  return leaving;
}
