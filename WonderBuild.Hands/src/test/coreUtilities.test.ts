import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { alignIndentation } from '../core/indentationAligner';
import { JsonRpcStreamReader } from '../ipc/streamReader';

describe('indentationAligner', () => {
  const cases: [label: string, code: string, indent: string, isNew: boolean, expected: string][] = [
    ['removes excess indentation', '    const a = 1;\n    const b = 2;', '  ', false, '  const a = 1;\n  const b = 2;'],
    ['keeps relative child indentation and blank lines', '    if (c) {\n\n        nested();\n    }', '  ', false, '  if (c) {\n\n      nested();\n  }'],
    ['normalizes CRLF to LF', 'const x = 1;\r\nconst y = 2;', '  ', false, '  const x = 1;\n  const y = 2;'],
    ['adds no trailing newline to existing code', 'const a = 1;', '', false, 'const a = 1;'],
    ['ends new code with a newline', 'const a = 1;', '', true, 'const a = 1;\n'],
    ['turns empty new code into a single newline', '', '    ', true, '\n'],
    ['LLM artifact: first line stripped to column 0, rest at 8 spaces', 'int count = 1;\n        var a = 2;\n        var b = 3;', '    ', false, '    int count = 1;\n    var a = 2;\n    var b = 3;'],
    ['LLM artifact: signature at column 0, body and brace at 8 spaces', 'public void Foo()\n        {\n            Bar();\n        }', '    ', false, '    public void Foo()\n    {\n        Bar();\n    }'],
    ['Python block opener keeps its relative indentation', 'def calculate(x):\n    y = x * 2\n    return y', '    ', false, '    def calculate(x):\n        y = x * 2\n        return y'],
    ['attribute at column 0 followed by an 8-space declaration', '[Fact]\n        public void TestFoo()\n        {\n        }', '    ', false, '    [Fact]\n    public void TestFoo()\n    {\n    }'],
    ['LLM artifact: first line over-indented relative to the rest', '        int a = 1;\nint b = 2;\nint c = 3;', '  ', false, '  int a = 1;\n  int b = 2;\n  int c = 3;'],
    [
      'tag continuation lines keep their offset from the open tag',
      '                <TextBlock Text="{Binding Count}"\n                           FontSize="11"\n                           Foreground="White"/>', '    ', false,
      '    <TextBlock Text="{Binding Count}"\n               FontSize="11"\n               Foreground="White"/>'
    ],
    ['call continuation lines keep their offset from the call', 'Run(first,\n    second);', '        ', false, '        Run(first,\n            second);'],
    ['a first line at column 0 that continues keeps its continuation lines deeper', 'total = (value +\n         2)', '    ', false, '    total = (value +\n             2)'],
    ['a doc comment ending in ? or = is complete, not continued', '/// Is it ready?\n    public bool Ready => true;', '    ', false, '    /// Is it ready?\n    public bool Ready => true;'],
    ['a preprocessor line ending in \\ is still continued', '#define TWICE(x) \\\n    ((x) * 2)', '', false, '#define TWICE(x) \\\n    ((x) * 2)'],
    ['a doc comment at column 0 with the rest at file indentation lost its indent', '/// <summary>Runs.</summary>\n    /// <returns>Done.</returns>\n    public bool Run() => true;', '    ', false, '    /// <summary>Runs.</summary>\n    /// <returns>Done.</returns>\n    public bool Run() => true;'],
    [
      'expression-bodied member sent with its indent keeps its body one level deeper',
      '    public bool IsNear(DateOnly d) =>\n        !Contains(d) &&\n        ((a && b) ||\n         (c && d));', '    ', false,
      '    public bool IsNear(DateOnly d) =>\n        !Contains(d) &&\n        ((a && b) ||\n         (c && d));'
    ],
    ['tab target indentation with a nested block', 'if (c) {\n    nested();\n}', '\t', false, '\tif (c) {\n\t\tnested();\n\t}']
  ];

  for (const [label, code, indent, isNew, expected] of cases) {
    it(label, () => {
      assert.equal(alignIndentation(code, indent, isNew), expected);
    });
  }

  it('preserves interior lines of multi-line template, verbatim, Python, and Go string literals', () => {
    const tsCode = [
      'const sql = `',
      'SELECT *',
      '  FROM items  ',
      '`;',
      'return sql;'
    ].join('\n');
    const tsExpected = [
      '    const sql = `',
      'SELECT *',
      '  FROM items  ',
      '`;',
      '    return sql;'
    ].join('\n');
    assert.equal(alignIndentation(tsCode, '    ', false, 'typescript'), tsExpected);

    const csVerbatim = [
      'var text = @"line1',
      'flush-left',
      '  indented";',
      'return text;'
    ].join('\n');
    const csVerbatimExpected = [
      '        var text = @"line1',
      'flush-left',
      '  indented";',
      '        return text;'
    ].join('\n');
    assert.equal(alignIndentation(csVerbatim, '        ', false, 'csharp'), csVerbatimExpected);

    const pyDoc = [
      'def greet():',
      '    msg = """',
      'hello',
      '  world',
      '"""',
      '    return msg'
    ].join('\n');
    const pyExpected = [
      '    def greet():',
      '        msg = """',
      'hello',
      '  world',
      '"""',
      '        return msg'
    ].join('\n');
    assert.equal(alignIndentation(pyDoc, '    ', false, 'python'), pyExpected);
  });

  it('shifts C# raw string literals (""") together with their closing delimiter so CS8997 is avoided', () => {
    const csRaw = [
      'var json = """',
      '    { "a": 1 }',
      '    """;',
      'return json;'
    ].join('\n');
    const csRawExpected = [
      '        var json = """',
      '            { "a": 1 }',
      '            """;',
      '        return json;'
    ].join('\n');
    assert.equal(alignIndentation(csRaw, '        ', false, 'csharp'), csRawExpected);
  });

  it('shifts Python statement-level docstrings with their enclosing function and handles C# @""""', () => {
    const pyFn = [
      'def greet():',
      '    """',
      '    Returns a greeting.',
      '    """',
      '    return "hi"'
    ].join('\n');
    const pyFnExpected = [
      '    def greet():',
      '        """',
      '        Returns a greeting.',
      '        """',
      '        return "hi"'
    ].join('\n');
    assert.equal(alignIndentation(pyFn, '    ', false, 'python'), pyFnExpected);

    const csQuote = [
      'const string q = @"""";',
      'return q;'
    ].join('\n');
    const csQuoteExpected = [
      '    const string q = @"""";',
      '    return q;'
    ].join('\n');
    assert.equal(alignIndentation(csQuote, '    ', false, 'csharp'), csQuoteExpected);
  });

  it('does not freeze the lines after a backtick that opens no string', () => {
    // A backtick inside a JS regex literal.
    const jsRegex = ['const tick = /`/g;', 'if (ok) {', '  run();', '}'].join('\n');
    const jsRegexExpected = ['    const tick = /`/g;', '    if (ok) {', '      run();', '    }'].join('\n');
    assert.equal(alignIndentation(jsRegex, '    ', false, 'typescript'), jsRegexExpected);

    // The regex's backtick does not pair with the template literal that follows it.
    const regexThenTemplate = ['const tick = /`/g;', 'run();', 'const s = `a', '  b`;', 'done();'].join('\n');
    const regexThenTemplateExpected = ['    const tick = /`/g;', '    run();', '    const s = `a', '  b`;', '    done();'].join('\n');
    assert.equal(alignIndentation(regexThenTemplate, '    ', false, 'typescript'), regexThenTemplateExpected);

    // PowerShell: the backtick is a line continuation, not a string.
    const powershell = ['Get-Item `', '  -Path $p', 'Write-Host done'].join('\n');
    const powershellExpected = ['    Get-Item `', '      -Path $p', '    Write-Host done'].join('\n');
    assert.equal(alignIndentation(powershell, '    ', false, 'powershell'), powershellExpected);

    // A backtick in a comment opens a string the snippet never closes: the rest is still aligned.
    const unclosed = ['const a = 1; /* use ` here */', 'const b = 2;', 'const c = 3;'].join('\n');
    const unclosedExpected = ['    const a = 1; /* use ` here */', '    const b = 2;', '    const c = 3;'].join('\n');
    assert.equal(alignIndentation(unclosed, '    ', false, 'typescript'), unclosedExpected);

    const cut = ['const s = `a', 'b', 'c'].join('\n');
    const cutExpected = ['    const s = `a', '    b', '    c'].join('\n');
    assert.equal(alignIndentation(cut, '    ', false, 'typescript'), cutExpected);
  });
});

