import { OutlineSymbol } from '../../ipc/types';
import { extractTscnSkeleton, extractXamlSkeleton } from './skeletonExtractors';
import * as table from './fileKinds.json';

/**
 * What the workspace outline does with a file, by kind. The table is fileKinds.json next to this file, the one source
 * every reader takes: VS Code Hands through this module, the .NET host (Visual Studio, Neovim, the in-app host) through
 * the locator core (locator/fileKinds), and the app (WonderBuild.Core, which embeds the JSON).
 *
 * - code: outlined from the editor's symbols (its language server; Roslyn for C# in the .NET host).
 * - markup: outlined from its text (a XAML-style element skeleton, or a Godot scene's nodes). XML user-interface markup
 *   (WPF, WinUI and MAUI XAML, Avalonia, Apple Interface Builder, JavaFX, Qt Designer) takes the XAML skeleton; a file
 *   of another extension does too when its root element says it is such markup (isUiMarkup).
 * - binary: by extension (images, archives, fonts, media, compiled files): never read nor listed, only counted in a
 *   collapsed folder's line.
 * - listed: every other text file, named by its path alone, so the model knows it exists.
 */
export type FileKind = 'code' | 'markup' | 'binary' | 'listed';

/** How a markup file is outlined. */
export type MarkupFormat = 'xaml' | 'tscn';

/** Extensions (lower case, with the dot) whose symbols come from the editor's language service. */
export const CODE_EXTENSIONS: readonly string[] = table.code;

/** Extensions outlined from their text, with the format each takes. */
export const MARKUP_EXTENSIONS: Readonly<Record<string, MarkupFormat>> = table.markup as Record<string, MarkupFormat>;

/** Extensions of binary files: never read (not even to sniff), never listed. */
export const BINARY_EXTENSIONS: readonly string[] = table.binary;

/** Files larger than this are neither outlined nor listed: generated data or bundles, not source. */
export const MAX_OUTLINE_FILE_BYTES: number = table.maxFileBytes;

/** The bytes a host reads to tell a text file from a binary one (a NUL among them) and to sniff markup. */
export const SNIFF_BYTES: number = table.sniffBytes;

/**
 * A folder holding more listed-only files than this (its subfolders included) is collapsed to one line with the count
 * per extension (collapseLargeFolders), so an asset folder cannot flood the outline.
 */
export const MAX_LISTED_FILES_PER_FOLDER: number = table.maxListedFilesPerFolder;

const codeExtensions = new Set(CODE_EXTENSIONS);
const binaryExtensions = new Set(BINARY_EXTENSIONS);

/** The file's extension in lower case with its dot; '' when it has none (a dot file such as ".gitignore" has none). */
export function extensionOf(filePath: string): string {
    const name = filePath.substring(Math.max(filePath.lastIndexOf('/'), filePath.lastIndexOf('\\')) + 1);
    const dot = name.lastIndexOf('.');
    return dot > 0 ? name.substring(dot).toLowerCase() : '';
}

/** The kind the extension alone gives: listed for every extension the table does not name. */
export function kindByExtension(filePath: string): FileKind {
    const extension = extensionOf(filePath);
    if (codeExtensions.has(extension)) return 'code';
    if (MARKUP_EXTENSIONS[extension] !== undefined) return 'markup';
    return binaryExtensions.has(extension) ? 'binary' : 'listed';
}

/**
 * How the file is outlined from its text: by its extension, else, for a file the table does not name as code, by its
 * content (isUiMarkup). Undefined: not markup.
 */
export function markupFormatOf(filePath: string, text?: string): MarkupFormat | undefined {
    const extension = extensionOf(filePath);
    const byExtension = MARKUP_EXTENSIONS[extension];
    if (byExtension !== undefined) return byExtension;
    if (codeExtensions.has(extension) || binaryExtensions.has(extension) || text === undefined) return undefined;
    return isUiMarkup(text) ? 'xaml' : undefined;
}

/** The markup file's skeleton in its format. */
export function extractMarkupSkeleton(format: MarkupFormat, text: string): OutlineSymbol[] {
    return format === 'tscn' ? extractTscnSkeleton(text) : extractXamlSkeleton(text);
}

/**
 * Whether the first bytes of a file say it is binary: a NUL among them, unless the file starts with a UTF-16 byte-order
 * mark (UTF-16 text is full of NULs). Such text is listed, never sniffed for markup (isUtf16).
 */
export function looksBinary(head: Uint8Array): boolean {
    return !isUtf16(head) && head.includes(0);
}

/** A UTF-16 byte-order mark (FF FE or FE FF) at the start. */
export function isUtf16(head: Uint8Array): boolean {
    return head.length >= 2 && ((head[0] === 0xff && head[1] === 0xfe) || (head[0] === 0xfe && head[1] === 0xff));
}

