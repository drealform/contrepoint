import * as vscode from 'vscode';
import * as fs from 'fs';
import { CODE_EXTENSIONS, MAX_OUTLINE_FILE_BYTES } from '../core/outline/fileKinds';
import { findWorkspaceFiles } from './workspaceFiles';

/**
 * The startup warm-up: when a window opens on a folder where the app was used before ('auto'), VS Code's language
 * servers are asked, quietly and a few files at a time, for the document symbols of the workspace's code files, so a
 * cold C# server loads its solution while the user starts work and the app's first outline (which the app's host
 * builds by asking this window for the same symbols) is answered from warm servers. Nothing is stored here: the
 * outline cache lives in the app's host. The setting 'wb.warmupOnStartup' can force it on ('always') or off ('never').
 */

/** workspaceState key set the first time the app connects to this workspace's window. */
export const BRAIN_USED_KEY = 'wb.brainUsedInWorkspace';

/** Files asked for symbols at once by the startup warm-up: low, so it does not compete with the user's own editing. */
export const STARTUP_WARMUP_CONCURRENCY = 4;

/** The files warmed: as many as the app's outline takes (WorkspaceOutlineLimits.MaxFiles, SymbolMap.DefaultMaxFiles). */
export const STARTUP_WARMUP_MAX_FILES = 3000;

/** Left out as the app's outline leaves them out (DefaultExcludes in the host's SymbolMap.cs). */
export const WARMUP_EXCLUDES: readonly string[] = [
  '**/bin/**', '**/obj/**', '**/out/**', '**/node_modules/**', '**/.git/**', '**/dist/**', '**/build/**', '**/.godot/**',
  '**/*.min.js', '**/*.min.css', '**/*bundle*.js', '**/app.js', '**/vendor*.js', '**/*.test.*', '**/*.spec.*',
  '**/GlobalUsings.cs', '**/AssemblyInfo.cs'
];

/** How long the warm-up waits for a cold language server to answer before it asks for every file anyway. */
export const languageServerReadiness = { capMs: 60_000, pollMs: 1_000 };

/** The languages whose servers are waited for (each by a few of its files): those that load a project first. */
const PROBED_EXTENSIONS: readonly string[] = ['.cs', '.ts'];
const FILES_PER_PROBE = 3;

export type WarmupOnStartupMode = 'auto' | 'always' | 'never';

export function shouldWarmUpOnStartup(mode: string | undefined, brainUsedBefore: boolean, hasWorkspace: boolean): boolean {
  if (!hasWorkspace) {
    return false;
  }

  switch (mode) {
    case 'always':
      return true;
    case 'never':
      return false;
    default:
      return brainUsedBefore;
  }
}

/** The code files of the file-kind table (the app's outline asks symbols for these alone), as one glob. */
export function warmupIncludeGlob(extensions: readonly string[] = CODE_EXTENSIONS): string {
  return `**/*.{${extensions.map((e) => e.replace(/^\./, '')).join(',')}}`;
}

/** The excludes as one glob, as findFiles and the git list take it. */
export function warmupExcludeGlob(patterns: readonly string[] = WARMUP_EXCLUDES): string {
  return `{${patterns.join(',')}}`;
}

/** The files warmed, in path order (the outline's order without scopes), cut at `maxFiles`. */
export function selectWarmupFiles<T extends { fsPath: string }>(files: readonly T[], maxFiles: number = STARTUP_WARMUP_MAX_FILES): T[] {
  const key = (f: T) => f.fsPath.replace(/\\/g, '/').toLowerCase();
  return [...files].sort((a, b) => key(a).localeCompare(key(b))).slice(0, maxFiles);
}

/** What the warm-up needs from VS Code (injected so tests can drive it). */
export interface WarmupDeps {
  findFiles(include: string, exclude: string): Promise<vscode.Uri[]>;
  /** The file's size in bytes; null when it cannot be read. */
  sizeOf(fsPath: string): Promise<number | null>;
  /** The symbols the document-symbol provider returns; null or empty when none (yet). */
  documentSymbols(uri: vscode.Uri): Promise<readonly unknown[] | null | undefined>;
  delay(ms: number): Promise<void>;
  log(message: string): void;
}

