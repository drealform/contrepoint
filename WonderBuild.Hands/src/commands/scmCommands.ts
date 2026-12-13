import * as vscode from 'vscode';
import * as path from 'path';
import { CommitFileChangePayload, ShowCommitChangesPayload } from '../ipc/types';
import { logger } from '../core/logger';

const SHA_PATTERN = /^[0-9a-fA-F]{7,64}$/;

/** File documents with unsaved edits; untitled buffers are not files and are left out. */
export function handleListDirtyFiles(): { files: string[] } {
  return { files: dirtyFileDocuments().map((d) => d.fileName) };
}

/** Saves every editor; `remainingDirty` lists the files that are still unsaved (a save the user refused, say). */
export async function handleSaveAll(): Promise<{ saved: boolean; remainingDirty: string[] }> {
  const saved = await vscode.workspace.saveAll(false);
  const remainingDirty = dirtyFileDocuments().map((d) => d.fileName);
  logger.info('scmCommands', `Save all requested over IPC: saved=${saved}, still unsaved=${remainingDirty.length}.`);
  return { saved, remainingDirty };
}

/**
 * Opens a commit's changes in the multi-file diff view, read from git through the built-in Git extension
 * (`toGitUri`). Paths are relative to the repository root and must stay inside it.
 */
export async function handleShowCommitChanges(payload: ShowCommitChangesPayload): Promise<{ shown: number }> {
  const root = requireAbsolute(payload?.repositoryRoot, 'repositoryRoot');
  const sha = requireSha(payload?.sha, 'sha');
  const parentSha = payload?.parentSha ? requireSha(payload.parentSha, 'parentSha') : undefined;
  const files = payload?.files ?? [];
  if (files.length === 0) throw new Error('The commit has no files in this workspace.');

  const git = await getGitApi();
  const resources = files.map((file) => toChangeResource(git, root, file, sha, parentSha));
  const title = payload.title?.trim() || `Commit ${sha.substring(0, 7)}`;

  try {
    await vscode.commands.executeCommand('vscode.changes', title, resources);
  } catch (error) {
    // vscode.changes (the multi-file diff) is missing on older VS Code: show the first file on its own.
    logger.warn('scmCommands', `vscode.changes unavailable (${String(error)}); opening the first file's diff.`);
    const [resource, original, modified] = resources[0];
    await vscode.commands.executeCommand('vscode.diff', original ?? modified ?? resource, modified ?? original ?? resource, title);
  }

  return { shown: resources.length };
}

type ChangeResource = [vscode.Uri, vscode.Uri | undefined, vscode.Uri | undefined];

function toChangeResource(
  git: GitApi,
  root: string,
  file: CommitFileChangePayload,
  sha: string,
  parentSha: string | undefined
): ChangeResource {
  const relative = file?.path ?? '';
  const resolvedRoot = path.resolve(root);
  const absolute = path.resolve(resolvedRoot, ...relative.split('/'));
  const rel = path.relative(resolvedRoot, absolute);
  if (relative.length === 0 || rel.length === 0 || rel === '..' || rel.startsWith(`..${path.sep}`) || path.isAbsolute(rel)) {
    throw new Error(`The path '${relative}' is not inside the repository.`);
  }

  const uri = vscode.Uri.file(absolute);
  // A rename or copy is recorded by its new path only, which the parent does not have.
  const added = file.status === 'A' || file.status === 'R' || file.status === 'C' || parentSha === undefined;
  const deleted = file.status === 'D';
  return [
    uri,
    added ? undefined : git.toGitUri(uri, parentSha!),
    deleted ? undefined : git.toGitUri(uri, sha)
  ];
}

interface GitApi {
  toGitUri(uri: vscode.Uri, ref: string): vscode.Uri;
}

async function getGitApi(): Promise<GitApi> {
  const extension = vscode.extensions.getExtension<{ getAPI(version: 1): GitApi }>('vscode.git');
  if (!extension) throw new Error('The built-in Git extension is not available, so the commit cannot be shown.');
  const exports = extension.isActive ? extension.exports : await extension.activate();
  return exports.getAPI(1);
}

export function dirtyFileDocuments(): vscode.TextDocument[] {
  return vscode.workspace.textDocuments.filter((d) => d.isDirty && d.uri.scheme === 'file');
}

function requireAbsolute(value: string | undefined, name: string): string {
  if (!value || !path.isAbsolute(value)) throw invalidParam(name);
  return value;
}

function requireSha(value: string | undefined, name: string): string {
  if (!value || !SHA_PATTERN.test(value)) throw invalidParam(name);
  return value;
}

function invalidParam(name: string): Error {
  const error = new Error(`Missing or invalid required parameter: '${name}'`);
  (error as any).code = -32602;
  return error;
}
