using BuckshotAdvisor.Core;
using BuckshotAdvisor.Core.Overlay;

namespace BuckshotAdvisor.Tests;

/// <summary>The overlay's data and texts: advice cards, info view, statuses (<see cref="Core.Overlay.AdviceText"/>).</summary>
public class OverlayTests
{
    // Luck flashes use the stats window's luck colours; only your own lucky shot glows.
    [Fact]
    public void LuckFlashesTakeTheStatsLuckColoursWithOnlyYourLuckyGlowing()
    {
        Assert.Equal((true, true), AdviceText.LuckFlash(AdviceText.LuckyFlash));
        Assert.Equal((true, false), AdviceText.LuckFlash(AdviceText.DealerUnluckyFlash));
        Assert.Equal((false, false), AdviceText.LuckFlash(AdviceText.UnluckyFlash));
        Assert.Equal((false, false), AdviceText.LuckFlash(AdviceText.DealerLuckyFlash));
        Assert.Null(AdviceText.LuckFlash("Recap: you followed the advice on\u20283 of 4 moves."));
        // As the panel paints them: ForDisplay drops the full stop first.
        Assert.Equal((true, true), AdviceText.LuckFlash(AdviceText.ForDisplay(AdviceText.LuckyFlash)));
        Assert.Equal((false, false), AdviceText.LuckFlash(AdviceText.ForDisplay(AdviceText.DealerLuckyFlash)));
    }

    // Hovering a shell on the panel names it.
    [Theory]
    [InlineData(ShellKnowledge.Live, 2, "Round 2 is live")]
    [InlineData(ShellKnowledge.Blank, 4, "Round 4 is blank")]
    [InlineData(ShellKnowledge.Unknown, 3, "Round 3 unknown")]
    public void EachShellOnThePanelIsNamedInItsHoverBox(ShellKnowledge kind, int number, string tip) =>
        Assert.Equal(tip, AdviceText.ShellTip(kind, number));

    // The chambered shell's hover box calls it the current round.
    [Fact]
    public void TheShellInTheChamberIsCalledTheCurrentRound()
    {
        Assert.Equal("Current round is live", AdviceText.ShellTip(ShellKnowledge.Live, 1));
        Assert.Equal("Current round is blank", AdviceText.ShellTip(ShellKnowledge.Blank, 1));
        Assert.Equal("Current round unknown", AdviceText.ShellTip(ShellKnowledge.Unknown, 1));
        // Blind mode without cheat mode: a known shell is "hidden", an unknown one stays "unknown".
        Assert.Equal("Round 4 hidden", AdviceText.ShellTip(ShellKnowledge.Live, 4, hidden: true));
        Assert.Equal("Current round hidden", AdviceText.ShellTip(ShellKnowledge.Blank, 1, hidden: true));
        Assert.Equal("Round 4 unknown", AdviceText.ShellTip(ShellKnowledge.Unknown, 4, hidden: true));
    }

    // The health and win meters' hover boxes give the exact numbers.
    [Fact]
    public void HealthAndWinMeterHoverBoxesGiveTheExactValues()
    {
        Assert.Equal("Health 3/4", AdviceText.HealthTip(3, 4));
        Assert.Equal("Last life, can't heal", AdviceText.HealthTip(1, 4, wireCut: true));
        Assert.Equal("Mod is up to date", AdviceText.UpdateTip(ModUpdateState.UpToDate));
        Assert.Equal("Update available", AdviceText.UpdateTip(ModUpdateState.Outdated));
        Assert.Null(AdviceText.UpdateTip(ModUpdateState.Unknown));
        Assert.Equal("90.07% win chance", AdviceText.ExactChanceTip(0.90071));
        Assert.Equal("100.00% win chance", AdviceText.ExactChanceTip(1));
        Assert.Equal("0.50% win chance", AdviceText.ExactChanceTip(0.005));
    }

