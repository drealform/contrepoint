import * as vscode from 'vscode';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import { RpcHandler, invalidParams } from './jsonRpc';
import { AppInfo, EditorSide, HelloAnswer } from './editorConnection';
import { Highlights } from './highlights';
import { ArmedChange, toRange, WireRange } from './armedChange';
import { EditorEvents } from './editorEvents';
import { findDeclarations, flattenAnswer, flattenSymbols, isDeclarationOf, parseSymbol, SearchSymbol } from './symbolSearch';
import { revealWindow, supportsWindowActivation } from './windowActivation';
import { tryReadDiskText } from './diskText';
import {
  arePathsEqual, findOpenFileDocument, isInsideFolder, isInsideWorkspace, isOpenInEditor, isRepositoryRootOfWorkspace, pathKey,
  requireInsideWorkspace
} from '../utils/pathUtils';
import { saveKey } from '../commands/keyHints';
import { handsVersion, hostKindOf } from '../commands/hostInfo';

/** What the editor side needs besides VS Code itself. */
export interface VsCodeEditorOptions {
  /** A test window (wb.automationPipe): `window/reload` is answered there only. */
  automationWindow: boolean;
  highlights: Highlights;
  armed: ArmedChange;
  events: EditorEvents;
  /** Whether the app runs in a terminal of this window: a direct apply then leaves it the keyboard. */
  appInTerminal(): boolean;
  /** Shows the terminal the app runs in and gives it the keyboard; nothing when the app runs elsewhere. */
  showApp(): void;
  log(message: string): void;
  /**
   * Folders besides the workspace whose files a diff may show: where the app writes the two sides of a commit's diff
   * (its temp folder's Contrepoint\commit-diff). By default that folder of this system's temp folder.
   */
  diffFolders?(): string[];
}

/** The app's commit-diff folder in this system's temp folder (CommitDiff.DefaultTempRoot). */
export function defaultDiffFolder(tempDir: string = os.tmpdir()): string {
  return path.join(tempDir, 'Contrepoint', 'commit-diff');
}

/** How long a window reload or folder switch waits after its answer, so the answer leaves first. */
const RESTART_DELAY_MS = 250;

/** At most this many declarations of one name are asked for references. */
const MAX_DECLARATIONS = 10;

/**
 * The C# extension's scheme for a file a source generator wrote (seen in 11.10.7). It can be asked for references, but
 * it is no file on disk: never an answer itself.
 */
const GENERATED_SCHEME = 'roslyn-source-generated';

type Doc = { filePath: string; text: string; version: number; languageId: string; isDirty: boolean };

function documentOf(document: vscode.TextDocument): Doc {
  return { filePath: document.uri.fsPath, text: document.getText(), version: document.version, languageId: document.languageId, isDirty: document.isDirty };
}

function position(p: vscode.Position): { line: number; character: number } {
  return { line: p.line, character: p.character };
}

function range(r: vscode.Range): WireRange {
  return { start: position(r.start), end: position(r.end) };
}

function requireString(params: any, name: string): string {
  const value = params?.[name];
  if (typeof value !== 'string' || value.length === 0) throw invalidParams(name);
  return value;
}

/** A path parameter naming a file the app reads or changes: refused outside the workspace unless open in a tab. */
function requireWorkspaceFile(params: any, name: string): string {
  return requireInsideWorkspace(requireString(params, name));
}

/** A symbol's whole range: a DocumentSymbol's own, else a SymbolInformation's location. */
function wholeRange(symbol: any): vscode.Range | undefined {
  return symbol?.range ?? symbol?.location?.range;
}

function requireRange(params: any, name: string): vscode.Range {
  const r = params?.[name];
  const ok = (p: any) => p && Number.isInteger(p.line) && Number.isInteger(p.character) && p.line >= 0 && p.character >= 0;
  if (!r || !ok(r.start) || !ok(r.end)) throw invalidParams(name);
  return toRange(r);
}

