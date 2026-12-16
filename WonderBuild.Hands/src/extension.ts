import * as vscode from 'vscode';
import { contributedCommandIds, startWhenTrusted } from './restrictedMode';
import * as fs from 'fs';
import * as path from 'path';
import { createConfiguredRouter, isAutomationWindow } from './commands/dispatcher';
import { watchProblemsSummary } from './commands/problemsCommands';
import { watchDirtyFiles } from './commands/dirtyFilesWatch';
import { LanguageIndexWatch, watchLanguageIndex } from './commands/languageIndex';
import { invalidateSymbolOutline, setHarnessFallbackHandler, setScopeMemory, warmWorkspaceSymbolCache } from './commands/workspaceCommands';
import { showHarnessKnowledgeNotice } from './harnessKnowledgeNotice';
import { NamedPipeServer, removeStaleUnixSocket } from './ipc/pipeServer';
import { BrainScope, fallbackBrainScope, resolveBrainScope } from './ipc/brainScope';
import { HANDS_PROTOCOL_VERSION, handsVersion, hostKindOf, onAppDescribed } from './commands/hostInfo';
import { focusOrSpawnBrain, launchBrainApp, killBrainProcess, waitForGracefulClose, waitForProcessExit, GRACEFUL_CLOSE_TIMEOUT_MS, markBrainConnected, hasBrainEverConnected, usesUserSetApp } from './launcher/brainlauncher';
import { askBrainToClose, CLOSE_ANSWER_TIMEOUT_MS, CloseOutcome } from './launcher/closeRequest';
import { REOPEN_ACTION, StaleAppNotice, userSetAppWarning } from './launcher/appVersionCheck';
import { initRepositoryContext, resetRepositoryChoice } from './repoContext';
import { BRAIN_ATTACH_METHOD, BRAIN_STATUS_METHOD, BrainAttachReason, buildAttachRequest, controlPipePathFor, requestBrainControl } from './ipc/brainControl';
import { mutationTracker } from './tracking/mutationTracker';
import { clearMutationDecorations } from './commands/editorShared';
import { logger } from './core/logger';
import { isDirectApplyReason } from './core/applyReasons';
import { getHandsVersionAndBuildInfo } from './utils/version';
import { getSettingWithLegacy } from './utils/legacySettings';
import { BRAIN_USED_KEY, LAST_SCOPES_KEY, STARTUP_WARMUP_CONCURRENCY, shouldWarmUpOnStartup } from './startupWarmup';


let pipeServer: NamedPipeServer | null = null;
/** The bridge this window serves once its pipe server listens (see ensurePipeServerStarted). */
let activeScope: BrainScope | null = null;
let pipeServerReady: Promise<NamedPipeServer> | null = null;
let logChannel: vscode.OutputChannel;
let extensionContext: vscode.ExtensionContext | undefined;
let problemsWatch: ReturnType<typeof watchProblemsSummary> | undefined;
let languageIndexWatch: LanguageIndexWatch | undefined;
let dirtyFilesWatch: ReturnType<typeof watchDirtyFiles> | undefined;
let staleAppNotice: StaleAppNotice | undefined;
let repositoryContext: { onBridgeConnected: () => Promise<void> } | undefined;

/** Before falling back, the default pipe is retried briefly: a window just reloaded may still hold it for a moment. */
const DEFAULT_PIPE_RETRY_DELAYS_MS = [300, 700];

function log(msg: string): void {
  const timestamp = new Date().toISOString().substring(11, 23);
  logChannel.appendLine(`[${timestamp}] ${msg}`);
}

/**
 * Starts this window's pipe server once and resolves when it listens. The configured pipe is used; when that is the
 * shared default pipe and another editor window already serves it, this window serves its own fallback pipe instead,
 * and a Brain launched from here is pointed at it (see activeScope). Isolated pipes never fall back.
 */
