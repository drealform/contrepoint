using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace WonderBuild.Architecture.Level0;

/// <summary>
/// Which C# projects can use which, from their <c>&lt;ProjectReference&gt;</c>s (read from disk, followed transitively, as
/// SDK projects pass them on). Level 0 matches type names, so a name declared in one project and used in another that
/// cannot reference it (a Godot scene named after a WPF view, a framework type sharing a workspace type's name) would
/// otherwise draw a dependency that cannot exist.
/// <para>
/// INVARIANT: an edge is ruled out only when both ends are C# projects whose references are fully known and the target
/// is not among the source's. Anything unclear answers "can see": a project with several or no .csproj, a project file
/// that does not parse, imports other files, names a reference through an MSBuild property or wildcard, or references a
/// compiled .dll; a Directory.Build.props/.targets that adds references or imports others; a reference to a project whose
/// own references are unknown. A NuGet package named like the target project counts as referencing it, one a
/// Directory.Build.props/.targets adds included.
/// </para>
/// </summary>
public sealed class ArchProjectVisibility
{
    /// <summary>The file-system questions the visibility asks; replaceable for tests.</summary>
    public interface IProjectFiles
    {
        /// <summary>The full paths of the .csproj files directly in <paramref name="fullDirectory"/> (none when it is missing).</summary>
        IReadOnlyList<string> ProjectFilesIn(string fullDirectory);

        /// <summary>The text of <paramref name="fullPath"/>, or null when it is missing or unreadable.</summary>
        string? ReadText(string fullPath);
    }

    /// <summary>Reads the disk.</summary>
    public sealed class FileSystem : IProjectFiles
    {
        public static FileSystem Instance { get; } = new();

        public IReadOnlyList<string> ProjectFilesIn(string fullDirectory)
        {
            try
            {
                return Directory.Exists(fullDirectory)
                    ? Directory.EnumerateFiles(fullDirectory, "*.csproj").Select(Normalize).ToList()
                    : Array.Empty<string>();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
            {
                return Array.Empty<string>();
            }
        }

        public string? ReadText(string fullPath)
        {
            try
            {
                return File.Exists(fullPath) ? File.ReadAllText(fullPath) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
            {
                return null;
            }
        }
    }

    /// <summary>Every project sees every other (nothing known).</summary>
    public static ArchProjectVisibility All { get; } = new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), _ => null);

    private readonly Dictionary<string, string> _projectOfRoot;
    private readonly Func<string, Closure?> _closureOf;

    private sealed record Closure(HashSet<string> Projects, HashSet<string> Packages);

    private ArchProjectVisibility(Dictionary<string, string> projectOfRoot, Func<string, Closure?> closureOf)
    {
        _projectOfRoot = projectOfRoot;
        _closureOf = closureOf;
    }

