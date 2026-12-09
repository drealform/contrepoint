import * as vscode from 'vscode';
import * as fs from 'fs';
import * as path from 'path';
import { execFile } from 'child_process';
import { HARNESS_KNOWLEDGE_FILES, OWN_KNOWLEDGE_FILES, readKnowledgeFile, setRepositoryKnowledgeProvider } from './commands/workspaceCommands';

/*
 * A workspace folder that is part of a larger git repository (docs/manual.md, "You open a subfolder"). WonderBuild sees
 * only the folder; the user is warned once, and can opt in to the knowledge files at the repository root. Nothing
 * outside the folder is read before that opt-in, and after it only those files.
 */

/** Per workspace (VS Code's own storage, nothing written to the project): the user opted in to the root's knowledge files. */
export const USE_REPOSITORY_KNOWLEDGE_KEY = 'wb.useRepositoryKnowledge';
/** Per workspace: the user asked not to be warned again. */
export const REPOSITORY_WARNING_OFF_KEY = 'wb.repositoryWarningOff';

const USE_CHOICE = 'Use repository knowledge files';
const OPEN_CHOICE = 'Open repository root';
const OFF_CHOICE = "Don't show again";

/** True when `ancestor` is a parent folder of `folder` (not the folder itself). */
export function isStrictAncestor(ancestor: string, folder: string, platform: NodeJS.Platform = process.platform): boolean {
  const p = platform === 'win32' ? path.win32 : path.posix;
  // resolve() already drops trailing separators except on a root (X:\ or /), which must keep it to stay absolute.
  const norm = (value: string) => {
    const resolved = p.resolve(value);
    return platform === 'win32' ? resolved.toLowerCase() : resolved;
  };
  const relative = p.relative(norm(ancestor), norm(folder));
  return relative.length > 0 && !relative.startsWith('..') && !p.isAbsolute(relative);
}

/** VS Code's `git.path`: a path, or a list of paths tried in order (the first one is used here); else `git` on PATH. */
// The path with links and short names resolved; the path itself when it cannot be resolved (it no longer exists).
function realPathOf(p: string): string {
  try {
    return fs.realpathSync.native(p);
  } catch {
    return path.resolve(p);
  }
}

// One path spelled twice: Windows compares without case.
function samePath(a: string, b: string): boolean {
  return process.platform === 'win32' ? a.toLowerCase() === b.toLowerCase() : a === b;
}

export function configuredGitPath(setting: unknown): string {
  const first = Array.isArray(setting) ? setting.find((entry) => typeof entry === 'string' && entry.trim()) : setting;
  return typeof first === 'string' && first.trim() ? first.trim() : 'git';
}

/**
 * The root of the git repository `folder` is part of, when that root is above the folder; else undefined (no git, no
 * repository, or the folder is the root). Git finds the root itself; WonderBuild reads nothing outside the folder here.
 */
export function findEnclosingRepoRoot(folder: string, gitPath = 'git', timeoutMs = 5000): Promise<string | undefined> {
  return new Promise((resolve) => {
    execFile(gitPath, ['rev-parse', '--show-toplevel'], { cwd: folder, timeout: timeoutMs, windowsHide: true }, (err, stdout) => {
      const top = err ? '' : String(stdout).trim();
      if (!top) return resolve(undefined);
      // git names the root by its real path; the folder may be spelled otherwise (a Windows 8.3 short path such as
      // RUNNER~1, macOS's /var for /private/var), so the two are compared as real paths.
      const realTop = realPathOf(top);
      const realFolder = realPathOf(folder);
      if (!isStrictAncestor(realTop, realFolder)) return resolve(undefined);
      // The root in the folder's own spelling, so paths taken relative to the folder stay right. That holds when a parent
      // of the folder is the link or short name; when the folder itself is a link into the repository (/tmp/ws ->
      // /repo/a/b/ws), walking up from it leaves the repository, and the root's real path is used instead.
      const levels = path.relative(realTop, realFolder).split(/[\\/]+/).filter(Boolean).length;
      const candidate = path.resolve(folder, ...Array<string>(levels).fill('..'));
      resolve(samePath(realPathOf(candidate), realTop) ? candidate : realTop);
    });
  });
}

