import * as vscode from 'vscode';
import * as fs from 'fs';
import * as path from 'path';
import { execFile } from 'child_process';
import { logger } from '../core/logger';
import { compileGlob } from '../core/glob';

/**
 * The workspace's files for the startup warm-up (startupWarmup.ts), listed as the app's host lists them (GitFileList.cs).
 *
 * INVARIANT: in a git workspace the list is git's own: tracked files plus untracked ones git does not ignore
 * (`git ls-files -co --exclude-standard`), with the files of registered submodules listed the same way in each.
 * `vscode.workspace.findFiles` never applies .gitignore, so ignored copies of the repository (agent worktrees,
 * backups, vendored checkouts) were mapped as projects. Outside git, or when git cannot answer, findFiles lists them.
 * Either way the user's `files.exclude` is honoured: an explicit exclude glob makes findFiles drop it.
 */
export async function findWorkspaceFiles(include: string, exclude?: string, maxResults?: number): Promise<vscode.Uri[]> {
  const folders = (vscode.workspace.workspaceFolders ?? []).filter((f) => f.uri.scheme === 'file');
  const listed = await Promise.all(folders.map((f) => gitFileList(f.uri.fsPath)));
  const limit = maxResults ?? Number.POSITIVE_INFINITY;

  const isUserExcluded = userExcludeFilter();
  if (listed.every((list) => list === null)) {
    // No folder in git: findFiles as before, then files.exclude, which the explicit exclude glob switched off.
    return findFilesWithUserExcludes(include, exclude, maxResults, isUserExcluded);
  }

  const includeGlob = compileGlob(include);
  const excludeGlob = exclude ? compileGlob(exclude) : null;
  const result: vscode.Uri[] = [];
  for (let index = 0; index < folders.length && result.length < limit; index++) {
    const folder = folders[index];
    const list = listed[index];
    if (list === null) {
      // A folder outside git next to folders in it: findFiles for this one alone.
      const left = Number.isFinite(limit) ? limit - result.length : undefined;
      result.push(...await findFilesWithUserExcludes(new vscode.RelativePattern(folder, include), exclude, left, isUserExcluded));
      continue;
    }
    const userExcludes = filesExcludeGlobs(folder.uri);
    for (const relative of list) {
      if (!includeGlob.matches(relative)) continue;
      if (excludeGlob?.matchesPathOrFolder(relative)) continue;
      if (userExcludes.some((glob) => glob.matchesPathOrFolder(relative))) continue;
      result.push(vscode.Uri.file(path.join(folder.uri.fsPath, relative)));
      if (result.length >= limit) break;
    }
  }
  return result;
}

/** Runs git with the arguments in the folder: its output, or null when it failed (not a repository, no git). */
export type GitRunner = (args: readonly string[], cwd: string) => Promise<string | null>;

/** A list is reused this long: one scan asks for several patterns in a row (projects, sources, solutions). */
const LIST_REUSE_MS = 2000;
/** Submodules inside submodules are followed this deep. */
const MAX_SUBMODULE_DEPTH = 8;

let runGit: GitRunner = realGitRunner;
const lists = new Map<string, { at: number; list: Promise<readonly string[] | null> }>();
const reportedFallback = new Set<string>();

/** Tests: the git the lists come from, and a fresh start. */
export function setGitRunnerForTests(runner: GitRunner | undefined): void {
  runGit = runner ?? realGitRunner;
  lists.clear();
  reportedFallback.clear();
}

/** The folder's files from git (relative, '/' separators), or null when git cannot list them. */
function gitFileList(root: string): Promise<readonly string[] | null> {
  const now = Date.now();
  const cached = lists.get(root);
  if (cached && now - cached.at < LIST_REUSE_MS) return cached.list;
  const list = fs.existsSync(root) ? listGitFiles(root, runGit) : Promise.resolve(null);
  lists.set(root, { at: now, list });
  void list.then((files) => {
    if (files === null && !reportedFallback.has(root)) {
      reportedFallback.add(root);
      logger.info('WorkspaceFiles', `${root} is not a git repository git could list (or lists no files): its files are found without .gitignore.`);
    }
  });
  return list;
}

/**
 * Tracked files (without those deleted from disk) and untracked files git does not ignore, then each registered,
 * checked-out submodule's files the same way under its path. An untracked nested repository (a clone, a worktree
 * .gitignore does not name) is left out: git lists it as one folder entry. Null when git cannot list the folder, or
 * lists nothing (an empty repository, or a folder its repository ignores): the caller lists it without git.
 */
export async function listGitFiles(root: string, run: GitRunner): Promise<string[] | null> {
  const files = new Set<string>();
  if (!(await listRepository(root, '', 0, files, run))) return null;
  return files.size > 0 ? [...files] : null;
}