/** Namespaces (or their start) whose root element marks user-interface markup. Compared without case. */
export const UI_MARKUP_NAMESPACES: readonly string[] = [
    'http://schemas.microsoft.com/winfx/2006/xaml/presentation', // WPF, UWP, WinUI
    'http://schemas.microsoft.com/dotnet/2021/maui',            // .NET MAUI
    'http://xamarin.com/schemas/2014/forms',                    // Xamarin.Forms
    'https://github.com/avaloniaui',                            // Avalonia
    'http://javafx.com/javafx',                                 // JavaFX (versioned: .../javafx/21)
    'http://javafx.com/fxml'
];

const PROLOG = /^(?:\s+|<\?[\s\S]*?\?>|<!--[\s\S]*?-->|<!DOCTYPE[^>]*>)/i;
const ROOT_START_TAG = /^<([A-Za-z_][\w.:-]*)((?:[^>"']|"[^"]*"|'[^']*')*)\/?>/;
const NAMESPACE_DECLARATION = /\bxmlns(?::[\w.-]+)?\s*=\s*(?:"([^"]*)"|'([^']*)')/g;

/**
 * Whether the text is XML user-interface markup: after the prolog (declaration, comments, doctype), its root element
 * carries x:Class, or declares a namespace of UI_MARKUP_NAMESPACES, or is a Qt Designer form (<ui version=...>). Plain
 * XML data (project files, resources, SVG, configuration) is not.
 */
export function isUiMarkup(text: string): boolean {
    let rest = text.length > SNIFF_BYTES ? text.substring(0, SNIFF_BYTES) : text;
    if (rest.charCodeAt(0) === 0xfeff) rest = rest.substring(1);
    for (let match = PROLOG.exec(rest); match; match = PROLOG.exec(rest)) {
        rest = rest.substring(match[0].length);
    }

    const root = ROOT_START_TAG.exec(rest);
    if (!root) return false;
    const [, name, attributes] = root;
    if (/(?:^|\s)x:Class\s*=/.test(attributes)) return true;
    if (name === 'ui' && /(?:^|\s)version\s*=/.test(attributes)) return true;
    for (const declaration of attributes.matchAll(NAMESPACE_DECLARATION)) {
        const value = (declaration[1] ?? declaration[2] ?? '').trim().toLowerCase();
        if (UI_MARKUP_NAMESPACES.some((ns) => value === ns || value.startsWith(ns + '/'))) return true;
    }
    return false;
}

/** Files of one extension in a collapsed folder. */
export interface ExtensionCount {
    /** Lower case with its dot; '' for files without one. */
    extension: string;
    count: number;
}

/** A folder the outline shows as one line instead of its listed-only files. */
export interface CollapsedFolder {
    /** Relative to its workspace folder, '/'-separated, no trailing '/'; '' is the workspace folder itself. */
    folder: string;
    /** Every listed-only and binary file under it, its subfolders included. */
    fileCount: number;
    /** The counts per extension, most files first, then by extension. */
    extensions: ExtensionCount[];
}

/**
 * The files directly in one folder, counted per extension: listed ones (they count toward the folder's limit) and
 * binary ones (counted only in a collapsed folder's line). What a host sends instead of every path.
 */
export interface FolderFileCounts {
    /** Relative to its workspace folder, '/'-separated, no trailing '/'; '' is the workspace folder itself. */
    folder: string;
    listed?: Record<string, number>;
    binary?: Record<string, number>;
}

/** The files counted per folder (FolderFileCounts), from relative '/'-separated paths. */
export function countFilesByFolder(listedPaths: readonly string[], binaryPaths: readonly string[] = []): FolderFileCounts[] {
    const byFolder = new Map<string, FolderFileCounts>();
    const add = (raw: string, key: 'listed' | 'binary') => {
        const posix = raw.replace(/\\/g, '/').replace(/^\/+|\/+$/g, '');
        if (posix.length === 0) return;
        const slash = posix.lastIndexOf('/');
        const folder = slash < 0 ? '' : posix.substring(0, slash);
        let counts = byFolder.get(folder);
        if (!counts) byFolder.set(folder, counts = { folder });
        const map = counts[key] ?? (counts[key] = {});
        const extension = extensionOf(posix);
        map[extension] = (map[extension] ?? 0) + 1;
    };
    for (const path of listedPaths) add(path, 'listed');
    for (const path of binaryPaths) add(path, 'binary');
    return [...byFolder.values()];
}

interface FolderNode {
    path: string;
    children: Map<string, FolderNode>;
    /** Extensions of every file directly in this folder (listed and binary), with their counts. */
    direct: Map<string, number>;
    /** The listed files directly in this folder: what counts toward the limit. */
    directCount: number;
    collapsed: boolean;
}

function folderNode(path: string): FolderNode {
    return { path, children: new Map(), direct: new Map(), directCount: 0, collapsed: false };
}

/**
 * The folders to collapse among the listed-only files (paths relative to one workspace folder, '/'-separated): no
 * folder that stays open holds more than `limit` of them, its subfolders included, so neither does the workspace.
 * Deepest folders first: a folder over the limit has its largest subfolders collapsed until it is under it, and is
 * collapsed itself when its own files alone are still over. A collapsed folder's line counts every file under it (a
 * collapsed subfolder is part of it), binary files included; binary files never count toward the limit, since they are
 * never listed. Sorted by folder path. Code and markup files are never passed: they are outlined wherever they are.
 */
export function collapseLargeFolders(relativePaths: readonly string[], limit: number = MAX_LISTED_FILES_PER_FOLDER, binaryPaths: readonly string[] = []): CollapsedFolder[] {
    return collapseFolderCounts(countFilesByFolder(relativePaths, binaryPaths), limit);
}

/** collapseLargeFolders on files already counted per folder (one entry per folder, as countFilesByFolder gives them). */
export function collapseFolderCounts(counts: readonly FolderFileCounts[], limit: number = MAX_LISTED_FILES_PER_FOLDER): CollapsedFolder[] {
    const root = folderNode('');
    for (const entry of counts) {
        const parts = (entry.folder ?? '').replace(/\\/g, '/').split('/').filter((p) => p.length > 0);
        let node = root;
        for (const key of parts) {
            let child = node.children.get(key);
            if (!child) node.children.set(key, child = folderNode(node.path ? `${node.path}/${key}` : key));
            node = child;
        }
        for (const [extension, count] of Object.entries(entry.listed ?? {})) {
            if (!(count > 0)) continue;
            node.direct.set(extension, (node.direct.get(extension) ?? 0) + count);
            node.directCount += count;
        }
        for (const [extension, count] of Object.entries(entry.binary ?? {})) {
            if (count > 0) node.direct.set(extension, (node.direct.get(extension) ?? 0) + count);
        }
    }

    collapseOver(root, limit);

    const summaries: CollapsedFolder[] = [];
    collectCollapsed(root, summaries);
    return summaries.sort((a, b) => (a.folder < b.folder ? -1 : a.folder > b.folder ? 1 : 0));
}

/** Collapses what keeps the folder at or under the limit; returns the files left open under it. */
function collapseOver(node: FolderNode, limit: number): number {
    let open = node.directCount;
    const openChildren: Array<{ child: FolderNode; open: number }> = [];
    for (const child of node.children.values()) {
        const childOpen = collapseOver(child, limit);
        if (childOpen > 0) openChildren.push({ child, open: childOpen });
        open += childOpen;
    }
    if (open <= limit) return open;

    openChildren.sort((a, b) => b.open - a.open || (a.child.path < b.child.path ? -1 : a.child.path > b.child.path ? 1 : 0));
    for (const { child, open: childOpen } of openChildren) {
        if (open <= limit) return open;
        child.collapsed = true;
        open -= childOpen;
    }
    if (open <= limit) return open;
    node.collapsed = true;
    return 0;
}

function collectCollapsed(node: FolderNode, into: CollapsedFolder[]): void {
    if (!node.collapsed) {
        for (const child of node.children.values()) collectCollapsed(child, into);
        return;
    }
    const counts = new Map<string, number>();
    countFiles(node, counts);
    const extensions = [...counts.entries()]
        .map(([extension, count]) => ({ extension, count }))
        .sort((a, b) => b.count - a.count || (a.extension < b.extension ? -1 : a.extension > b.extension ? 1 : 0));
    into.push({ folder: node.path, fileCount: extensions.reduce((sum, e) => sum + e.count, 0), extensions });
}

function countFiles(node: FolderNode, counts: Map<string, number>): void {
    for (const [extension, count] of node.direct) counts.set(extension, (counts.get(extension) ?? 0) + count);
    for (const child of node.children.values()) countFiles(child, counts);
}

/**
 * Whether the relative path is inside one of the collapsed folders ('' holds every path): its folder and each folder
 * above it are looked up, so the cost is the path's depth, not the number of folders.
 */
export function isInCollapsedFolder(relativePath: string, folders: ReadonlySet<string>): boolean {
    if (folders.size === 0) return false;
    if (folders.has('')) return true;
    const posix = relativePath.replace(/\\/g, '/');
    for (let slash = posix.indexOf('/'); slash > 0; slash = posix.indexOf('/', slash + 1)) {
        if (folders.has(posix.substring(0, slash))) return true;
    }
    return false;
}