describe('streamReader (IPC framing & fragmentation)', () => {
  it('buffers fragments, splits chunked messages, and supports clear()', () => {
    const reader = new JsonRpcStreamReader();

    // 1. Buffers fragments until newline
    assert.deepEqual(reader.append('{"jsonrpc":'), []);
    assert.deepEqual(reader.append('"2.0", "id":'), []);
    assert.deepEqual(reader.append('"1"}\n{"jsonrpc":"2.0"'), ['{"jsonrpc":"2.0", "id":"1"}']);
    assert.deepEqual(reader.append(',"id":"2"}\n'), ['{"jsonrpc":"2.0","id":"2"}']);

    // 2. Multiple messages in single packet with empty lines
    assert.deepEqual(reader.append('\n\n{"id":"3"}\n{"id":"4"}\n{"partial":'), ['{"id":"3"}', '{"id":"4"}']);

    // 3. clear() discards dangling partial buffer
    reader.clear();
    assert.deepEqual(reader.append('{"id":"5"}\n'), ['{"id":"5"}']);
  });

  it('keeps a multi-byte character split across two chunks intact', () => {
    const reader = new JsonRpcStreamReader();
    const text = '{"t":"a—b中"}';
    const bytes = Buffer.from(text + '\n', 'utf8');
    const emDash = bytes.indexOf(0xe2);
    const cjk = bytes.indexOf(0xe4);

    assert.deepEqual(reader.append(bytes.subarray(0, emDash + 1)), []);
    assert.deepEqual(reader.append(bytes.subarray(emDash + 1, cjk + 2)), []);
    assert.deepEqual(reader.append(bytes.subarray(cjk + 2)), [text]);
  });

  it('clear() drops a pending partial byte sequence', () => {
    const reader = new JsonRpcStreamReader();
    reader.append(Buffer.from([0xe2, 0x80]));
    reader.clear();

    assert.deepEqual(reader.append(Buffer.from('{"id":"1"}\n')), ['{"id":"1"}']);
  });
});