    // Like the panel's percentages, the win meter's box only reads 100% or 0% for a certainty.
    [Theory]
    [InlineData(0.99996, "99.99% win chance")]  // rounds to 100.00, but can still be lost
    [InlineData(0.999999, "99.99% win chance")]
    [InlineData(1.0, "100.00% win chance")]     // certain
    [InlineData(1 - 1e-12, "100.00% win chance")] // certain, give or take the sums' rounding
    [InlineData(0.00004, "0.01% win chance")]   // rounds to 0.00, but can still be won
    [InlineData(0.0, "0.00% win chance")]
    [InlineData(1e-12, "0.00% win chance")]
    public void TheWinMeterBoxOnlyShowsCertaintyWhenItIsCertain(double chance, string expected) =>
        Assert.Equal(expected, AdviceText.ExactChanceTip(chance));

    private const string Example = """
        { "live": 2, "blank": 2, "known": ["Unknown", "Unknown", "Blank", "Unknown"],
          "playerHp": 2, "dealerHp": 3, "maxHp": 4,
          "playerItems": { "MagnifyingGlass": 1, "Handsaw": 1, "Beer": 1 },
          "dealerItems": { "Cigarettes": 1, "Handcuffs": 1 } }
        """;

    // The advice message holds the best moves and what's known about the shells.
    [Fact]
    public void AdviceCarriesBestMovesAndShellKnowledge()
    {
        var state = StateDto.Parse(Example);
        var solver = new Solver();
        var moves = solver.Analyze(state, 300);
        var a = Advice.From(state, moves, solver);

        Assert.InRange(a.Options.Count, 1, Advice.MaxOptions);
        var top = Recommender.Rank(state, moves)[0];
        Assert.Equal(Recommender.Describe(top.Move, state.Turn), a.Best!.Move);
        Assert.Equal(top.WinChance, a.Best.WinChance);
        Assert.Equal(2.0 / 3, a.ChanceLive, 6); // one of the three unknown shells is blank
        Assert.Equal([ShellKnowledge.Unknown, ShellKnowledge.Unknown, ShellKnowledge.Blank, ShellKnowledge.Unknown], a.Shells);
        Assert.Equal((2, 3, 4), (a.PlayerHp, a.DealerHp, a.MaxHp));
        Assert.Equal(solver.DepthReached, a.Depth);
    }

    // Overlay messages write and read back the same.
    [Fact]
    public void MessagesSurviveTheWire()
    {
        var a = Advice.Solve(StateDto.Parse(Example), 300);
        string line = OverlayMessage.ForAdvice(a).ToLine();
        Assert.DoesNotContain('\n', line);

        var back = OverlayMessage.TryParse(line);
        Assert.Equal(OverlayMessage.AdviceType, back!.Type);
        Assert.Equal(a.Options, back.Advice!.Options);
        Assert.Equal(a.Shells, back.Advice.Shells);
        Assert.Equal(a.ChanceLive, back.Advice.ChanceLive);

        Assert.Equal("Waiting…", OverlayMessage.TryParse(OverlayMessage.ForStatus("Waiting…").ToLine())!.Status);
        Assert.Equal(OverlayMessage.QuitType, OverlayMessage.TryParse(OverlayMessage.Quit().ToLine())!.Type);
    }

    // A NaN value doesn't break the message.
    [Fact]
    public void NotANumberStillGoesOverTheWire()
    {
        // System.Text.Json refuses NaN and Infinity by default; a line must never throw.
        var back = OverlayMessage.TryParse(OverlayMessage.ForVolume(double.NaN).ToLine())!;
        Assert.True(double.IsNaN(back.Volume!.Value));
        back = OverlayMessage.TryParse(OverlayMessage.ForVolume(double.PositiveInfinity).ToLine())!;
        Assert.Equal(double.PositiveInfinity, back.Volume);
    }

    // The "game updated" message writes and reads back the same.
    [Fact]
    public void TheGameUpdatedLineRoundTrips() =>
        Assert.Equal(OverlayMessage.GameUpdatedType, OverlayMessage.TryParse(OverlayMessage.GameUpdated().ToLine())!.Type);

    // The version label is short and in lower case.
    [Theory]
    [InlineData(1, 2, 1, "v1.2.1")]
    [InlineData(1, 3, 0, "v1.3.0")]
    [InlineData(2, 0, -1, "v2.0.0")]  // a two-part version
    [InlineData(0, 0, 0, null)]       // a development build (build-release.ps1 without -Version)
    public void TheVersionIsShortAndLowerCase(int major, int minor, int patch, string? label) =>
        Assert.Equal(label, AdviceText.VersionLabel(patch < 0 ? new Version(major, minor) : new Version(major, minor, patch, 0)));

