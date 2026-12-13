import * as vscode from 'vscode';
import { CommandRouter, requireParam } from '../ipc/commandRouter';
import { handleGetDiagnostics } from './diagnosticsCommands';
import { handleGetProblems } from './problemsCommands';
import { LocateMutationPayload, DisarmMutationPayload, LocateMutationResultPayload } from '../ipc/types';
import {
  handleGetActiveFile,
  handleReadFile,
  handleReadFilesBatch,
  handleGetWorkspaceKnowledge,
  handleGrepSearch,
  handleGetWorkspaceSymbolMap,
  handleGetWorkspaceInfo,
  handleReloadWindow,
  rememberScopePatterns,
  DEFAULT_MAX_OUTLINE_FILES
} from './workspaceCommands';
import {
  handleReplaceSelection,
  handleJumpAndPaste,
  handleNavigateAndSelect,
  locateAndPrepareMutation,
  readReplacedText,
  applyMutationDirectly,
  handleDisarmMutation
} from './editorCommands';
import { handleFindReferenceExcerpts } from './referenceExcerpts';
import { handleGetSymbolCallEdges } from './archCallEdges';
import { handleListDirtyFiles, handleSaveAll, handleShowCommitChanges } from './scmCommands';
import { handleGetHostInfo } from './hostInfo';
import { editQueue } from './editQueue';
import { timeLimitReason } from './editorShared';
import { timeLimitFailure } from './editorDirectApply';
import { receiveCloseAnswer } from '../launcher/closeRequest';
import { logger } from '../core/logger';
import { canRaiseWithCommandLine, raiseWithCommandLine, whyNotRaiseWithCommandLine } from './raiseWithCli';

const activateWindowCommand = 'workbench.action.activateWindowWithToken';

/** Whether VS Code itself takes an activation token (no release does yet). */
async function supportsTokenActivation(): Promise<boolean> {
  try {
    return await vscode.commands.executeCommand<boolean>(activateWindowCommand) === true;
  } catch {
    return false;
  }
}

async function supportsWindowActivation(automationWindow: boolean): Promise<boolean> {
  if (process.platform !== 'linux' || automationWindow || vscode.env.remoteName) return false;
  if (await supportsTokenActivation()) return true;
  const whyNot = whyNotRaiseWithCommandLine();
  if (whyNot === null) {
    logger.info('editorFocus', 'VS Code runs through XWayland and wb.raiseWithCommandLine is on: the window is raised with its command line.');
    return true;
  }
  logger.info('editorFocus', `The editor did not advertise Wayland activation support; no command-line raise: ${whyNot}.`);
  return false;
}

export function isAutomationWindow(): boolean {
  return (vscode.workspace.getConfiguration('wb').get<string>('automationPipe', '') ?? '').trim().length > 0;
}

