import { OutlineSymbol } from '../../ipc/types';
import { SymbolKind } from '../symbols';

/**
 * A document symbol as an outline reads it: VS Code's DocumentSymbol and the core's SymbolNode both fit, so every
 * editor builds the same outline from its own language service's symbols.
 */
export interface OutlineSourceSymbol {
    name: string;
    detail?: string;
    kind: number;
    range: { start: { line: number }; end: { line: number } };
    selectionRange: { start: { line: number } };
    children?: readonly OutlineSourceSymbol[];
}

/** SymbolKind names by number, as VS Code spells them (SymbolKind[kind]). */
const KIND_NAMES: Record<number, string> = Object.fromEntries(Object.entries(SymbolKind).map(([name, value]) => [value, name]));

const LOCAL_KINDS: ReadonlySet<string> = new Set(['variable', 'constant']);
const BODY_PARENT_KINDS: ReadonlySet<string> = new Set(['method', 'function', 'constructor', 'variable', 'constant']);
const PURE_ATTRIBUTE_LINE = /^\s*\[.*\]\s*$/;
const INLINE_ATTRIBUTE = /\]\s*(?:private|public|internal|protected|static|readonly)\b/;
const ACCESSOR_PREFIX = /^\((?:get|set)\)\s+/;
const TEST_ATTRIBUTE = /^\s*\[\s*(?:Fact|Theory|Test|TestMethod|TestCase|DataTestMethod)\b/;
const TYPE_KINDS: ReadonlySet<string> = new Set(['class', 'struct', 'interface']);
const CALLABLE_KINDS: ReadonlySet<string> = new Set(['method', 'function', 'constructor', 'operator']);

/** Extracts a concise single-line declaration header for signature hashing without mutating prompt-facing `name`. */
function extractSymbolSignature(sym: OutlineSourceSymbol, kind: string, lines: readonly string[] | null): string | undefined {
    const detail = sym.detail?.trim();
    if (detail) {
        return detail.replace(/\s+/g, ' ');
    }

    if (!lines || !CALLABLE_KINDS.has(kind)) {
        return undefined;
    }

    const startLine = sym.selectionRange?.start.line ?? sym.range.start.line;
    if (startLine < 0 || startLine >= lines.length) {
        return undefined;
    }

    const endLine = Math.min(sym.range.end.line, startLine + 3, lines.length - 1);
    let combined = '';
    for (let i = startLine; i <= endLine; i++) {
        const line = lines[i].replace(/\/\/.*$/, '').trim();
        if (!line) continue;
        combined = combined.length > 0 ? `${combined} ${line}` : line;
        if (line.includes('{') || line.includes('=>') || line.includes(';')) {
            break;
        }
    }

    combined = combined.replace(/\s*(?:\{|=>|;).*$/, '').replace(/\s+/g, ' ').trim();
    return combined.length > 0 ? combined : undefined;
}


/** Extracts base class and implemented interfaces from class/interface declaration line(s). */
export function extractInheritance(sym: OutlineSourceSymbol, lines: readonly string[]): string | undefined {
    const startLine = sym.selectionRange?.start.line ?? sym.range.start.line;
    if (startLine < 0 || startLine >= lines.length) {
        return undefined;
    }

    const symName = sym.name.split(/[<(]/)[0].trim();
    for (let i = startLine; i < Math.min(startLine + 3, lines.length); i++) {
        // Strip comments before scanning for ':' so "// Note: ..." doesn't corrupt inheritance.
        const line = lines[i].replace(/\/\/.*$/, '').replace(/\/\*[\s\S]*?\*\//g, '');
        const nameIdx = i === startLine ? line.indexOf(symName) : -1;
        const scanStart = i === startLine && nameIdx !== -1 ? nameIdx + symName.length : 0;
        let colonIdx = -1;
        let pDepth = 0;
        let bDepth = 0;
        let aDepth = 0;
        for (let j = scanStart; j < line.length; j++) {
            const ch = line[j];
            if (ch === '(') pDepth++;
            else if (ch === ')') pDepth = Math.max(0, pDepth - 1);
            else if (ch === '[') bDepth++;
            else if (ch === ']') bDepth = Math.max(0, bDepth - 1);
            else if (ch === '<') aDepth++;
            else if (ch === '>') aDepth = Math.max(0, aDepth - 1);
            else if (ch === ':' && pDepth === 0 && bDepth === 0 && aDepth === 0 && line[j + 1] !== ':' && line[j - 1] !== ':') {
                colonIdx = j;
                break;
            }
        }
        if (colonIdx === -1) {
            continue;
        }

        let part = line.substring(colonIdx + 1);
        part = part.replace(/\{.*$/, '').replace(/\bwhere\b.*$/, '').replace(/;.*$/, '').trim();

        let curIdx = i;
        while ((part.length === 0 || part.endsWith(',')) && curIdx + 1 < lines.length && curIdx + 1 < startLine + 5) {
            curIdx++;
            const nextPart = lines[curIdx].replace(/\{.*$/, '').replace(/\bwhere\b.*$/, '').replace(/;.*$/, '').replace(/\/\/.*$/, '').trim();
            if (nextPart.length === 0 || nextPart === '{') break;
            part = part.length === 0 ? nextPart : part + ' ' + nextPart;
        }

        const cleaned = part.replace(/\s+/g, ' ').trim().replace(/^[\s,]+|[\s,]+$/g, '');
        return cleaned.length > 0 ? cleaned : undefined;
    }

    return undefined;
}

/** Extracts positional record parameters as synthetic property OutlineSymbols when a C# record has primary constructor parameters. */
export function extractRecordParameters(sym: OutlineSourceSymbol, lines: readonly string[]): OutlineSymbol[] {
    const startLine = sym.selectionRange?.start.line ?? sym.range.start.line;
    const endLine = Math.min(sym.range.end.line, lines.length - 1);
    if (startLine < 0 || startLine >= lines.length) {
        return [];
    }

    const headerLine = lines[startLine];
    if (!isRecordDeclaration(headerLine, sym.name)) {
        return [];
    }

    const symName = sym.name.split(/[<(]/)[0].trim();
    const nameIdx = headerLine.indexOf(symName);
    if (nameIdx === -1) {
        return [];
    }

    let combined = '';
    let scanDepth = 0;
    let sawOpenParen = false;
    for (let i = startLine; i <= Math.min(endLine, startLine + 25); i++) {
        const rawLine = i === startLine ? lines[i].substring(nameIdx + symName.length) : lines[i];
        const stripped = rawLine.replace(/\/\/.*$/, '');
        combined += (combined.length > 0 ? '\n' : '') + stripped;
        for (let j = 0; j < stripped.length; j++) {
            const ch = stripped[j];
            if (ch === '(') {
                sawOpenParen = true;
                scanDepth++;
            } else if (ch === ')' && sawOpenParen) {
                scanDepth--;
                if (scanDepth === 0) break;
            }
        }
        if (sawOpenParen && scanDepth === 0) {
            break;
        }
    }

    const openParen = combined.indexOf('(');
    if (openParen === -1) {
        return [];
    }

    let depth = 0;
    let closeParen = -1;
    for (let i = openParen; i < combined.length; i++) {
        const ch = combined[i];
        if (ch === '(') depth++;
        else if (ch === ')') {
            depth--;
            if (depth === 0) {
                closeParen = i;
                break;
            }
        }
    }

    if (closeParen <= openParen + 1) {
        return [];
    }

    const paramBlock = combined.substring(openParen + 1, closeParen);
    const params: string[] = [];
    let current = '';
    let angleDepth = 0;
    let parenDepth = 0;
    let bracketDepth = 0;

    for (let i = 0; i < paramBlock.length; i++) {
        const ch = paramBlock[i];
        if (ch === '<') angleDepth++;
        else if (ch === '>') angleDepth = Math.max(0, angleDepth - 1);
        else if (ch === '(') parenDepth++;
        else if (ch === ')') parenDepth = Math.max(0, parenDepth - 1);
        else if (ch === '[') bracketDepth++;
        else if (ch === ']') bracketDepth = Math.max(0, bracketDepth - 1);
        else if (ch === ',' && angleDepth === 0 && parenDepth === 0 && bracketDepth === 0) {
            params.push(current.trim());
            current = '';
            continue;
        }
        current += ch;
    }
    if (current.trim().length > 0) {
        params.push(current.trim());
    }

    const properties: OutlineSymbol[] = [];
    for (const rawParam of params) {
        // Strip leading attributes like [property: JsonPropertyName("...")]
        let cleaned = rawParam.replace(/^\s*(?:\[[^\]]*\]\s*)+/, '').trim();
        // Strip default value (= ...)
        const eqIdx = cleaned.indexOf('=');
        if (eqIdx !== -1) {
            cleaned = cleaned.substring(0, eqIdx).trim();
        }
        if (cleaned.length === 0) continue;

        const lastSpace = cleaned.lastIndexOf(' ');
        if (lastSpace === -1) continue;

        const propType = cleaned.substring(0, lastSpace).replace(/\s+/g, ' ').trim();
        const propName = cleaned.substring(lastSpace + 1).trim();
        if (propName.length === 0 || propType.length === 0) continue;

        properties.push({
            name: `${propName} : ${propType}`,
            kind: 'property',
            startLine: startLine + 1,
            endLine: startLine + 1
        });
    }

    return properties;
}

function kindName(sym: OutlineSourceSymbol): string {
    return (KIND_NAMES[sym.kind] || 'Symbol').toLowerCase();
}

function isPrivateBackingField(sym: OutlineSourceSymbol): boolean {
    return kindName(sym) === 'field' && sym.name.startsWith('_');
}

/** True when the tree contains a `_`-prefixed field, i.e. the source text is needed for the attribute probe. */
export function containsPrivateField(symbols: readonly OutlineSourceSymbol[]): boolean {
    for (const sym of symbols) {
        if (isPrivateBackingField(sym) || containsPrivateField(sym.children ?? [])) {
            return true;
        }
    }
    return false;
}

/** `_count : int` -> `Count : int` (the property a source generator emits for an attributed backing field). */
export function toGeneratedPropertyName(fieldName: string): string {
    const stripped = fieldName.replace(/^_+/, '');
    return stripped.length === 0 ? fieldName : stripped.charAt(0).toUpperCase() + stripped.substring(1);
}

function hasAttribute(sym: OutlineSourceSymbol, lines: readonly string[]): boolean {
    const selectionLine = sym.selectionRange.start.line;
    if (INLINE_ATTRIBUTE.test(lines[selectionLine] ?? '')) {
        return true;
    }

    const firstLine = Math.min(sym.range.start.line, selectionLine);
    for (let i = firstLine; i < selectionLine; i++) {
        if (/^\s*\[/.test(lines[i] ?? '')) {
            return true;
        }
    }

    return selectionLine > 0 && PURE_ATTRIBUTE_LINE.test(lines[selectionLine - 1] ?? '');
}

function mergeAccessors(symbols: OutlineSymbol[]): OutlineSymbol[] {
    const merged = new Map<string, OutlineSymbol>();
    for (const sym of symbols) {
        const name = sym.name.replace(ACCESSOR_PREFIX, '');
        const existing = merged.get(`${sym.kind}:${name}`);
        if (existing) {
            existing.startLine = Math.min(existing.startLine, sym.startLine);
            existing.endLine = Math.max(existing.endLine, sym.endLine);
        } else {
            merged.set(`${sym.kind}:${name}`, { ...sym, name });
        }
    }
    return Array.from(merged.values());
}

/**
 * Builds the prompt-facing outline: drops body-local variables, hoists namespace members,
 * drops private backing fields (keeping attributed ones as their generated property) and merges accessors.
 * `lines` is the source text of the file, or null when attribute probing is not applicable.
 */
/**
 * True when the declaration line declares `typeName` as a record: `record`, optionally followed by `class`/`struct`,
 * directly before the type's own name, outside comments. A comment mentioning "record" or a primary-constructor
 * parameter named `record` does not count.
 */
export function isRecordDeclaration(line: string, typeName: string): boolean {
    const code = line.replace(/\/\*.*?\*\//g, ' ').replace(/\/\/.*$/, '');
    const bare = typeName.replace(/[<(:][\s\S]*$/, '').trim();
    if (bare.length === 0) return false;
    const escaped = bare.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
    return new RegExp(`\\brecord(?:\\s+(?:class|struct))?\\s+${escaped}\\b`).test(code);
}

export function buildOutline(
    symbols: readonly OutlineSourceSymbol[],
    lines: readonly string[] | null,
    parentKind?: string
): OutlineSymbol[] {
    const result: OutlineSymbol[] = [];

    for (const sym of symbols) {
        const kind = kindName(sym);
        if (kind === 'namespace') {
            result.push(...buildOutline(sym.children ?? [], lines, parentKind));
            continue;
        }

        if (LOCAL_KINDS.has(kind) && parentKind !== undefined && BODY_PARENT_KINDS.has(parentKind)) {
            continue;
        }

        let outKind = kind;
        let name = sym.name;
        if (isPrivateBackingField(sym)) {
            if (lines === null || !hasAttribute(sym, lines)) {
                continue;
            }
            outKind = 'property';
            name = toGeneratedPropertyName(name);
        } else if (TYPE_KINDS.has(kind) && lines !== null) {
            const selLine = sym.selectionRange?.start.line ?? sym.range.start.line;
            if ((kind === 'class' || kind === 'struct') && selLine >= 0 && selLine < lines.length && isRecordDeclaration(lines[selLine], name)) {
                outKind = 'record';
            }
            const inheritance = extractInheritance(sym, lines);
            if (inheritance && !name.includes(':')) {
                name = `${name} : ${inheritance}`;
            }
        }

        const children = sym.children && sym.children.length > 0
            ? buildOutline(sym.children, lines, kind)
            : [];

        if (TYPE_KINDS.has(kind) && lines !== null) {
            const recordProps = extractRecordParameters(sym, lines);
            if (recordProps.length > 0) {
                const existingNames = new Set(children.map(c => c.name.split(':')[0].trim()));
                const toPrepend = recordProps.filter(rp => !existingNames.has(rp.name.split(':')[0].trim()));
                children.unshift(...toPrepend);
            }
        }

        const signature = extractSymbolSignature(sym, outKind, lines);

        result.push({
            name,
            kind: outKind,
            startLine: sym.range.start.line + 1,
            endLine: sym.range.end.line + 1,
            children: children.length > 0 ? children : undefined,
            signature
        });
    }

    return mergeAccessors(result);
}

/** True when the C# source declares at least one test method attribute. */
export function isTestSource(lines: readonly string[]): boolean {
    return lines.some(line => TEST_ATTRIBUTE.test(line));
}

function hasTestAttribute(sym: OutlineSourceSymbol, lines: readonly string[]): boolean {
    const selectionLine = sym.selectionRange.start.line;
    const firstLine = Math.min(sym.range.start.line, selectionLine);
    for (let i = firstLine; i <= selectionLine; i++) {
        if (TEST_ATTRIBUTE.test(lines[i] ?? '')) {
            return true;
        }
    }

    for (let i = selectionLine - 1; i >= 0 && PURE_ATTRIBUTE_LINE.test(lines[i] ?? ''); i--) {
        if (TEST_ATTRIBUTE.test(lines[i])) {
            return true;
        }
    }

    return false;
}

/**
 * Compact outline for test sources: top-level test classes and their attributed test methods only.
 * Fixtures, fields, helpers and nested types are dropped.
 */
export function buildTestOutline(symbols: readonly OutlineSourceSymbol[], lines: readonly string[]): OutlineSymbol[] {
    const result: OutlineSymbol[] = [];

    for (const sym of symbols) {
        const kind = kindName(sym);
        if (kind === 'namespace') {
            result.push(...buildTestOutline(sym.children ?? [], lines));
            continue;
        }

        if (!TYPE_KINDS.has(kind)) {
            continue;
        }

        const tests = (sym.children ?? [])
            .filter(child => kindName(child) === 'method' && hasTestAttribute(child, lines))
            .map(child => ({
                name: child.name,
                kind: 'method',
                startLine: child.range.start.line + 1,
                endLine: child.range.end.line + 1
            }));

        if (tests.length > 0) {
            result.push({
                name: sym.name,
                kind,
                startLine: sym.range.start.line + 1,
                endLine: sym.range.end.line + 1,
                children: tests
            });
        }
    }

    return result;
}
