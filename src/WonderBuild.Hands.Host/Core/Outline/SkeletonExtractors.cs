using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Hands.Host.Core.Outline;

/// <summary>Outlines of markup read from its text (core/outline/skeletonExtractors.ts in WonderBuild.Hands).</summary>
public static class SkeletonExtractors
{
    private const int MaxSceneNodes = 60;
    private const RegexOptions Options = RegexOptions.CultureInvariant;
    private const RegexOptions Scanning = RegexOptions.CultureInvariant | RegexOptions.Compiled;

    private static readonly Regex XamlRootTag = new("<(?!\\?|!--)([A-Za-z0-9_.:]+)((?:" + JsText.Space + "[^>]*)?)>", Scanning);
    private static readonly Regex XamlNamedElement = new(
        "<([A-Za-z0-9_.:]+)" + JsText.Boundary + "[^>]*?" + JsText.Space + "(?:x:Name|Name)=\"([^\"{]+)\"", Scanning);
    private static readonly Regex XamlClassAttribute = new(JsText.Boundary + "x:Class=\"([^\"]+)\"", Options);
    private static readonly Regex XamlDataTemplate = new("<DataTemplate" + JsText.Boundary + @"([\s\S]*?)>", Scanning);
    private static readonly Regex XamlControlTemplate = new("<ControlTemplate" + JsText.Boundary + @"([\s\S]*?)>", Scanning);
    private static readonly Regex XamlNamedStyle = new(
        "<Style" + JsText.Boundary + "([^>]*?" + JsText.Space + "x:Key=\"[^\"]+\"" + @"[\s\S]*?)>", Scanning);
    private static readonly Regex XType = new(@"\{x:Type" + JsText.Space + @"+([^}]+)\}", Options);

    private static readonly Regex TscnExtResource = new(@"^\[ext_resource" + JsText.Boundary + "(" + JsText.Dot + @"*)\]" + JsText.Space + @"*\z", Options);
    private static readonly Regex TscnNode = new(@"^\[node" + JsText.Boundary + "(" + JsText.Dot + @"*)\]" + JsText.Space + @"*\z", Options);
    private static readonly Regex TscnScriptProperty = new(
        "^script" + JsText.Space + "*=" + JsText.Space + @"*ExtResource\(" + JsText.Space + "*\"([^\"]+)\"" + JsText.Space + @"*\)", Options);
    private static readonly Regex TscnInstance = new(JsText.Boundary + "instance=", Options);

    private static readonly Dictionary<string, Regex> Attributes = new[] { "DataType", "x:Key", "TargetType", "id", "path", "type", "name", "parent" }
        .ToDictionary(name => name, name => new Regex(JsText.Boundary + Regex.Escape(name) + "=\"([^\"]*)\"", Options), StringComparer.Ordinal);

    /// <summary>The lines of the text, as <c>text.split('\n').length</c> counts them; at least 1.</summary>
    private static int LineOf(string text)
    {
        int lines = 1;
        foreach (char c in text)
        {
            if (c == '\n') lines++;
        }
        return lines;
    }

    /// <summary>The attribute's value in the source (<c>name="value"</c>), or null.</summary>
    private static string? Attr(string source, string name)
    {
        var match = Attributes[name].Match(source);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string? CleanType(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        var match = XType.Match(value);
        string cleaned = match.Success ? JsText.Trim(match.Groups[1].Value) : JsText.Trim(value);
        return cleaned.Length > 0 ? cleaned : null;
    }

    /// <summary>
    /// Shallow XAML skeleton: root element, code-behind class, named controls, and architectural resource
    /// templates/styles. Presentation brushes and colors are omitted.
    /// </summary>
    public static IReadOnlyList<OutlineSymbol> ExtractXamlSkeleton(string text)
    {
        var root = XamlRootTag.Match(text);
        if (!root.Success) return Array.Empty<OutlineSymbol>();

        string rootType = root.Groups[1].Value;
        var codeBehindMatch = XamlClassAttribute.Match(root.Groups[2].Value);
        string? codeBehind = codeBehindMatch.Success ? codeBehindMatch.Groups[1].Value : null;
        int total = LineOf(text);
        var children = new List<OutlineSymbol>();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var match = XamlNamedElement.Match(text); match.Success; match = match.NextMatch())
        {
            string name = $"{match.Groups[2].Value} : {match.Groups[1].Value}";
            if (seen.Add(name)) children.Add(new OutlineSymbol(name, "control", 1, 1));
        }

        for (var match = XamlDataTemplate.Match(text); match.Success; match = match.NextMatch())
        {
            string body = match.Groups[1].Value;
            string? dataType = CleanType(Attr(body, "DataType"));
            string? key = Attr(body, "x:Key");
            if (!string.IsNullOrEmpty(dataType) || !string.IsNullOrEmpty(key))
            {
                string name = !string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(dataType) ? $"{key} : {dataType}" : (dataType ?? key!);
                if (seen.Add($"template:{name}")) children.Add(new OutlineSymbol(name, "template", 1, 1));
            }
        }

        for (var match = XamlControlTemplate.Match(text); match.Success; match = match.NextMatch())
        {
            string body = match.Groups[1].Value;
            string? targetType = CleanType(Attr(body, "TargetType"));
            string? key = Attr(body, "x:Key");
            if (!string.IsNullOrEmpty(key) || (!string.IsNullOrEmpty(targetType) && !targetType.StartsWith('.')))
            {
                // As the core: an empty x:Key ("") is kept over the target type (key ?? ttype).
                string name = !string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(targetType) ? $"{key} : {targetType}" : (key ?? targetType!);
                if (seen.Add($"control-template:{name}")) children.Add(new OutlineSymbol(name, "control-template", 1, 1));
            }
        }

        for (var match = XamlNamedStyle.Match(text); match.Success; match = match.NextMatch())
        {
            string body = match.Groups[1].Value;
            string? key = Attr(body, "x:Key");
            string? targetType = CleanType(Attr(body, "TargetType"));
            if (!string.IsNullOrEmpty(key))
            {
                string name = !string.IsNullOrEmpty(targetType) ? $"{key} : {targetType}" : key;
                if (seen.Add($"style:{name}")) children.Add(new OutlineSymbol(name, "style", 1, 1));
            }
        }

        return new[]
        {
            new OutlineSymbol(codeBehind != null ? $"{rootType} : {codeBehind}" : rootType, "view", 1, total, children.Count > 0 ? children : null),
        };
    }

