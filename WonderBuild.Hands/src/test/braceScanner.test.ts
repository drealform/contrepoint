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