/**
 * The knowledge files at the repository root, by the folder's own rule: `CONTREPOINT.md`, `AGENTS.md` and `PROJECT.md`,
 * else the first agent-harness file. Labelled by their path from the folder (e.g. `../../agents.md`). Nothing else at
 * the root, and no folder between it and the workspace folder, is read.
 */
export function readRepositoryKnowledge(repoRoot: string, folder: string): Array<{ relativePath: string; content: string }> {
  let names: string[];
  try {
    names = fs.readdirSync(repoRoot);
  } catch {
    return [];
  }

  const read = (wanted: string) => {
    const name = names.find((n) => n.toLowerCase() === wanted);
    if (!name) return null;
    const file = path.join(repoRoot, name);
    try {
      return fs.statSync(file).isFile() ? readKnowledgeFile(file, path.relative(folder, file)) : null;
    } catch {
      return null;
    }
  };

  const files = OWN_KNOWLEDGE_FILES.map(read).filter((f): f is { relativePath: string; content: string } => f !== null);
  if (files.length > 0) return files;
  for (const wanted of HARNESS_KNOWLEDGE_FILES) {
    const harness = read(wanted);
    if (harness) return [harness];
  }
  return [];
}

/**
 * Wires the warning and the opt-in for this window. `onBridgeConnected` runs when the app connects: the first time,
 * git is asked once, and the warning is shown when the folder is part of a larger repository. It resolves once the
 * warning (if any) is answered; the connection does not wait for it.
 */
export function initRepositoryContext(state: vscode.Memento, log: (msg: string) => void): { onBridgeConnected: () => Promise<void> } {
  let repoRoot: string | undefined;
  let detection: Promise<void> | undefined;
  let warnedThisSession = false;

  setRepositoryKnowledgeProvider((rootPath) =>
    repoRoot && state.get<boolean>(USE_REPOSITORY_KNOWLEDGE_KEY, false) ? readRepositoryKnowledge(repoRoot, rootPath) : []);

  const detect = (): Promise<void> => {
    detection ??= (async () => {
      const folder = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath;
      if (!folder) return;
      repoRoot = await findEnclosingRepoRoot(folder, configuredGitPath(vscode.workspace.getConfiguration('git').get<unknown>('path')));
      if (repoRoot) log(`This folder is part of the repository at '${repoRoot}'; Contrepoint sees only the folder.`);
    })();
    return detection;
  };

  const warn = async () => {
    await detect();
    if (!repoRoot || warnedThisSession) return;
    if (state.get<boolean>(REPOSITORY_WARNING_OFF_KEY, false) || state.get<boolean>(USE_REPOSITORY_KNOWLEDGE_KEY, false)) return;
    warnedThisSession = true;

    const root = repoRoot;
    const choice = await vscode.window.showWarningMessage(
      `This folder is part of the repository '${path.basename(root)}'. Contrepoint sees only this folder: the repository's ` +
      'knowledge files (CONTREPOINT.md, agents.md), code outside the folder that calls into it, and the rest of its ' +
      'architecture are not included.',
      USE_CHOICE, OPEN_CHOICE, OFF_CHOICE);

    if (choice === USE_CHOICE) {
      await state.update(USE_REPOSITORY_KNOWLEDGE_KEY, true);
      log(`Knowledge files at the repository root '${root}' are now sent with this folder's.`);
    } else if (choice === OPEN_CHOICE) {
      await vscode.commands.executeCommand('vscode.openFolder', vscode.Uri.file(root), { forceNewWindow: false });
    } else if (choice === OFF_CHOICE) {
      await state.update(REPOSITORY_WARNING_OFF_KEY, true);
    }
  };

  return {
    onBridgeConnected: () => warn().catch((err) => log(`Repository check failed: ${err?.message ?? err}`))
  };
}

/** WonderBuild: Reset Repository Choice — the warning shows again and repository knowledge files are no longer sent. */
export async function resetRepositoryChoice(state: vscode.Memento): Promise<void> {
  await state.update(USE_REPOSITORY_KNOWLEDGE_KEY, undefined);
  await state.update(REPOSITORY_WARNING_OFF_KEY, undefined);
}
