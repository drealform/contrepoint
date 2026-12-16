import * as path from 'path';
import * as vscode from 'vscode';
import { LanguageIndexStatusPayload } from '../ipc/types';
import { logger } from '../core/logger';
import { findWorkspaceFiles } from './workspaceFiles';

/**
 * A per-file outline works even when the C# extension has loaded no project (it then outlines each file on its own), but
 * workspace symbol and reference search find nothing there, so a task plans without callers and tests and nobody is
 * told (2026-12-11: C# Dev Kit 11.12.10 required .NET SDK 10.0.400, found 10.0.302 and loaded no project; all 51
 * lookups of an e2e run came back unresolved). So one file per project is probed: a type it declares must be found by
 * the workspace symbol search, in that file. Any cause of a project not loading is caught: an outdated or missing SDK,
 * the extension disabled or blocked on setup, a failed restore or a broken project file.
 *
 * Within `graceMs` after the first check starts, projects still loading are not reported (a large solution loads for
 * a while); later checks run every `recheckIncompleteMs` while a project is missing, every `recheckCompleteMs` otherwise.
 */
export const languageIndexCheck = { graceMs: 120_000, recheckIncompleteMs: 30_000, recheckCompleteMs: 300_000 };

const EXCLUDE = '**/{bin,obj,node_modules,.git,.vs}/**';
const MAX_SOLUTIONS = 20;
const MAX_PROJECTS = 500;
const MAX_SOURCES = 50_000;
/** Files tried per project: a file may hold no type (top-level statements, global usings). */
const CANDIDATES_PER_PROJECT = 4;
const TYPE_KINDS = new Set([vscode.SymbolKind.Class, vscode.SymbolKind.Struct, vscode.SymbolKind.Interface, vscode.SymbolKind.Enum]);
const UNHELPFUL_FILE = /(^|[\\/])(AssemblyInfo|GlobalUsings)\.cs$|\.(g|designer|generated)\.cs$/i;

type ProbeResult = 'loaded' | 'notLoaded' | 'unknown';

/**
 * Checks every C# project of the workspace once. Null when the workspace has no C# project. ProjectCount counts the
 * projects a type could be probed in; a project without one is left out of both counts.
 */
export async function checkCSharpProjectIndex(): Promise<LanguageIndexStatusPayload | null> {
  const found = await findWorkspaceFiles('**/*.csproj', EXCLUDE, MAX_PROJECTS);
  if (!found || found.length === 0) return null;
  // INVARIANT: only the opened solution's projects are probed: the C# extension never loads the others, and they would
  // be reported as not loaded for good (4 of the e2e worktree's 28 projects are outside its solution).
  const inSolution = await solutionProjects();
  const projects = inSolution ? found.filter((p) => inSolution.has(normalize(p.fsPath))) : found;
  if (projects.length === 0) return null;

  const projectDirs = projects.map((p) => normalize(path.dirname(p.fsPath)));
  const sources = groupByProject(await findWorkspaceFiles('**/*.cs', EXCLUDE, MAX_SOURCES) ?? [], projectDirs);

  let probed = 0;
  const unloaded: string[] = [];
  for (const project of [...projects].sort((a, b) => a.fsPath.localeCompare(b.fsPath))) {
    const result = await probeProject(sources.get(normalize(path.dirname(project.fsPath))) ?? []);
    if (result === 'unknown') continue;
    probed++;
    if (result === 'notLoaded') unloaded.push(relativeToWorkspace(project.fsPath));
  }
  return { language: 'csharp', projectCount: probed, unloadedProjects: unloaded };
}

/**
 * The projects of the solution the C# extension opens, as normalized paths: the one `dotnet.defaultSolution` names, else
 * the solutions at the workspace root, else the solutions anywhere in it (all of them when there are several, so none of
 * their projects is reported wrongly). Null without a solution: the extension then loads every project it finds.
 * INVARIANT: a project outside the opened solution is never loaded, so it must not be probed: reported "not loaded"
 * for good, it would make every task that needs usages stop and ask.
 */