function optionalVersion(params: any, name: string): number | undefined {
  const value = params?.[name];
  if (value === undefined || value === null) return undefined;
  if (typeof value !== 'number' || !Number.isInteger(value)) throw invalidParams(name);
  return value;
}

function maxSites(params: any): number {
  const value = params?.maxSites;
  return typeof value === 'number' && Number.isInteger(value) && value > 0 ? value : 50;
}

/** The severities the protocol names; hints are left out, as the Problems list's counts leave them out. */
function severityOf(severity: vscode.DiagnosticSeverity): 'error' | 'warning' | 'information' | null {
  switch (severity) {
    case vscode.DiagnosticSeverity.Error: return 'error';
    case vscode.DiagnosticSeverity.Warning: return 'warning';
    case vscode.DiagnosticSeverity.Information: return 'information';
    default: return null;
  }
}

function codeOf(d: vscode.Diagnostic): string | null {
  if (d.code === undefined || d.code === null) return null;
  return typeof d.code === 'object' ? String(d.code.value) : String(d.code);
}

function diagnosticsOf(uri: vscode.Uri, diagnostics: readonly vscode.Diagnostic[]): object[] {
  const out: object[] = [];
  for (const d of diagnostics) {
    const severity = severityOf(d.severity);
    if (!severity) continue;
    out.push({ filePath: uri.fsPath, line: d.range.start.line, column: d.range.start.character, severity, code: codeOf(d), message: d.message });
  }
  return out;
}

/** A symbol in the protocol's shape: LSP's DocumentSymbol with VS Code's kind numbers. */
export function symbolOf(s: vscode.DocumentSymbol | vscode.SymbolInformation): object {
  const docSymbol = s as Partial<vscode.DocumentSymbol>;
  const whole = docSymbol.range ?? (s as vscode.SymbolInformation).location?.range;
  const selection = docSymbol.selectionRange ?? whole;
  return {
    name: s.name,
    detail: docSymbol.detail ?? '',
    kind: s.kind,
    range: whole ? range(whole) : { start: { line: 0, character: 0 }, end: { line: 0, character: 0 } },
    selectionRange: selection ? range(selection) : undefined,
    children: (docSymbol.children ?? []).map(symbolOf)
  };
}

async function documentSymbols(uri: vscode.Uri): Promise<vscode.DocumentSymbol[] | undefined> {
  return vscode.commands.executeCommand<vscode.DocumentSymbol[]>('vscode.executeDocumentSymbolProvider', uri);
}

/** The reference provider's locations as the index has them (a file that no longer exists included); none for a file it cannot open. */
async function references(uri: vscode.Uri, at: vscode.Position): Promise<vscode.Location[]> {
  try {
    return (await vscode.commands.executeCommand<vscode.Location[]>('vscode.executeReferenceProvider', uri, at)) ?? [];
  } catch {
    return [];
  }
}

/** The references of each declaration (its name position), declarations themselves left out, up to `max` lines. */
async function sitesOf(declarations: readonly vscode.Location[], max: number): Promise<{ filePath: string; line: number }[]> {
  const sites: { filePath: string; line: number }[] = [];
  const seen = new Set<string>();
  const isDeclaration = (l: vscode.Location) => declarations.some((d) => arePathsEqual(d.uri.fsPath, l.uri.fsPath) && d.range.start.isEqual(l.range.start));
  // At once: each request of the C# extension takes half a second or more, and a method has one per overload.
  const answers = await Promise.all(declarations.map((d) => references(d.uri, d.range.start)));
  for (const answer of answers) {
    for (const reference of answer) {
      if (!reference?.uri || !reference.range || reference.uri.scheme !== 'file' || isDeclaration(reference)) continue;
      const key = `${pathKey(reference.uri.fsPath)}:${reference.range.start.line}`;
      if (seen.has(key)) continue;
      seen.add(key);
      sites.push({ filePath: reference.uri.fsPath, line: reference.range.start.line });
      if (sites.length >= max) return sites;
    }
  }
  return sites;
}

