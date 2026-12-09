import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import {
  countCodeBraces,
  findStatementTerminator,
  isAstRangeHealthy,
  scanBalancedBlock
} from '../core/locator/braceScanner';
import { createMockSnapshot } from './mockDocument';

describe('braceScanner - countCodeBraces', () => {
  it('correctly counts code braces and ignores braces inside strings, escaped quotes, and comments', () => {
    const code = [
      'function test() {',
      '    const str1 = " { not a brace } ";',
      '    const str2 = \' { also not } \';',
      '    const str3 = ` ` + "{ neither }";',
      '    const str4 = "escaped \\" { quote";',
      '    // { comment brace',
      '    /* { block comment } */',
      '    if (true) {',
      '        doWork();',
      '    }',
      '}'
    ].join('\n');

    const counts = countCodeBraces(code);
    assert.equal(counts.openBraces, 2, 'Expected exactly 2 opening code braces');
    assert.equal(counts.closeBraces, 2, 'Expected exactly 2 closing code braces');
  });
});

describe('braceScanner - isAstRangeHealthy', () => {
  const testCases = [
    {
      name: 'balanced braces',
      code: 'public void Run() { if (true) { DoStuff(); } }',
      lang: 'csharp',
      expectedHealthy: true
    },
    {
      name: 'unbalanced braces',
      code: 'public void Run() { if (true) { DoStuff();',
      lang: 'csharp',
      expectedHealthy: false
    },
    {
      name: 'abstract method ending in semicolon',
      code: 'public abstract Task<Result> ExecuteAsync(Command cmd, CancellationToken ct);',
      lang: 'csharp',
      expectedHealthy: true
    },
    {
      name: 'broken signature with 0 braces and no semicolon',
      code: 'public void BrokenSignature(',
      lang: 'csharp',
      expectedHealthy: false
    },
    {
      name: 'non-brace language (Python)',
      code: 'def compute():\n    return 42',
      lang: 'python',
      expectedHealthy: true
    }
  ];

  for (const tc of testCases) {
    it(`evaluates health correctly for ${tc.name}`, () => {
      const doc = createMockSnapshot(tc.code, `/test.${tc.lang === 'python' ? 'py' : 'cs'}`, tc.lang);
      const range = new vscode.Range(0, 0, doc.lineCount - 1, tc.code.length);
      const health = isAstRangeHealthy(doc, range);
      assert.equal(health.healthy, tc.expectedHealthy);
    });
  }
});

