import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import { buildAdditionLineReplacement, computeAdditionInsertPosition } from '../core/editPlan';
import { createMockSnapshot } from './mockDocument';

describe('computeAdditionInsertPosition (AST & language-agnostic InsertBefore)', () => {
  it('an anchor on the class declaration line inserts before the class, above its attributes', () => {
    const doc = createMockSnapshot(
      [
        'namespace Demo;',
        '',
        '[GenViewModel]',
        'public sealed partial class PlanRootVertex : StagingVertexBase',
        '{',
        '    [GenProp]',
        '    [AlsoNotify(nameof(WarningBadgeText))]',
        '    private bool _hasIncompleteContext;',
        '}'
      ].join('\n')
    );

    const containerSymbol: vscode.DocumentSymbol = {
      name: 'PlanRootVertex',
      detail: '',
      kind: vscode.SymbolKind.Class,
      range: new vscode.Range(3, 0, 8, 1),
      selectionRange: new vscode.Range(3, 28, 3, 42),
      children: [
        {
          name: '_hasIncompleteContext',
          detail: '',
          kind: vscode.SymbolKind.Field,
          range: new vscode.Range(7, 4, 7, 39),
          selectionRange: new vscode.Range(7, 17, 7, 38),
          children: []
        }
      ]
    };

    const pos = computeAdditionInsertPosition(doc, new vscode.Range(3, 0, 3, 62), true, vscode.SymbolKind.Class, containerSymbol);

    // Before the anchor, which stays: line 2 (above [GenViewModel]), never inside the class body, with the class's indent
    assert.equal(pos.insertLine, 2);
    assert.equal(pos.indentLine, 3);
    assert.equal(pos.isAtOrPastEof, false);
  });

  it('adds a container-level member as the first member when there is no anchor', () => {
    const doc = createMockSnapshot(
      [
        'public class Service',
        '{',
        '    /// <summary>Existing.</summary>',
        '    private int _count;',
        '}'
      ].join('\n')
    );
    const classSymbol: vscode.DocumentSymbol = {
      name: 'Service',
      detail: '',
      kind: vscode.SymbolKind.Class,
      range: new vscode.Range(0, 0, 4, 1),
      selectionRange: new vscode.Range(0, 13, 0, 20),
      children: [
        {
          name: '_count',
          detail: '',
          kind: vscode.SymbolKind.Field,
          range: new vscode.Range(3, 4, 3, 23),
          selectionRange: new vscode.Range(3, 16, 3, 22),
          children: []
        }
      ]
    };

    const pos = computeAdditionInsertPosition(doc, new vscode.Range(0, 0, 4, 1), false, vscode.SymbolKind.Class, classSymbol);

    assert.equal(pos.insertLine, 2); // above the member's doc comment, inside the class
    assert.equal(pos.indentLine, 3);
  });

  it('gives code inserted before a file-scoped class closing brace its members indentation', () => {
    const doc = createMockSnapshot(
      [
        'namespace Demo;',
        '',
        'public sealed class FormatterTests',
        '{',
        '    [Fact]',
        '    public void Existing() { }',
        '}'
      ].join('\n')
    );
    const classSymbol: vscode.DocumentSymbol = {
      name: 'FormatterTests',
      detail: '',
      kind: vscode.SymbolKind.Class,
      range: new vscode.Range(2, 0, 6, 1),
      selectionRange: new vscode.Range(2, 20, 2, 34),
      children: [
        {
          name: 'Existing',
          detail: '',
          kind: vscode.SymbolKind.Method,
          range: new vscode.Range(4, 4, 5, 30),
          selectionRange: new vscode.Range(5, 16, 5, 24),
          children: []
        }
      ]
    };

    const pos = computeAdditionInsertPosition(doc, new vscode.Range(6, 0, 6, 1), true, vscode.SymbolKind.Class, classSymbol);

    assert.equal(pos.insertLine, 6);
    assert.equal(pos.indentLine, 4);
  });

  it('inserts before XAML closing tag and Godot .tscn node header without splitting attributes', () => {
    const xamlDoc = createMockSnapshot(
      [
        '<StackPanel>',
        '    <TextBlock Text="Existing" />',
        '</StackPanel>'
      ].join('\n')
    );
    const xamlPos = computeAdditionInsertPosition(
      xamlDoc,
      new vscode.Range(2, 0, 2, 13),
      true
    );
    assert.equal(xamlPos.insertLine, 2);
    assert.equal(xamlPos.isAtOrPastEof, false);

    const tscnDoc = createMockSnapshot(
      [
        '[node name="Root" type="Control"]',
        '',
        '[node name="Player" type="Node2D" parent="."]',
        'position = Vector2(10, 20)'
      ].join('\n')
    );
    const tscnPos = computeAdditionInsertPosition(
      tscnDoc,
      new vscode.Range(2, 0, 2, 45),
      true
    );
    assert.equal(tscnPos.insertLine, 2);
    assert.equal(tscnPos.isAtOrPastEof, false);
  });

  it('buildAdditionLineReplacement selects full existing line and stages aligned insertion + existing line for uniform Ctrl+V and DirectApply', () => {
    const csharpDoc = createMockSnapshot(
      [
        'public class Service',
        '{',
        '    [Fact]',
        '    public void ExistingMethod()',
        '    {',
        '    }',
        '}'
      ].join('\n')
    );

    const insertPos = computeAdditionInsertPosition(
      csharpDoc,
      new vscode.Range(3, 4, 3, 32),
      true
    );
    assert.equal(insertPos.insertLine, 2); // walks up above [Fact]
    assert.equal(insertPos.indentLine, 3);

    const replacement = buildAdditionLineReplacement(
      csharpDoc,
      insertPos,
      'public void NewMethod()\n{\n    DoWork();\n}'
    );

    // Selects line 2 ('    [Fact]') from col 0 to end of line
    assert.equal(replacement.range.start.line, 2);
    assert.equal(replacement.range.start.character, 0);
    assert.equal(replacement.range.end.line, 2);
    assert.equal(replacement.range.end.character, '    [Fact]'.length);

    assert.equal(
      replacement.payload,
      [
        '    public void NewMethod()',
        '    {',
        '        DoWork();',
        '    }',
        '',
        '    [Fact]'
      ].join('\n')
    );
  });

  it('buildAdditionLineReplacement indents child element 1 level deeper when inserting before a XAML closing tag', () => {
    const xamlDoc = createMockSnapshot(
      [
        '<UserControl>',
        '    <StackPanel>',
        '        <TextBlock Text="First" />',
        '    </StackPanel>',
        '</UserControl>'
      ].join('\n')
    );

    const insertPos = computeAdditionInsertPosition(
      xamlDoc,
      new vscode.Range(3, 4, 3, 17),
      true
    );
    const replacement = buildAdditionLineReplacement(
      xamlDoc,
      insertPos,
      '<Button Content="Added" />'
    );

    assert.equal(replacement.range.start.line, 3);
    assert.equal(replacement.range.start.character, 0);
    assert.equal(replacement.range.end.line, 3);
    assert.equal(replacement.range.end.character, '    </StackPanel>'.length);
    assert.equal(
      replacement.payload,
      '        <Button Content="Added" />\n    </StackPanel>'
    );
  });
});