/** The name position of a workspace symbol (its range may span the whole declaration). */
async function nameLocation(location: vscode.Location, memberId: string): Promise<vscode.Location> {
  const flat = flattenSymbols(((await documentSymbols(location.uri).then(undefined, () => undefined)) ?? []) as (vscode.DocumentSymbol & SearchSymbol)[]);
  const line = location.range.start.line;
  const declared = flat.find(({ symbol }) => {
    const whole = wholeRange(symbol);
    return parseSymbol(symbol.name).memberId === memberId && whole !== undefined && whole.start.line <= line && line <= whole.end.line;
  });
  const at = declared ? declared.symbol.selectionRange ?? wholeRange(declared.symbol) : undefined;
  return at ? new vscode.Location(location.uri, at.start) : location;
}

let workspaceSymbolsFailureLogged = false;

async function workspaceSymbols(query: string): Promise<vscode.SymbolInformation[]> {
  try {
    return (await vscode.commands.executeCommand<vscode.SymbolInformation[]>('vscode.executeWorkspaceSymbolProvider', query)) ?? [];
  } catch (err) {
    // A provider that throws means no results, not a failed RPC; said once.
    if (!workspaceSymbolsFailureLogged) {
      workspaceSymbolsFailureLogged = true;
      console.warn(`Workspace symbol provider failed: ${err instanceof Error ? err.message : String(err)}`);
    }
    return [];
  }
}

/** The file's editor: the visible one brought forward, else the file opened and shown; it takes the keyboard unless told not to. */
async function editorFor(filePath: string, preserveFocus: boolean): Promise<vscode.TextEditor> {
  const visible = vscode.window.visibleTextEditors.find((e) => e.document.uri.scheme === 'file' && arePathsEqual(e.document.uri.fsPath, filePath));
  if (visible) return vscode.window.showTextDocument(visible.document, { viewColumn: visible.viewColumn, preview: false, preserveFocus });
  const document = await vscode.workspace.openTextDocument(vscode.Uri.file(filePath));
  return vscode.window.showTextDocument(document, { preview: false, preserveFocus });
}

/**
 * Makes a document the file on disk again: a dirty one is reverted; a clean one whose text differs from disk (a file
 * rewritten outside VS Code, not yet reloaded) first takes the disk text, since VS Code reverts only dirty documents.
 */
async function reloadFromDisk(document: vscode.TextDocument): Promise<boolean> {
  const disk = fs.existsSync(document.uri.fsPath) ? tryReadDiskText(document.uri.fsPath) : undefined;
  const normalize = (s: string) => s.replace(/\r\n?/g, '\n');
  if (!document.isDirty && disk !== undefined && normalize(disk) !== normalize(document.getText())) {
    const edit = new vscode.WorkspaceEdit();
    const last = document.lineAt(Math.max(0, document.lineCount - 1));
    edit.replace(document.uri, new vscode.Range(new vscode.Position(0, 0), last.range.end), disk);
    await vscode.workspace.applyEdit(edit);
  }
  if (document.isDirty) await vscode.commands.executeCommand('workbench.action.files.revert', document.uri);
  return !document.isDirty && (disk === undefined || normalize(disk) === normalize(document.getText()));
}

/** Whether the C# extension is on: its language server can be restarted. */
function hasCSharpServer(): boolean {
  return vscode.extensions.getExtension('ms-dotnettools.csharp') !== undefined;
}

/** Every file editor tab showing the file (either side of a diff included). */
function tabsOf(filePath: string): vscode.Tab[] {
  const tabs: vscode.Tab[] = [];
  for (const group of vscode.window.tabGroups.all) {
    for (const tab of group.tabs) {
      const input = tab.input;
      const uris = input instanceof vscode.TabInputText ? [input.uri]
        : input instanceof vscode.TabInputTextDiff ? [input.original, input.modified] : [];
      if (uris.some((uri) => uri.scheme === 'file' && arePathsEqual(uri.fsPath, filePath))) tabs.push(tab);
    }
  }
  return tabs;
}