async function listRepository(dir: string, prefix: string, depth: number, files: Set<string>, run: GitRunner): Promise<boolean> {
  const [staged, deleted, untracked] = await Promise.all([
    run(['ls-files', '-z', '--stage'], dir),
    run(['ls-files', '-z', '--deleted'], dir),
    run(['ls-files', '-z', '--others', '--exclude-standard'], dir)
  ]);
  if (staged === null || deleted === null || untracked === null) return false;

  const gone = new Set(entries(deleted));
  // A set: a submodule in a merge conflict has one record per stage, and is listed once.
  const submodules = new Set<string>();
  for (const record of entries(staged)) {
    // "<mode> <object> <stage>\t<path>"; a conflicted file has one record per stage.
    const tab = record.indexOf('\t');
    if (tab < 0) continue;
    const file = record.substring(tab + 1);
    if (record.startsWith('160000 ')) submodules.add(file);
    else if (!gone.has(file)) files.add(prefix + file);
  }
  for (const file of entries(untracked)) {
    if (!file.endsWith('/')) files.add(prefix + file); // "name/" is a nested repository
  }

  if (depth < MAX_SUBMODULE_DEPTH) {
    for (const submodule of submodules) {
      const subdir = path.join(dir, submodule);
      // Not checked out (no .git inside): nothing to list.
      if (fs.existsSync(path.join(subdir, '.git'))) await listRepository(subdir, `${prefix}${submodule}/`, depth + 1, files, run);
    }
  }
  return true;
}

function entries(output: string): string[] {
  return output.split('\0').filter((entry) => entry.length > 0);
}

function realGitRunner(args: readonly string[], cwd: string): Promise<string | null> {
  return new Promise((resolve) => {
    // core.fsmonitor off: a repository's config must not start a program when its files are listed.
    execFile(gitExecutable(), ['-c', 'core.fsmonitor=false', ...args], { cwd, encoding: 'utf8', maxBuffer: 512 * 1024 * 1024, timeout: 30_000, windowsHide: true },
      (error, stdout) => resolve(error ? null : stdout));
  });
}

/** The git VS Code's Git extension found (git.path or its search), else git on the PATH. */
function gitExecutable(): string {
  try {
    const extension = vscode.extensions.getExtension<{ getAPI(version: 1): { git?: { path?: string } } }>('vscode.git');
    const found = extension?.isActive ? extension.exports?.getAPI(1)?.git?.path : undefined;
    return typeof found === 'string' && found.length > 0 ? found : 'git';
  } catch {
    return 'git';
  }
}

/** The user's `files.exclude` globs that are switched on (a `when` condition is not evaluated: it is left out). */
function filesExcludeGlobs(scope: vscode.Uri | undefined): ReturnType<typeof compileGlob>[] {
  const setting = vscode.workspace.getConfiguration('files', scope).get<Record<string, unknown>>('exclude', {}) ?? {};
  return Object.entries(setting).filter(([, on]) => on === true).map(([glob]) => compileGlob(glob));
}

/** Whether a file is in the user's `files.exclude`; the setting is read once per workspace folder. */
function userExcludeFilter(): (uri: vscode.Uri) => boolean {
  const byFolder = new Map<string, ReturnType<typeof compileGlob>[]>();
  return (uri) => {
    const folder = vscode.workspace.getWorkspaceFolder?.(uri);
    if (!folder) return false;
    const key = folder.uri.toString();
    let globs = byFolder.get(key);
    if (!globs) byFolder.set(key, globs = filesExcludeGlobs(folder.uri));
    if (globs.length === 0) return false;
    const relative = path.relative(folder.uri.fsPath, uri.fsPath).replace(/\\/g, '/');
    return globs.some((glob) => glob.matchesPathOrFolder(relative));
  };
}

/**
 * findFiles, then the user's `files.exclude` (an explicit exclude glob switches VS Code's own off). The cap counts
 * files the setting then drops, so when it was reached and too few are left, findFiles is asked again without it:
 * a small cap (3, 5) never comes back empty while files it may return exist.
 */
async function findFilesWithUserExcludes(
  include: vscode.GlobPattern,
  exclude: string | undefined,
  maxResults: number | undefined,
  isUserExcluded: (uri: vscode.Uri) => boolean): Promise<vscode.Uri[]> {
  const found = (await vscode.workspace.findFiles(include, exclude, maxResults)) ?? [];
  let kept = found.filter((uri) => !isUserExcluded(uri));
  if (maxResults !== undefined && found.length >= maxResults && kept.length < maxResults) {
    kept = ((await vscode.workspace.findFiles(include, exclude)) ?? []).filter((uri) => !isUserExcluded(uri));
  }
  return maxResults === undefined ? kept : kept.slice(0, maxResults);
}