describe('braceScanner - scanBalancedBlock', () => {
  it('scans balanced method block and includes preceding C# attributes', () => {
    const fileContent = [
      'namespace Web;',
      '',
      'public class Controller',
      '{',
      '    [HttpGet]',
      '    [Authorize]',
      '    public IActionResult GetData()',
      '    {',
      '        var data = Fetch();',
      '        return Ok(data);',
      '    }',
      '}'
    ].join('\n');

    const doc = createMockSnapshot(fileContent, '/Controller.cs', 'csharp');
    const result = scanBalancedBlock(doc, 6);
    assert.equal(result.source, 'BRACE_HEURISTIC');
    assert.ok(result.range);
    assert.equal(result.range.start.line, 4);
    assert.equal(result.range.end.line, 10);
  });

  it('scans single-line semicolon declaration without braces', () => {
    const fileContent = [
      'public interface IRepo',
      '{',
      '    Task<Item> GetByIdAsync(int id);',
      '}'
    ].join('\n');

    const doc = createMockSnapshot(fileContent, '/IRepo.cs', 'csharp');
    const result = scanBalancedBlock(doc, 2);
    assert.equal(result.source, 'BRACE_HEURISTIC');
    assert.ok(result.range);
    assert.equal(result.range.start.line, 2);
    assert.equal(result.range.end.line, 2);
  });

  it('clamps to sibling boundary when an opening brace is never closed due to syntax error', () => {
    const fileContent = [
      'public class Broken',
      '{',
      '    public void MethodA()',
      '    {',
      '        brokenCode(',
      '    ',
      '    public void MethodB()',
      '    {',
      '        return;',
      '    }',
      '}'
    ].join('\n');

    const doc = createMockSnapshot(fileContent, '/Broken.cs', 'csharp');
    const result = scanBalancedBlock(doc, 2);
    assert.equal(result.source, 'BRACE_HEURISTIC');
    assert.ok(result.range);
    assert.equal(result.range.start.line, 2);
    assert.equal(result.range.end.line, 4);
  });

  it('stops at a sibling declaration instead of swallowing the next function when no brace or semicolon is found', () => {
    const fileContent = [
      'const limit = 10',
      '',
      'export function run() {',
      '  return limit',
      '}'
    ].join('\n');

    const doc = createMockSnapshot(fileContent, '/app.ts', 'typescript');
    const result = scanBalancedBlock(doc, 0);
    assert.equal(result.source, 'NONE');
    assert.equal(result.range, undefined);
  });

  it('accepts valid declarations without braces or semicolons in Go, ASI TypeScript, and C# enum members', () => {
    const goDoc = createMockSnapshot('type UserID int', '/types.go', 'go');
    assert.equal(isAstRangeHealthy(goDoc, new vscode.Range(0, 0, 0, 15), vscode.SymbolKind.Struct).healthy, true);

    const tsDoc = createMockSnapshot('export const add = (a: number, b: number) => a + b', '/math.ts', 'typescript');
    assert.equal(isAstRangeHealthy(tsDoc, new vscode.Range(0, 0, 0, 50), vscode.SymbolKind.Function).healthy, true);

    const brokenTs = createMockSnapshot('export function broken(', '/broken.ts', 'typescript');
    assert.equal(isAstRangeHealthy(brokenTs, new vscode.Range(0, 0, 0, 23), vscode.SymbolKind.Function).healthy, false);

    const csEnum = createMockSnapshot('    Active = 1,', '/status.cs', 'csharp');
    assert.equal(isAstRangeHealthy(csEnum, new vscode.Range(0, 0, 0, 15), vscode.SymbolKind.EnumMember).healthy, true);

    const brokenCsMethod = createMockSnapshot('public void BrokenMethod()', '/broken.cs', 'csharp');
    assert.equal(isAstRangeHealthy(brokenCsMethod, new vscode.Range(0, 0, 0, 26), vscode.SymbolKind.Method).healthy, false);
  });

  it('keeps the closing brace of a column-0 top-level function when scanning without symbols', () => {
    const fileContent = [
      'function topLevel() {',
      '  return 1;',
      '}'
    ].join('\n');

    const doc = createMockSnapshot(fileContent, '/top.ts', 'typescript');
    const result = scanBalancedBlock(doc, 0);
    assert.equal(result.source, 'BRACE_HEURISTIC');
    assert.ok(result.range);
    assert.equal(result.range.start.line, 0);
    assert.equal(result.range.end.line, 2);
  });

  it('rejects cut-off TS, JS, and Go concrete function or class headers missing their opening brace', () => {
    const cutTs = createMockSnapshot('export function compute(a: number): string', '/cut.ts', 'typescript');
    assert.equal(isAstRangeHealthy(cutTs, new vscode.Range(0, 0, 0, 42), vscode.SymbolKind.Function).healthy, false);

    const cutGo = createMockSnapshot('func Handle(x int) error', '/cut.go', 'go');
    assert.equal(isAstRangeHealthy(cutGo, new vscode.Range(0, 0, 0, 24), vscode.SymbolKind.Function).healthy, false);

    const cutClass = createMockSnapshot('export class Service', '/cut.ts', 'typescript');
    assert.equal(isAstRangeHealthy(cutClass, new vscode.Range(0, 0, 0, 20), vscode.SymbolKind.Class).healthy, false);

    const ambientTs = createMockSnapshot('declare function external(x: number): void', '/env.d.ts', 'typescript');
    assert.equal(isAstRangeHealthy(ambientTs, new vscode.Range(0, 0, 0, 42), vscode.SymbolKind.Function).healthy, true);
  });

  it('rejects a brace-less range that stops right before its own opening brace', () => {
    // A class method whose range ends at the return type: the body that follows would be left behind.
    const sameLine = createMockSnapshot(
      ['class Service {', '  run(a: number): number {', '    return a;', '  }', '}'].join('\n'),
      '/service.ts',
      'typescript'
    );
    assert.equal(isAstRangeHealthy(sameLine, new vscode.Range(1, 2, 1, 25), vscode.SymbolKind.Method).healthy, false);

    // The brace on the next line (Allman style) counts as well.
    const nextLine = createMockSnapshot(
      ['class Service', '{', '  run(a: number): number', '  {', '    return a;', '  }', '}'].join('\n'),
      '/service.ts',
      'typescript'
    );
    assert.equal(isAstRangeHealthy(nextLine, new vscode.Range(2, 2, 2, 25), vscode.SymbolKind.Method).healthy, false);

    // A signature that really has no body is followed by the next member or the parent's closing brace.
    const signatures = createMockSnapshot(
      ['interface Repo {', '  run(a: number): number', '  stop(): void', '}'].join('\n'),
      '/repo.ts',
      'typescript'
    );
    assert.equal(isAstRangeHealthy(signatures, new vscode.Range(1, 2, 1, 25), vscode.SymbolKind.Method).healthy, true);
    assert.equal(isAstRangeHealthy(signatures, new vscode.Range(2, 2, 2, 14), vscode.SymbolKind.Method).healthy, true);
  });
});