async function revertDirtyDocuments(): Promise<string[]> {
  const dirty = vscode.workspace.textDocuments.filter((d) => d.isDirty && d.uri.scheme === 'file');
  for (const document of dirty) await vscode.commands.executeCommand('workbench.action.files.revert', document.uri);
  const remaining = dirty.filter((d) => d.isDirty).map((d) => d.fileName);
  if (remaining.length > 0) throw new Error(`Could not discard unsaved changes in: ${remaining.join(', ')}`);
  return dirty.map((d) => d.fileName);
}

/** The keys the app names in its hints (hello `keys`), as this system binds them. */
export function hintKeys(platform: NodeJS.Platform = process.platform): { paste: string; save: string; delete: string } {
  return { paste: platform === 'darwin' ? 'Cmd+V' : 'Ctrl+V', save: saveKey(platform), delete: 'Delete' };
}

/** The workspace as the protocol names it: the folders' paths and the workspace's name. */
export function currentWorkspace(): { roots: string[]; name: string | null } {
  return {
    roots: (vscode.workspace.workspaceFolders ?? []).filter((f) => f.uri.scheme === 'file').map((f) => f.uri.fsPath),
    name: vscode.workspace.name ?? null
  };
}

/**
 * The languages for which `editor.formatOnPaste` is on (hello `settings.formatOnPasteLanguages`): the user's formatter
 * then owns a paste's indentation, so the app does not repair it. A language without its own value takes the global one.
 */
export async function formatOnPasteLanguages(): Promise<string[]> {
  let languages: string[];
  try {
    languages = await vscode.languages.getLanguages();
  } catch {
    return [];
  }
  return languages.filter((languageId) =>
    vscode.workspace.getConfiguration('editor', { languageId }).get<boolean>('formatOnPaste') === true).sort();
}

/**
 * VS Code as the editor side of the editor protocol (docs/editor-protocol.md, Requests): every app request answered
 * from VS Code's APIs. Positions are UTF-16 in VS Code already.
 */
export class VsCodeEditor implements EditorSide {
  private readonly handlers: Record<string, RpcHandler>;

  constructor(private readonly options: VsCodeEditorOptions) {
    this.handlers = this.createHandlers();
  }

  /** A side of a diff: a workspace file, a file open in a tab, or one the app wrote for a commit's diff. */
  private requireDiffSide(filePath: string): string {
    const folders = this.options.diffFolders?.() ?? [defaultDiffFolder()];
    return folders.some((folder) => isInsideFolder(filePath, folder)) ? filePath : requireInsideWorkspace(filePath);
  }

  public handler(method: string): RpcHandler | undefined {
    return Object.prototype.hasOwnProperty.call(this.handlers, method) ? this.handlers[method] : undefined;
  }

  /** The methods answered (for tests and the log). */
  public methods(): string[] {
    return Object.keys(this.handlers).sort();
  }

  public notified(method: string, params: any): void {
    if (method === 'editor/setArmedChange') this.options.armed.set(params);
    else if (method === 'editor/showApp') this.options.showApp();
    else this.options.log(`Ignored the app's '${method}'.`);
  }

