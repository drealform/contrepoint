namespace WonderBuild.Core.Tests.Models;

public sealed class ManualStepsTests
{
    [Fact]
    public void EachNumber_IsAStep_WithoutItsNumber()
    {
        var steps = ManualSteps.Parse("1. Open combat.tscn.\r\n2) Add a Panel under HUD.\r\n\r\n3. Check: the panel shows.");

        Assert.Equal(new[] { "Open combat.tscn.", "Add a Panel under HUD.", "Check: the panel shows." }, steps.Items);
        Assert.Equal(3, steps.Count);
    }

    [Fact]
    public void ALineWithoutANumber_ContinuesTheStepAbove()
    {
        var steps = ManualSteps.Parse("1. Run:\n   docker compose up -d\n2. Check: docker ps lists it.");

        Assert.Equal(new[] { "Run:\ndocker compose up -d", "Check: docker ps lists it." }, steps.Items);
    }

    [Fact]
    public void ANestedNumber_ContinuesTheStepAbove()
    {
        var steps = ManualSteps.Parse("  1. Add two nodes:\n     1. Panel\n     2. Label\n  2. Save.");

        Assert.Equal(new[] { "Add two nodes:\n1. Panel\n2. Label", "Save." }, steps.Items);
    }

    [Fact]
    public void TextBeforeTheFirstNumber_BelongsToStepOne_SoTheNumbersStay()
    {
        var steps = ManualSteps.Parse("In the Godot editor:\n1. Open combat.tscn.\n2. Save.");

        Assert.Equal(new[] { "In the Godot editor:\nOpen combat.tscn.", "Save." }, steps.Items);
    }

    [Fact]
    public void WithoutNumbers_EachLineIsAStep()
    {
        var steps = ManualSteps.Parse("- Open combat.tscn.\n* Add a Panel.\nSave.");

        Assert.Equal(new[] { "Open combat.tscn.", "Add a Panel.", "Save." }, steps.Items);
    }

    [Fact]
    public void MoreStepsThanAskedFor_AreAllKept()
    {
        string text = string.Join("\n", Enumerable.Range(1, 12).Select(n => $"{n}. Step {n}"));

        Assert.Equal(12, ManualSteps.Parse(text).Count);
    }

    [Theory]
    [InlineData("1.5 GB of memory is needed.")]
    [InlineData("--volume is a flag, not a bullet.")]
    public void ANumberOrDashInsideTheText_IsNotAMarker(string line)
    {
        Assert.Equal(new[] { line }, ManualSteps.Parse(line).Items);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \n\t\n")]
    public void NoText_GivesNoSteps(string? text)
    {
        Assert.Same(ManualSteps.None, ManualSteps.Parse(text));
    }
}
