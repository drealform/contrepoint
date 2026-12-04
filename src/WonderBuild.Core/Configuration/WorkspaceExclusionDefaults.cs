using System.Collections.Generic;

namespace WonderBuild.Core.Configuration;

public static class WorkspaceExclusionDefaults
{
    public static readonly IReadOnlyList<string> DefaultPatterns = new[]
    {
        "**/bin/**",
        "**/obj/**",
        "**/out/**",
        "**/node_modules/**",
        "**/.git/**",
        "**/.vs/**",
        "**/.vscode/**",
        "**/dist/**",
        "**/build/**",
        "**/.godot/**",
        "**/tests/**",
        "**/test/**",
        "**/*.min.js",
        "**/*.min.css",
        "**/*bundle*.js",
        "**/app.js",
        "**/vendor*.js",
        "**/*.test.*",
        "**/*.spec.*",
        "**/GlobalUsings.cs",
        "**/AssemblyInfo.cs"
    };

    public static List<string> CreateDefaultList() => new(DefaultPatterns);
}
