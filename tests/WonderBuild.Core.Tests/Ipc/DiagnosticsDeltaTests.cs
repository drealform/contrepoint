using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Tests.Ipc;

public sealed class DiagnosticsDeltaTests
{
    private static WorkspaceDiagnostic Error(string file, int line, string code, string message = "m") => new(file, line, code, message);

    [Fact]
    public void NewErrors_IgnoresPreExistingErrorsEvenWhenTheirLineMoved()
    {
        var before = new[] { Error("src/A.cs", 10, "CS0168", "unused") };
        var after = new[] { Error("src/A.cs", 14, "CS0168", "unused"), Error("src/A.cs", 20, "CS0103", "missing") };

        var added = DiagnosticsDelta.NewErrors(before, after);

        Assert.Equal("CS0103", Assert.Single(added).Code);
    }

    [Fact]
    public void NewErrors_CountsDuplicates_AndTreatsPathSeparatorsAndCaseAlike()
    {
        var before = new[] { Error(@"src\A.cs", 1, "CS1002", "; expected") };
        var after = new[] { Error("src/a.cs", 5, "CS1002", "; expected"), Error("src/a.cs", 9, "CS1002", "; expected") };

        Assert.Single(DiagnosticsDelta.NewErrors(before, after));
    }
}
