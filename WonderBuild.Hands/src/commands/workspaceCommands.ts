import * as vscode from 'vscode';
import { findOpenFileDocument, isInsideFolder, readLiveText, resolveStrictWorkspacePath } from '../utils/pathUtils';
import { recordSymbolsReturned } from '../locator/symbolProviderRegistry';
import * as path from 'path';
import * as fs from 'fs';
import * as crypto from 'crypto';
import { OutlineSymbol, FileSymbolOutline, WorkspaceInfoPayload } from '../ipc/types';
import { logger } from '../core/logger';
import { hasGeneratedHeader } from './diagnosticsCommands';
import { buildOutline, buildTestOutline, containsPrivateField, isTestSource } from './symbolOutline';
import { extractTscnSkeleton, extractXamlSkeleton } from './skeletonExtractors';
import { getCompiledReferenceRules, extractFileReferenceHints, filterRulesByIds, CompiledReferenceRule } from './referenceExtractor';
import { BuildResult, FileStamp, OutlineCache, mapWithConcurrency } from './symbolCache';
import { findWorkspaceFiles } from './workspaceFiles';

export function handleGetActiveFile(): any {
    const editor = vscode.window.activeTextEditor;
    if (!editor) {
        throw new Error('No active editor found.');
    }
    const doc = editor.document;
    const selection = editor.selection;
    return {
        filePath: doc.uri.fsPath,
        version: doc.version,
        isDirty: doc.isDirty,
        cursorLine: selection.active.line,
        cursorCharacter: selection.active.character,
        selectedText: doc.getText(selection),
        totalLines: doc.lineCount,
        content: doc.getText()
    };
}

export async function handleReadFile(filePath?: string): Promise<any> {
    if (!filePath) {
        throw new Error('filePath parameter missing.');
    }
    // Absolute, or relative to a workspace folder (Quick Ask sends anchors as the architecture stores them).
    const fileUri = resolveStrictWorkspacePath(filePath);
    const content = await readLiveText(fileUri);
    const openDoc = findOpenFileDocument(fileUri.fsPath);
    return {
        filePath,
        version: openDoc ? openDoc.version : null,
        content
    };
}

export async function handleReadFilesBatch(filePaths?: string[]): Promise<any> {
    if (!filePaths || !Array.isArray(filePaths)) {
        throw new Error('filePaths array parameter missing.');
    }

    const filesData: Array<{ filePath: string; content: string }> = [];

    for (const fp of filePaths) {
        const uri = resolveStrictWorkspacePath(fp);
        try {
            filesData.push({ filePath: fp, content: await readLiveText(uri) });
        } catch {
            // Ignore missing files gracefully in batch read
        }
    }

    return { files: filesData };
}

export async function handleGrepSearch(query?: string): Promise<any> {
    if (!query) {
        throw new Error('query parameter missing.');
    }

    const matches: Array<{ file: string; line: number; text: string }> = [];
    const MAX_MATCHES = 200;

    // Search source/text files while strictly ignoring binaries, build artifacts, and vendor caches
    const files = await findWorkspaceFiles(
        '**/*',
        '{**/node_modules/**,**/bin/**,**/obj/**,**/.git/**,**/.vs/**,**/dist/**,**/out/**,**/.vscode/**}'
    );

    for (const file of files) {
        if (matches.length >= MAX_MATCHES) {
            break;
        }

        try {
            const content = await readLiveText(file);

            // Quick skip if the file does not contain the query substring
            if (!content.includes(query)) {
                continue;
            }

            const lines = content.split('\n');
            for (let idx = 0; idx < lines.length; idx++) {
                const lineText = lines[idx];
                if (lineText.includes(query)) {
                    matches.push({
                        file: file.fsPath,
                        line: idx + 1,
                        text: lineText.trim()
                    });

                    if (matches.length >= MAX_MATCHES) {
                        break;
                    }
                }
            }
        } catch {
            // Skip unreadable / binary files gracefully
        }
    }

    return { matches };
}

const DEFAULT_AST_EXCLUDES: readonly string[] = [
    '**/bin/**',
    '**/obj/**',
    '**/out/**',
    '**/node_modules/**',
    '**/.git/**',
    '**/dist/**',
    '**/build/**',
    '**/.godot/**',
    '**/*.min.js',
    '**/*.min.css',
    '**/*bundle*.js',
    '**/app.js',
    '**/vendor*.js',
    '**/*.test.*',
    '**/*.spec.*',
    '**/GlobalUsings.cs',
    '**/AssemblyInfo.cs'
];

