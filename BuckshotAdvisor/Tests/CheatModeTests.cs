using BuckshotAdvisor.Cli;
using BuckshotAdvisor.Core;
using BuckshotAdvisor.Core.Bridge;
using BuckshotAdvisor.Core.Overlay;

namespace BuckshotAdvisor.Tests;

/// <summary>
/// Cheat mode: the real shell order from the bridge, laid over what the player knows
/// (<see cref="KnowledgeTracker"/> with cheat on), the switch in live mode, and above all that fair
/// play is left exactly as it was.
/// </summary>
public class CheatModeTests
{
    private static LoadMessage Load(int live, int blank, int hp = 4) =>
        new(live, blank, hp, hp, hp,
            new() { [Item.MagnifyingGlass] = 1, [Item.Inverter] = 1 },
            new() { [Item.MagnifyingGlass] = 1 });

    private static ShellsMessage Order(params Shell[] shells) => new([.. shells]);
    private const Shell L = Shell.Live, B = Shell.Blank;

    private static KnowledgeTracker Replay(bool cheat, params BridgeMessage[] messages)
    {
        var t = new KnowledgeTracker(cheat);
        foreach (var m in messages) t.Apply(m);
        return t;
    }

    // With the real order, every shell in the gun counts as known.
    [Fact]
    public void TheRealOrderMakesEveryShellKnown()
    {
        var t = Replay(true, Load(2, 2), Order(B, L, B, L));

        Assert.Equal([ShellKnowledge.Blank, ShellKnowledge.Live, ShellKnowledge.Blank, ShellKnowledge.Live], t.State.Known);
        Assert.Equal((2, 2), (t.State.Live, t.State.Blank));
        Assert.Equal(0.0, t.State.ChanceCurrentLive());
    }

    // The fair tracker never uses the real order.
    [Fact]
    public void TheFairTrackerIgnoresTheRealOrder()
    {
        BridgeMessage[] game = [Load(2, 2), new TurnMessage(Side.Player), new ShotMessage(Side.Player, Side.Player, B, 0)];
        var plain = Replay(false, game);
        var withOrders = Replay(false, [Load(2, 2), Order(B, L, B, L), new TurnMessage(Side.Player), Order(L, B, L), new ShotMessage(Side.Player, Side.Player, B, 0)]);

        Assert.Equal(plain.State.Key(), withOrders.State.Key());
        Assert.All(withOrders.State.Known, k => Assert.Equal(ShellKnowledge.Unknown, k));
    }

    // The game takes a fired shell off its list a moment before the bridge sees the shot: the shorter
    // order must wait for the shot rather than be laid over the shells before it.
    [Fact]
    public void AnOrderThatComesBeforeItsShotWaitsForIt()
    {
        var t = Replay(true, Load(2, 1), Order(B, L, L), Order(L, L));
        Assert.Equal(ShellKnowledge.Blank, t.State.Known[0]); // still three shells: the old order stands

        t.Apply(new ShotMessage(Side.Player, Side.Player, B, 0));
        Assert.True(t.IsReady);
        Assert.Equal([ShellKnowledge.Live, ShellKnowledge.Live], t.State.Known);
    }

    // Either way round, an inverter ends with the shell the game really has.
    [Fact]
    public void AnInverterEndsWithTheRealShellWhicheverComesFirst()
    {
        var orderFirst = Replay(true, Load(1, 1), Order(L, B), Order(B, B), new InvertMessage(Side.Player));
        var eventFirst = Replay(true, Load(1, 1), Order(L, B), new InvertMessage(Side.Player), Order(B, B));

        foreach (var t in new[] { orderFirst, eventFirst })
        {
            Assert.Equal([ShellKnowledge.Blank, ShellKnowledge.Blank], t.State.Known);
            Assert.Equal((0, 2), (t.State.Live, t.State.Blank));
            Assert.False(t.State.CurrentInverted);
        }
    }