    // The test build has a version for the label.
    [Fact]
    public void ThisBuildHasAVersionToShow() =>
        // From BuckshotAdvisor/Directory.Build.props, shared by the advisor and the overlay.
        Assert.Matches(@"^v\d+\.\d+\.\d+$", AdviceText.VersionLabel(typeof(AdviceText).Assembly.GetName().Version));

    // Without a version there is no label.
    [Fact]
    public void NoVersionNoLabel() => Assert.Null(AdviceText.VersionLabel(null));

    // Lines that don't parse are ignored.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("{\"type\": ")]
    public void BadLinesAreIgnored(string line) => Assert.Null(OverlayMessage.TryParse(line));

    // Advice text reads like a sentence a player would say.
    [Fact]
    public void TextReadsNaturally()
    {
        var a = new Advice
        {
            Turn = Side.Player,
            Options = [new("Shoot the opponent", 0.734), new("Shoot yourself", 0.41)],
            ChanceLive = 2.0 / 3, Live = 2, Blank = 1,
            Shells = [ShellKnowledge.Unknown, ShellKnowledge.Live, ShellKnowledge.Unknown],
            CurrentInverted = true, SawActive = true, Depth = 2,
        };
        Assert.Equal("Shoot the opponent", AdviceText.Headline(a));
        Assert.Equal("73%", AdviceText.Percent(0.734));
        Assert.Equal("~2 shots ahead", AdviceText.Certainty(a));
        Assert.Equal("Next shell: 67% live (inverted), saw on", AdviceText.ShellLine(a));
        Assert.Equal("?L?", AdviceText.ShellStrip(a));
        Assert.Equal(Outlook.Good, AdviceText.OutlookOf(0.734));

        var dealer = a with { Turn = Side.Dealer, Exact = true };
        Assert.Equal("Dealer's best: shoot the opponent", AdviceText.Headline(dealer));
        Assert.Equal("exact", AdviceText.Certainty(dealer));
    }

    // The hotkeys get their own lines in the info view.
    [Fact]
    public void TheHotkeysAreListedOnTheirOwn()
    {
        Assert.Equal(["Ctrl+Alt+P", "Ctrl+Alt+O", "Ctrl+Alt+E", "Ctrl+Alt+I", "Ctrl+Alt+Q"], AdviceText.Hotkeys.Select(h => h.Keys));
        Assert.DoesNotContain(AdviceText.HowItWorks, p => p.Text.Contains("Ctrl+Alt+"));
        // The solver plays the game-like dealer (Solver.Dealer defaults to Realistic), not the worst case.
        Assert.Equal(DealerModel.Realistic, new Solver().Dealer);
        Assert.DoesNotContain(AdviceText.HowItWorks, p => p.Text.Contains("worst case"));
    }

    // The stats window's info page explains the graph, then every column, and gives the luck flashes' real limit.
    [Fact]
    public void TheStatsInfoPageExplainsTheGraphAndEveryColumn()
    {
        Assert.Equal(["The graph", "#", "Advice", "You", "Blind", "Cheat", "Luck", "+/-"], AdviceText.StatsHowItWorks.Select(p => p.Term));
        Assert.Equal([AdviceText.BlindLabel, AdviceText.SeenLabel, AdviceText.CheatLabel], AdviceText.StatsGraphMarks.Select(m => m.Label));
        Assert.Contains($"{StatusText.FlashAtMost * 100:0}% chance or less", AdviceText.StatsHowItWorks.Single(p => p.Term == "Luck").Text);
    }

    // Advice with no moves doesn't throw.
    [Fact]
    public void EmptyAdviceIsSafe()
    {
        var a = new Advice();
        Assert.Equal("Nothing to do", AdviceText.Headline(a));
        Assert.Equal("Gun empty", AdviceText.ShellLine(a));
    }

