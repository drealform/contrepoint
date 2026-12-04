using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed class ArchExpandRoomTests
{
    [Fact]
    public void Expanding_moves_only_the_cards_below_it_in_its_column()
    {
        var cards = new[]
        {
            new ArchCardBox("grown", 100, 100, 270, 66),
            new ArchCardBox("below", 110, 200, 270, 66),     // same column, below: moves
            new ArchCardBox("above", 100, 0, 270, 66),       // same column, above: stays
            new ArchCardBox("beside", 500, 220, 270, 66),    // another column: stays
            new ArchCardBox("touching", 362, 300, 270, 66)   // only grazes the column's edge: stays
        };

        var moves = ArchExpandRoom.PushDown(cards, "grown", 60);

        Assert.Equal(new[] { "below" }, moves.Keys);
        Assert.Equal(260, moves["below"]);
        Assert.Empty(ArchExpandRoom.PushDown(cards, "grown", 0));
        Assert.Empty(ArchExpandRoom.PushDown(cards, "missing", 60));
    }

    [Fact]
    public void Details_height_grows_with_wrapped_lines()
    {
        Assert.Equal(0, ArchCardDetails.EstimateExtraHeight(Array.Empty<ArchCardDetailLine>()));
        double one = ArchCardDetails.EstimateExtraHeight(new[] { new ArchCardDetailLine(null, "Short.") });
        double long3 = ArchCardDetails.EstimateExtraHeight(new[] { new ArchCardDetailLine(null, new string('x', 120)) });
        Assert.Equal(8 + 15, one);
        Assert.Equal(8 + 3 * 15, long3);
    }
}