function buildExcludeGlob(patterns: Iterable<string>): string {
    const globs = new Set<string>();
    for (const raw of patterns) {
        if (!raw || typeof raw !== 'string') continue;
        const p = raw.trim().replace(/\\/g, '/');
        if (!p) continue;

        if (isNameGlob(p)) {
            globs.add(`**/${p}`);
        } else if (p.includes('*')) {
            globs.add(p);
        } else if (p.endsWith('/')) {
            const clean = p.replace(/\/+$/, '');
            globs.add(`**/${clean}/**`);
        } else {
            globs.add(`**/${p}`);
            globs.add(`**/${p}/**`);
            if (p.startsWith('.')) globs.add(`**/*${p}`);
        }
    }
    return `{${Array.from(globs).join(',')}}`;
}

/** A glob on the file name alone ("*.min.js", "*bundle*.js"): it matches in any folder, as "**\/" + it. */
function isNameGlob(p: string): boolean {
    return p.startsWith('*') && !p.startsWith('**') && !p.includes('/');
}

/**
 * Whether an exclude pattern drops the path. INVARIANT (as the Brain's ExclusionPatternMatcher and the Rider host's
 * PathPatterns): a plain pattern names the whole path or its end after a '/' ("app.js" never drops "MyApp.js"); one
 * starting '.' is also a suffix (".g.cs"), and a file-name glob starting '*' matches in any folder.
 */
export function isPathExcluded(normPath: string, patterns: Iterable<string>): boolean {
    const posix = normPath.replace(/\\/g, '/');
    for (const raw of patterns) {
        if (!raw || typeof raw !== 'string') continue;
        const p = raw.trim().replace(/\\/g, '/');
        if (!p) continue;

        if (posix.endsWith('/' + p) || posix === p) return true;

        if (p.startsWith('**/') && p.endsWith('/**')) {
            const middle = p.substring(3, p.length - 3);
            if (posix.includes('/' + middle + '/') || posix.startsWith(middle + '/')) return true;
        }

        // A file-name glob ("*.min.js", "*bundle*.js", or with "**/" in front) is tested against the file name, each '*'
        // within the name, as the Brain's matcher does.
        const nameGlob = isNameGlob(p) ? p : p.startsWith('**/') && isNameGlob(p.substring(3)) ? p.substring(3) : undefined;
        if (nameGlob !== undefined) {
            if (nameGlobRegex(nameGlob).test(posix.substring(posix.lastIndexOf('/') + 1))) return true;
        } else if (p.startsWith('**/')) {
            const suffix = p.substring(3);
            if (suffix.startsWith('*')) {
                const ext = suffix.substring(1);
                if (posix.endsWith(ext)) return true;
            } else if (posix.endsWith('/' + suffix) || posix === suffix) {
                return true;
            }
        }

        if (p.startsWith('.') && !p.includes('*') && posix.endsWith(p)) return true;
    }
    return false;
}

const nameGlobRegexes = new Map<string, RegExp>();

/** The file-name glob as a regex: '*' is any run of characters and '?' one character, never across a '/'. */
function nameGlobRegex(glob: string): RegExp {
    let regex = nameGlobRegexes.get(glob);
    if (!regex) {
        const body = glob.replace(/[.+^${}()|[\]\\]/g, '\\$&').replace(/\*/g, '[^/]*').replace(/\?/g, '[^/]');
        regex = new RegExp(`^${body}$`, 'i');
        nameGlobRegexes.set(glob, regex);
    }
    return regex;
}
const TEST_PATH = /(?:^|[\\/])tests?[\\/]|(?:test|spec|tests)\.cs$/i;

/**
 * Reads C# source lines only when needed: underscore fields (attribute probe) or likely test files (test-method probe).
 * The lines come from the same text as the symbols' ranges (the loaded editor document), so unsaved edits line up.
 */
async function readSourceLines(uri: vscode.Uri, docSymbols: readonly vscode.DocumentSymbol[]): Promise<string[] | null> {
    if (!uri.fsPath.endsWith('.cs')) {
        return null;
    }

    try {
        return (await readLiveText(uri)).split(/\r?\n/);
    } catch (err: unknown) {
        logger.warn('SymbolCache', `Failed to read source lines for attribute/test probe on ${uri.fsPath}: ${err instanceof Error ? err.message : String(err)}. Falling back to standard outline.`);
        return null;
    }
}

const MAX_OUTLINE_FILE_BYTES = 200 * 1024;
const SYMBOL_CONCURRENCY = 16;

/** Files a symbol-map request outlines when the Brain does not say (it sends its own limit). */
export const DEFAULT_MAX_OUTLINE_FILES = 3000;