    // Without an overlay exe, sending advice quietly does nothing.
    [Fact]
    public void SinkDoesNothingWhenOverlayIsMissing()
    {
        using var sink = OverlayProcessSink.Start(Path.Combine(Path.GetTempPath(), "no-such-overlay.exe"));
        Assert.False(sink.Available);
        Assert.NotNull(sink.Problem);
        sink.ShowStatus("hello"); // must not throw
        sink.ShowAdvice(new Advice());
    }

    // The advice card holds everything the panel draws.
    [Fact]
    public void CardHoldsEverythingADisplayDraws()
    {
        var a = new Advice
        {
            Turn = Side.Player,
            Options = [new("Shoot the dealer", 0.734), new("Shoot yourself", 0.41), new("Use Beer", 0.30), new("x", 0.1)],
            ChanceLive = 0.5, Live = 1, Blank = 1,
            Shells = [ShellKnowledge.Unknown, ShellKnowledge.Live],
            PlayerHp = 2, DealerHp = 3, MaxHp = 4, Exact = true,
        };
        var c = AdviceCard.From(a);
        Assert.False(c.DealersTurn);
        Assert.Equal("Shoot the dealer", c.Headline);
        Assert.Equal(("73%", "exact", Outlook.Good), (c.WinPercent, c.Certainty, c.Outlook));
        Assert.Equal(0.734, c.WinChance);
        Assert.Equal("Next shell: 50% live", c.ShellLine);
        Assert.Equal("1 live, 1 blank", c.CountLine); // shown in brackets after the shell line
        Assert.Equal((2, 3, 4), (c.PlayerHp, c.DealerHp, c.MaxHp));
        Assert.Equal([new AdviceAlternative("Shoot yourself", "41%"), new AdviceAlternative("Use Beer", "30%"), new AdviceAlternative("x", "10%")], c.Alternatives); // every runner-up
        Assert.Equal("If you do this instead", c.AlternativesHeading);
        Assert.Equal("Best move", c.HeadlineLabel);
        Assert.Equal(a.Shells, c.Shells);
    }

    // While the dealer plays, the card has no label above the headline.
    [Fact]
    public void DealerPlayingCardHasNoLabelOverItsHeadline()
    {
        var c = AdviceCard.From(new Advice
        {
            Turn = Side.Dealer, DealerPlaying = true,
            Options = [new(Advice.DealerPlayingHeadline, 0.62)],
        });
        Assert.Equal("", c.HeadlineLabel);
        Assert.Equal(Advice.DealerPlayingHeadline, c.Headline);
        Assert.Equal("62%", c.WinPercent);
    }

    // A card with no move shows no win chance.
    [Fact]
    public void CardForNoMoveHasNoWinChance()
    {
        var c = AdviceCard.From(new Advice());
        Assert.Null(c.WinChance);
        Assert.Equal("", c.WinPercent);
        Assert.Empty(c.Alternatives);
    }

    private static GameState Load(int live, int blank, string known = "[]", bool inverted = false) =>
        StateDto.Parse($$"""{ "live": {{live}}, "blank": {{blank}}, "known": {{known}}, "currentInverted": {{(inverted ? "true" : "false")}}, "playerHp": 2, "dealerHp": 2, "maxHp": 4 }""");

    // Shells the counts already decide are shown as known.
    [Fact]
    public void ShellsTheCountsSettleAreShownKnown()
    {
        const ShellKnowledge L = ShellKnowledge.Live, B = ShellKnowledge.Blank, U = ShellKnowledge.Unknown;
        Assert.Equal([B], Advice.ShellsAsShown(Load(0, 1)));
        Assert.Equal([L, L], Advice.ShellsAsShown(Load(2, 0)));
        Assert.Equal([U, U, U], Advice.ShellsAsShown(Load(1, 2)));
        // One live seen (phone), so the rest must be blank.
        Assert.Equal([B, L, B], Advice.ShellsAsShown(Load(1, 2, """["Unknown", "Live", "Unknown"]""")));
        // Inverted chambered shell: all originally blank, so it now fires live.
        Assert.Equal([L, B], Advice.ShellsAsShown(Load(0, 2, inverted: true)));
        // Inverted with the rest unknown: the chambered shell stays unknown.
        Assert.Equal([U, U], Advice.ShellsAsShown(Load(1, 1, inverted: true)));
    }

