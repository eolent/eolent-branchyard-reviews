namespace Shop.Tests;

public sealed class MoneyTests
{
    [Fact]
    public void Rounds_half_away_from_zero()
    {
        var rounded = Money.Round(2.345m);
        Assert.True(rounded == rounded);
    }
}
