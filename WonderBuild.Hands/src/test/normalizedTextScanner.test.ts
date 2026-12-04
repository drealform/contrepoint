import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import {
  extractBaseIdentifier,
  extractParentQualifier,
  sanitizeLlmSnippet,
  normalizeLine,
  normalizeSignatureTokens,
  findNormalizedAnchorRange
} from '../core/locator/normalizedTextScanner';
import { createMockSnapshot } from './mockDocument';

describe('normalizedTextScanner - Identifier & Qualifier Extraction', () => {
  const baseIdentifierCases = [
    {
      name: 'complex C# signature with generics and modifiers',
      input: 'public async Task<List<Dictionary<string, int>>> ProcessTransactionsAsync<T>(int id, CancellationToken ct)',
      expected: 'processtransactionsasync'
    },
    {
      name: 'TypeScript exported function',
      input: 'export async function calculateOrderTotal(items: CartItem[]): Promise<number> {',
      expected: 'calculateordertotal'
    },
    {
      name: 'class with inheritance and interfaces',
      input: 'public sealed class OrderProcessorService<T> : BaseService, IOrderProcessor',
      expected: 'orderprocessorservice'
    },
    {
      name: 'comma-separated hallucinations',
      input: 'ProcessPayment, ValidatePaymentMethod',
      expected: 'processpayment'
    },
    {
      name: 'terminal identifier from fully qualified dot-notation',
      input: 'WonderBuild.Core.Services.PaymentGateway.AuthorizeTransaction',
      expected: 'authorizetransaction'
    }
  ];

  for (const tc of baseIdentifierCases) {
    it(`extracts base identifier from ${tc.name}`, () => {
      assert.equal(extractBaseIdentifier(tc.input), tc.expected);
    });
  }

  it('extracts parent class qualifier from dot-qualified symbol and returns undefined for bare symbols', () => {
    assert.equal(extractParentQualifier('OrderService.ProcessPayment'), 'orderservice');
    assert.equal(extractParentQualifier('Company.App.Domain.InvoiceAggregator.CalculateTax(decimal rate)'), 'invoiceaggregator');
    assert.equal(extractParentQualifier('CalculateTax'), undefined);
  });
});

describe('normalizedTextScanner - LLM Snippet Sanitization', () => {
  it('strips markdown code blocks, normalizes CRLF, and heals doubled XML quotes', () => {
    const markdown = '```csharp\r\npublic void DoWork()\r\n{\r\n    Console.WriteLine(42);\r\n}\r\n```';
    assert.equal(sanitizeLlmSnippet(markdown), 'public void DoWork()\n{\n    Console.WriteLine(42);\n}');

    const xaml = '<ComboBox FontSize=""11"" Height=""26"" IsEnabled=""{Binding CanSendPrompt}"" />';
    assert.equal(sanitizeLlmSnippet(xaml), '<ComboBox FontSize="11" Height="26" IsEnabled="{Binding CanSendPrompt}" />');
  });
});

describe('normalizedTextScanner - Anchor Matching & Signature Tokens', () => {
  it('normalizes lines collapsing whitespace and compresses signature tokens', () => {
    const line = '   public    static   void    Main( string[]  args )  ';
    assert.equal(normalizeLine(line), 'public static void Main( string[] args )');

    const sig = 'public void Run ( int a , string b ) ;';
    assert.equal(normalizeSignatureTokens(sig), 'public void run(int a,string b);');
  });

  const anchorCases: { name: string; lines: string[]; anchor: string; expected: { start: number; end?: number } | null }[] = [
    {
      name: 'different indentation',
      lines: ['class Service {', '    public execute(): void {', '        const x = 10;', '        doSomething(x);', '    }', '}'],
      anchor: '  const x = 10;\n  doSomething(x);',
      expected: { start: 2, end: 3 }
    },
    {
      name: 'CRLF document, LF anchor',
      lines: ['function run() {\r', '    const ready = true;\r', '    return ready;\r', '}'],
      anchor: 'const ready = true;\nreturn ready;',
      expected: { start: 1, end: 2 }
    },
    {
      name: 'blank line between anchor lines',
      lines: ['function test() {', '    stepOne();', '', '    stepTwo();', '}'],
      anchor: 'stepOne();\nstepTwo();',
      expected: { start: 1, end: 3 }
    },
    {
      name: 'missing anchor',
      lines: ['function test() {', '    stepOne();', '}'],
      anchor: 'const missing = 4;',
      expected: null
    },
    {
      name: 'anchor without the trailing open brace',
      lines: ['namespace App;', '', 'public class Worker', '{', '    public void ExecuteJob(int jobId)', '    {', '        LogJob(jobId);', '    }', '}'],
      anchor: 'public void ExecuteJob(int jobId)',
      expected: { start: 4 }
    },
    {
      name: 'expanded multi-line attributes vs a compact anchor (full span)',
      lines: [
        '<!-- Start block -->',
        '<Widget Height="100"',
        '        Width="200"',
        '        IsEnabled="True"',
        '        Title="Test">',
        '    <Child Tag="One"/>',
        '    <Child Tag="Two"/>',
        '</Widget>',
        '<!-- Other stuff -->'
      ],
      anchor: ['<!-- Start block -->', '<Widget Height="100" IsEnabled="True" Title="Test" Width="200">', '</Widget>'].join('\n'),
      expected: { start: 0, end: 7 }
    }
  ];

  for (const tc of anchorCases) {
    it(`findNormalizedAnchorRange: ${tc.name}`, () => {
      const doc = createMockSnapshot(tc.lines.join('\n'));
      const match = findNormalizedAnchorRange(doc, tc.anchor, 0, doc.lineCount - 1);

      if (tc.expected === null) {
        assert.equal(match, null);
        return;
      }
      assert.ok(match);
      assert.equal(match.startPos.line, tc.expected.start);
      assert.equal(match.startPos.character, 0);
      if (tc.expected.end !== undefined) {
        assert.equal(match.endPos.line, tc.expected.end);
      }
    });
  }
});