/**
 * Source files a symbol-map request looks at, outlined or not: every one, up to a safety cap. Finding is cheap (paths
 * only); scopes then choose which are outlined, so a scope never loses files to a cut made before it.
 */
const MAX_FOUND_FILES = 100_000;

/** Files the warm-up outlines: the scopes of the Brain's last request first, then path order. */
export const warmupLimits = { maxFiles: 5000 };

/** Where the Brain's last scopes are kept between VS Code starts (the extension's workspace state). */
export interface ScopeMemory {
    get(): readonly string[] | undefined;
    update(patterns: readonly string[]): void;
}

let scopeMemory: ScopeMemory | undefined;
let lastScopePatterns: readonly string[] | undefined;

export function setScopeMemory(memory: ScopeMemory | undefined): void {
    scopeMemory = memory;
    lastScopePatterns = undefined;
}

/** The scopes of the Brain's latest symbol-map request (none: the whole workspace), for the next warm-up to put first. */
export function rememberScopePatterns(patterns: readonly string[] | undefined): void {
    const next = [...(patterns ?? [])];
    if (JSON.stringify(next) === JSON.stringify(rememberedScopePatterns())) {
        return;
    }
    lastScopePatterns = next;
    scopeMemory?.update(next);
}

export function rememberedScopePatterns(): readonly string[] {
    return lastScopePatterns ?? scopeMemory?.get() ?? [];
}

/**
 * A scope folder pattern as a test on a workspace-relative POSIX path, read as the Brain and Visual Studio Hands read
 * it (ScopePatterns.cs): a pattern without '*' is a folder (or a file), '**' spans folders, '*' stays within one.
 * Case-insensitive. All three run the cases in tests/Shared/scope-patterns.json.
 */