function ensurePipeServerStarted(context?: vscode.ExtensionContext): Promise<NamedPipeServer> {
  if (!pipeServerReady) {
    pipeServerReady = startPipeServer(context).catch((err: unknown) => {
      pipeServerReady = null;
      const message = err instanceof Error ? err.message : String(err);
      log(`Could not start the IPC server: ${message}`);
      void vscode.window.showErrorMessage(`The Contrepoint extension could not open its connection to the app: ${message}`);
      throw err;
    });
  }
  return pipeServerReady;
}

async function startPipeServer(context?: vscode.ExtensionContext): Promise<NamedPipeServer> {
  log(context ? `Starting Named Pipe IPC server (${getHandsVersionAndBuildInfo(context)})...` : 'Starting Named Pipe IPC server...');
  const configured = resolveBrainScope();
  // Hands activates in every window at startup; its log panel only comes forward once the bridge is in use.
  logChannel.show(true);

  for (let attempt = 0; ; attempt++) {
    try {
      return await listenOn(configured);
    } catch (err: unknown) {
      const inUse = (err as { code?: string })?.code === 'EADDRINUSE';
      if (inUse && attempt === 0 && (await removeStaleUnixSocket(configured.pipePath))) {
        log(`Removed a stale socket file left at ${configured.pipePath}; listening again.`);
        continue;
      }
      if (!inUse || configured.kind !== 'default') throw err;
      if (attempt < DEFAULT_PIPE_RETRY_DELAYS_MS.length) {
        await new Promise((resolve) => setTimeout(resolve, DEFAULT_PIPE_RETRY_DELAYS_MS[attempt]));
        continue;
      }
      const fallback = fallbackBrainScope(hostKindOf(vscode.env?.appName ?? ''), process.pid);
      log(`Pipe '${configured.pipeName}' is served by another editor window; this window serves '${fallback.pipeName}'. ` +
        'A Brain launched from here connects to it.');
      return await listenOn(fallback);
    }
  }
}

async function listenOn(scope: BrainScope): Promise<NamedPipeServer> {
  log(`IPC scope: pipe '${scope.pipeName}' (${scope.kind})${scope.isIsolated ? `, isolated profile '${scope.profileRoot}'` : ''}`);
  const server = new NamedPipeServer(scope.pipePath, createConfiguredRouter(), log, () => {
    markBrainConnected();
    staleAppNotice?.connected();
    dirtyFilesWatch?.reset();
    // Remembered per workspace: the next VS Code start warms this workspace's outline right away.
    void extensionContext?.workspaceState.update(BRAIN_USED_KEY, true);
    void warmWorkspaceSymbolCache();
    problemsWatch?.pushNow();
    languageIndexWatch?.start();
    languageIndexWatch?.pushNow();
    void repositoryContext?.onBridgeConnected();
  });
  await server.listen();
  pipeServer = server;
  activeScope = scope;
  return server;
}

/** The started pipe server, or undefined when it could not start (already reported to the user). */
async function pipeServerOrReported(context: vscode.ExtensionContext): Promise<NamedPipeServer | undefined> {
  try {
    return await ensurePipeServerStarted(context);
  } catch {
    return undefined;
  }
}

/** Stops listening; a connected Brain is told this window is leaving and stays open (it is never closed from here). */
function stopPipeServer(): Promise<void> {
  const server = pipeServer;
  pipeServer = null;
  pipeServerReady = null;
  activeScope = null;
  return server ? server.detach() : Promise.resolve();
}

/**
 * Asks a running Brain (the one of this window's profile) to connect to this window. Returns false when no Brain
 * answers, so the caller can start one. The Brain decides itself whether it connects at once or asks the user first.
 */
async function askRunningBrain(scope: BrainScope, reason: BrainAttachReason): Promise<boolean> {
  const request = buildAttachRequest(
    scope.pipeName,
    vscode.workspace.workspaceFolders?.[0]?.uri.fsPath,
    vscode.workspace.name,
    reason);
  const answer = await requestBrainControl(controlPipePathFor(scope), BRAIN_ATTACH_METHOD, request);
  switch (answer.kind) {
    case 'none':
      log(`No Contrepoint app answered on its control pipe (${reason}).`);
      return false;
    case 'error':
      log(`The running app refused the request to connect: ${answer.message}`);
      return true;
    case 'status':
      log(`Asked the running app to connect to this window (${reason}); it was ${answer.status.connected ? `connected to '${answer.status.connectedPipeName}'` : 'not connected'}.`);
      return true;
  }
}

