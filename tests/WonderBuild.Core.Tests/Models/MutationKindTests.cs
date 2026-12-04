using System.Text.Json;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Tests.Models;

public sealed class MutationKindTests
{
    [Theory]
    [InlineData("CoreLogic", MutationKind.CoreLogic)]
    [InlineData("core_logic", MutationKind.CoreLogic)]
    [InlineData("core-logic", MutationKind.CoreLogic)]
    [InlineData("Core Logic", MutationKind.CoreLogic)]
    [InlineData("integration", MutationKind.Integration)]
    [InlineData("presentation", MutationKind.Presentation)]
    [InlineData("presentation_logic", MutationKind.Presentation)]
    [InlineData("UI", MutationKind.Ui)]
    [InlineData("helper", MutationKind.Helper)]
    [InlineData("test", MutationKind.Test)]
    [InlineData("tests", MutationKind.Test)]
    [InlineData("config", MutationKind.Config)]
    [InlineData("configuration", MutationKind.Config)]
    [InlineData("boilerplate", MutationKind.Boilerplate)]
    public void TryParse_KnownOrSeparatorVariant_Maps(string raw, MutationKind expected)
    {
        Assert.True(MutationKinds.TryParse(raw, out var kind));
        Assert.Equal(expected, kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("unknown")]
    [InlineData("8")]
    public void TryParse_UnknownOrNumeric_ReturnsFalse(string? raw)
    {
        Assert.False(MutationKinds.TryParse(raw, out _));
    }

    [Fact]
    public void JsonConverter_RoundTripsAndRejectsInvalidValues()
    {
        string json = JsonSerializer.Serialize(MutationKind.CoreLogic);
        Assert.Equal("\"CoreLogic\"", json);
        Assert.Equal(MutationKind.CoreLogic, JsonSerializer.Deserialize<MutationKind>("\"core_logic\""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MutationKind>("\"bogus\""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MutationKind>("8"));
    }

    [Theory]
    [InlineData(null, MutationExpandThreshold.All, false)]
    [InlineData(MutationKind.CoreLogic, MutationExpandThreshold.None, false)]
    [InlineData(MutationKind.Boilerplate, MutationExpandThreshold.All, true)]
    [InlineData(MutationKind.Presentation, MutationExpandThreshold.Presentation, true)]
    [InlineData(MutationKind.Ui, MutationExpandThreshold.Presentation, false)]
    [InlineData(MutationKind.Integration, MutationExpandThreshold.CoreLogic, false)]
    [InlineData(MutationKind.CoreLogic, MutationExpandThreshold.CoreLogic, true)]
    public void ShouldAutoExpand_RespectsThresholdAndNullKind(MutationKind? kind, MutationExpandThreshold threshold, bool expected)
    {
        Assert.Equal(expected, MutationKinds.ShouldAutoExpand(kind, threshold));
    }
}