export function createConfiguredRouter(): CommandRouter {
  const router = new CommandRouter();
  const automationWindow = isAutomationWindow();

  router
    .register('host/getInfo', (params) => handleGetHostInfo(automationWindow, params))
    .register('window/closeAnswer', (params) => receiveCloseAnswer(params))
    .register('editor/supportsWindowActivation', () => supportsWindowActivation(automationWindow))
    .register(['workspace/getActiveFile', 'GET_ACTIVE_FILE'], () =>
      handleGetActiveFile()
    )
    .register(['workspace/readFile', 'READ_FILE'], async (params) => {
      const filePath = requireParam(params?.filePath, 'filePath');
      return await handleReadFile(filePath);
    })
    .register(['workspace/readFilesBatch', 'READ_FILES_BATCH'], async (params) => {
      const filePaths = requireParam(params?.filePaths, 'filePaths');
      return await handleReadFilesBatch(filePaths);
    })
    .register(['workspace/grepSearch', 'GREP_SEARCH'], async (params) => {
      const query = requireParam(params?.query, 'query');
      return await handleGrepSearch(query);
    })
    .register('workspace/getSymbolMap', async (params) => {
      const maxFiles = params?.maxFiles !== undefined && params?.maxFiles !== null ? Number(params.maxFiles) : DEFAULT_MAX_OUTLINE_FILES;
      const customExcludes = Array.isArray(params?.customExcludes) ? params.customExcludes : undefined;
      const activeReferenceRuleIds = Array.isArray(params?.activeReferenceRuleIds)
        ? params.activeReferenceRuleIds.filter((id: unknown): id is string => typeof id === 'string' && id.length > 0)
        : undefined;
      const scopePatterns = Array.isArray(params?.scopePatterns)
        ? params.scopePatterns.filter((p: unknown): p is string => typeof p === 'string' && p.trim().length > 0)
        : undefined;
      rememberScopePatterns(scopePatterns);
      return await handleGetWorkspaceSymbolMap(maxFiles, customExcludes, activeReferenceRuleIds, scopePatterns);
    })
    .register(['editor/navigateAndSelect', 'NAVIGATE_AND_SELECT'], async (params) => {
      requireParam(params?.filePath, 'filePath');
      return await handleNavigateAndSelect(params);
    })
    .register('editor/locateMutation', async (params) => {
      const payload = params as LocateMutationPayload;
      requireParam(payload?.mutationId, 'mutationId');
      requireParam(payload?.filePath, 'filePath');
      requireParam(payload?.action, 'action');
      // Past the time limit the Brain is told at once; the stalled command can no longer arm anything.
      const replacedText = await editQueue.run((ticket) => locateAndPrepareMutation(payload, ticket), true,
        () => { throw new Error(timeLimitReason('armed')); });
      const result: LocateMutationResultPayload = { success: true, replacedText };
      return result;
    })
    .register('editor/readReplacedText', async (params) => {
      // Read-only: nothing is shown, selected or armed, so it does not wait in the edit queue.
      const payload = params as LocateMutationPayload;
      requireParam(payload?.filePath, 'filePath');
      requireParam(payload?.action, 'action');
      return await readReplacedText(payload);
    })
    .register('editor/activateWindow', async (params) => {
      // The token is optional: the app has one only right after a click. The command-line raise needs none.
      const token: unknown = params?.activationToken;
      if (token !== undefined && token !== null &&
        !(typeof token === 'string' && token.length > 0 && token.length <= 1024 && !/[\x00-\x1f\x7f]/.test(token))) {
        requireParam(undefined, 'activationToken');
      }
      const validatedToken = typeof token === 'string' ? token : undefined;
      // How long the app waits for this answer; the command-line raise must end first. Absent from older apps.
      const deadline: unknown = params?.deadlineMs;
      if (deadline !== undefined && deadline !== null &&
        !(typeof deadline === 'number' && Number.isInteger(deadline) && deadline > 0 && deadline <= 60000)) {
        requireParam(undefined, 'deadlineMs');
      }
      const deadlineMs = typeof deadline === 'number' ? deadline : undefined;
      if (process.platform !== 'linux' || automationWindow || vscode.env.remoteName) return false;
      if (validatedToken !== undefined && await supportsTokenActivation()) {
        return await vscode.commands.executeCommand<boolean>(activateWindowCommand, validatedToken) === true;
      }
      // The token is the app's proof of the user's click; `code -r` needs none (XWayland grants it), so it goes unused.
      return canRaiseWithCommandLine() ? await raiseWithCommandLine(deadlineMs) : false;
    })
    .register(['editor/applyMutation', 'APPLY_MUTATION'], async (params) => {
      const payload = params as LocateMutationPayload;
      requireParam(payload?.mutationId, 'mutationId');
      requireParam(payload?.filePath, 'filePath');
      requireParam(payload?.action, 'action');
      return await editQueue.run((ticket) => applyMutationDirectly(payload, ticket), true, timeLimitFailure);
    })
    .register(['editor/disarmMutation', 'DISARM_MUTATION'], async (params) => {
      const payload = params as DisarmMutationPayload;
      return await editQueue.run(() => handleDisarmMutation(payload?.mutationId, payload?.armSessionToken), false);
    })
    .register(['editor/replaceSelection', 'REPLACE_SELECTION'], async (params) => 
      await editQueue.run(() => handleReplaceSelection(params?.text), false)
    )
    .register(['editor/jumpAndPaste', 'JUMP_AND_PASTE'], async (params) => {
      requireParam(params?.filePath, 'filePath');
      return await editQueue.run(() => handleJumpAndPaste(params), false);
    })
    .register(['workspace/getKnowledge', 'GET_WORKSPACE_KNOWLEDGE'], async () => 
      await handleGetWorkspaceKnowledge()
    )
    .register(['workspace/getWorkspaceInfo', 'GET_WORKSPACE_INFO'], () => 
      handleGetWorkspaceInfo()
    )
    .register('workspace/findReferenceExcerpts', async (params) => {
      const symbols = requireParam(params?.symbols, 'symbols');
      return await handleFindReferenceExcerpts({
        symbols,
        contextLines: requireParam(params?.contextLines, 'contextLines'),
        maxPerSymbol: requireParam(params?.maxPerSymbol, 'maxPerSymbol')
      });
    })
    .register('workspace/getSymbolCallEdges', async (params) => {
      const targets = requireParam(params?.targets, 'targets');
      return await handleGetSymbolCallEdges({
        targets,
        maxReferencesPerTarget: params?.maxReferencesPerTarget ?? 50,
        budgetMs: params?.budgetMs
      });
    })
    .register('workspace/getDiagnostics', async (params) =>
      await handleGetDiagnostics({ filePaths: requireParam(params?.filePaths, 'filePaths') }))
    .register('workspace/getProblems', async (params) =>
      handleGetProblems({ includeWarnings: params?.includeWarnings === true }))
    .register('workspace/listDirtyFiles', () => handleListDirtyFiles())
    .register('workspace/saveAll', async () => await handleSaveAll())
    .register('scm/showCommitChanges', async (params) => await handleShowCommitChanges(params));

  // Reloading can discard unsaved edits, so only windows set up for automation (wb.automationPipe) accept it.
  if (automationWindow) {
    router.register('window/reload', async (params) => await handleReloadWindow(params?.discardUnsaved === true));
  }

  return router;
}
