import './setup';
import { describe, it, beforeEach } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import { locateMarkupElement, markupTagBalance } from '../core/locator/markupLocator';
import { locateSymbolAstRange } from '../locator/vscodeLocator';
import { verifyPostEditIntegrity } from '../core/astVerifier';
import { createMockDocument } from './mockDocument';
import { snapshotOf } from '../adapters/vscodeAdapter';
import { stubCommands } from './stubs';

const xaml = [
  '<ResourceDictionary xmlns:graph="clr-namespace:Graph">',              // 0
  '    <DataTemplate DataType="{x:Type graph:PlanRootVertex}">',          // 1
  '        <StackPanel>',                                                 // 2
  '            <Button Content="Run" Command="{Binding Run}"/>',          // 3
  '            <Button Content="Stop">',                                  // 4
  '                <Button.ToolTip>Stops when a &gt; b</Button.ToolTip>', // 5
  '            </Button>',                                                // 6
  '        </StackPanel>',                                                // 7
  '    </DataTemplate>',                                                  // 8
  '    <!-- <DataTemplate DataType="{x:Type graph:Other}"> -->',          // 9
  '    <DataTemplate DataType="{x:Type graph:LeafVertex}">',              // 10
  '        <Button Content="Open"/>',                                     // 11
  '    </DataTemplate>',                                                  // 12
  '</ResourceDictionary>'                                                 // 13
].join('\n');

const doc = () => createMockDocument(xaml, '/Views/Graph.xaml', 'xml');
const lines = (r: { range?: { start: { line: number }; end: { line: number } } }) => [r.range?.start.line, r.range?.end.line];

describe('markupLocator.locateMarkupElement', () => {
  it("finds the element by the replacement's own opening tag and ends at the matching close", () => {
    const replacement = '<DataTemplate DataType="{x:Type graph:PlanRootVertex}">\n    <TextBlock Text="Root"/>\n</DataTemplate>';
    assert.deepEqual(lines(locateMarkupElement(snapshotOf(doc()), 'DataTemplate', undefined, replacement)), [1, 8]);
  });

  it('tracks nesting of the same tag name, ignoring Button.ToolTip and self-closing Buttons', () => {
    const replacement = '<Button Content="Stop">\n    <Button.ToolTip>Halts</Button.ToolTip>\n</Button>';
    const located = locateMarkupElement(snapshotOf(doc()), 'Button', undefined, replacement);
    assert.deepEqual(lines(located), [4, 6]);
    assert.equal(located.range?.end.character, '            </Button>'.length);
  });

  it('falls back to the nearest same-name tag above a unique anchor when the opening tag matches several lines', () => {
    const located = locateMarkupElement(snapshotOf(doc()), 'Button', '<Button Content="Open"/>', '<Button Content="Open" IsDefault="True"/>');
    assert.deepEqual(lines(located), [11, 11]);
  });

  it('widens the element to a unique anchor that starts with a comment above the tag (surgical replace)', () => {
    const commented = createMockDocument(
      ['<Grid>', '    <!-- Pill -->', '    <Border Padding="4">', '        <TextBlock Text="A"/>', '    </Border>', '</Grid>'].join('\n'),
      '/Pill.xaml', 'xml');
    const located = locateMarkupElement(snapshotOf(commented), 'Border', '<!-- Pill -->\n    <Border Padding="4">\n        <TextBlock Text="A"/>');
    assert.deepEqual(lines(located), [1, 4]);
  });

  it('locates a partial edit named by a binding or x:Name through its unique anchor', () => {
    const located = locateMarkupElement(snapshotOf(doc()), 'Run', '<Button Content="Run" Command="{Binding Run}"/>');
    assert.deepEqual(lines(located), [3, 3]);
  });

  it('refuses when nothing singles out one element', () => {
    const cases: [name: string, target: string, anchor?: string, replacement?: string][] = [
      ['neither the opening tag nor the anchor is unique', 'DataTemplate', '</DataTemplate>', '<DataTemplate>\n</DataTemplate>'],
      ['the target is not an element name', '{x:Type graph:PlanRootVertex}'],
      ['anchor-only fallback is not used for a whole-element replacement', 'Run', '<Button Content="Run" Command="{Binding Run}"/>', '<Grid/>'],
      ['anchor-only fallback is not used for an ambiguous anchor', 'Run', '</DataTemplate>']
    ];
    for (const [name, target, anchor, replacement] of cases) {
      assert.equal(locateMarkupElement(snapshotOf(doc()), target, anchor, replacement).range, undefined, name);
    }
  });
});

describe('symbolLocator markup fallback', () => {
  beforeEach(() => stubCommands(() => []));

  it('resolves a whole XAML element as MARKUP when the language server has no symbols', async () => {
    const replacement = '<DataTemplate DataType="{x:Type graph:LeafVertex}">\n    <Button Content="Open" IsDefault="True"/>\n</DataTemplate>';
    const result = await locateSymbolAstRange(doc(), 'DataTemplate', 0, undefined, replacement);
    assert.equal(result.source, 'MARKUP');
    assert.deepEqual(lines(result), [10, 12]);
  });
});

describe('markup tag balance', () => {
  it('counts unclosed elements, skipping self-closing tags, comments, void elements and > inside attributes', () => {
    assert.equal(markupTagBalance(xaml), 0);
    assert.equal(markupTagBalance('<Grid Tag="a > b"><Button/><!-- <Grid> --><br></Grid>'), 0);
    assert.equal(markupTagBalance('<Grid><StackPanel></Grid>'), 1);
  });

  it('rejects an edit that leaves an element unclosed', () => {
    const after = xaml.replace('            </Button>\n', '');
    const result = verifyPostEditIntegrity({
      languageId: 'xml', beforeText: xaml, afterText: after, beforeSymbols: [], afterSymbols: [], targetSymbol: 'Button', action: 'ReplaceBlock'
    });
    assert.equal(result.valid, false);
    assert.match(result.reason ?? '', /unclosed/);
  });
});