  public async hello(app: AppInfo): Promise<HelloAnswer> {
    const appName = vscode.env.appName || 'Visual Studio Code';
    const wb = vscode.workspace.getConfiguration('wb');
    const defaultSolution = vscode.workspace.getConfiguration('dotnet').get<string>('defaultSolution', '')?.trim() ?? '';
    const automation = this.options.automationWindow;
    this.options.log(`The app ${app.appVersion || '(no version)'} (pid ${app.appPid}) says hello.`);
    return {
      hostKind: hostKindOf(appName),
      hostName: appName,
      hostVersion: vscode.version ?? '',
      pluginVersion: handsVersion(),
      pid: process.pid,
      workspace: currentWorkspace(),
      capabilities: {
        decorations: true,
        diffView: true,
        reliableSaveSignal: true,
        problemsPush: true,
        diagnosticsForUnopenedFiles: true,
        windowReload: automation,
        clipboardPaste: true,
        windowActivation: await supportsWindowActivation(automation),
        armedChange: true,
        showDiffs: true,
        choose: true,
        openFolder: true,
        closeDocument: true,
        restartLanguageServer: hasCSharpServer()
      },
      // The app raises VS Code's window by its process; there is no tab or pane to bring forward.
      reveal: false,
      keys: hintKeys(),
      settings: {
        advanceOnSave: wb.get<boolean>('advanceOnSave', true) !== false,
        formatOnPasteLanguages: await formatOnPasteLanguages(),
        ...(defaultSolution ? { defaultSolution } : {})
      }
    };
  }