    /// <summary>
    /// False only when <paramref name="sourceRoot"/> provably cannot use <paramref name="targetRoot"/> (both project root
    /// paths as the map names them); true otherwise.
    /// </summary>
    public bool CanSee(string sourceRoot, string targetRoot)
    {
        if (!_projectOfRoot.TryGetValue(sourceRoot, out var source) || !_projectOfRoot.TryGetValue(targetRoot, out var target)) return true;
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) return true;
        if (_closureOf(source) is not { } closure) return true;
        return closure.Projects.Contains(target) || closure.Packages.Contains(Path.GetFileNameWithoutExtension(target));
    }

    /// <summary>
    /// The visibility of the project roots <paramref name="rootPaths"/> (relative to one of <paramref name="workspaceRoots"/>,
    /// as the Level 0 builder names them). A root found under no workspace root, or under several, is unknown.
    /// </summary>
    public static ArchProjectVisibility From(IEnumerable<string> rootPaths, IEnumerable<string> workspaceRoots, IProjectFiles files)
    {
        ArgumentNullException.ThrowIfNull(rootPaths);
        ArgumentNullException.ThrowIfNull(workspaceRoots);
        ArgumentNullException.ThrowIfNull(files);
        var fullRoots = workspaceRoots.Where(r => !string.IsNullOrWhiteSpace(r)).Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var projectOfRoot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in rootPaths.Where(r => r != null).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string rel = root.Replace('\\', '/').Trim('/');
            var found = fullRoots
                .Select(full => rel.Length == 0 || rel == "." ? full : $"{full}/{rel}")
                .Select(files.ProjectFilesIn)
                .Where(p => p.Count > 0)
                .ToList();
            // One workspace root holding exactly one .csproj there.
            if (found.Count == 1 && found[0].Count == 1) projectOfRoot[root] = Normalize(found[0][0]);
        }
        if (projectOfRoot.Count < 2) return All;

        var reader = new Reader(files);
        return new ArchProjectVisibility(projectOfRoot, reader.ClosureOf);
    }

    /// <summary>Parses project files and their closures once each, memoized.</summary>
    private sealed class Reader(IProjectFiles files)
    {
        private readonly Dictionary<string, Direct?> _direct = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Closure?> _closures = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<string>?> _buildFilePackages = new(StringComparer.OrdinalIgnoreCase);

        private sealed record Direct(List<string> Projects, List<string> Packages);

        public Closure? ClosureOf(string project)
        {
            if (_closures.TryGetValue(project, out var known)) return known;
            var projects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var packages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<string>();
            stack.Push(project);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { project };
            Closure? result = new(projects, packages);
            while (stack.Count > 0)
            {
                if (DirectOf(stack.Pop()) is not { } direct)
                {
                    result = null;
                    break;
                }
                packages.UnionWith(direct.Packages);
                foreach (string reference in direct.Projects)
                {
                    projects.Add(reference);
                    if (seen.Add(reference)) stack.Push(reference);
                }
            }
            return _closures[project] = result;
        }

        private Direct? DirectOf(string project)
        {
            if (_direct.TryGetValue(project, out var known)) return known;
            return _direct[project] = Parse(project);
        }

        private Direct? Parse(string project)
        {
            string? text = files.ReadText(project);
            if (text == null) return null;
            XDocument doc;
            try
            {
                doc = XDocument.Parse(text);
            }
            catch (System.Xml.XmlException)
            {
                return null;
            }
            string dir = Path.GetDirectoryName(project)?.Replace('\\', '/') ?? string.Empty;
            if (BuildFilePackages(dir) is not { } sharedPackages) return null;

            var elements = doc.Descendants().ToList();
            // Another file may add references; a compiled .dll may be another project's output.
            if (elements.Any(e => e.Name.LocalName == "Import")) return null;
            if (elements.Any(e => e.Name.LocalName == "Reference" &&
                                  (e.Elements().Any(c => c.Name.LocalName == "HintPath") ||
                                   ((string?)e.Attribute("Include"))?.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) == true)))
            {
                return null;
            }

            var projects = new List<string>();
            foreach (var reference in elements.Where(e => e.Name.LocalName == "ProjectReference"))
            {
                string? include = (string?)reference.Attribute("Include");
                if (string.IsNullOrWhiteSpace(include) || include.Contains("$(", StringComparison.Ordinal) ||
                    include.Contains("@(", StringComparison.Ordinal) || include.Contains('*'))
                {
                    return null;
                }
                try
                {
                    projects.Add(Normalize(Path.Combine(dir, include.Replace('\\', '/'))));
                }
                catch (ArgumentException)
                {
                    return null;
                }
            }
            var packages = PackagesOf(elements);
            packages.AddRange(sharedPackages);
            return new Direct(projects, packages);
        }

        private static List<string> PackagesOf(IEnumerable<XElement> elements) => elements
            .Where(e => e.Name.LocalName == "PackageReference")
            .Select(e => (string?)e.Attribute("Include") ?? (string?)e.Attribute("Update"))
            .OfType<string>()
            .ToList();

        /// <summary>
        /// The packages the nearest Directory.Build.props and Directory.Build.targets above <paramref name="dir"/> add to
        /// every project under it (MSBuild reads only the nearest of each); null when one adds a project or .dll reference,
        /// imports another file or does not parse.
        /// </summary>
        private List<string>? BuildFilePackages(string dir)
        {
            if (_buildFilePackages.TryGetValue(dir, out var known)) return known;
            List<string>? packages = new();
            foreach (string name in new[] { "Directory.Build.props", "Directory.Build.targets" })
            {
                for (string? current = dir; !string.IsNullOrEmpty(current); current = Parent(current))
                {
                    if (files.ReadText($"{current}/{name}") is not { } text) continue;
                    if (packages != null &&
                        (text.Contains("ProjectReference", StringComparison.OrdinalIgnoreCase) ||
                         text.Contains("<Import", StringComparison.OrdinalIgnoreCase) ||
                         text.Contains("<Reference", StringComparison.OrdinalIgnoreCase)))
                    {
                        packages = null;
                    }
                    if (packages != null && text.Contains("PackageReference", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            packages.AddRange(PackagesOf(XDocument.Parse(text).Descendants()));
                        }
                        catch (System.Xml.XmlException)
                        {
                            packages = null;
                        }
                    }
                    break;
                }
            }
            return _buildFilePackages[dir] = packages;
        }

        private static string? Parent(string dir)
        {
            int slash = dir.TrimEnd('/').LastIndexOf('/');
            return slash > 0 ? dir[..slash] : null;
        }
    }

    private static string Normalize(string path) => Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/');
}