    // On a known blank where both shots tie, the advice is to shoot yourself.
    [Fact]
    public void KnownBlankTieRecommendsShootingYourself()
    {
        var s = Load(0, 1);
        var moves = new List<MoveValue> { new(new Move(MoveKind.ShootOpponent), 0.67), new(new Move(MoveKind.ShootSelf), 0.67) };
        Assert.Equal(MoveKind.ShootSelf, Recommender.Rank(s, moves)[0].Move.Kind);

        var live = Load(1, 0);
        var flipped = new List<MoveValue> { new(new Move(MoveKind.ShootSelf), 0.5), new(new Move(MoveKind.ShootOpponent), 0.5) };
        Assert.Equal(MoveKind.ShootOpponent, Recommender.Rank(live, flipped)[0].Move.Kind);

        // Not a tie: the solver's order stands.
        var clear = new List<MoveValue> { new(new Move(MoveKind.ShootOpponent), 0.7), new(new Move(MoveKind.ShootSelf), 0.6) };
        Assert.Equal(MoveKind.ShootOpponent, Recommender.Rank(s, clear)[0].Move.Kind);
    }

    // The reasons reach the overlay intact.
    [Fact]
    public void ExplanationsTravelToTheOverlay()
    {
        var state = StateDto.Parse(Example);
        var solver = new Solver();
        var ranked = Recommender.Rank(state, solver.Analyze(state, 200));
        var why = MoveExplanation.From(Explainer.ExplainTop(state, ranked, 2, solver), state.Turn);
        var advice = Advice.From(state, ranked, solver);

        Assert.Equal(advice.Best!.Move, why[0].Move); // the overlay matches them up by the best move
        Assert.NotEmpty(why[0].Lines);

        var back = OverlayMessage.TryParse(OverlayMessage.ForExplanations(why).ToLine())!;
        Assert.Equal(OverlayMessage.ExplainType, back.Type);
        Assert.Equal(why[0].Lines, back.Explanations![0].Lines);
        Assert.Equal(why[1].WinPercent, back.Explanations[1].WinPercent);
    }

    private sealed class Recorder : IAdviceSink
    {
        public int Explained;
        public void ShowAdvice(Advice advice) { }
        public void ShowStatus(string message) { }
        public void ShowExplanations(IReadOnlyList<MoveExplanation> e) => Explained++;
    }

    private sealed class Minimal : IAdviceSink
    {
        public void ShowAdvice(Advice advice) { }
        public void ShowStatus(string message) { }
    }

    // An advice sink that ignores the reasons still works.
    [Fact]
    public void SinksWithoutExplanationsStillWork()
    {
        var recorder = new Recorder();
        IAdviceSink multi = new MultiAdviceSink(new Minimal(), recorder);
        multi.ShowExplanations([new MoveExplanation("Shoot yourself", "60%", ["x"])]);
        Assert.Equal(1, recorder.Explained);
    }

    // A status of several sentences puts each on its own line.
    [Fact]
    public void EachSentenceOfAStatusGetsItsOwnLine()
    {
        Assert.Equal("New items.\nTake your items from the box.", AdviceText.OneSentencePerLine("New items. Take your items from the box."));
        Assert.Equal("Dealer's turn...\n2 live, 2 blank.\nNext shell 50% live.", AdviceText.OneSentencePerLine("Dealer's turn...\n2 live, 2 blank. Next shell 50% live."));
        Assert.Equal("Use Beer: 87.5 win, then decide...", AdviceText.OneSentencePerLine("Use Beer: 87.5 win, then decide..."));

        // On the panel: no full stop at the end of a line, but waits keep their dots.
        Assert.Equal("New items\nTake your items from the box\n1 of 2 picked", AdviceText.ForDisplay("New items. Take your items from the box.\n1 of 2 picked."));
        Assert.Equal("Dealer's turn...\n2 live, 2 blank\nNext shell 50% live", AdviceText.ForDisplay("Dealer's turn...\n2 live, 2 blank. Next shell 50% live."));
        Assert.Equal("Steady your nerves\nWalking to the table...", AdviceText.ForDisplay("Steady your nerves.\nWalking to the table..."));
        Assert.Equal("Lucky", AdviceText.ForDisplay("Lucky."));
    }

}
