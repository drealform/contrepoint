namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class Phase2OutlineFilterTests
{
    private static string Context(params string[] entries) =>
        "=== TARGET PROJECT SYMBOL OUTLINE (PHASE 1 EXTENDED) ===\nLegend: [path] then the file's symbols.\n" +
        string.Join(string.Empty, entries) +
        "========================================================\n\n" +
        "=== REQUISITIONED WORKSPACE FILES ===\n" +
        "[File: src/App/Worker.cs]\n```\nclass Worker { void Run(AttachmentOptions options) {} }\n```\n" +
        "[File: tests/App/StoreTests.cs]\n```\nvar store = PlanBuilder.Create();\n```\n=====================================";

    private const string Options = "[src/App/AttachmentOptions.cs]\n  class AttachmentOptions\n    Limits : AttachmentLimits\n";
    private const string Limits = "[src/App/AttachmentLimits.cs]\n  class AttachmentLimits\n    MaxCount : int\n";
    private const string Builder = "[tests/Shared/PlanBuilder.cs]\n  class PlanBuilder\n    Create() : PlanBuilder\n";
    private const string Missing = "[src/App/LogLevelParser.cs]\n  class LogLevelParser\n    ParseLogLevel(string) : LogLevel?\n";
    private const string Wire = "[src/App/IpcModels.cs]\n  record ReferenceExcerptsRequest\n    MaxTotalChars : int\n";
    private const string Unrelated = "[src/App/Telemetry.cs]\n  class TelemetryStore\n    Flush() : void\n";

    private static TargetChangeItem Target(string path, MutationAction action = MutationAction.ReplaceBlock, string anchor = "a") =>
        new("t1", path, "change it", "Worker", action, anchor);

    private static string Narrow(string context, TargetChangeItem target, string? prompt = null, string[]? examples = null) =>
        Phase2OutlineFilter.Filter(context, new[] { target }, "notes", null, out _, prompt, examples);

    [Fact]
    public void ANameOnlyTheUserPromptGives_KeepsItsFile()
    {
        string narrowed = Narrow(Context(Missing, Unrelated), Target("src/App/Worker.cs"),
            prompt: "Fix the new error: CS0103 'ParseLogLevel' does not exist in the current context.");

        Assert.Contains("[src/App/LogLevelParser.cs]", narrowed);
        Assert.DoesNotContain("[src/App/Telemetry.cs]", narrowed);
    }

    [Fact]
    public void ANewFile_KeepsWhatItsExampleFileUses()
    {
        string narrowed = Narrow(Context(Builder, Unrelated), Target("tests/App/WorkerTests.cs", MutationAction.CreateFile, string.Empty),
            examples: new[] { @"C:\ws\tests\App\StoreTests.cs" });

        Assert.Contains("[tests/Shared/PlanBuilder.cs]", narrowed);
        Assert.DoesNotContain("[src/App/Telemetry.cs]", narrowed);
    }

    [Fact]
    public void NamesMatchIgnoringCase_SoTypeScriptMeetsCSharp()
    {
        string narrowed = Narrow(Context(Wire, Unrelated), Target("hands/src/excerpts.ts", anchor: "const cap = request.maxTotalChars;"));

        Assert.Contains("[src/App/IpcModels.cs]", narrowed);
    }

    [Fact]
    public void ATypeAKeptEntryNames_IsKeptOneLevelFurther()
    {
        string narrowed = Narrow(Context(Options, Limits, Unrelated), Target("src/App/Worker.cs"));

        Assert.Contains("[src/App/AttachmentOptions.cs]", narrowed);
        Assert.Contains("[src/App/AttachmentLimits.cs]", narrowed);
        Assert.DoesNotContain("[src/App/Telemetry.cs]", narrowed);
    }

    [Fact]
    public void OrdinaryWordsInThePrompt_DoNotKeepFilesWithMembersOfThatName()
    {
        const string flushOnly = "[src/App/Buffer.cs]\n  class OutputBuffer\n    Flush() : void\n";
        string narrowed = Narrow(Context(flushOnly), Target("src/App/Worker.cs"), prompt: "flush the log on exit");

        Assert.DoesNotContain("[src/App/Buffer.cs]", narrowed);
    }
}