describe('braceScanner - findStatementTerminator', () => {
  it('finds the first top-level semicolon, ignoring strings, comments and nested blocks', () => {
    assert.equal(findStatementTerminator('_bar;'), 4);
    assert.equal(findStatementTerminator('_s = "a;b"; // c;'), 10);
    assert.equal(findStatementTerminator('_f = () => { Run(); };'), 21);
    assert.equal(findStatementTerminator('_bar'), -1);
  });
});

describe('braceScanner - Rust lifetimes, labels and raw strings', () => {
  it('counts only code braces around lifetimes, labels, char literals and raw strings', () => {
    const code = [
      "fn first<'a>(s: &'a str) -> &'a str {",
      "    'outer: loop { break 'outer; }",
      "    let open = '{';",
      "    let quote = '\\'';",
      "    let close = b'}';",
      "    let face = '😀';",
      '    let raw = r#"a "quoted" { brace"#;',
      '    let path = r"C:\\dir\\";',
      '    s',
      '}'
    ].join('\n');

    assert.deepEqual(countCodeBraces(code, 'rust'), { openBraces: 2, closeBraces: 2 });
  });

  it("finds a statement's semicolon after a 'static lifetime", () => {
    assert.equal(findStatementTerminator("let s: &'static str = x;", 'rust'), 23);
  });

  it("accepts the language server's range of a function with lifetimes", () => {
    const code = "fn first<'a>(s: &'a str) -> &'a str {\n    &s[..1]\n}";
    const doc = createMockSnapshot(code, '/lib.rs', 'rust');

    assert.equal(isAstRangeHealthy(doc, new vscode.Range(0, 0, 2, 1)).healthy, true);
  });

  it('ends each function at its own closing brace and keeps its #[...] attribute', () => {
    const doc = createMockSnapshot([
      'impl Parser {',
      "    fn first<'a>(&self, s: &'a str) -> &'a str {",
      '        if s.is_empty() { return s; }',
      '        &s[..1]',
      '    }',
      '',
      '    #[inline]',
      '    fn second(&self) -> char {',
      "        let c = '{';",
      '        c',
      '    }',
      '}'
    ].join('\n'), '/parser.rs', 'rust');

    const first = scanBalancedBlock(doc, 1);
    assert.deepEqual([first.range?.start.line, first.range?.end.line, first.boundsGuessed], [1, 4, undefined]);
    const second = scanBalancedBlock(doc, 7);
    assert.deepEqual([second.range?.start.line, second.range?.end.line, second.boundsGuessed], [6, 10, undefined]);
  });

  it('stops a guessed range at the next fn, not at the parent closing brace', () => {
    const doc = createMockSnapshot([
      'impl Parser {',
      '    fn broken(&self) {',
      '        if ready {',
      '',
      '    fn next(&self) {}',
      '}'
    ].join('\n'), '/parser.rs', 'rust');

    const result = scanBalancedBlock(doc, 1);
    assert.deepEqual([result.range?.start.line, result.range?.end.line, result.boundsGuessed], [1, 2, true]);
  });
});