export function scopePatternMatcher(raw: string): (relativePath: string) => boolean {
    const p = raw.trim().replace(/\\/g, '/').replace(/^\.\//, '');
    const glob = p.includes('*') ? p : `${p.replace(/\/+$/, '')}/**`;
    const source = glob
        .replace(/[.+^${}()|[\]\\?]/g, '\\$&')
        .replace(/\*\*\//g, '\u0000')   // '**/': any leading folders, or none
        .replace(/\/\*\*$/, '\u0001')    // trailing '/**': the folder and everything under it
        .replace(/\*\*/g, '\u0002')
        .replace(/\*/g, '[^/]*')
        .replace(/\u0000/g, '(?:.*/)?')
        .replace(/\u0001/g, '(?:/.*)?')
        .replace(/\u0002/g, '.*');
    const regex = new RegExp(`^${source}$`, 'i');
    const exactFile = p.includes('*') ? null : p.toLowerCase();
    return (relativePath) => regex.test(relativePath) || relativePath.toLowerCase() === exactFile;
}

/** The path relative to the workspace folder that holds it, POSIX; the absolute POSIX path when none does. */
export function workspaceRelativePath(fsPath: string): string {
    const posix = fsPath.replace(/\\/g, '/');
    for (const folder of vscode.workspace.workspaceFolders ?? []) {
        const root = folder.uri.fsPath.replace(/\\/g, '/').replace(/\/+$/, '');
        if (posix.toLowerCase().startsWith(root.toLowerCase() + '/')) {
            return posix.substring(root.length + 1);
        }
    }
    return posix;
}

/**
 * The files a request outlines: those under a scope pattern first, then the rest, each part in path order, cut at
 * maxFiles and returned in path order. Without scope patterns it is the first maxFiles in path order.
 */
export function selectOutlineFiles<T extends { fsPath: string }>(files: readonly T[], maxFiles: number, scopePatterns?: readonly string[] | null): T[] {
    const key = (f: T) => f.fsPath.replace(/\\/g, '/').toLowerCase();
    const byPath = (a: T, b: T) => key(a).localeCompare(key(b));
    const sorted = [...files].sort(byPath);
    const matchers = (scopePatterns ?? []).filter(p => typeof p === 'string' && p.trim().length > 0).map(scopePatternMatcher);
    if (matchers.length === 0 || sorted.length <= maxFiles) {
        return sorted.slice(0, maxFiles);
    }

    const inScope: T[] = [];
    const rest: T[] = [];
    for (const file of sorted) {
        const relative = workspaceRelativePath(file.fsPath);
        (matchers.some(m => m(relative)) ? inScope : rest).push(file);
    }
    return [...inScope, ...rest].slice(0, maxFiles).sort(byPath);
}

const outlineCache = new OutlineCache<FileSymbolOutline>(async (filePath) => {
    const stat = await vscode.workspace.fs.stat(vscode.Uri.file(filePath));
    return { mtime: stat.mtime, size: stat.size };
});

let warmupInFlight: Promise<void> | null = null;

/** Only these outlines carry reference hints, so only they are cached per reference-rule set. */
const RULE_DEPENDENT_EXTENSIONS = new Set(['.xaml', '.tscn']);

/**
 * How long a symbol-map request or the warm-up waits for cold language servers before outlining anyway. The cap stays
 * well under the Brain's 120 s symbol-map timeout so the outline itself still has time to run.
 */
export const languageServerReadiness = { capMs: 60_000, pollMs: 1_000 };

let languageServersReady: Promise<void> | null = null;

/** Forgets the session's readiness result (tests only). */
export function resetLanguageServerReadiness(): void {
    languageServersReady = null;
}

function isDirtyDocument(uri: vscode.Uri): boolean {
    return findOpenFileDocument(uri.fsPath)?.isDirty === true;
}

async function buildFileOutline(uri: vscode.Uri, stamp: FileStamp | null, referenceRules: CompiledReferenceRule[]): Promise<BuildResult<FileSymbolOutline>> {
    // Defensive skip for large files to prevent minified/bundled scripts from inflating AST tokens
    if (stamp && stamp.size > MAX_OUTLINE_FILE_BYTES) {
        return { value: null, cacheable: true };
    }

    const cacheable = !isDirtyDocument(uri);
    const ext = path.extname(uri.fsPath).toLowerCase();
    if (ext === '.xaml' || ext === '.tscn') {
        // Unsaved edits come from the editor and are never cached; a saved file is read from disk, so a clean buffer
        // not yet reloaded after an external write cannot be cached under the file's new mtime.
        const text = cacheable
            ? Buffer.from(await vscode.workspace.fs.readFile(uri)).toString('utf8')
            : await readLiveText(uri);
        const skeleton = ext === '.xaml' ? extractXamlSkeleton(text) : extractTscnSkeleton(text);
        const hints = extractFileReferenceHints(uri.fsPath, text, referenceRules);
        if (hints.length > 0 && skeleton.length > 0 && skeleton[0].children) {
            (skeleton[0].children as OutlineSymbol[]).unshift(...hints);
        } else if (hints.length > 0 && skeleton.length > 0) {
            skeleton[0].children = hints;
        }
        return { value: skeleton.length > 0 ? { filePath: uri.fsPath, symbols: skeleton, isGenerated: hasGeneratedHeader(text) } : null, cacheable };
    }

    const docSymbols = await vscode.commands.executeCommand<vscode.DocumentSymbol[]>(
        'vscode.executeDocumentSymbolProvider',
        uri
    );
    recordSymbolsReturned(uri.fsPath, docSymbols?.length ?? 0);
    if (!docSymbols || docSymbols.length === 0) {
        // INVARIANT: a file without symbols (a top-level Program.cs) is still listed, so discovery can pick it; the
        // answer is never cached, since a language server that is not ready yet answers the same way. The request logs
        // these files in one line (zeroSymbolSummary).
        return { value: { filePath: uri.fsPath, symbols: [], isGenerated: await startsWithGeneratedHeader(uri.fsPath) }, cacheable: false };
    }

    const lines = await readSourceLines(uri, docSymbols);
    const symbols = lines && isTestSource(lines) ? buildTestOutline(docSymbols, lines) : buildOutline(docSymbols, lines);
    return { value: { filePath: uri.fsPath, symbols, isGenerated: await startsWithGeneratedHeader(uri.fsPath) }, cacheable };
}

/** Reads only the head of the file: generated-code markers sit in its first lines. */
async function startsWithGeneratedHeader(fsPath: string): Promise<boolean> {
    const handle = await fs.promises.open(fsPath, 'r');
    try {
        const head = Buffer.alloc(1024);
        const { bytesRead } = await handle.read(head, 0, head.length, 0);
        return hasGeneratedHeader(head.subarray(0, bytesRead).toString('utf8'));
    } finally {
        await handle.close();
    }
}

async function getFileOutline(uri: vscode.Uri, referenceRules: CompiledReferenceRule[], rulesVariant: string): Promise<FileSymbolOutline | null> {
    // C# and other symbol-provider outlines do not depend on the reference rules: one cached copy serves every
    // request, whichever rules it activates (and the warm-up, which activates them all).
    const variant = RULE_DEPENDENT_EXTENSIONS.has(path.extname(uri.fsPath).toLowerCase()) ? rulesVariant : '';
    return outlineCache.getOrBuild(uri.fsPath, stamp => buildFileOutline(uri, stamp, referenceRules), variant);
}

export function invalidateSymbolOutline(filePath: string): void {
    outlineCache.invalidate(filePath);
}

/**
 * Resolves once each workspace language with files answers a document-symbol probe, or after the readiness cap.
 * Shared by the warm-up and every symbol-map request and run once per session: on a window that just opened, a
 * request waits for the language servers instead of outlining hundreds of files as empty (and caching nothing).
 */
export function whenLanguageServersReady(): Promise<void> {
    if (!languageServersReady) {
        const startedAt = Date.now();
        languageServersReady = Promise.all([
            probeUntilReady('**/*.cs', 'C#', startedAt),
            probeUntilReady('**/*.ts', 'TypeScript', startedAt)
        ]).then(
            () => undefined,
            // Never let a failed probe fail every later request: outline without the wait.
            (err: unknown) => logger.warn('SymbolCache', `Language-server readiness check failed; outlining anyway: ${err instanceof Error ? err.message : String(err)}`)
        );
    }
    return languageServersReady;
}

async function probeUntilReady(pattern: string, langName: string, startedAt: number): Promise<void> {
    const excludeGlob = buildExcludeGlob(new Set<string>(DEFAULT_AST_EXCLUDES));
    // A few files, since any one of them may legitimately have no symbols.
    const probeFiles = await findWorkspaceFiles(pattern, excludeGlob, 3);
    if (!probeFiles || probeFiles.length === 0) return;

    for (let attempt = 1; ; attempt++) {
        for (const uri of probeFiles) {
            try {
                const symbols = await vscode.commands.executeCommand<vscode.DocumentSymbol[]>('vscode.executeDocumentSymbolProvider', uri);
                if (symbols && symbols.length > 0) {
                    recordSymbolsReturned(uri.fsPath, symbols.length);
                    if (attempt > 1) {
                        logger.info('SymbolCache', `${langName} language server ready after ${Date.now() - startedAt} ms.`);
                    }
                    return;
                }
            } catch (err: unknown) {
                logger.info('SymbolCache', `${langName} probe error: ${err instanceof Error ? err.message : String(err)}`);
            }
        }
        if (Date.now() - startedAt >= languageServerReadiness.capMs) {
            logger.warn('SymbolCache', `${langName} language server returned no symbols within ${languageServerReadiness.capMs} ms; outlining anyway.`);
            return;
        }
        if (attempt === 1) {
            logger.info('SymbolCache', `${langName} language server not ready; waiting up to ${Math.round(languageServerReadiness.capMs / 1000)} s.`);
        }
        await new Promise(resolve => setTimeout(resolve, languageServerReadiness.pollMs));
    }
}

/**
 * Outlines up to warmupLimits.maxFiles files into the cache, the Brain's last scopes first, so the next request is warm:
 * it takes the same files first, and fewer of them. `concurrency` is lowered for the startup warm-up.
 */
export function warmWorkspaceSymbolCache(concurrency: number = SYMBOL_CONCURRENCY): Promise<void> {
    if (warmupInFlight) {
        return warmupInFlight;
    }

    const startedAt = Date.now();
    warmupInFlight = (async () => {
        try {
            const scopes = rememberedScopePatterns();
            const map = await handleGetWorkspaceSymbolMap(warmupLimits.maxFiles, undefined, undefined, [...scopes], concurrency);
            logger.info('SymbolCache', `Warmup indexed ${map.outlines.length} of ${map.matchedFileCount} files` +
                `${scopes.length > 0 ? ` (scopes first: ${scopes.join(', ')})` : ''} in ${Date.now() - startedAt} ms.`);
        } catch (err: unknown) {
            logger.error('SymbolCache', `Warmup failed: ${err instanceof Error ? err.message : String(err)}`);
        } finally {
            warmupInFlight = null;
        }
    })();

    return warmupInFlight;
}

/** One log line for the files a symbol-map request got no symbols for, in path order; null when there are none. */
export function zeroSymbolSummary(relativePaths: readonly string[]): string | null {
    if (relativePaths.length === 0) return null;
    const sorted = [...relativePaths].sort((a, b) => a.localeCompare(b));
    return `Language server returned 0 symbols for ${sorted.length} file(s): ${sorted.join(', ')}`;
}

export async function handleGetWorkspaceSymbolMap(
    maxFiles: number = DEFAULT_MAX_OUTLINE_FILES,
    customExcludes?: string[],
    activeReferenceRuleIds?: string[] | null,
    scopePatterns?: string[] | null,
    concurrency: number = SYMBOL_CONCURRENCY
): Promise<any> {
    const patternSet = new Set<string>(DEFAULT_AST_EXCLUDES);
    if (customExcludes && Array.isArray(customExcludes)) {
        for (const item of customExcludes) {
            if (item && typeof item === 'string') {
                patternSet.add(item.trim());
            }
        }
    }

    // Resolve reference-extraction rules once per request. Restrictions are honored strictly:
    // unknown ids are logged and skipped (never widening to all rules); an unreadable config
    // disables reference hints for this request rather than guessing.
    let referenceRules: CompiledReferenceRule[] = [];
    try {
        const compiledRules = getCompiledReferenceRules();
        if (activeReferenceRuleIds && Array.isArray(activeReferenceRuleIds) && activeReferenceRuleIds.length > 0) {
            const { matched, missingIds } = filterRulesByIds(compiledRules, activeReferenceRuleIds);
            if (missingIds.length > 0) {
                logger.error('SymbolCache', `ActiveReferenceRuleIds not found in .contrepoint/references.json (skipped): ${missingIds.join(', ')}`);
            }
            referenceRules = matched;
        } else {
            referenceRules = compiledRules;
        }
    } catch (err: unknown) {
        logger.error('SymbolCache', `Reference rule resolution failed; reference hints disabled for this request: ${err instanceof Error ? err.message : String(err)}`);
        referenceRules = [];
    }

    // Outlines that carry reference hints are cached per effective rule set, so they never mix hints from
    // different activations; all other outlines are shared across rule sets.
    const rulesSignature = referenceRules
        .map(r => `${r.id}|${r.glob}|${r.kind}|${r.regex}|${r.splitRegex ?? ''}|${r.label ?? ''}|${JSON.stringify(r.pathPrefix ?? {})}`)
        .sort()
        .join('\n');
    const rulesVariant = rulesSignature ? crypto.createHash('sha1').update(rulesSignature).digest('hex').slice(0, 16) : '';

    // A cold window: wait for the language servers (shared with the warm-up, once per session) rather than outline
    // everything as empty. Files the warm-up is already outlining are shared through the cache, not rebuilt.
    await whenLanguageServersReady();

    const excludeGlob = buildExcludeGlob(patternSet);
    const rawMatches = await findWorkspaceFiles(
        '**/*.{cs,ts,js,py,rs,go,java,cpp,c,h,xaml,tscn}',
        excludeGlob,
        MAX_FOUND_FILES
    );

    // Deterministic: files under the selected scopes first, then the rest, cut at maxFiles, in path order. Ordering
    // only, never filtering: an out-of-scope file the Brain keeps can still be resolved when a model asks for it.
    const inScope = rawMatches.filter(uri => !isPathExcluded(workspaceRelativePath(uri.fsPath), patternSet));
    const sortedUris = selectOutlineFiles(inScope, maxFiles, scopePatterns);
    if (sortedUris.length < inScope.length) {
        logger.info('SymbolCache', `Outline cut at ${sortedUris.length} of ${inScope.length} files${scopePatterns?.length ? ' (selected scopes first)' : ''}.`);
    }

    const results = await mapWithConcurrency(sortedUris, concurrency, async (uri) => {
        try {
            return await getFileOutline(uri, referenceRules, rulesVariant);
        } catch (err: unknown) {
            logger.warn('SymbolCache', `Failed to get outline for ${uri.fsPath}: ${err instanceof Error ? err.message : String(err)}`);
            return null;
        }
    });

    const outlineList = results.filter((item): item is FileSymbolOutline => item !== null);
    const zeroSymbols = zeroSymbolSummary(outlineList.filter(o => o.symbols.length === 0).map(o => workspaceRelativePath(o.filePath)));
    if (zeroSymbols) {
        logger.info('SymbolCache', zeroSymbols);
    }
    if (outlineList.length < sortedUris.length) {
        const missing = sortedUris.length - outlineList.length;
        logger.info('SymbolCache', `Symbol resolution: ${outlineList.length}/${sortedUris.length} files resolved (${missing} files failed or were skipped).`);
    }
    return {
        outlines: outlineList,
        matchedFileCount: inScope.length,
        workspaceRoot: vscode.workspace.workspaceFolders?.[0]?.uri.fsPath ?? null,
        workspaceRoots: vscode.workspace.workspaceFolders?.map(f => f.uri.fsPath) ?? null
    };
}
/** Told the harness file sent in place of WonderBuild's own knowledge files (extension.ts shows the notice). */
let onHarnessFallback: ((fileName: string, rootPath: string) => void) | undefined;

export function setHarnessFallbackHandler(handler: ((fileName: string, rootPath: string) => void) | undefined): void {
    onHarnessFallback = handler;
}

/** Files from the root of the repository the workspace folder is part of, when the user opted in (repoContext.ts). */
let repositoryKnowledge: ((rootPath: string) => Array<{ relativePath: string; content: string }>) | undefined;

export function setRepositoryKnowledgeProvider(provider: ((rootPath: string) => Array<{ relativePath: string; content: string }>) | undefined): void {
    repositoryKnowledge = provider;
}

/** The workspace's own knowledge files, at its root, matched whatever their case (CONTREPOINT.md, AGENTS.md, ...). */
export const OWN_KNOWLEDGE_FILES = ['contrepoint.md', 'agents.md', 'project.md'];

export async function handleGetWorkspaceKnowledge(): Promise<{ files: Array<{ relativePath: string; content: string }> }> {
    const folders = vscode.workspace.workspaceFolders;
    if (!folders || folders.length === 0) {
        return { files: [] };
    }

    const rootUri = folders[0].uri;
    const rootPath = rootUri.fsPath;
    let rootNames: string[] = [];
    try {
        rootNames = fs.readdirSync(rootPath);
    } catch {
        // A root that cannot be listed has no knowledge files of its own.
    }
    // Found whatever their case (Linux too), and sent under their own names.
    const defaultCandidates = OWN_KNOWLEDGE_FILES
        .map(wanted => rootNames.find(n => n.toLowerCase() === wanted))
        .filter((n): n is string => n !== undefined);
    const customConfiguredFiles: string[] = [];

    // 1. Read from VS Code configuration (settings.json / Settings UI)
    const configFiles = vscode.workspace.getConfiguration('wb').get<string[]>('knowledgeFiles') ?? [];
    if (Array.isArray(configFiles)) {
        customConfiguredFiles.push(...configFiles.filter(f => typeof f === 'string' && f.trim().length > 0));
    }

    // 2. Read from workspace package.json (if present)
    try {
        const pkgUri = vscode.Uri.file(path.join(rootPath, 'package.json'));
        const pkgBytes = await vscode.workspace.fs.readFile(pkgUri);
        const pkgJson = JSON.parse(Buffer.from(pkgBytes).toString('utf8'));
        const pkgFiles = pkgJson?.wb?.knowledgeFiles ?? pkgJson?.contrepoint?.knowledgeFiles;
        if (Array.isArray(pkgFiles)) {
            customConfiguredFiles.push(...pkgFiles.filter(f => typeof f === 'string' && f.trim().length > 0));
        }
    } catch {
        // Ignore missing package.json
    }

    const seen = new Set<string>();
    const allCandidates = [...defaultCandidates, ...customConfiguredFiles]
        .filter(f => {
            const key = f.replace(/\\/g, '/').toLowerCase();
            if (seen.has(key)) return false;
            seen.add(key);
            return true;
        })
        .sort((a, b) => a.localeCompare(b));

    const files: Array<{ relativePath: string; content: string }> = [];

    for (const relPath of allCandidates) {
        const isCustom = customConfiguredFiles.includes(relPath);
        try {
            const resolvedPath = path.resolve(rootPath, relPath);

            // Guard against traversal: '..', a sibling folder whose name starts with the root's, or a symlink out of the root.
            if (!isInsideFolder(resolvedPath, rootPath)) {
                logger.warn('workspaceCommands', `[Knowledge] Traversal attempt blocked: '${relPath}'`);
                continue;
            }

            if (!fs.existsSync(resolvedPath)) {
                if (isCustom) {
                    logger.warn('workspaceCommands', `[Knowledge] Configured file not found: '${relPath}' in '${rootPath}'`);
                }
                continue;
            }

            if (fs.statSync(resolvedPath).isDirectory()) {
                if (isCustom) {
                    logger.warn('workspaceCommands', `[Knowledge] Configured path is a directory, not a file: '${relPath}'`);
                }
                continue;
            }

            files.push(readKnowledgeFile(resolvedPath, relPath));
        } catch (err: unknown) {
            const msg = err instanceof Error ? err.message : String(err);
            logger.error('workspaceCommands', `[Knowledge] Failed to read '${relPath}': ${msg}`);
        }
    }

    if (files.length === 0) {
        const harness = readHarnessKnowledgeFile(rootPath);
        if (harness) {
            files.push(harness);
            onHarnessFallback?.(harness.relativePath, rootPath);
        }
    }

    files.push(...(repositoryKnowledge?.(rootPath) ?? []));
    return { files };
}

const MAX_KNOWLEDGE_FILE_BYTES = 64 * 1024;

/** A knowledge file as sent: at most 64 KB, LF line endings, a forward-slash path. */
export function readKnowledgeFile(resolvedPath: string, relPath: string): { relativePath: string; content: string } {
    const fileBytes = fs.readFileSync(resolvedPath);
    const clampedBytes = fileBytes.byteLength > MAX_KNOWLEDGE_FILE_BYTES
        ? fileBytes.subarray(0, MAX_KNOWLEDGE_FILE_BYTES)
        : fileBytes;

    if (fileBytes.byteLength > MAX_KNOWLEDGE_FILE_BYTES) {
        logger.warn('workspaceCommands', `[Knowledge] File '${relPath}' exceeded 64 KB and was truncated.`);
    }

    logger.info('workspaceCommands', `[Knowledge] Loaded '${relPath}' (${clampedBytes.byteLength} bytes)`);
    return {
        relativePath: relPath.replace(/\\/g, '/'),
        content: clampedBytes.toString('utf8').replace(/\r\n/g, '\n')
    };
}

/**
 * Instruction files of agent harnesses, in the order one is taken: read only when the workspace has no knowledge
 * file of its own, and only the first found, as they often repeat each other and go out with every turn.
 */
export const HARNESS_KNOWLEDGE_FILES = ['claude.md', 'gemini.md'];

/** The first harness file at the workspace root, matched whatever its case, or null. */
function readHarnessKnowledgeFile(rootPath: string): { relativePath: string; content: string } | null {
    let names: string[];
    try {
        names = fs.readdirSync(rootPath);
    } catch {
        return null;
    }

    for (const wanted of HARNESS_KNOWLEDGE_FILES) {
        const name = names.find(n => n.toLowerCase() === wanted);
        if (!name) continue;
        const resolvedPath = path.join(rootPath, name);
        try {
            if (!fs.statSync(resolvedPath).isFile()) continue;
            logger.warn('workspaceCommands', `[Knowledge] No CONTREPOINT.md, AGENTS.md or PROJECT.md: using '${name}', written for an agent harness.`);
            return readKnowledgeFile(resolvedPath, name);
        } catch (err: unknown) {
            const msg = err instanceof Error ? err.message : String(err);
            logger.error('workspaceCommands', `[Knowledge] Failed to read '${name}': ${msg}`);
        }
    }

    return null;
}

export function handleGetWorkspaceInfo(): WorkspaceInfoPayload {
  const folders = vscode.workspace.workspaceFolders;
  if (!folders || folders.length === 0) {
    return {
      hasWorkspace: false,
      rootPath: null,
      workspaceName: null
    };
  }

  const primaryFolder = folders[0];
  return {
    hasWorkspace: true,
    rootPath: primaryFolder.uri.fsPath,
    workspaceName: primaryFolder.name
  };
}
const RELOAD_DELAY_MS = 250;

/**
 * Reloads this VS Code window so a freshly installed extension version takes effect. The reload is deferred so the
 * JSON-RPC reply reaches the caller before the extension host shuts down. With discardUnsaved (automation windows,
 * which hold no user work) unsaved buffers are reverted first, so no save prompt blocks the reload and no leftover
 * buffer survives it; a buffer that cannot be reverted fails the call instead of reloading.
 */
export async function handleReloadWindow(discardUnsaved: boolean): Promise<{ scheduled: boolean; discarded: string[] }> {
  logger.info('workspaceCommands', `Window reload requested over IPC (discardUnsaved=${discardUnsaved}).`);
  const discarded = discardUnsaved ? await revertDirtyDocuments() : [];
  setTimeout(() => {
    void vscode.commands.executeCommand('workbench.action.reloadWindow');
  }, RELOAD_DELAY_MS);
  return { scheduled: true, discarded };
}

async function revertDirtyDocuments(): Promise<string[]> {
  const dirty = vscode.workspace.textDocuments.filter((d) => d.isDirty && d.uri.scheme === 'file');
  for (const document of dirty) {
    await vscode.window.showTextDocument(document, { preview: false });
    await vscode.commands.executeCommand('workbench.action.files.revert');
  }

  const remaining = dirty.filter((d) => d.isDirty).map((d) => d.fileName);
  if (remaining.length > 0) throw new Error(`Could not discard unsaved changes in: ${remaining.join(', ')}`);
  return dirty.map((d) => d.fileName);
}
