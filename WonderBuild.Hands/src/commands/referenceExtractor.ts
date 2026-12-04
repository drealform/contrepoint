import * as vscode from 'vscode';
import * as path from 'path';
import * as fs from 'fs';
import { OutlineSymbol } from '../ipc/types';

export interface ReferenceRuleConfig {
    id: string;
    glob: string;
    kind: 'member' | 'type' | 'file';
    pattern: string;
    split?: string;
    pathPrefix?: Record<string, string>;
    label?: string;
}

export interface CompiledReferenceRule {
    id: string;
    glob: string;
    kind: 'member' | 'type' | 'file';
    regex: RegExp;
    splitRegex?: RegExp;
    pathPrefix?: Record<string, string>;
    label?: string;
}

export interface WorkspaceReferenceRulesFile {
    rules: ReferenceRuleConfig[];
}

let cachedRules: CompiledReferenceRule[] | null = null;
let lastRulesMtime = 0;

/**
 * Loads and compiles reference extraction rules exclusively from .contrepoint/references.json.
 * A missing file is a legitimate "no rules" configuration and returns [].
 * A file that exists but cannot be parsed throws, so the caller can fail loudly
 * instead of silently dropping all reference hints.
 */
export function getCompiledReferenceRules(workspaceRoot?: string | null): CompiledReferenceRule[] {
    if (!workspaceRoot && vscode.workspace.workspaceFolders?.[0]) {
        workspaceRoot = vscode.workspace.workspaceFolders[0].uri.fsPath;
    }

    if (!workspaceRoot) {
        return [];
    }

    const configPath = path.join(workspaceRoot, '.contrepoint', 'references.json');
    if (!fs.existsSync(configPath)) {
        return [];
    }

    const stat = fs.statSync(configPath);
    if (cachedRules && stat.mtimeMs === lastRulesMtime) {
        return cachedRules;
    }

    let parsed: WorkspaceReferenceRulesFile;
    try {
        parsed = JSON.parse(fs.readFileSync(configPath, 'utf8')) as WorkspaceReferenceRulesFile;
    } catch (err: unknown) {
        throw new Error(`Invalid reference rules config ${configPath}: ${err instanceof Error ? err.message : String(err)}`);
    }

    if (!parsed || !Array.isArray(parsed.rules)) {
        throw new Error(`Invalid reference rules config ${configPath}: expected a top-level 'rules' array.`);
    }

    cachedRules = parsed.rules.map(compileRule);
    lastRulesMtime = stat.mtimeMs;
    return cachedRules;
}

/**
 * Filters compiled rules down to the ids activated by the C# orchestration layer.
 * Returns the matched subset plus any requested ids missing from the config,
 * so the caller can log the misconfiguration without ever applying unactivated rules.
 */
export function filterRulesByIds(
    rules: CompiledReferenceRule[],
    activeIds: ReadonlyArray<string>
): { matched: CompiledReferenceRule[]; missingIds: string[] } {
    const wanted = new Set(activeIds);
    const matched = rules.filter(r => wanted.has(r.id));
    for (const rule of matched) {
        wanted.delete(rule.id);
    }
    return { matched, missingIds: [...wanted] };
}

function compileRule(r: ReferenceRuleConfig): CompiledReferenceRule {
    return {
        id: r.id,
        glob: r.glob,
        kind: r.kind,
        regex: new RegExp(r.pattern, 'g'),
        splitRegex: r.split ? new RegExp(r.split, 'g') : undefined,
        pathPrefix: r.pathPrefix,
        label: r.label
    };
}

/**
 * Extracts reference hint OutlineSymbols (kind: 'reference') for a markup/scene file
 * based on active compiled reference rules.
 */
export function extractFileReferenceHints(
    filePath: string,
    content: string,
    rules: CompiledReferenceRule[]
): OutlineSymbol[] {
    const ext = path.extname(filePath).toLowerCase();
    const hints: OutlineSymbol[] = [];
    const seen = new Set<string>();

    function matchesGlob(normPath: string, fileExt: string, globPattern: string): boolean {
        const p = globPattern.trim().replace(/\\/g, '/');
        if (p.includes('{')) {
            const m = /\{([^}]+)\}/.exec(p);
            if (m) {
                const subExts = m[1].split(',').map(s => s.trim().startsWith('.') ? s.trim() : '.' + s.trim());
                return subExts.some(se => fileExt === se.toLowerCase());
            }
        }
        if (p.startsWith('**/*.')) {
            const expectedExt = p.substring(4).toLowerCase();
            return fileExt === expectedExt;
        }
        return fileExt === path.extname(p).toLowerCase();
    }

    for (const rule of rules) {
        if (!matchesGlob(filePath, ext, rule.glob)) {
            continue;
        }

        const label = rule.label ? `${rule.label}: ` : '';
        const matches = content.matchAll(rule.regex);

        for (const m of matches) {
            const rawCaptured = m[1];
            if (!rawCaptured) continue;

            if (rule.kind === 'file') {
                let resolved = rawCaptured;
                if (rule.pathPrefix) {
                    for (const [prefix, replacement] of Object.entries(rule.pathPrefix)) {
                        if (resolved.startsWith(prefix)) {
                            resolved = resolved.replace(prefix, replacement);
                            break;
                        }
                    }
                }
                const baseName = path.basename(resolved);
                const hint = `ref ${label}${baseName}`;
                if (!seen.has(hint)) {
                    seen.add(hint);
                    hints.push({ name: hint, kind: 'reference', startLine: 1, endLine: 1 });
                }
            } else if (rule.kind === 'type') {
                // e.g. <views:PromptActionBarView /> -> PromptActionBarView
                const typeName = rawCaptured.trim();
                if (typeName && !typeName.startsWith('x:') && !typeName.startsWith('d:')) {
                    const hint = `ref ${label}${typeName}`;
                    if (!seen.has(hint)) {
                        seen.add(hint);
                        hints.push({ name: hint, kind: 'reference', startLine: 1, endLine: 1 });
                    }
                }
            } else if (rule.kind === 'member') {
                // Member bindings e.g. UserPrompt or node_paths array
                if (rule.splitRegex) {
                    const subMatches = rawCaptured.matchAll(rule.splitRegex);
                    for (const sm of subMatches) {
                        const memberName = sm[1]?.trim();
                        if (memberName) {
                            const hint = `ref ${label}${memberName}`;
                            if (!seen.has(hint)) {
                                seen.add(hint);
                                hints.push({ name: hint, kind: 'reference', startLine: 1, endLine: 1 });
                            }
                        }
                    }
                } else {
                    const rootProp = rawCaptured.split('.')[0].trim();
                    if (rootProp && !rootProp.startsWith('{') && rootProp !== '.') {
                        const hint = `ref ${label}${rootProp}`;
                        if (!seen.has(hint)) {
                            seen.add(hint);
                            hints.push({ name: hint, kind: 'reference', startLine: 1, endLine: 1 });
                        }
                    }
                }
            }

            if (hints.length >= 8) {
                break;
            }
        }

        if (hints.length >= 8) {
            break;
        }
    }

    return hints;
}