async function solutionProjects(): Promise<Set<string> | null> {
  const root = vscode.workspace.workspaceFolders?.[0]?.uri;
  if (!root) return null;
  const configured = vscode.workspace.getConfiguration('dotnet').get<string>('defaultSolution', '')?.trim() ?? '';
  let solutions: vscode.Uri[];
  if (configured && configured !== 'disable') {
    solutions = [path.isAbsolute(configured) ? vscode.Uri.file(configured) : vscode.Uri.file(path.join(root.fsPath, configured))];
  } else {
    const found = await findWorkspaceFiles('**/*.{sln,slnx}', EXCLUDE, MAX_SOLUTIONS) ?? [];
    const atRoot = found.filter((uri) => normalize(path.dirname(uri.fsPath)) === normalize(root.fsPath));
    solutions = atRoot.length > 0 ? atRoot : found;
  }
  if (solutions.length === 0) return null;

  const projects = new Set<string>();
  for (const solution of solutions) {
    let text: string;
    try {
      text = Buffer.from(await vscode.workspace.fs.readFile(solution)).toString('utf8');
    } catch {
      return null; // an unreadable solution: probe every project rather than guess
    }
    for (const relative of parseSolutionProjects(text)) {
      projects.add(path.posix.normalize(`${normalize(path.dirname(solution.fsPath))}/${relative.replace(/\\/g, '/').toLowerCase()}`));
    }
  }
  return projects.size > 0 ? projects : null;
}