  private createHandlers(): Record<string, RpcHandler> {
    const { highlights, events, automationWindow, appInTerminal, log } = this.options;
    /** A direct apply asks the editor not to take the keyboard; the app only has it here when it runs in a terminal of this window. */
    const keepsFocus = (p: unknown) => (p as { keepFocus?: unknown } | undefined)?.keepFocus === true && appInTerminal();
    const handlers: Record<string, RpcHandler> = {
      'editor/getWorkspace': () => currentWorkspace(),

      'editor/getOpenDocument': (p) => {
        const filePath = requireString(p, 'filePath');
        // A document loaded in the background outside the workspace (a diagnostics request, a language server) is not given out.
        if (!isInsideWorkspace(filePath) && !isOpenInEditor(filePath)) return null;
        const document = findOpenFileDocument(filePath);
        return document ? documentOf(document) : null;
      },

      'editor/isOpen': (p) => isOpenInEditor(requireString(p, 'filePath')),

      'editor/getActiveEditor': () => {
        const editor = vscode.window.activeTextEditor;
        if (!editor || editor.document.uri.scheme !== 'file') return null;
        return {
          document: documentOf(editor.document),
          cursor: position(editor.selection.active),
          selectedText: editor.document.getText(editor.selection),
          lineCount: editor.document.lineCount
        };
      },

      'editor/showDocument': async (p) => documentOf((await editorFor(requireWorkspaceFile(p, 'filePath'), keepsFocus(p))).document),

      'editor/select': async (p) => {
        const filePath = requireWorkspaceFile(p, 'filePath');
        const target = requireRange(p, 'range');
        const editor = await editorFor(filePath, keepsFocus(p));
        const r = editor.document.validateRange(target);
        editor.selection = new vscode.Selection(r.start, r.end);
        editor.revealRange(r, vscode.TextEditorRevealType.InCenter);
        return null;
      },

      'editor/getDirtyFiles': () => vscode.workspace.textDocuments.filter((d) => d.isDirty && d.uri.scheme === 'file').map((d) => d.uri.fsPath),

      'editor/saveAll': async () => {
        const saved = await vscode.workspace.saveAll(false);
        return saved && !vscode.workspace.textDocuments.some((d) => d.isDirty && d.uri.scheme === 'file');
      },

      'editor/applyEdit': async (p) => {
        const filePath = requireWorkspaceFile(p, 'filePath');
        const target = requireRange(p, 'range');
        if (typeof p?.text !== 'string') throw invalidParams('text');
        const expected = optionalVersion(p, 'expectedVersion');
        if (expected === undefined) throw invalidParams('expectedVersion');
        const document = findOpenFileDocument(filePath);
        if (!document || document.version !== expected) return null;
        // One undo step, applied only while the document is at the version the extension host knows: the edit carries
        // that version to the window, which refuses it when the buffer moved on meanwhile.
        const edit = new vscode.WorkspaceEdit();
        edit.replace(document.uri, target, p.text);
        if (!(await vscode.workspace.applyEdit(edit))) return null;
        return document.version;
      },

      'editor/saveDocument': async (p) => {
        const document = findOpenFileDocument(requireWorkspaceFile(p, 'filePath'));
        const expected = optionalVersion(p, 'expectedVersion');
        if (!document || (expected !== undefined && document.version !== expected)) return false;
        if (!document.isDirty) return true;
        await document.save();
        return !document.isDirty;
      },

      'editor/reloadFromDisk': async (p) => {
        const document = findOpenFileDocument(requireWorkspaceFile(p, 'filePath'));
        const expected = optionalVersion(p, 'expectedVersion');
        if (!document || (expected !== undefined && document.version !== expected)) return false;
        try {
          return await reloadFromDisk(document);
        } catch (err) {
          log(`Could not reload ${document.uri.fsPath}: ${String(err)}`);
          return false;
        }
      },

      'editor/replaceSelection': async (p) => {
        if (typeof p?.text !== 'string') throw invalidParams('text');
        const editor = vscode.window.activeTextEditor;
        if (!editor) return false;
        const selection = editor.selection;
        return await editor.edit((b) => b.replace(selection, p.text));
      },

      'editor/setHighlight': (p) => {
        const filePath = requireString(p, 'filePath');
        const r = p?.range ? requireRange(p, 'range') : null;
        highlights.set(filePath, r, p?.kind === 'delete' ? 'delete' : 'change');
        return null;
      },

      'editor/clearHighlights': () => {
        highlights.clear();
        return null;
      },

      'editor/setClipboard': async (p) => {
        if (typeof p?.text !== 'string') throw invalidParams('text');
        await vscode.env.clipboard.writeText(p.text);
        return null;
      },

      'editor/showMessage': (p) => {
        const message = String(p?.message ?? '');
        // Never waits for the user.
        void (p?.isWarning === true ? vscode.window.showWarningMessage(message) : vscode.window.showInformationMessage(message));
        return null;
      },

      'editor/confirm': async (p) => {
        const question = requireString(p, 'question');
        const confirmLabel = typeof p?.confirmLabel === 'string' && p.confirmLabel ? p.confirmLabel : 'OK';
        const declineLabel = typeof p?.declineLabel === 'string' && p.declineLabel ? p.declineLabel : 'Cancel';
        return (await vscode.window.showInformationMessage(question, confirmLabel, declineLabel)) === confirmLabel;
      },

      'editor/choose': async (p) => {
        const question = requireString(p, 'question');
        const options: unknown = p?.options;
        if (!Array.isArray(options) || options.length === 0 || !options.every((o) => typeof o === 'string' && o.length > 0)) throw invalidParams('options');
        const picked = await vscode.window.showInformationMessage(question, ...(options as string[]));
        const index = picked === undefined ? -1 : (options as string[]).indexOf(picked);
        return index >= 0 ? index : null;
      },

      'editor/moveToTrash': async (p) => {
        const filePath = requireWorkspaceFile(p, 'filePath');
        if (findOpenFileDocument(filePath)?.isDirty) return false;
        const tabs = tabsOf(filePath);
        if (tabs.length > 0 && !(await vscode.window.tabGroups.close(tabs, true))) return false;
        // Typing that slipped in meanwhile is kept: closing a dirty tab would have asked, and the file stays.
        if (findOpenFileDocument(filePath)?.isDirty) return false;
        try {
          await vscode.workspace.fs.delete(vscode.Uri.file(filePath), { useTrash: true, recursive: false });
          return true;
        } catch (err) {
          log(`Could not move ${filePath} to the trash: ${String(err)}`);
          return false;
        }
      },

      'editor/closeDocument': async (p) => {
        const filePath = requireWorkspaceFile(p, 'filePath');
        if (p?.onlyIfUnmodified !== true) throw invalidParams('onlyIfUnmodified');
        // Never asks and never saves: a tab with unsaved changes is kept (closing it would ask to save).
        if (findOpenFileDocument(filePath)?.isDirty) return { closed: false, reason: 'unsaved' };
        const tabs = tabsOf(filePath);
        if (tabs.length === 0) return { closed: false, reason: 'notOpen' };
        const closed = await vscode.window.tabGroups.close(tabs, true);
        // Typing that slipped in before the close made it ask; whatever the user answered, the buffer is theirs.
        if (findOpenFileDocument(filePath)?.isDirty) return { closed: false, reason: 'unsaved' };
        if (!closed || tabsOf(filePath).length > 0) {
          log(`Could not close the tab of ${filePath}.`);
          return { closed: false };
        }
        return { closed: true };
      },

      // The C# server can miss a file just created and report errors that are not there; started again, it finds the file.
      'editor/restartLanguageServer': async () => {
        if (!hasCSharpServer()) return false;
        try {
          await vscode.commands.executeCommand('dotnet.restartServer');
          log('Restarted the C# language server for the app.');
          return true;
        } catch (err) {
          log(`Could not restart the C# language server: ${String(err)}`);
          return false;
        }
      },

      'editor/getDocumentSymbols': async (p) => {
        const uri = vscode.Uri.file(requireWorkspaceFile(p, 'filePath'));
        let symbols: vscode.DocumentSymbol[] | undefined;
        try {
          symbols = await documentSymbols(uri);
        } catch {
          return null;
        }
        // VS Code cannot tell a language server that is still loading from a file without symbols: the app waits.
        if (!symbols || symbols.length === 0) return { notReady: true };
        return symbols.map(symbolOf);
      },

      'editor/findReferences': async (p) => {
        const { memberQuery, memberId, containerId } = parseSymbol(requireString(p, 'symbol'));
        if (!memberId) return null;
        const named = (await workspaceSymbols(memberQuery))
          // As the index has them, files that no longer exist included: the app finds a moved declaration again itself.
          .filter((info) => (info.location.uri.scheme === 'file' || info.location.uri.scheme === GENERATED_SCHEME)
            && isDeclarationOf(info.name, info.containerName, memberId, containerId));
        // The name in its own case first: a generated property (Title) differs from its field (title) only in case.
        const exact = named.filter((info) => parseSymbol(info.name).memberQuery === memberQuery);
        const matches = (exact.length > 0 ? exact : named).slice(0, MAX_DECLARATIONS);
        if (matches.length === 0) return null;
        const declarations = await Promise.all(matches.map((info) => nameLocation(info.location, memberId)));
        return await sitesOf(declarations, maxSites(p));
      },

      'editor/findReferencesInFile': async (p) => {
        const uri = vscode.Uri.file(requireWorkspaceFile(p, 'filePath'));
        const symbolPath = requireString(p, 'symbolPath');
        let symbols: vscode.DocumentSymbol[] | undefined;
        try {
          symbols = await documentSymbols(uri);
        } catch {
          return null;
        }
        const declared = findDeclarations(flattenAnswer((symbols ?? []) as (vscode.DocumentSymbol & SearchSymbol)[]), symbolPath);
        if (declared.length === 0) return null;
        const declarations = declared.flatMap(({ symbol }) => {
          const at = symbol.selectionRange ?? wholeRange(symbol);
          return at ? [new vscode.Location(uri, at.start)] : [];
        });
        return await sitesOf(declarations, maxSites(p));
      },

      'editor/getProblems': () => vscode.languages.getDiagnostics().flatMap(([uri, list]) => uri.scheme === 'file' ? diagnosticsOf(uri, list) : []),

      'editor/getFileDiagnostics': async (p) => {
        const uri = vscode.Uri.file(requireWorkspaceFile(p, 'filePath'));
        // Opened (not shown), so its language server analyzes it; the app waits for the diagnostics to settle.
        await vscode.workspace.openTextDocument(uri).then(undefined, () => undefined);
        return diagnosticsOf(uri, vscode.languages.getDiagnostics(uri));
      },

      'editor/findDeclarationFiles': async (p) => {
        const { memberQuery, memberId, containerId } = parseSymbol(requireString(p, 'name'));
        if (!memberId) return null;
        const files = new Map<string, string>();
        for (const info of await workspaceSymbols(memberQuery)) {
          if (info.location.uri.scheme !== 'file' || !isDeclarationOf(info.name, info.containerName, memberId, containerId)) continue;
          files.set(pathKey(info.location.uri.fsPath), info.location.uri.fsPath);
        }
        return files.size > 0 ? [...files.values()] : null;
      },

      'editor/showDiff': async (p) => {
        const left = vscode.Uri.file(this.requireDiffSide(requireString(p, 'leftPath')));
        const right = vscode.Uri.file(this.requireDiffSide(requireString(p, 'rightPath')));
        const labels = [p?.leftLabel, p?.rightLabel].filter((l) => typeof l === 'string' && l.length > 0);
        const title = typeof p?.title === 'string' && p.title ? p.title : labels.join(' ↔ ');
        await vscode.commands.executeCommand('vscode.diff', left, right, title, { preview: false });
        return null;
      },

      'editor/showDiffs': async (p) => {
        const pairs: unknown = p?.pairs;
        if (!Array.isArray(pairs) || pairs.length === 0) throw invalidParams('pairs');
        const title = typeof p?.title === 'string' && p.title ? p.title : 'Changes';
        const resources = pairs.map((pair: any) => {
          if (typeof pair?.left !== 'string' || typeof pair?.right !== 'string') throw invalidParams('pairs');
          const right = vscode.Uri.file(this.requireDiffSide(pair.right));
          return [right, vscode.Uri.file(this.requireDiffSide(pair.left)), right] as [vscode.Uri, vscode.Uri, vscode.Uri];
        });
        try {
          await vscode.commands.executeCommand('vscode.changes', title, resources);
        } catch (err) {
          // The multi-file diff is missing on an older VS Code: the first pair on its own.
          log(`vscode.changes failed (${String(err)}); showing the first file's diff.`);
          await vscode.commands.executeCommand('vscode.diff', resources[0][1], resources[0][2], title);
        }
        return null;
      },

      'editor/watchDocuments': (p) => {
        const list: unknown = p?.filePaths;
        if (list !== undefined && list !== null && !Array.isArray(list)) throw invalidParams('filePaths');
        events.watch(((list as unknown[] | null) ?? []).filter((f): f is string => typeof f === 'string' && f.length > 0));
        return null;
      },

      'editor/reveal': async (p) => await revealWindow(p, automationWindow),

      'editor/openFolder': (p) => {
        const folder = requireString(p, 'path');
        if (!fs.existsSync(folder) || !fs.statSync(folder).isDirectory()) return false;
        // Only the git repository the workspace is part of ("Open repository root"): no other folder is opened from here.
        if (!isRepositoryRootOfWorkspace(folder)) {
          log(`Refused to open ${folder}: it is not the git repository of the open workspace.`);
          return false;
        }
        log(`Opening the folder ${folder} in this window, as the app asked.`);
        // Answered first: the window's extensions restart with the folder.
        setTimeout(() => void vscode.commands.executeCommand('vscode.openFolder', vscode.Uri.file(folder), { forceNewWindow: false }), RESTART_DELAY_MS);
        return true;
      }
    };

    // Reloading can discard unsaved edits, so only windows set up for automation (wb.automationPipe) accept it.
    if (automationWindow) {
      handlers['window/reload'] = async (p) => {
        const discardUnsaved = p?.discardUnsaved === true;
        log(`Window reload requested (discardUnsaved=${discardUnsaved}).`);
        const discarded = discardUnsaved ? await revertDirtyDocuments() : [];
        setTimeout(() => void vscode.commands.executeCommand('workbench.action.reloadWindow'), RESTART_DELAY_MS);
        return { scheduled: true, discarded };
      };
    }
    return handlers;
  }
}
