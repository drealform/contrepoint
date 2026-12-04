using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests.Llm;

/// <summary>Which uncovered files Map the rest sends (<see cref="ArchRestFiles"/>).</summary>
public sealed class ArchRestFilesTests
{
    private static FileSymbolOutline Outline(string path, params OutlineSymbol[] symbols) => new(path, symbols);

    private static OutlineSymbol Type(string name, string kind, params OutlineSymbol[] members) => new(name, kind, 1, 20, members);

    private static OutlineSymbol Method(string name) => new(name, "method", 2, 5);

    [Fact]
    public void Generated_files_migrations_and_files_of_only_interfaces_or_enums_never_hold_a_step()
    {
        Assert.True(ArchRestFiles.NeverBehavior("src/Db/Schema.Designer.cs", new FileSymbolOutline("x", new[] { Type("Schema", "class", Method("Build()")) }, IsGenerated: true)));
        Assert.True(ArchRestFiles.NeverBehavior("src/Migrations/20260901_Initial.cs", Outline("x", Type("Initial", "class", Method("Up()"), Method("Down()")))));
        Assert.True(ArchRestFiles.NeverBehavior("src/Services/IMapper.cs", Outline("x", Type("App", "namespace", Type("IMapper", "interface", Method("Map()"))))));
        Assert.True(ArchRestFiles.NeverBehavior("src/Models/Status.cs", Outline("x", Type("Status", "enum"), Type("IStatusSource", "interface"))));

        Assert.False(ArchRestFiles.NeverBehavior("src/Services/Mapper.cs", Outline("x", Type("IMapper", "interface"), Type("Mapper", "class", Method("Map()")))));
        // A folder named like a migration only counts as a folder, not as a file name.
        Assert.False(ArchRestFiles.NeverBehavior("src/Migrations.cs", Outline("x", Type("Migrations", "class", Method("Run()")))));
        Assert.False(ArchRestFiles.NeverBehavior("src/Unknown.cs", null));
    }

    [Fact]
    public void A_file_checked_with_no_step_is_left_out_until_its_outline_changes()
    {
        var service = Outline("src/Status.cs", Type("StatusService", "class", Method("Get()")));
        var noStep = new[] { new ArchCheckedFile("src/Status.cs", ArchRestFiles.OutlineHash(service)) };
        var outlines = new Dictionary<string, FileSymbolOutline> { ["src/Status.cs"] = service, ["src/Other.cs"] = Outline("src/Other.cs", Type("Other", "class", Method("Run()"))) };

        Assert.Equal(new[] { "src/Other.cs" }, ArchRestFiles.Filter(new[] { "src/Status.cs", "src/Other.cs" }, noStep, f => outlines.GetValueOrDefault(f)));

        outlines["src/Status.cs"] = Outline("src/Status.cs", Type("StatusService", "class", Method("Get()"), Method("List()")));
        Assert.Equal(new[] { "src/Status.cs", "src/Other.cs" }, ArchRestFiles.Filter(new[] { "src/Status.cs", "src/Other.cs" }, noStep, f => outlines.GetValueOrDefault(f)));
    }
}
