/**
 * VS Code-style globs matched in code, for file lists that do not come from `vscode.workspace.findFiles` (git's list):
 * `**` any number of folders, `*` and `?` within one path segment, `{a,b}` alternatives (nested too), `[abc]` and
 * `[!abc]` character classes. Paths are workspace-relative with '/' separators. Case is ignored on Windows and macOS,
 * whose file systems ignore it, as findFiles does there.
 */
export interface CompiledGlob {
  /** Whether the glob matches the whole path. */
  matches(relativePath: string): boolean;
  /** Whether the glob matches the path or one of its folders: how an exclude glob ("**\/.git") drops a folder's files. */
  matchesPathOrFolder(relativePath: string): boolean;
}

const compiled = new Map<string, CompiledGlob>();

export function compileGlob(glob: string, ignoreCase: boolean = process.platform === 'win32' || process.platform === 'darwin'): CompiledGlob {
  const key = `${ignoreCase ? 'i' : 's'}:${glob}`;
  let found = compiled.get(key);
  if (!found) {
    const regex = new RegExp(`^${globToRegExpSource(glob.replace(/\\/g, '/'))}$`, ignoreCase ? 'i' : '');
    found = {
      matches: (relativePath) => regex.test(relativePath),
      matchesPathOrFolder: (relativePath) => {
        if (regex.test(relativePath)) return true;
        for (let slash = relativePath.indexOf('/'); slash > 0; slash = relativePath.indexOf('/', slash + 1)) {
          if (regex.test(relativePath.substring(0, slash))) return true;
        }
        return false;
      }
    };
    compiled.set(key, found);
  }
  return found;
}

/** The glob as a regular expression body (without anchors). */
export function globToRegExpSource(glob: string): string {
  let i = 0;

  function sequence(inBraces: boolean): string {
    let out = '';
    while (i < glob.length) {
      const c = glob[i];
      if (inBraces && (c === ',' || c === '}')) break;
      if (c === '*') {
        let stars = 0;
        while (glob[i] === '*') { stars++; i++; }
        if (stars === 1) {
          out += '[^/]*';
          continue;
        }
        const atSegmentStart = out === '' || out.endsWith('/');
        if (atSegmentStart && glob[i] === '/') {
          i++;
          out += '(?:.*/)?'; // "**/": no folder or any number of them
        } else {
          out += '.*';
        }
      } else if (c === '?') {
        out += '[^/]';
        i++;
      } else if (c === '{') {
        i++;
        const alternatives: string[] = [];
        for (;;) {
          alternatives.push(sequence(true));
          if (glob[i] === ',') { i++; continue; }
          if (glob[i] === '}') i++; // an unclosed '{' ends with the glob
          break;
        }
        out += `(?:${alternatives.join('|')})`;
      } else if (c === '[') {
        const found = characterClass(glob, i);
        if (found === null) {
          out += '\\['; // no class here: a plain '[' (the ']' after it is plain too), as in "[my-id].tsx"
          i++;
        } else {
          out += found.source;
          i = found.end;
        }
      } else {
        out += c.replace(/[.+^$()|\\\]}]/g, '\\$&');
        i++;
      }
    }
    return out;
  }

  let source = sequence(false);
  // A '}' or ',' outside braces is literal.
  while (i < glob.length) {
    source += `\\${glob[i]}`;
    i++;
    source += sequence(false);
  }
  return source;
}

/**
 * The character class opening at `open`, or null when there is none: no closing ']', or a range a regular expression
 * refuses ("[my-id]", whose y-i runs backwards). A ']' right after '[' or '[!' belongs to the class, as in other globs.
 * A negated class never matches '/', which only '**' crosses.
 */
function characterClass(glob: string, open: number): { source: string; end: number } | null {
  let start = open + 1;
  const negated = glob[start] === '!' || glob[start] === '^';
  if (negated) start++;
  const close = glob.indexOf(']', glob[start] === ']' ? start + 1 : start);
  if (close < 0) return null;

  let body = glob.substring(start, close).replace(/[\\\]^[]/g, '\\$&');
  // After the added '/', a leading '-' would start a range from '/' ("[!-z]" is "not '-' or 'z'"): escaped.
  if (negated && body.startsWith('-')) body = `\\${body}`;
  const source = `[${negated ? '^/' : ''}${body}]`;
  try {
    new RegExp(source);
  } catch {
    return null;
  }
  return { source, end: close + 1 };
}

/** The text as a glob that matches it literally: a file name searched for by name ("[slug].tsx", "a{1}.cs"). */
export function escapeGlob(text: string): string {
  return text.replace(/[[*?{}]/g, '[$&]');
}
