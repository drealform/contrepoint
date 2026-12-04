import { OutlineSymbol } from '../../ipc/types';

const MAX_SCENE_NODES = 60;

const XAML_ROOT_TAG = /<(?!\?|!--)([\w.:]+)((?:\s[^>]*)?)>/;
const XAML_NAMED_ELEMENT = /<([\w.:]+)\b[^>]*?\s(?:x:Name|Name)="([^"{]+)"/g;
const XAML_CLASS_ATTRIBUTE = /\bx:Class="([^"]+)"/;
const XAML_DATA_TEMPLATE = /<DataTemplate\b([\s\S]*?)>/g;
const XAML_CONTROL_TEMPLATE = /<ControlTemplate\b([\s\S]*?)>/g;
const XAML_NAMED_STYLE = /<Style\b([^>]*?\sx:Key="[^"]+"[\s\S]*?)>/g;

const TSCN_EXT_RESOURCE = /^\[ext_resource\b(.*)\]\s*$/;
const TSCN_NODE = /^\[node\b(.*)\]\s*$/;
const TSCN_SCRIPT_PROPERTY = /^script\s*=\s*ExtResource\(\s*"([^"]+)"\s*\)/;

function lineOf(text: string): number {
    return Math.max(1, text.split('\n').length);
}

function attr(source: string, name: string): string | undefined {
    const match = new RegExp(`\\b${name}="([^"]*)"`).exec(source);
    return match ? match[1] : undefined;
}

function cleanType(val: string | undefined): string | undefined {
    if (!val) {
        return undefined;
    }
    const match = /\{x:Type\s+([^}]+)\}/.exec(val);
    const cleaned = match ? match[1].trim() : val.trim();
    return cleaned.length > 0 ? cleaned : undefined;
}

/**
 * Shallow XAML skeleton: root element, code-behind class, named controls,
 * and architectural resource templates/styles. Presentation brushes and colors are omitted.
 */
export function extractXamlSkeleton(text: string): OutlineSymbol[] {
    const root = XAML_ROOT_TAG.exec(text);
    if (!root) {
        return [];
    }

    const rootType = root[1];
    const codeBehind = XAML_CLASS_ATTRIBUTE.exec(root[2] ?? '')?.[1];
    const total = lineOf(text);
    const children: OutlineSymbol[] = [];

    const seen = new Set<string>();
    for (const match of text.matchAll(XAML_NAMED_ELEMENT)) {
        const name = `${match[2]} : ${match[1]}`;
        if (!seen.has(name)) {
            seen.add(name);
            children.push({ name, kind: 'control', startLine: 1, endLine: 1 });
        }
    }

    for (const match of text.matchAll(XAML_DATA_TEMPLATE)) {
        const body = match[1];
        const dtype = cleanType(attr(body, 'DataType'));
        const key = attr(body, 'x:Key');
        if (dtype || key) {
            const name = key && dtype ? `${key} : ${dtype}` : (dtype ?? key!);
            const keyStr = `template:${name}`;
            if (!seen.has(keyStr)) {
                seen.add(keyStr);
                children.push({ name, kind: 'template', startLine: 1, endLine: 1 });
            }
        }
    }

    for (const match of text.matchAll(XAML_CONTROL_TEMPLATE)) {
        const body = match[1];
        const ttype = cleanType(attr(body, 'TargetType'));
        const key = attr(body, 'x:Key');
        if (key || (ttype && !ttype.startsWith('.'))) {
            const name = key && ttype ? `${key} : ${ttype}` : (key ?? ttype!);
            const keyStr = `control-template:${name}`;
            if (!seen.has(keyStr)) {
                seen.add(keyStr);
                children.push({ name, kind: 'control-template', startLine: 1, endLine: 1 });
            }
        }
    }

    for (const match of text.matchAll(XAML_NAMED_STYLE)) {
        const body = match[1];
        const key = attr(body, 'x:Key');
        const ttype = cleanType(attr(body, 'TargetType'));
        if (key) {
            const name = ttype ? `${key} : ${ttype}` : key;
            const keyStr = `style:${name}`;
            if (!seen.has(keyStr)) {
                seen.add(keyStr);
                children.push({ name, kind: 'style', startLine: 1, endLine: 1 });
            }
        }
    }

    return [{
        name: codeBehind ? `${rootType} : ${codeBehind}` : rootType,
        kind: 'view',
        startLine: 1,
        endLine: total,
        children: children.length > 0 ? children : undefined
    }];
}

interface SceneNode {
    path: string;
    symbol: OutlineSymbol;
}

/**
 * Shallow Godot scene skeleton: node hierarchy (name + type) and attached scripts.
 * Transforms, sub-resources, UIDs and animation data are ignored.
 */
export function extractTscnSkeleton(text: string): OutlineSymbol[] {
    const scripts = new Map<string, string>();
    const nodes: SceneNode[] = [];
    let current: SceneNode | undefined;
    let overflow = 0;

    for (const rawLine of text.split(/\r?\n/)) {
        const line = rawLine.trim();

        const ext = TSCN_EXT_RESOURCE.exec(line);
        if (ext) {
            const id = attr(ext[1], 'id');
            const path = attr(ext[1], 'path');
            if (attr(ext[1], 'type') === 'Script' && id && path) {
                scripts.set(id, path);
            }
            current = undefined;
            continue;
        }

        const node = TSCN_NODE.exec(line);
        if (node) {
            current = undefined;
            const created = createSceneNode(node[1], nodes.length === 0);
            if (!created) {
                continue;
            }
            if (nodes.length >= MAX_SCENE_NODES) {
                overflow++;
                continue;
            }
            nodes.push(created);
            current = created;
            continue;
        }

        const scriptRef = current ? TSCN_SCRIPT_PROPERTY.exec(line) : null;
        const scriptPath = scriptRef ? scripts.get(scriptRef[1]) : undefined;
        if (current && scriptPath) {
            current.symbol.name += ` [script ${scriptPath}]`;
        }
    }

    return assembleScene(nodes, overflow);
}

function createSceneNode(source: string, isRoot: boolean): SceneNode | undefined {
    const name = attr(source, 'name');
    if (!name) {
        return undefined;
    }

    const type = attr(source, 'type') ?? (/\binstance=/.test(source) ? 'instance' : 'Node');
    const parent = attr(source, 'parent');
    const path = isRoot ? '.' : (parent === '.' ? name : `${parent}/${name}`);
    return {
        path,
        symbol: { name: `${name} : ${type}`, kind: isRoot ? 'scene' : 'node', startLine: 1, endLine: 1 }
    };
}

function assembleScene(nodes: SceneNode[], overflow: number): OutlineSymbol[] {
    if (nodes.length === 0) {
        return [];
    }

    const byPath = new Map<string, OutlineSymbol>();
    for (const n of nodes) {
        byPath.set(n.path, n.symbol);
    }

    const root = nodes[0].symbol;
    for (const n of nodes.slice(1)) {
        const slash = n.path.lastIndexOf('/');
        const parentPath = slash < 0 ? '.' : n.path.substring(0, slash);
        const parent = byPath.get(parentPath) ?? root;
        const siblings = (parent.children ?? []) as OutlineSymbol[];
        siblings.push(n.symbol);
        parent.children = siblings;
    }

    if (overflow > 0) {
        const siblings = (root.children ?? []) as OutlineSymbol[];
        siblings.push({ name: `+${overflow} more nodes`, kind: 'node', startLine: 1, endLine: 1 });
        root.children = siblings;
    }

    return [root];
}