    // A shot that doesn't match the real order stops the advice instead of guessing.
    [Fact]
    public void AShotThatContradictsTheRealOrderStopsTheAdvice()
    {
        var t = Replay(true, Load(1, 1), Order(L, B), new ShotMessage(Side.Player, Side.Dealer, B, 0));
        Assert.False(t.IsReady);
    }

    // What the dealer saw with his magnifier holds until that shell is gone.
    [Fact]
    public void TheDealersLookLastsUntilTheShellLeaves()
    {
        var t = Replay(true, Load(1, 2), Order(B, L, B), new TurnMessage(Side.Dealer),
            new ItemMessage(Side.Dealer, Item.MagnifyingGlass));
        Assert.True(t.State.DealerKnowsCurrent);

        t.Apply(new ShotMessage(Side.Dealer, Side.Dealer, B, 0));
        Assert.False(t.State.DealerKnowsCurrent);

        // The fair tracker leaves it alone: the player doesn't know the shell either.
        var fair = Replay(false, Load(1, 2), new ItemMessage(Side.Dealer, Item.MagnifyingGlass));
        Assert.False(fair.State.DealerKnowsCurrent);
    }

    // A new load throws away the old order.
    [Fact]
    public void ANewLoadForgetsTheLastOrder()
    {
        var t = Replay(true, Load(1, 1), Order(L, B), Load(1, 1));
        Assert.All(t.State.Known, k => Assert.Equal(ShellKnowledge.Unknown, k));
    }

    // The cheat switch and shells messages write and read back the same.
    [Fact]
    public void TheSwitchAndTheOrderSurviveTheWire()
    {
        Assert.Equal("""{"type":"cheat","on":true}""", BridgeJson.Serialize(new CheatMessage(true)));
        var order = Assert.IsType<ShellsMessage>(BridgeJson.Parse("""{"type":"shells","order":["Live","Blank"]}"""));
        Assert.Equal([L, B], order.Order);

        var line = OverlayMessage.ForCheat(true).ToLine();
        Assert.Equal("""{"type":"cheat","on":true}""", line);
        Assert.Equal(true, OverlayMessage.TryParse(line)!.On);
    }

    // ---- live mode ----

    private sealed class RecordingSink : IAdviceSink
    {
        public List<Advice> Advice { get; } = [];
        public List<string> Status { get; } = [];
        public List<bool> Cheat { get; } = [];
        public List<SoundCue> Cues { get; } = [];
        public List<MatchStats> Stats { get; } = [];
        public void PlayCue(SoundCue cue) => Cues.Add(cue);
        public void ShowMatchStats(MatchStats stats) => Stats.Add(stats);
        public void ShowAdvice(Advice advice) => Advice.Add(advice);
        public void ShowStatus(string message) => Status.Add(message);
        public void ShowCheat(bool on) => Cheat.Add(on);
        public bool ShellsSeen { get; private set; }
        public void ShowShellsSeen(bool on) => ShellsSeen = on;
        /// <summary>What the panel marks: the overlay hides it while cheat mode is on.</summary>
        public bool Marked => ShellsSeen && !(Cheat.Count > 0 && Cheat[^1]);
    }

    private static (LiveMode Live, RecordingSink Sink, List<BridgeMessage> ToGame) NewLive()
    {
        var sink = new RecordingSink();
        var toGame = new List<BridgeMessage>();
        var live = new LiveMode(sink)
        {
            RunInBackground = _ => { },
            Schedule = (_, work) => work(),
            SendToGame = m => { toGame.Add(m); return true; },
        };
        return (live, sink, toGame);
    }

    // Turning cheat mode on redoes the advice from the real shells at once.
    [Fact]
    public void SwitchingOnAdvisesAgainFromTheRealShells()
    {
        var (live, sink, toGame) = NewLive();
        live.OnMessage(new HelloMessage(LiveMode.CheatBridgeVersion, "singleplayer"));
        live.OnMessage(Load(1, 1));
        live.OnMessage(Order(L, B)); // a stray order while fair: ignored
        live.OnMessage(new TurnMessage(Side.Player));
        Assert.Equal(0.5, sink.Advice[^1].ChanceLive, 6);

        live.SetCheat(true);
        Assert.Equal([new CheatMessage(true)], toGame);
        Assert.Equal([true], sink.Cheat);
        live.OnMessage(Order(L, B)); // the bridge answers with the order
        live.OnMessage(new TurnMessage(Side.Player));
        Assert.Equal(1.0, sink.Advice[^1].ChanceLive, 6);

        // Off again: straight back to the fair advice, with nothing left over.
        live.SetCheat(false);
        Assert.Equal(new CheatMessage(false), toGame[^1]);
        Assert.Equal(0.5, sink.Advice[^1].ChanceLive, 6);
    }

