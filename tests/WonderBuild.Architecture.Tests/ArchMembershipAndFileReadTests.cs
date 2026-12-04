using System;
using System.Collections.Generic;
using System.IO;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Core.Ipc;
using Xunit;

namespace WonderBuild.Architecture.Tests;

/// <summary>Membership while the editor is still indexing, and reading anchored files from any workspace root.</summary>
public class ArchMembershipAndFileReadTests
{
    [Fact]
    public void A_mapped_subsystem_kept_while_the_editor_indexes_still_owns_new_files_in_its_folder()
    {
        var existing = new WorkspaceArchitectureRecord("ws", null, new[]
        {
            new ArchSubsystemNode("sub:gen", "Generators", "s", new[] { "src/Gen/**" }, "src/Gen",
                Level1Graph: new ArchLevel1Graph("sub:gen", new[] { new ArchStepNode("step:make", "sub:gen", "Make", "m") }, Array.Empty<ArchStepEdge>()))
        }, Array.Empty<ArchSubsystemEdge>());
        // The editor has not listed src/Gen yet.
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 10) })
        });

        var record = new DeterministicLevel0Builder().Build("ws", map, existing);

        Assert.Contains(record.Subsystems, s => s.Id == "sub:gen");
        Assert.Equal("sub:gen", ArchSubsystemMembership.For(record, map).OwnerOf("src/Gen/NewGenerator.cs"));
    }

    [Fact]
    public void A_file_under_a_second_workspace_root_is_read()
    {
        string first = Directory.CreateTempSubdirectory("arch-root1-").FullName;
        string second = Directory.CreateTempSubdirectory("arch-root2-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(second, "lib"));
            File.WriteAllText(Path.Combine(second, "lib", "Tool.cs"), "class Tool { }");

            string? text = ArchAnchorFactory.ReadFileTextCached(
                "lib/Tool.cs", first, new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase), provider: null, new[] { first, second });

            Assert.Equal("class Tool { }", text);
        }
        finally
        {
            Directory.Delete(first, recursive: true);
            Directory.Delete(second, recursive: true);
        }
    }
}