export function vscodeWarmupDeps(log: (message: string) => void): WarmupDeps {
  return {
    findFiles: (include, exclude) => findWorkspaceFiles(include, exclude),
    sizeOf: async (fsPath) => {
      try {
        return (await fs.promises.stat(fsPath)).size;
      } catch {
        return null;
      }
    },
    documentSymbols: (uri) => Promise.resolve(vscode.commands.executeCommand<unknown[]>('vscode.executeDocumentSymbolProvider', uri)),
    delay: (ms) => new Promise((resolve) => setTimeout(resolve, ms)),
    log
  };
}

/** Stops a running warm-up (the window closes). */
export interface WarmupHandle {
  readonly done: Promise<WarmupResult>;
  cancel(): void;
}

export interface WarmupResult {
  /** Files asked for symbols. */
  asked: number;
  /** Files whose provider returned symbols. */
  withSymbols: number;
  cancelled: boolean;
}

/**
 * Asks the language servers for the symbols of the workspace's code files: first a few files of each probed language
 * until its server answers (at most `languageServerReadiness.capMs`), so a server still loading its project is not
 * asked for every file while it answers nothing, then every file, `concurrency` at a time. Files larger than the
 * outline's cap are skipped, as the outline skips them. Never throws: a failure is logged.
 */
export function warmLanguageServers(deps: WarmupDeps, concurrency: number = STARTUP_WARMUP_CONCURRENCY, maxFiles: number = STARTUP_WARMUP_MAX_FILES): WarmupHandle {
  let cancelled = false;
  const done = (async (): Promise<WarmupResult> => {
    const startedAt = Date.now();
    const result: WarmupResult = { asked: 0, withSymbols: 0, cancelled: false };
    try {
      const found = await deps.findFiles(warmupIncludeGlob(), warmupExcludeGlob());
      const files = selectWarmupFiles(found, maxFiles);
      if (files.length === 0 || cancelled) return { ...result, cancelled };

      await waitForLanguageServers(files, deps, () => cancelled, startedAt);

      let next = 0;
      const worker = async () => {
        while (!cancelled && next < files.length) {
          const uri = files[next++];
          const size = await deps.sizeOf(uri.fsPath);
          if (size === null || size > MAX_OUTLINE_FILE_BYTES) continue;
          result.asked++;
          try {
            if ((await deps.documentSymbols(uri))?.length) result.withSymbols++;
          } catch {
            // A provider that fails for one file is no reason to stop warming the others.
          }
        }
      };
      await Promise.all(Array.from({ length: Math.max(1, Math.min(concurrency, files.length)) }, worker));
      deps.log(`Startup warm-up ${cancelled ? 'stopped after' : 'asked'} ${result.asked} of ${files.length} code files for symbols ` +
        `(${result.withSymbols} with symbols) in ${Date.now() - startedAt} ms.`);
    } catch (err: unknown) {
      deps.log(`Startup warm-up failed: ${err instanceof Error ? err.message : String(err)}`);
    }
    return { ...result, cancelled };
  })();
  return { done, cancel: () => { cancelled = true; } };
}

/** Resolves once each probed language with files answers with symbols, or after the readiness cap. */
async function waitForLanguageServers(files: readonly vscode.Uri[], deps: WarmupDeps, isCancelled: () => boolean, startedAt: number): Promise<void> {
  await Promise.all(PROBED_EXTENSIONS.map(async (extension) => {
    const probes = files.filter((f) => f.fsPath.toLowerCase().endsWith(extension)).slice(0, FILES_PER_PROBE);
    if (probes.length === 0) return;
    for (let attempt = 1; !isCancelled(); attempt++) {
      for (const uri of probes) {
        try {
          if ((await deps.documentSymbols(uri))?.length) {
            if (attempt > 1) deps.log(`Startup warm-up: the ${extension} language server answered after ${Date.now() - startedAt} ms.`);
            return;
          }
        } catch {
          // Asked again on the next attempt.
        }
      }
      if (Date.now() - startedAt >= languageServerReadiness.capMs) {
        deps.log(`Startup warm-up: the ${extension} language server returned no symbols within ${languageServerReadiness.capMs / 1000} s; warming anyway.`);
        return;
      }
      await deps.delay(languageServerReadiness.pollMs);
    }
  }));
}