/**
 * At startup (also after a reload or a folder switch in this window): when a Brain of this window's profile runs and
 * no editor is connected to it, listen and ask it to connect. Nothing happens without such a Brain, so windows of
 * people who do not use WonderBuild stay quiet.
 */
async function attachToWaitingBrain(context: vscode.ExtensionContext): Promise<boolean> {
  let configured: BrainScope;
  try {
    configured = resolveBrainScope();
  } catch {
    return false; // Reported when the bridge is first used.
  }
  const status = await requestBrainControl(controlPipePathFor(configured), BRAIN_STATUS_METHOD);
  if (status.kind !== 'status' || status.status.connected) return false;

  const server = await pipeServerOrReported(context);
  if (!server || server.isConnected || !activeScope) return false;
  log('A Contrepoint app is open and waiting for an editor; asking it to connect to this window.');
  void warmWorkspaceSymbolCache();
  return askRunningBrain(activeScope, 'startup');
}

/**
 * Asks the connected Brain to close (`window/closeBrain`, as Close App does). When it closes, waits for it to write its
 * history and disconnect; only the Brain this window started is ended if it then hangs.
 */
async function closeConnectedBrain(server: NamedPipeServer): Promise<CloseOutcome> {
  // The Brain asks its user first when there is work to lose and answers (see closeRequest.ts).
  const outcome = await askBrainToClose(() => {
    server.notify('window/closeBrain', {});
    server.notify('CLOSE_BRAIN', {});
  }, () => server.isConnected);
  if (outcome === 'closing' && !(await waitForGracefulClose(() => server.isConnected, GRACEFUL_CLOSE_TIMEOUT_MS))) {
    log(`The Brain did not close within ${GRACEFUL_CLOSE_TIMEOUT_MS / 1000} s; ending the one this window started, if any.`);
    killBrainProcess();
  }
  return outcome;
}

/**
 * Waits until the closed app is gone: its process when it said which (host/getInfo), else until its control pipe no
 * longer answers (an older app). A second app started earlier would find the profile still held.
 */
async function waitUntilAppGone(appPid: number | null | undefined): Promise<void> {
  if (appPid) {
    if (!(await waitForProcessExit(appPid, GRACEFUL_CLOSE_TIMEOUT_MS))) log(`The app (PID ${appPid}) has not exited yet; opening it anyway.`);
    return;
  }
  const scope = activeScope;
  if (!scope) return;
  const deadline = Date.now() + GRACEFUL_CLOSE_TIMEOUT_MS;
  while (Date.now() < deadline) {
    if ((await requestBrainControl(controlPipePathFor(scope), BRAIN_STATUS_METHOD)).kind === 'none') return;
    await new Promise((resolve) => setTimeout(resolve, 100));
  }
  log('The closed app still answers on its control pipe; opening it anyway.');
}

/**
 * Show or Open App / Open App (reason 'command'), and wb.autoLaunchApp at startup ('startup', so opening a window never
 * takes a Brain from another one): focus the connected Brain, else ask a running one to come here, else start one.
 */
async function connectOrLaunchBrain(
  context: vscode.ExtensionContext,
  server: NamedPipeServer,
  focusWhenConnected: boolean,
  reason: BrainAttachReason = 'command'
): Promise<void> {
  const scope = activeScope!;
  if (server.isConnected) {
    if (focusWhenConnected) focusOrSpawnBrain(context, server.socket, log, scope);
    else log('The app is already connected to this window.');
    return;
  }
  if (await askRunningBrain(scope, reason)) return;
  await launchBrainApp(context, log, scope);
}

export function activate(context: vscode.ExtensionContext): void {
  // In Restricted Mode only placeholders that explain why; the extension starts fully once the folder is trusted.
  startWhenTrusted(contributedCommandIds(context.extension.packageJSON), context.subscriptions, () => activateTrusted(context));
}

