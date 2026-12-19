import * as vscode from 'vscode';
import * as path from 'path';
import * as fs from 'fs';

/**
 * A path as a key for telling files apart: without case where the file system usually ignores it (Windows, macOS),
 * as it is on Linux (WSL included), where two names in other case are two files.
 */
export function pathKey(filePath: string, platform: NodeJS.Platform = process.platform): string {
  const normalized = path.normalize(filePath).replace(/\\/g, '/');
  return platform === 'win32' || platform === 'darwin' ? normalized.toLowerCase() : normalized;
}

/** pathKey, with '' for an empty path (path.normalize gives '.'). */
export function normalizeFsPath(filePath: string, platform: NodeJS.Platform = process.platform): string {
  return filePath ? pathKey(filePath, platform) : '';
}

export function arePathsEqual(pathA: string, pathB: string, platform: NodeJS.Platform = process.platform): boolean {
  return normalizeFsPath(pathA, platform) === normalizeFsPath(pathB, platform);
}

/**
 * The file's loaded editor document. Only a `file:` document is the file itself: diff sides, git refs and other
 * virtual documents share its fsPath but hold other text.
 */
export function findOpenFileDocument(fsPath: string): vscode.TextDocument | undefined {
  return vscode.workspace.textDocuments.find((d) => d.uri.scheme === 'file' && arePathsEqual(d.uri.fsPath, fsPath));
}

/** Files shown in an editor tab: a text, custom-editor or notebook tab, or either side of a text or notebook diff tab. */
function tabFileUris(tab: vscode.Tab): vscode.Uri[] {
  const input = tab.input;
  if (input instanceof vscode.TabInputText || input instanceof vscode.TabInputCustom || input instanceof vscode.TabInputNotebook) {
    return [input.uri];
  }
  if (input instanceof vscode.TabInputTextDiff || input instanceof vscode.TabInputNotebookDiff) {
    return [input.original, input.modified];
  }
  return [];
}

/**
 * True when the user has the file open in an editor tab. Only real tabs count: workspace.textDocuments also holds
 * documents loaded in the background (by language servers, or for the app's diagnostics), which the user never opened.
 */
export function isOpenInEditor(fsPath: string): boolean {
  return vscode.window.tabGroups.all.some((group) => group.tabs.some((tab) =>
    tabFileUris(tab).some((uri) => uri.scheme === 'file' && arePathsEqual(uri.fsPath, fsPath))));
}

/** Real path (symlinks resolved) of the file, or of its closest existing parent for a file that does not exist yet. */
function realPathOf(fsPath: string): string {
  let current = path.resolve(fsPath);
  const missing: string[] = [];
  for (;;) {
    try {
      return path.join(fs.realpathSync.native(current), ...missing);
    } catch {
      const parent = path.dirname(current);
      if (parent === current) return path.join(current, ...missing);
      missing.unshift(path.basename(current));
      current = parent;
    }
  }
}

/** True when the path is the folder or lies inside it (after resolving '..' and symlinks on both). */
export function isInsideFolder(fsPath: string, folderPath: string): boolean {
  const target = pathKey(realPathOf(fsPath));
  const root = pathKey(realPathOf(folderPath)).replace(/\/+$/, '');
  return target === root || target.startsWith(root + '/');
}

/** The window's workspace folders on disk. */
function workspaceFolderPaths(): string[] {
  return (vscode.workspace.workspaceFolders ?? []).filter((f) => f.uri.scheme === 'file').map((f) => f.uri.fsPath);
}

/** True when the path lies inside one of the open workspace folders (after resolving '..' and symlinks). */
export function isInsideWorkspace(fsPath: string): boolean {
  return workspaceFolderPaths().some((folder) => isInsideFolder(fsPath, folder));
}

/**
 * The app reads and changes only files of the open workspace, plus files the user has open in an editor tab: a wrong or
 * invented path, or a program that took the app's pipe name, must never reach any other file on disk.
 */
export function requireInsideWorkspace(fsPath: string): string {
  if (!path.isAbsolute(fsPath)) throw new Error(`Refused: '${fsPath}' is not an absolute path.`);
  if (!isInsideWorkspace(fsPath) && !isOpenInEditor(fsPath)) {
    throw new Error(`Refused: '${fsPath}' is outside the open workspace folders and not open in an editor.`);
  }
  return fsPath;
}

/**
 * True when the folder holds the git repository a workspace folder is part of (it has `.git` and is that folder or one
 * of its parents): the only folder the app opens in this window, for its "Open repository root" answer.
 */
export function isRepositoryRootOfWorkspace(folderPath: string): boolean {
  if (!fs.existsSync(path.join(folderPath, '.git'))) return false;
  return workspaceFolderPaths().some((root) => isInsideFolder(root, folderPath));
}
