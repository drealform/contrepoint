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
      'tag continuation lines copied from the first token keep their file indentation',
      '<TextBlock Text="{Binding Count}"\n                           FontSize="11"\n                           Foreground="White"/>', '                ', false,
      '                <TextBlock Text="{Binding Count}"\n                           FontSize="11"\n                           Foreground="White"/>'
    ],
    ['call continuation lines copied from the first token keep their file indentation', 'Run(first,\n            second);', '        ', false, '        Run(first,\n            second);'],
    ['tab target indentation with a nested block', 'if (c) {\n    nested();\n}', '\t', false, '\tif (c) {\n\t\tnested();\n\t}']
  ];

  for (const [label, code, indent, isNew, expected] of cases) {
    it(label, () => {
      assert.equal(alignIndentation(code, indent, isNew), expected);
    });
  }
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
});
