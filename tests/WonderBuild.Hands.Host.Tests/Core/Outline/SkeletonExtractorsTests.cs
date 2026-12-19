using WonderBuild.Hands.Host.Core.Outline;

namespace WonderBuild.Hands.Host.Tests.Core.Outline;

/// <summary>XAML and Godot scene skeletons (skeletonExtractors.test.ts in WonderBuild.Hands).</summary>
public sealed class SkeletonExtractorsTests
{
    [Fact]
    public void ExtractsRootCodeBehindClassAndNamedControls()
    {
        const string xaml = """
            <?xml version="1.0"?>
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
            </UserControl>
            """;

        var view = SkeletonExtractors.ExtractXamlSkeleton(xaml)[0];

        Assert.Equal("view", view.Kind);
        Assert.Equal("UserControl : App.Views.PromptBarView", view.Name);
        Assert.Equal(new[] { "PromptInputBox : TextBox", "ExecuteButton : Button" }, view.Children!.Select(c => c.Name));
    }

    [Fact]
    public void ExtractsArchitecturalTemplatesAndNamedStylesWhileOmittingPresentationBrushesAndColors()
    {
        const string xaml = """
            <ResourceDictionary xmlns="a" xmlns:x="b">
              <Style x:Key="CelestialButton" TargetType="Button"/>
              <DataTemplate DataType="{x:Type vm:TaskTabViewModel}"/>
              <ControlTemplate x:Key="DarkComboBox" TargetType="ComboBox"/>
              <SolidColorBrush x:Key="Accent" Color="#fff"/>
              <Color x:Key="TextPrimaryColor">#FFFFFF</Color>
            </ResourceDictionary>
            """;

        var view = SkeletonExtractors.ExtractXamlSkeleton(xaml)[0];

        Assert.Equal("ResourceDictionary", view.Name);
        Assert.Equal(new[]
        {
            "template:vm:TaskTabViewModel",
            "control-template:DarkComboBox : ComboBox",
            "style:CelestialButton : Button",
        }, view.Children!.Select(c => $"{c.Kind}:{c.Name}"));

        // Resource dictionary with only brushes/colors returns no children
        var brushOnly = SkeletonExtractors.ExtractXamlSkeleton("<ResourceDictionary xmlns=\"a\"><SolidColorBrush x:Key=\"B\" Color=\"#000\"/></ResourceDictionary>")[0];
        Assert.Null(brushOnly.Children);
    }

    [Fact]
    public void ReturnsEmptyArrayForInvalidOrNonRootMarkup()
    {
        Assert.Empty(SkeletonExtractors.ExtractXamlSkeleton("plain text"));
    }

    [Fact]
    public void BuildsTheNodeHierarchyWithAttachedScriptsAndHandlesNonNodeText()
    {
        const string tscn = """
            [gd_scene load_steps=3 format=3 uid="uid://abc"]

            [ext_resource type="Script" path="res://Views/PromptBarViewNode.cs" id="1_xyz"]
            [ext_resource type="Texture2D" path="res://icon.png" id="2_tex"]

            [node name="PromptBar" type="Control"]
            layout_mode = 3
            script = ExtResource("1_xyz")

            [node name="Row" type="HBoxContainer" parent="."]

            [node name="StatusLabel" type="Label" parent="Row"]
            text = "hi"

            [node name="Child" parent="." instance=ExtResource("2_tex")]

            """;

        var root = SkeletonExtractors.ExtractTscnSkeleton(tscn)[0];

        Assert.Equal("scene", root.Kind);
        Assert.Equal("PromptBar : Control [script res://Views/PromptBarViewNode.cs]", root.Name);
        Assert.Equal(new[] { "Row : HBoxContainer", "Child : instance" }, root.Children!.Select(c => c.Name));
        Assert.Equal(new[] { "StatusLabel : Label" }, root.Children![0].Children!.Select(c => c.Name));

        Assert.Empty(SkeletonExtractors.ExtractTscnSkeleton("[gd_resource type=\"Theme\"]"));
    }
}