    // The promise that matters most: with the switch off, nothing changes, even if shell orders were
    // to arrive. The demo game is played twice, once with a (made-up) order after every message.
    [Fact]
    public void WithTheSwitchOffTheAdviceIsExactlyTheSame()
    {
        string demo = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Samples", "demo-game.jsonl");
        var messages = SimulateCommand.Parse(File.ReadLines(demo)).OfType<SimulateCommand.SendStep>().Select(s => BridgeJson.Parse(s.Line)).ToList();

        var (plain, plainSink, _) = NewLive();
        foreach (var m in messages) plain.OnMessage(m);

        var (withOrders, ordersSink, toGame) = NewLive();
        foreach (var m in messages)
        {
            withOrders.OnMessage(m);
            withOrders.OnMessage(Order(L, B, L, B, L, B, L, B));
        }

        Assert.NotEmpty(plainSink.Advice);
        Assert.Equal(plainSink.Advice.Select(OverlayMessage.ForAdvice).Select(m => m.ToLine()),
            ordersSink.Advice.Select(OverlayMessage.ForAdvice).Select(m => m.ToLine()));
        Assert.Equal(plainSink.Status, ordersSink.Status);
        Assert.Empty(toGame); // and the game is never asked for the shells
    }

    // Switched on mid-turn, the advice on screen changes as soon as the real order is in: the game
    // sends no new turn until the player does something.
    [Fact]
    public void SwitchingOnMidTurnRedoesTheAdviceWhenTheOrderComes()
    {
        var (live, sink, _) = NewLive();
        live.OnMessage(new HelloMessage(LiveMode.CheatBridgeVersion, "singleplayer"));
        live.OnMessage(Load(1, 1));
        live.OnMessage(new TurnMessage(Side.Player));
        int shown = sink.Advice.Count;

        live.SetCheat(true);
        Assert.Equal(shown, sink.Advice.Count); // not twice: once, from the real shells
        live.OnMessage(Order(L, B));
        Assert.Equal(shown + 1, sink.Advice.Count);
        Assert.Equal(1.0, sink.Advice[^1].ChanceLive, 6);
    }

    // The dealer's turn card shows the player's chance too, so the switch changes it at once.
    [Fact]
    public void SwitchingDuringTheDealersTurnRedoesHisCard()
    {
        var (live, sink, _) = NewLive();
        live.OnMessage(new HelloMessage(LiveMode.CheatBridgeVersion, "singleplayer"));
        live.OnMessage(Load(2, 2));
        live.OnMessage(new TurnMessage(Side.Player));
        live.OnMessage(new ShotMessage(Side.Player, Side.Dealer, B, 0)); // his turn now
        Assert.True(sink.Advice[^1].DealerPlaying);
        Assert.Equal(2.0 / 3, sink.Advice[^1].ChanceLive, 6);

        live.SetCheat(true);
        live.OnMessage(Order(B, L, L));
        Assert.True(sink.Advice[^1].DealerPlaying);
        Assert.Equal(0.0, sink.Advice[^1].ChanceLive, 6);

        live.SetCheat(false); // off: straight back, nothing to wait for
        Assert.True(sink.Advice[^1].DealerPlaying);
        Assert.Equal(2.0 / 3, sink.Advice[^1].ChanceLive, 6);
    }

