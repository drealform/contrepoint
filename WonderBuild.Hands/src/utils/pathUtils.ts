import * as vscode from 'vscode';
import * as path from 'path';
import * as fs from 'fs';
import { findWorkspaceFiles } from '../commands/workspaceFiles';
import { escapeGlob } from '../core/glob';

export function normalizeFsPath(filePath: string): string {
  if (!filePath) return '';
  return path.normalize(filePath).replace(/\\/g, '/').toLowerCase();
}

export function arePathsEqual(pathA: string, pathB: string): boolean {
  return normalizeFsPath(pathA) === normalizeFsPath(pathB);
}

/**
 * The file's loaded editor document. Only a `file:` document is the file itself: diff sides, git refs and other
 * virtual documents (e.g. the commit view's `git:` documents) share its fsPath but hold other text.
 */
export function findOpenFileDocument(fsPath: string): vscode.TextDocument | undefined {
  return vscode.workspace.textDocuments.find((d) => d.uri.scheme === 'file' && arePathsEqual(d.uri.fsPath, fsPath));
}

/**
 * The file's text as the editor holds it, unsaved edits included, when it is loaded; else as on disk. Edits are
 * applied to that same editor text, so everything shown to the model is read through here.
 */
export async function readLiveText(uri: vscode.Uri): Promise<string> {
  const open = findOpenFileDocument(uri.fsPath);
  return open ? open.getText() : Buffer.from(await vscode.workspace.fs.readFile(uri)).toString('utf8');
}

export async function resolveWorkspaceUri(rawPath: string): Promise<vscode.Uri> {
  return requireInsideWorkspace(await resolveUnchecked(rawPath));
}

async function resolveUnchecked(rawPath: string): Promise<vscode.Uri> {
  if (path.isAbsolute(rawPath)) {
    return vscode.Uri.file(rawPath);
  }

  // Exact relative path under any workspace folder wins before basename search, so duplicate filenames never mis-navigate.
  const folders = vscode.workspace.workspaceFolders;
  if (folders && folders.length > 0) {
    for (const folder of folders) {
      const candidate = path.join(folder.uri.fsPath, rawPath);
      if (fs.existsSync(candidate)) {
        return vscode.Uri.file(candidate);
      }
    }
  }

  const fileName = path.basename(rawPath);
  // The name is matched literally: "[id].tsx" names a file, not a one-letter class.
  const matches = await findWorkspaceFiles(`**/${escapeGlob(fileName)}`, '**/node_modules/**', 5);
  if (matches.length > 0) {
    return matches[0];
  }

  if (folders && folders.length > 0) {
    return vscode.Uri.file(path.join(folders[0].uri.fsPath, rawPath));
  }

  return vscode.Uri.file(rawPath);
}

export function resolveStrictWorkspacePath(rawPath: string): vscode.Uri {
  return requireInsideWorkspace(resolveStrictUnchecked(rawPath));
}

function resolveStrictUnchecked(rawPath: string): vscode.Uri {
  if (path.isAbsolute(rawPath)) {
    return vscode.Uri.file(rawPath);
  }

  const folders = vscode.workspace.workspaceFolders;
  if (folders && folders.length > 0) {
    // A relative path is relative to a workspace folder: the one holding the file, else the first (a new file).
    // No basename search here: a strict path names one file or none.
    for (const folder of folders) {
      const candidate = path.join(folder.uri.fsPath, rawPath);
      if (fs.existsSync(candidate)) return vscode.Uri.file(candidate);
    }
    return vscode.Uri.file(path.join(folders[0].uri.fsPath, rawPath));
  }

  return vscode.Uri.file(rawPath);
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

/** True when the path lies inside one of the open workspace folders (after resolving '..' and symlinks). */
export function isInsideWorkspace(fsPath: string): boolean {
  const folders = vscode.workspace.workspaceFolders ?? [];
  return folders.some((folder) => isInsideFolder(fsPath, folder.uri.fsPath));
}

/** True when the path is the folder or lies inside it (after resolving '..' and symlinks on both). */
export function isInsideFolder(fsPath: string, folderPath: string): boolean {
  const target = normalizeFsPath(realPathOf(fsPath));
  const root = normalizeFsPath(realPathOf(folderPath)).replace(/\/+$/, '');
  return target === root || target.startsWith(root + '/');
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
 * A file the user opened in an editor tab is a deliberate target even when it lies outside the workspace folders.
 * Only real tabs count: workspace.textDocuments also holds documents loaded in the background (by language servers or
 * by Hands itself), which the user never chose.
 */
function isOpenInEditor(fsPath: string): boolean {
  return vscode.window.tabGroups.all.some((group) => group.tabs.some((tab) =>
    tabFileUris(tab).some((uri) => uri.scheme === 'file' && arePathsEqual(uri.fsPath, fsPath))));
}

/**
 * Hands only reads and edits files of the open workspace, plus files the user has open in an editor: a wrong or
 * invented path (e.g. from a model) must never reach any other file on disk.
 */
export function requireInsideWorkspace(uri: vscode.Uri): vscode.Uri {
  if (!isInsideWorkspace(uri.fsPath) && !isOpenInEditor(uri.fsPath)) {
    throw new Error(`Refused: '${uri.fsPath}' is outside the open workspace folders and not open in an editor.`);
  }
  return uri;
}