function activateTrusted(context: vscode.ExtensionContext): void {
  logChannel = vscode.window.createOutputChannel('Contrepoint');
  logger.init(logChannel);
  context.subscriptions.push(logChannel);
  extensionContext = context;
  setHarnessFallbackHandler((fileName, rootPath) => void showHarnessKnowledgeNotice(fileName, rootPath, context.workspaceState));
  repositoryContext = initRepositoryContext(context.workspaceState, log);
  setScopeMemory({
    get: () => context.workspaceState.get<string[]>(LAST_SCOPES_KEY),
    update: (patterns) => void context.workspaceState.update(LAST_SCOPES_KEY, patterns)
  });

  const buildInfo = getHandsVersionAndBuildInfo(context);
  log(`=== ${buildInfo} activated ===`);


  context.subscriptions.push({ dispose: () => void stopPipeServer() });

  // 1. Commands Registration
  const handlePing = () => {
    vscode.window.showInformationMessage('The Contrepoint extension is active and listening.');
  };
  const handleLaunch = async () => {
    log(`[wb.launchBrain] Launching Brain... (${buildInfo})`);
    const server = await pipeServerOrReported(context);
    if (!server) return;
    void warmWorkspaceSymbolCache();
    await connectOrLaunchBrain(context, server, false);
  };
  const handleFocus = async () => {
    log(`[wb.focusBrain] Show or Open App triggered | ${buildInfo}`);
    const server = await pipeServerOrReported(context);
    if (!server) return;
    void warmWorkspaceSymbolCache();
    await connectOrLaunchBrain(context, server, true);
  };
  const handleStopAndClose = async () => {
    log('Requested stop IPC listener and close Brain...');
    const server = pipeServer;
    let leftAppRunning = false;
    if (server?.isConnected) {
      // Closing: time to write its history and exit. Only the Brain this window started is ended if it hangs; a Brain
      // started by hand or by another window is never killed.
      const outcome = await closeConnectedBrain(server);

      if (outcome === 'cancelled') {
        log('The Brain was asked to close; its user kept it open. Still listening.');
        vscode.window.showInformationMessage('Contrepoint stays open: closing was cancelled in the app. The extension keeps listening.');
        return;
      }
      if (outcome === 'noAnswer') {
        log(`The Brain did not answer the close request within ${CLOSE_ANSWER_TIMEOUT_MS / 1000} s; it is left running.`);
        await stopPipeServer();
        log('IPC listener stopped.');
        vscode.window.showWarningMessage(
          `The Contrepoint app did not answer within ${CLOSE_ANSWER_TIMEOUT_MS / 1000} s, so it was left running. The extension stopped listening.`);
        return;
      }
    } else {
      // Not connected: only end a Brain this window started that never connected. A Brain that already connected once
      // may now be in use by another editor window, so it is left running.
      if (!hasBrainEverConnected()) {
        killBrainProcess();
      } else {
        leftAppRunning = true;
        log('Not connected to the Brain (it may be in use by another window); leaving the app running.');
      }
    }

    if (pipeServer) {
      await stopPipeServer();
      log('IPC listener stopped.');
    }
    vscode.window.showInformationMessage(
      leftAppRunning
        ? 'The extension stopped listening. The Contrepoint app is not connected to this window and was left running.'
        : 'The Contrepoint app was closed and the extension stopped listening.'
    );
  };

  /**
   * The warning's Close and reopen: closes the running app the normal way (it writes its history first; its user may
   * cancel), waits until it is gone, then opens the app as Show or Open App (Ctrl+Alt+D) does. The pipe keeps serving.
   */
  const handleCloseAndReopen = async (appPid: number | null | undefined) => {
    log('Close and reopen: asking the running app to close.');
    const server = pipeServer;
    if (server?.isConnected) {
      const outcome = await closeConnectedBrain(server);
      if (outcome === 'cancelled') {
        void vscode.window.showInformationMessage('Contrepoint stays open: closing was cancelled in the app.');
        return;
      }
      if (outcome === 'noAnswer') {
        void vscode.window.showWarningMessage(
          `The Contrepoint app did not answer within ${CLOSE_ANSWER_TIMEOUT_MS / 1000} s, so it was left running.`);
        return;
      }
      await waitUntilAppGone(appPid);
    }
    await handleFocus();
  };

  // Shown once per connection, and never in automation windows (test drivers call host/getInfo without describing an app).
  staleAppNotice = new StaleAppNotice(handsVersion, HANDS_PROTOCOL_VERSION, (message, app) => {
    if (isAutomationWindow()) return;
    log(message);
    // An app the user set by path is theirs to update: reopening would start the same one, and the warning come back.
    if (usesUserSetApp()) {
      log('Not shown: the app is set by path in the settings.');
      // A protocol change still matters: said without Close and reopen, which would start the same app.
      const protocolWarning = userSetAppWarning(HANDS_PROTOCOL_VERSION, app);
      if (protocolWarning) void vscode.window.showWarningMessage(`Contrepoint: ${protocolWarning}`);
      return;
    }
    void vscode.window.showWarningMessage(message, REOPEN_ACTION).then((choice) => {
      if (choice === REOPEN_ACTION) void handleCloseAndReopen(app?.appPid);
    });
  });
  onAppDescribed((app) => staleAppNotice?.appDescribed(app));
  context.subscriptions.push({ dispose: () => onAppDescribed(null) });

  context.subscriptions.push(
    // Canonical wb.* commands
    vscode.commands.registerCommand('wb.ping', handlePing),
    vscode.commands.registerCommand('wb.launchBrain', handleLaunch),
    vscode.commands.registerCommand('wb.focusBrain', handleFocus),
    vscode.commands.registerCommand('wb.stopBrain', handleStopAndClose),
    vscode.commands.registerCommand('wb.closeBrain', handleStopAndClose),
    vscode.commands.registerCommand('wb.resetRepositoryChoice', async () => {
      await resetRepositoryChoice(context.workspaceState);
      void vscode.window.showInformationMessage('Contrepoint: repository knowledge files are no longer sent, and the warning shows again on the next connect after a restart.');
    }),

    // ws.* commands
    vscode.commands.registerCommand('ws.ping', handlePing),
    vscode.commands.registerCommand('ws.launchBrain', handleLaunch),
    vscode.commands.registerCommand('ws.focusBrain', handleFocus),
    vscode.commands.registerCommand('ws.stopBrain', handleStopAndClose),
    vscode.commands.registerCommand('ws.closeBrain', handleStopAndClose)
  );

  // 2. Active Editor Synchronization
  context.subscriptions.push(
    vscode.window.onDidChangeActiveTextEditor((editor) => {
      if (editor && pipeServer?.isConnected) {
        const doc = editor.document;
        log(`Active editor switched: ${doc.uri.fsPath} (v${doc.version})`);
        pipeServer.notify('ACTIVE_FILE_CHANGED', {
          filePath: doc.uri.fsPath,
          version: doc.version
        });
      }
    })
  );

  // 2b. Symbol outline cache invalidation (entries are also validated by mtime/size on every read)
  context.subscriptions.push(
    vscode.workspace.onDidChangeTextDocument((e) => {
      if (e.document.uri.scheme === 'file' && e.contentChanges.length > 0) {
        invalidateSymbolOutline(e.document.uri.fsPath);
      }
    }),
    vscode.workspace.onDidDeleteFiles((e) => e.files.forEach((uri) => invalidateSymbolOutline(uri.fsPath))),
    vscode.workspace.onDidRenameFiles((e) => e.files.forEach((f) => invalidateSymbolOutline(f.oldUri.fsPath)))
  );

  // 2c. Problems-list counts for the Brain's errors pill
  problemsWatch = watchProblemsSummary((summary) => {
    if (pipeServer?.isConnected) pipeServer.notify('workspace/problemsChanged', summary);
  });
  context.subscriptions.push(problemsWatch);

  // 2d. Whether the C# extension loaded every project: workspace symbol and reference search need it
  languageIndexWatch = watchLanguageIndex((status) => {
    if (pipeServer?.isConnected) pipeServer.notify('workspace/languageIndexChanged', status);
  });
  context.subscriptions.push(languageIndexWatch);

  // 2e. Unsaved files for the app's Architecture map: a revert writes nothing to disk, so the app hears it from here
  dirtyFilesWatch = watchDirtyFiles((payload) => {
    if (pipeServer?.isConnected) pipeServer.notify('workspace/dirtyFilesChanged', payload);
  });
  context.subscriptions.push(dirtyFilesWatch);

  // 3. Mutation Tracker

  mutationTracker.initialize(
    context,
    (statusEvent) => {
      log(`[MutationTracker] Status event: ${statusEvent.state} (${statusEvent.reason ?? 'No reason'})`);
      pipeServer?.notify('editor/mutationStatusChanged', statusEvent);
      // A paste the user saved here sends them back to the app; a direct apply was started there and moves nothing.
      if (statusEvent.state === 'Applied' && !isDirectApplyReason(statusEvent.reason)) {
        log('[MutationTracker] Mutation applied on save. Requesting focus back to Brain.');
        pipeServer?.notify('window/focusBrain', {});
      }
    },
    (disarmEvent) => {
      log(`[MutationTracker] Disarmed passively: ${disarmEvent.mutationId} (${disarmEvent.reason})`);
      pipeServer?.notify('editor/mutationDisarmed', disarmEvent);
    },
    clearMutationDecorations
  );

  // 4. Auto-launch Brain if explicitly enabled in configuration (default is false)
  const wbConfig = vscode.workspace.getConfiguration('wb');
  const autoLaunch = getSettingWithLegacy<boolean>(wbConfig, 'autoLaunchApp') ?? false;
  if (autoLaunch) {
    void warmWorkspaceSymbolCache();
    ensurePipeServerStarted().then((server) => connectOrLaunchBrain(context, server, false, 'startup'), () => {
      // Reported by ensurePipeServerStarted
    });
  } else if (hasListenOnStartupMarker()) {
    ensurePipeServerStarted(context).then(() => attachToWaitingBrain(context), () => {
      // Reported by ensurePipeServerStarted
    });
    // Start outlining with the window, not when the Brain first connects: a cold C# server needs a minute.
    void warmWorkspaceSymbolCache();
  } else {
    void startQuietly(context, wbConfig);
  }
}

