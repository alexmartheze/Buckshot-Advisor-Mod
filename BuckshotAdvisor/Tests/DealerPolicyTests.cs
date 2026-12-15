using BuckshotAdvisor.Core;

namespace BuckshotAdvisor.Tests;

// The game's own dealer (normal mode), as read from its dealer script.
public class DealerPolicyTests
{
    private static GameState DealerTurn(int live, int blank) =>
        StateDto.Parse($$"""{ "live": {{live}}, "blank": {{blank}}, "playerHp": 3, "dealerHp": 3, "maxHp": 3, "turn": "Dealer" }""");

    [Theory]
    [InlineData(3, 1)]
    [InlineData(1, 3)]
    [InlineData(2, 0)]
    public void FlipsACoinOnAnUnknownShellWhateverTheCounts(int live, int blank)
    {
        var choices = DealerPolicy.Choose(DealerTurn(live, blank));
        Assert.Equal(2, choices.Count);
        Assert.All(choices, c => Assert.Equal(0.5, c.P));
        Assert.Contains(choices, c => c.M.Kind == MoveKind.ShootSelf);
    }

    [Fact]
    public void KnowsTheLastShell()
    {
        var (_, m) = Assert.Single(DealerPolicy.Choose(DealerTurn(1, 0)));
        Assert.Equal(MoveKind.ShootOpponent, m.Kind);
        (_, m) = Assert.Single(DealerPolicy.Choose(DealerTurn(0, 1)));
        Assert.Equal(MoveKind.ShootSelf, m.Kind);
    }

    [Fact]
    public void IgnoresWhatOnlyThePlayerKnows()
    {
        var s = DealerTurn(1, 3);
        s.Known[0] = ShellKnowledge.Live; // the player's phone found it; the dealer can't know
        Assert.Equal(2, DealerPolicy.Choose(s).Count);
    }

    [Fact]
    public void CuffsYouAndRacksBlindWithBeer()
    {
        var s = DealerTurn(3, 2);
        s.DealerItems[(int)Item.Beer] = 1;
        s.DealerItems[(int)Item.Handcuffs] = 1;
        var (_, first) = Assert.Single(DealerPolicy.Choose(s));
        Assert.Equal(Item.Beer, first.Item);
        s.DealerItems[(int)Item.Beer] = 0;
        Assert.All(DealerPolicy.Choose(s), c => Assert.True(c.M.WithCuffs));
    }

    [Fact]
    public void WithASawTheFlipIsSawAndShootYouOrShootItself()
    {
        var s = DealerTurn(2, 2);
        s.DealerItems[(int)Item.Handsaw] = 1;
        var choices = DealerPolicy.Choose(s);
        Assert.Contains(choices, c => c.P == 0.5 && c.M == new Move(MoveKind.ShootOpponent, WithSaw: true));
        Assert.Contains(choices, c => c.P == 0.5 && c.M == new Move(MoveKind.ShootSelf));
    }

    [Fact]
    public void LooksThenSawsAKnownLive()
    {
        var s = DealerTurn(2, 2);
        s.DealerItems[(int)Item.MagnifyingGlass] = 1;
        s.DealerItems[(int)Item.Handsaw] = 1;
        var (_, look) = Assert.Single(DealerPolicy.Choose(s));
        Assert.Equal(Item.MagnifyingGlass, look.Item);

        var afterLook = Rules.Apply(s, look).Single(o => o.S.Known[0] == ShellKnowledge.Live).S;
        Assert.True(afterLook.DealerKnowsCurrent);
        var (_, shot) = Assert.Single(DealerPolicy.Choose(afterLook));
        Assert.Equal(new Move(MoveKind.ShootOpponent, WithSaw: true), shot);
    }

    [Fact]
    public void RealisticDealerIsNoHarderThanPerfect()
    {
        var s = StateDto.Parse("""{ "live": 2, "blank": 2, "playerHp": 2, "dealerHp": 2, "maxHp": 2, "playerItems": { "MagnifyingGlass": 1 }, "dealerItems": { "Handsaw": 1 } }""");
        var perfect = new Solver().Analyze(s.Clone(), 5000)[0].WinChance;
        var realistic = new Solver { Dealer = DealerModel.Realistic }.Analyze(s.Clone(), 5000)[0].WinChance;
        Assert.True(realistic >= perfect - 1e-9, $"realistic {realistic} < perfect {perfect}");
    }
}