    // Cheat mode shows the shells, so a live one counts for "Why?" whatever the odds; without it the odds decide.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheWhyUsesTheRealShellOnlyInCheatMode(bool cheat)
    {
        var (live, sink, _) = NewLive();
        live.OnMessage(new HelloMessage(14, "singleplayer"));
        live.SetCheat(cheat);
        live.OnMessage(Load(1, 3));
        live.OnMessage(new StateMessage(1, 4, 4, new(), new(), false, false, false));
        live.OnMessage(Order(L, B, B, B));
        live.OnMessage(new TurnMessage(Side.Player));
        live.OnMessage(new AimMessage(Side.Player));
        Assert.Equal(cheat, sink.Status[^1] == "Why?");
    }

    // With a status up there is no position to redo: the next turn brings the advice.
    [Fact]
    public void SwitchingWhileAStatusIsUpLeavesTheStatus()
    {
        var (live, sink, _) = NewLive();
        live.OnMessage(new HelloMessage(LiveMode.CheatBridgeVersion, "singleplayer"));
        live.OnMessage(Load(1, 1)); // "New load: ..." until the player's turn
        live.SetCheat(true);
        live.OnMessage(Order(L, B));
        Assert.Empty(sink.Advice);
        Assert.StartsWith("New load", sink.Status[^1]);
    }

    private sealed class FakeSwitch : ICheatSwitch
    {
        public event Action<bool>? CheatSwitched;
        public event Action<bool>? BlindSwitched;
        public void Flip(bool on) => CheatSwitched?.Invoke(on);
        public void Blind(bool on) => BlindSwitched?.Invoke(on);
    }

