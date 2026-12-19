import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { extractTscnSkeleton, extractXamlSkeleton } from '../core/outline/skeletonExtractors';

describe('extractXamlSkeleton', () => {
  it('extracts root, code-behind class and named controls', () => {
    const xaml = `<?xml version="1.0"?>
<!-- header -->
<UserControl x:Class="App.Views.PromptBarView"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Margin="0,8,0,0">
    <TextBox x:Name="PromptInputBox" Width="200"/>
    <Button
        Name="ExecuteButton" Content="Go"/>
    <Setter Property="Name" Value="x"/>
  </Grid>
</UserControl>`;

    const [view] = extractXamlSkeleton(xaml);

    assert.equal(view.kind, 'view');
    assert.equal(view.name, 'UserControl : App.Views.PromptBarView');
    assert.deepEqual(view.children?.map(c => c.name), ['PromptInputBox : TextBox', 'ExecuteButton : Button']);
  });

  it('extracts architectural templates and named styles while omitting presentation brushes and colors', () => {
    const xaml = `<ResourceDictionary xmlns="a" xmlns:x="b">
  <Style x:Key="CelestialButton" TargetType="Button"/>
  <DataTemplate DataType="{x:Type vm:TaskTabViewModel}"/>
  <ControlTemplate x:Key="DarkComboBox" TargetType="ComboBox"/>
  <SolidColorBrush x:Key="Accent" Color="#fff"/>
  <Color x:Key="TextPrimaryColor">#FFFFFF</Color>
</ResourceDictionary>`;

    const [view] = extractXamlSkeleton(xaml);

    assert.equal(view.name, 'ResourceDictionary');
    assert.deepEqual(view.children?.map(c => `${c.kind}:${c.name}`), [
      'template:vm:TaskTabViewModel',
      'control-template:DarkComboBox : ComboBox',
      'style:CelestialButton : Button'
    ]);

    // Resource dictionary with only brushes/colors returns no children
    const [brushOnly] = extractXamlSkeleton(`<ResourceDictionary xmlns="a"><SolidColorBrush x:Key="B" Color="#000"/></ResourceDictionary>`);
    assert.equal(brushOnly.children, undefined);
  });

  it('returns empty array for invalid or non-root markup', () => {
    assert.deepEqual(extractXamlSkeleton('plain text'), []);
  });
});

describe('extractTscnSkeleton', () => {
  it('builds the node hierarchy with attached scripts and handles non-node text', () => {
    const tscn = `[gd_scene load_steps=3 format=3 uid="uid://abc"]

[ext_resource type="Script" path="res://Views/PromptBarViewNode.cs" id="1_xyz"]
[ext_resource type="Texture2D" path="res://icon.png" id="2_tex"]

[node name="PromptBar" type="Control"]
layout_mode = 3
script = ExtResource("1_xyz")

[node name="Row" type="HBoxContainer" parent="."]

[node name="StatusLabel" type="Label" parent="Row"]
text = "hi"

[node name="Child" parent="." instance=ExtResource("2_tex")]
`;

    const [root] = extractTscnSkeleton(tscn);

    assert.equal(root.kind, 'scene');
    assert.equal(root.name, 'PromptBar : Control [script res://Views/PromptBarViewNode.cs]');
    assert.deepEqual(root.children?.map(c => c.name), ['Row : HBoxContainer', 'Child : instance']);
    assert.deepEqual(root.children?.[0].children?.map(c => c.name), ['StatusLabel : Label']);

    assert.deepEqual(extractTscnSkeleton('[gd_resource type="Theme"]'), []);
  });
});