    /// <summary>One scene node while the scene is read: its symbol's name and children are filled in as lines come.</summary>
    private sealed class SceneNode
    {
        public SceneNode(string path, string name, string kind)
        {
            Path = path;
            Name = name;
            Kind = kind;
        }

        public string Path { get; }
        public string Name { get; set; }
        public string Kind { get; }
        public List<SceneNode>? Children { get; set; }

        public OutlineSymbol ToSymbol() => new(Name, Kind, 1, 1, Children?.Select(c => c.ToSymbol()).ToList());
    }

    /// <summary>
    /// Shallow Godot scene skeleton: node hierarchy (name + type) and attached scripts. Transforms, sub-resources, UIDs
    /// and animation data are ignored.
    /// </summary>
    public static IReadOnlyList<OutlineSymbol> ExtractTscnSkeleton(string text)
    {
        var scripts = new Dictionary<string, string>(StringComparer.Ordinal);
        var nodes = new List<SceneNode>();
        SceneNode? current = null;
        int overflow = 0;

        foreach (string rawLine in JsText.SplitLines(text))
        {
            string line = JsText.Trim(rawLine);

            var ext = TscnExtResource.Match(line);
            if (ext.Success)
            {
                string source = ext.Groups[1].Value;
                string? id = Attr(source, "id");
                string? path = Attr(source, "path");
                if (Attr(source, "type") == "Script" && !string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(path))
                {
                    scripts[id] = path;
                }
                current = null;
                continue;
            }

            var node = TscnNode.Match(line);
            if (node.Success)
            {
                current = null;
                var created = CreateSceneNode(node.Groups[1].Value, nodes.Count == 0);
                if (created == null) continue;
                if (nodes.Count >= MaxSceneNodes)
                {
                    overflow++;
                    continue;
                }
                nodes.Add(created);
                current = created;
                continue;
            }

            if (current == null) continue;
            var scriptRef = TscnScriptProperty.Match(line);
            if (scriptRef.Success && scripts.TryGetValue(scriptRef.Groups[1].Value, out string? scriptPath))
            {
                current.Name += $" [script {scriptPath}]";
            }
        }

        return AssembleScene(nodes, overflow);
    }

    private static SceneNode? CreateSceneNode(string source, bool isRoot)
    {
        string? name = Attr(source, "name");
        if (string.IsNullOrEmpty(name)) return null;

        string type = Attr(source, "type") ?? (TscnInstance.IsMatch(source) ? "instance" : "Node");
        string? parent = Attr(source, "parent");
        // As the core: a node without a parent is placed under "undefined/<name>" (found nowhere: under the root).
        string path = isRoot ? "." : (parent == "." ? name : $"{parent ?? "undefined"}/{name}");
        return new SceneNode(path, $"{name} : {type}", isRoot ? "scene" : "node");
    }

    private static IReadOnlyList<OutlineSymbol> AssembleScene(List<SceneNode> nodes, int overflow)
    {
        if (nodes.Count == 0) return Array.Empty<OutlineSymbol>();

        var byPath = new Dictionary<string, SceneNode>(StringComparer.Ordinal);
        foreach (var n in nodes) byPath[n.Path] = n;

        var root = nodes[0];
        foreach (var n in nodes.Skip(1))
        {
            int slash = n.Path.LastIndexOf('/');
            string parentPath = slash < 0 ? "." : n.Path.Substring(0, slash);
            var parent = byPath.TryGetValue(parentPath, out var found) ? found : root;
            (parent.Children ??= new List<SceneNode>()).Add(n);
        }

        if (overflow > 0)
        {
            (root.Children ??= new List<SceneNode>()).Add(new SceneNode(string.Empty, $"+{overflow} more nodes", "node"));
        }

        return new[] { root.ToSymbol() };
    }
}