    // `live` and the session the game starts are both set up through LiveMode.Connect: the switch
    // behind the screws reaches live mode, and live mode reaches the game.
    [Fact]
    public async Task ConnectWiresTheSwitchToLiveModeAndTheGame()
    {
        await using var listener = new BridgeListener(port: 0);
        var connected = new TaskCompletionSource();
        listener.Connected += () => connected.TrySetResult();
        listener.Start();
        var overlay = new FakeSwitch();
        var live = LiveMode.Connect(new RecordingSink(), listener, new RecordingSink(), overlay);

        using var game = new System.Net.Sockets.TcpClient();
        await game.ConnectAsync(System.Net.IPAddress.Loopback, listener.Port);
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));

        overlay.Flip(true);
        Assert.True(live.Cheat);
        using var reader = new StreamReader(game.GetStream());
        Assert.Equal("""{"type":"cheat","on":true}""", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
    }

    // After a reconnect the bridge is told again that cheat mode is on.
    [Fact]
    public void ANewConnectionIsToldAgainThatCheatModeIsOn()
    {
        var (live, _, toGame) = NewLive();
        live.SetCheat(true);
        toGame.Clear();
        live.OnMessage(new HelloMessage(LiveMode.CheatBridgeVersion, "singleplayer"));
        Assert.Equal([new CheatMessage(true)], toGame);
    }

    // A bridge too old for cheat mode is reported when it's switched on.
    [Fact]
    public void AnOldBridgeIsReportedWhenCheatModeIsSwitchedOn()
    {
        var (live, sink, _) = NewLive();
        live.OnMessage(new HelloMessage(3, "singleplayer"));
        live.SetCheat(true);
        Assert.Equal(StatusText.OldBridgeStatus, sink.Status[^1]);
    }

    // Plays one advised shot at the dealer, followed.
    private static void Shoot(MatchRecap recap)
    {
        recap.OnAdvice(new Move(MoveKind.ShootOpponent));
        recap.OnAction(new ShotMessage(Side.Player, Side.Dealer, Shell.Live, 1));
    }

    // The recap counts the moves played with cheat mode on, in a line of its own under the recap line.
    [Fact]
    public void TheRecapCountsTheMovesPlayedWithCheatModeOn()
    {
        var recap = new MatchRecap();
        Shoot(recap);
        recap.OnCheat(true);
        Shoot(recap);
        Shoot(recap);
        recap.OnCheat(false);
        Shoot(recap);
        string text = recap.Take(out var stats)!;
        Assert.Contains("on\u20284 of 4 moves.\n" + AdviceText.CheatCountMark + "(Cheat mode on for 2 of them)\n\nYou", text);
        Assert.Equal([false, true, true, false], stats!.Moves.Select(m => m.Cheat));
    }

    // Switched on and off again between moves, or before the first: no move was played with it, so no line.
    [Fact]
    public void CheatModeWithNoMovePlayedLeavesTheRecapAlone()
    {
        var recap = new MatchRecap();
        recap.OnCheat(true);
        recap.OnCheat(false);
        Shoot(recap);
        Assert.DoesNotContain("Cheat", recap.Take());
    }

    // Still on as the next match starts, its moves count from the first; switched off before any
    // move, the next match is clean.
    [Fact]
    public void CheatModeLeftOnCountsInTheNextMatchOnlyForMovesPlayedWithIt()
    {
        var recap = new MatchRecap();
        recap.OnCheat(true);
        Shoot(recap);
        Assert.Contains("(Cheat mode on for 1 of them)", recap.Take());
        Shoot(recap);
        Assert.Contains("(Cheat mode on for 1 of them)", recap.Take());
        recap.OnCheat(false);
        Shoot(recap);
        Assert.DoesNotContain("Cheat", recap.Take());
    }

    // A look at the shells with cheat mode, then off again: the rest of that load is marked as
    // shells seen, not as cheat mode, without luck for the player. The next load is clean.
    [Fact]
    public void ShellsSeenInCheatModeAreMarkedUntilTheNextLoad()
    {
        var (live, sink, _) = NewLive();
        live.OnMessage(new HelloMessage(LiveMode.CheatBridgeVersion, "singleplayer"));
        live.OnMessage(Load(1, 4));
        live.OnMessage(new TurnMessage(Side.Player));
        live.SetCheat(true);
        live.OnMessage(Order(L, B, B, B, B));
        live.SetCheat(false);
        live.OnMessage(new ShotMessage(Side.Player, Side.Dealer, L, 1)); // 20% live: lucky, if it weren't seen
        Assert.DoesNotContain(AdviceText.LuckyFlash, sink.Status);

        live.OnMessage(Load(1, 4));
        live.OnMessage(new TurnMessage(Side.Player));
        live.OnMessage(new ShotMessage(Side.Player, Side.Dealer, L, 1)); // not seen: a lucky one
        Assert.Contains(AdviceText.LuckyFlash, sink.Status);

        live.OnMessage(new PhaseMessage("Lost"));
        live.OnMessage(new PhaseMessage("Heaven"));
        Assert.All(sink.Stats[^1].Moves, m => Assert.False(m.Cheat)); // it was off for both
        Assert.Equal([true, false], sink.Stats[^1].Moves.Select(m => m.Seen));
    }

    // A move is blind only if its advice was hidden all along: seeing it first, or peeking, spoils that
    // move and no other.
    [Fact]
    public void AMoveIsBlindOnlyIfItsAdviceWasNeverSeen()
    {
        var recap = new MatchRecap();
        var shoot = new Move(MoveKind.ShootOpponent);
        var shot = new ShotMessage(Side.Player, Side.Dealer, Shell.Live, 1);
        recap.OnAdvice(shoot);
        recap.OnBlind(true);  // seen first
        recap.OnAction(shot);
        Shoot(recap);         // hidden all along
        recap.OnAdvice(shoot);
        recap.OnBlind(false); // a peek
        recap.OnBlind(true);
        recap.OnAdvice(shoot); // the same move's advice worked out again: still seen
        recap.OnAction(shot);
        Shoot(recap);         // hidden again
        recap.OnBlind(false); // between moves, back on before the next advice: nothing seen
        recap.OnBlind(true);
        Shoot(recap);
        recap.OnBlind(false);
        Shoot(recap);         // not blind
        recap.Take(out var stats);
        Assert.Equal([false, true, false, true, true, false], stats!.Moves.Select(m => m.Blind));
    }

    // On and off again before the real order reached the panel: nothing was seen.
    [Fact]
    public void CheatModeOffBeforeTheShellsShowedDoesNotCount()
    {
        var (live, sink, _) = NewLive();
        live.OnMessage(new HelloMessage(LiveMode.CheatBridgeVersion, "singleplayer"));
        live.OnMessage(Load(1, 4));
        live.OnMessage(new TurnMessage(Side.Player));
        live.SetCheat(true);
        live.SetCheat(false);
        live.OnMessage(new ShotMessage(Side.Player, Side.Dealer, L, 1));
        Assert.Contains(AdviceText.LuckyFlash, sink.Status);
    }

    // The bridge re-sends the load after a reconnect: its shells are still the ones seen.
    [Fact]
    public void AReconnectDoesNotForgetThatTheShellsWereSeen()
    {
        var (live, sink, _) = NewLive();
        live.OnMessage(new HelloMessage(LiveMode.CheatBridgeVersion, "singleplayer"));
        live.OnMessage(Load(1, 4));
        live.OnMessage(new TurnMessage(Side.Player));
        live.SetCheat(true);
        live.OnMessage(Order(L, B, B, B, B));
        live.SetCheat(false);
        live.OnMessage(new HelloMessage(LiveMode.CheatBridgeVersion, "singleplayer"));
        live.OnMessage(new ReplayMessage(1));
        live.OnMessage(Load(1, 4));
        live.OnMessage(new TurnMessage(Side.Player));
        live.OnMessage(new ShotMessage(Side.Player, Side.Dealer, L, 1));
        Assert.DoesNotContain(AdviceText.LuckyFlash, sink.Status);
    }

    // In cheat mode the player sees every shell, so their shots get no lucky or unlucky flash or
    // sound. The dealer's shots still do: he can't see them.
    [Fact]
    public void CheatModeDropsThePlayersLuckButKeepsTheDealers()
    {
        var (live, sink, _) = NewLive();
        live.OnMessage(new HelloMessage(LiveMode.CheatBridgeVersion, "singleplayer"));
        live.SetCheat(true);
        live.OnMessage(Load(1, 4));
        live.OnMessage(Order(L, B, B, B, B));
        live.OnMessage(new TurnMessage(Side.Player));
        live.OnMessage(new ShotMessage(Side.Player, Side.Player, Shell.Blank, 0)); // 80% blank: likely anyway
        live.OnMessage(new ShotMessage(Side.Player, Side.Dealer, Shell.Live, 1));  // 25% live: lucky, if it weren't seen
        Assert.DoesNotContain(sink.Status, s => s is AdviceText.LuckyFlash or AdviceText.UnluckyFlash);
        Assert.Empty(sink.Cues);

        live.OnMessage(Load(1, 4));
        live.OnMessage(Order(L, B, B, B, B));
        live.OnMessage(new TurnMessage(Side.Dealer));
        live.OnMessage(new ShotMessage(Side.Dealer, Side.Player, Shell.Live, 1)); // 20%: the dealer got lucky
        Assert.Contains(AdviceText.DealerLuckyFlash, sink.Status);
        Assert.Equal([SoundCue.Unlucky], sink.Cues);
    }

    // A game where cheat mode showed the load's shells and was switched off again.
    private static (LiveMode Live, RecordingSink Sink) Peeked(int live, int blank, params Shell[] order)
    {
        var (mode, sink, _) = NewLive();
        mode.OnMessage(new HelloMessage(LiveMode.CheatBridgeVersion, "singleplayer"));
        mode.OnMessage(Load(live, blank));
        mode.OnMessage(new TurnMessage(Side.Player));
        Assert.False(sink.Marked);
        mode.SetCheat(true);
        mode.OnMessage(Order(order));
        Assert.False(sink.Marked);
        mode.SetCheat(false);
        return (mode, sink);
    }

    // The panel's mark: there once cheat mode is off again, gone while it is on, gone with the next load.
    [Fact]
    public void TheShellsSeenMarkShowsOnlyWhileCheatModeIsOffAgain()
    {
        var (live, sink) = Peeked(2, 3, L, B, B, L, B);
        Assert.True(sink.Marked);
        live.SetCheat(true);
        live.OnMessage(Order(L, B, B, L, B));
        Assert.False(sink.Marked);
        live.SetCheat(false);
        Assert.True(sink.Marked);

        live.OnMessage(new ShotMessage(Side.Player, Side.Dealer, L, 1));
        live.OnMessage(new TurnMessage(Side.Dealer));
        Assert.True(sink.Marked); // on the dealer's turn too
        live.OnMessage(Load(1, 4));
        live.OnMessage(new TurnMessage(Side.Player));
        Assert.False(sink.Marked);
    }

    // Switched off before the real order came: nothing was seen, so no mark.
    [Fact]
    public void NoMarkWhenCheatModeNeverShowedTheShells()
    {
        var (live, sink, _) = NewLive();
        live.OnMessage(new HelloMessage(LiveMode.CheatBridgeVersion, "singleplayer"));
        live.OnMessage(Load(1, 4));
        live.OnMessage(new TurnMessage(Side.Player));
        live.SetCheat(true);
        live.SetCheat(false);
        Assert.False(sink.Marked);
    }

    // The match ending takes the mark off the recap.
    [Fact]
    public void TheMarkGoesWhenTheMatchEnds()
    {
        var (live, sink) = Peeked(2, 3, L, B, B, L, B);
        live.OnMessage(new PhaseMessage("Lost"));
        Assert.False(sink.Marked);
    }

    // Knowing some shells fairly isn't enough; once the magnifier and the counts give every one left,
    // the mark goes, on the panel and for the next moves in the stats.
    [Fact]
    public void ShellsWorkedOutFairlyEndTheMark()
    {
        var (live, sink) = Peeked(2, 2, B, L, L, B);
        live.OnMessage(new ItemMessage(Side.Player, Item.MagnifyingGlass));
        live.OnMessage(new RevealMessage(0, B, Item.MagnifyingGlass));
        live.OnMessage(new TurnMessage(Side.Player));
        Assert.True(sink.Marked); // one of four known
        live.OnMessage(new ShotMessage(Side.Player, Side.Player, B, 0));
        live.OnMessage(new TurnMessage(Side.Player));
        Assert.True(sink.Marked); // 2 live, 1 blank, in some order
        live.OnMessage(new ItemMessage(Side.Player, Item.BurnerPhone));
        live.OnMessage(new RevealMessage(2, B, Item.BurnerPhone));
        live.OnMessage(new TurnMessage(Side.Player));
        Assert.False(sink.Marked); // the last is blank, so the other two are live
        live.OnMessage(new ShotMessage(Side.Player, Side.Dealer, L, 1));

        live.OnMessage(new PhaseMessage("Lost"));
        live.OnMessage(new PhaseMessage("Heaven"));
        var seen = sink.Stats[^1].Moves.Select(m => m.Seen).ToArray();
        Assert.True(seen[0]);
        Assert.False(seen[^1]);
        Assert.DoesNotContain("Cheat", sink.Status[^1]); // no move counts as played with cheat mode
    }

    // Cheat mode on: cheat, not seen. Off again in the same load: seen, not cheat. The recap counts only the first.
    [Fact]
    public void AMoveIsEitherCheatModeOrShellsSeen()
    {
        var recap = new MatchRecap();
        recap.OnCheat(true, seen: true);
        Shoot(recap);
        recap.OnCheat(false, seen: true);
        Shoot(recap);
        recap.OnCheat(false);
        Shoot(recap);
        Assert.Contains("(Cheat mode on for 1 of them)", recap.Take(out var stats));
        Assert.Equal([(true, false), (false, true), (false, false)], stats!.Moves.Select(m => (m.Cheat, m.Seen)));
    }

    // The message the overlay gets, there and back.
    [Fact]
    public void TheMarkSurvivesTheWire()
    {
        var line = OverlayMessage.ForShellsSeen(true).ToLine();
        Assert.Equal("""{"type":"shellsSeen","on":true}""", line);
        Assert.Equal((OverlayMessage.ShellsSeenType, true), (OverlayMessage.TryParse(line)!.Type, OverlayMessage.TryParse(line)!.On));
    }
}