/** The C# project paths a .slnx (`<Project Path="...">`) or .sln (`Project(...) = "name", "path"`) lists, as written. */
export function parseSolutionProjects(text: string): string[] {
  const paths: string[] = [];
  for (const match of text.matchAll(/<Project\s+Path="([^"]+\.csproj)"/gi)) paths.push(match[1]);
  for (const match of text.matchAll(/^Project\("\{[^}]+\}"\)\s*=\s*"[^"]*",\s*"([^"]+\.csproj)"/gim)) paths.push(match[1]);
  return paths;
}

/** The workspace's source files keyed by the directory of the nearest project above them. */
function groupByProject(sources: readonly vscode.Uri[], projectDirs: readonly string[]): Map<string, vscode.Uri[]> {
  const longestFirst = [...new Set(projectDirs)].sort((a, b) => b.length - a.length);
  const byProject = new Map<string, vscode.Uri[]>();
  for (const source of [...sources].sort((a, b) => a.fsPath.localeCompare(b.fsPath))) {
    if (UNHELPFUL_FILE.test(source.fsPath)) continue;
    const file = normalize(source.fsPath);
    const owner = longestFirst.find((dir) => file.startsWith(dir + '/'));
    if (!owner) continue;
    const list = byProject.get(owner) ?? [];
    if (list.length < CANDIDATES_PER_PROJECT) list.push(source);
    byProject.set(owner, list);
  }
  return byProject;
}

async function probeProject(candidates: readonly vscode.Uri[]): Promise<ProbeResult> {
  for (const file of candidates) {
    const typeName = firstTypeName(await vscode.commands.executeCommand<vscode.DocumentSymbol[]>('vscode.executeDocumentSymbolProvider', file) ?? []);
    if (!typeName) continue;
    const found = await vscode.commands.executeCommand<vscode.SymbolInformation[]>('vscode.executeWorkspaceSymbolProvider', typeName) ?? [];
    const target = normalize(file.fsPath);
    return found.some((info) => info.location?.uri && normalize(info.location.uri.fsPath) === target) ? 'loaded' : 'notLoaded';
  }
  return 'unknown';
}

/** The first type declared in the file, looking through namespaces; generic arity and parameters are dropped. */
function firstTypeName(symbols: readonly vscode.DocumentSymbol[]): string | null {
  for (const symbol of symbols) {
    if (TYPE_KINDS.has(symbol.kind)) {
      const name = symbol.name.split(/[<(]/)[0].trim();
      if (name) return name;
    }
    const nested = firstTypeName(symbol.children ?? []);
    if (nested) return nested;
  }
  return null;
}

/** The path inside the workspace folder that holds it, POSIX; the absolute POSIX path when none does. */
function relativeToWorkspace(fsPath: string): string {
  const posix = fsPath.replace(/\\/g, '/');
  for (const folder of vscode.workspace.workspaceFolders ?? []) {
    const root = folder.uri.fsPath.replace(/\\/g, '/').replace(/\/+$/, '');
    if (posix.toLowerCase().startsWith(root.toLowerCase() + '/')) return posix.substring(root.length + 1);
  }
  return posix;
}

function normalize(fsPath: string): string {
  return fsPath.replace(/\\/g, '/').replace(/\/+$/, '').toLowerCase();
}

/** One line naming the projects, for the editor's warning and log. */
export function describeIncompleteIndex(status: LanguageIndexStatusPayload): string {
  const shown = status.unloadedProjects.slice(0, 5).map((p) => path.posix.basename(p, '.csproj'));
  const more = status.unloadedProjects.length > shown.length ? ` and ${status.unloadedProjects.length - shown.length} more` : '';
  return `${status.unloadedProjects.length} of ${status.projectCount} C# projects are not loaded by the C# extension: ${shown.join(', ')}${more}`;
}

export interface LanguageIndexWatch extends vscode.Disposable {
  /** Starts checking (idempotent): the first time a Brain connects. */
  start(): void;
  /** Sends the last status again, e.g. when a Brain connects. Nothing before the first reported check. */
  pushNow(): void;
  /** The last reported status when it found projects not loaded; null otherwise. */
  incomplete(): LanguageIndexStatusPayload | null;
  /** Checks again soon, e.g. after a lookup found nothing (coalesced with a check already pending). */
  recheckSoon(): void;
}

/**
 * Runs the check on a timer and reports a status when it changes: through `send` (to the Brain) and, when projects
 * stop loading, once as an editor warning. Within the grace period only a complete index is reported.
 */
export function watchLanguageIndex(
  send: (status: LanguageIndexStatusPayload) => void,
  check: () => Promise<LanguageIndexStatusPayload | null> = checkCSharpProjectIndex
): LanguageIndexWatch {
  let startedAt: number | null = null;
  let reported: LanguageIndexStatusPayload | null = null;
  let timer: ReturnType<typeof setTimeout> | undefined;
  let running = false;
  let disposed = false;

  const schedule = (delayMs: number) => {
    if (disposed) return;
    if (timer) clearTimeout(timer);
    timer = setTimeout(() => { timer = undefined; void run(); }, delayMs);
  };

  const run = async () => {
    if (running || disposed) return;
    running = true;
    let status: LanguageIndexStatusPayload | null = null;
    try {
      status = await check();
    } catch (err: unknown) {
      logger.warn('LanguageIndex', `C# project index check failed: ${err instanceof Error ? err.message : String(err)}`);
    } finally {
      running = false;
    }
    if (disposed) return;
    // INVARIANT: a check that probed no project knows nothing (right after a reload the C# server answers no document
    // symbols yet): reported, it read as a complete index and an e2e run went ahead on a broken one.
    if (status && status.projectCount === 0) {
      logger.info('LanguageIndex', 'No C# project could be probed yet; checking again.');
      schedule(languageIndexCheck.recheckIncompleteMs);
      return;
    }
    const incomplete = !!status && status.unloadedProjects.length > 0;
    const inGrace = startedAt !== null && Date.now() - startedAt < languageIndexCheck.graceMs;
    if (status && !(incomplete && inGrace)) report(status);
    else if (incomplete && status) logger.info('LanguageIndex', `${describeIncompleteIndex(status)} (may still be loading).`);
    schedule(incomplete ? languageIndexCheck.recheckIncompleteMs : languageIndexCheck.recheckCompleteMs);
  };

  const report = (status: LanguageIndexStatusPayload) => {
    const wasIncomplete = !!reported && reported.unloadedProjects.length > 0;
    const changed = !reported || reported.projectCount !== status.projectCount
      || reported.unloadedProjects.join('\n') !== status.unloadedProjects.join('\n');
    reported = status;
    if (!changed) return;
    send(status);
    if (status.unloadedProjects.length === 0) {
      if (wasIncomplete) logger.info('LanguageIndex', `All ${status.projectCount} C# projects are loaded again.`);
      return;
    }
    const line = describeIncompleteIndex(status);
    logger.warn('LanguageIndex', `${line}. Not loaded: ${status.unloadedProjects.join(', ')}`);
    if (!wasIncomplete) {
      void vscode.window.showWarningMessage(
        `Contrepoint: ${line}. Contrepoint cannot find usages or tests in them until they load. ` +
        'Check the C# output and C# Doctor; an outdated .NET SDK is a common cause.');
    }
  };

  const watch: LanguageIndexWatch = {
    start() {
      if (startedAt !== null || disposed) return;
      startedAt = Date.now();
      schedule(0);
    },
    pushNow() {
      if (reported) send(reported);
    },
    incomplete() {
      return reported && reported.unloadedProjects.length > 0 ? reported : null;
    },
    recheckSoon() {
      if (startedAt === null || running) return;
      schedule(1_000);
    },
    dispose() {
      disposed = true;
      if (timer) clearTimeout(timer);
      if (active === watch) active = null;
    }
  };
  active = watch;
  return watch;
}

/** The window's watch, for the reference lookup (one per extension host). */
let active: LanguageIndexWatch | null = null;

/** The last reported status when projects were not loaded; null when complete, unchecked or not watching. */
export function incompleteLanguageIndex(): LanguageIndexStatusPayload | null {
  return active?.incomplete() ?? null;
}

/** Asks the window's watch to check again soon; nothing when it is not running. */
export function recheckLanguageIndexSoon(): void {
  active?.recheckSoon();
}