/** A normal window: connect to a Brain left waiting (folder switch, reload, closed window), else only warm up. */
async function startQuietly(context: vscode.ExtensionContext, wbConfig: vscode.WorkspaceConfiguration): Promise<void> {
  if (await attachToWaitingBrain(context)) return;
  if (shouldWarmUpOnStartup(
    wbConfig.get<string>('warmupOnStartup', 'auto'),
    context.workspaceState.get<boolean>(BRAIN_USED_KEY, false),
    (vscode.workspace.workspaceFolders?.length ?? 0) > 0
  )) {
    // No pipe server and no log panel: just a quiet, low-concurrency outline so the first Brain task finds it cached.
    log(`Warming the symbol outline at startup (concurrency ${STARTUP_WARMUP_CONCURRENCY}).`);
    void warmWorkspaceSymbolCache(STARTUP_WARMUP_CONCURRENCY);
  }
}

/**
 * Automation windows (never normal usage) carry '.contrepoint/listen-on-startup' so the bridge is back right after a
 * reload; the same file is the 'workspaceContains' activation event, so other windows still activate on first command.
 */
function hasListenOnStartupMarker(): boolean {
  const root = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath;
  return Boolean(root && fs.existsSync(path.join(root, '.contrepoint', 'listen-on-startup')));
}

/**
 * The window closes, reloads or switches folders. The Brain is not closed: it is told this window is leaving and waits
 * until a window asks for it (attachToWaitingBrain, or a WonderBuild command). Close it with WonderBuild: Close App and Stop Listener (Ctrl+Alt+Q).
 */
export function deactivate(): Promise<void> {
  return stopPipeServer();
}
