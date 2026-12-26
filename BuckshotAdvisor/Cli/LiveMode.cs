using System.Net.Sockets;
using BuckshotAdvisor.Core;
using BuckshotAdvisor.Core.Bridge;
using BuckshotAdvisor.Core.Overlay;
using static BuckshotAdvisor.Core.Overlay.StatusText;

namespace BuckshotAdvisor.Cli;

/// <summary>
/// `BuckshotAdvisor live`: waits for the game, tracks what the player can see, and shows the best
/// moves (in the console and the overlay) every time it is the player's turn to act.
///
/// Cheat mode (<see cref="SetCheat"/>, switched from the overlay): two trackers see every message, a
/// fair one and a cheat one that also uses the real shell order (see <see cref="KnowledgeTracker"/>).
/// The advice comes from the cheat one while cheat mode is on, so switching it off goes straight back
/// to exactly the fair advice. The luck flashes always use the fair odds: what the shot looked like.
/// </summary>
public sealed class LiveMode(IAdviceSink sink)
{
    /// <summary>
    /// The search for the player's move. It starts as soon as the position is known (see
    /// <see cref="StartEarlySolve"/>), while the game is still putting the gun down, racking or
    /// finishing an item, so by the time the player can act it is usually done already.
    /// </summary>
    public const int SolveBudgetMs = 1500;
    /// <summary>
    /// How long it may think on, in the background, when that wasn't enough for the whole load. Nearly always
    /// that is the first move of a load, while the dealer is still putting the shells in. The player never
    /// waits for it.
    /// </summary>
    private const int ThinkOnMs = 8000;
    private const int DealerTurnBudgetMs = 300; // the dealer's turn card: he acts again within a second or two

    // Every message and switch is handled under this lock, one at a time.
    private readonly object _gate = new();
    private KnowledgeTracker _tracker = new();                  // what the player can see
    private KnowledgeTracker _cheatTracker = new(cheat: true);  // the same, plus the real shell order
    private bool _cheat;            // cheat mode is on: advise from _cheatTracker
    private bool _shellsSeen;       // cheat mode showed this load's shells: the stats mark the moves played once it's off
    private bool _shellsSeenShown;  // the panel was told so (see ShowShellsSeen)
    private int? _bridgeVersion;    // the protocol the game's bridge said hello with (null: no hello yet)
    private readonly AchievementWatch _achievements = new(); // Steam's answers, and what the notes go by
    // The last "shells don't add up" reason shown, so it's shown once.
    private string? _lastProblem;
    // Key of the position whose advice is on screen (null when a status is up).
    private UInt128? _lastAdvised;
    private bool _advisedSelfShot;  // that advice was to shoot yourself (or either side)
    private EarlySolve? _early;     // the player's next position, searched ahead of their turn
    private bool _atTable = true; // until the bridge says otherwise
    private bool _waitForLoad;     // a phase is on screen: whatever advice was current is stale
    private bool _matchEnded;      // its status stays up while the game changes scenes
    private bool _afterLoss;       // lost, and back in the restroom without the menu in between
    private bool _hurtBySelf;      // what last cost the player health was their own shot or medicine
    private bool _askedWhy;        // "Why?" went up for the shot being fired, or the one that just killed the player
    private bool _lostBySelf;      // and so it was when the run was lost
    private bool _afterRoundWon;   // the next item box is the first of a new round
    private int _statusCount;      // statuses shown so far, so a delayed change knows nothing came since
    private int _flash;            // the flash on screen (0: none); a later one cancels its end
    // Counts flashes, so each one can tell whether a later one replaced it.
    private int _flashCount;
    private readonly List<Action> _held = []; // what comes during a flash, shown once it ends
    // Counts followed moves and luck over the match, for the recap.
    private readonly MatchRecap _recap = new();
    private string? _waiverStatus;   // "Sign the waiver." while it is on screen: the name slots go under it
    private string _waiverName = ""; // the name typed on the waiver so far
    private string? _boxStatus;      // the item box's line while it is on screen: the picks go under it
    private string _picks = "";      // items taken from the box so far, "1/4"
    private string? _lastPhase;      // the last phase: a GOD right after the box is the form pulled from it (GodHumWanted)
    private bool _typedGodHummed;    // GOD typed on the waiver already hummed once this session
    private bool _warnedGameUpdated; // the game-updated pop-up has been put up this session (see CompatMessage)
    private int _replayLeft;         // messages still to come of the bridge's replay (see ReplayMessage)
    private MatchStats? _deathStats; // the stats of the match just died in, until the gates, the restroom or the menu offers them
    private string? _deathRecap;     // and its recap, for the gates
    private string? _endStatus;      // the "Lost"/"Heaven"/"Ending" status (with the recap, but for "Lost"), shown again if a reconnect re-sends the phase
    private MatchStats? _endStats;   // and its detailed stats, if any
    private bool _replaySeenBefore;  // that replay is of a load this session already counted in the recap
    // What the dealer did this load that could tell him the chambered shell (see DealerMayKnowShell).
    // Public moves only: the player sees him use these items too. Neither touches the advice, which
    // models the dealer's knowledge itself (Rules, DealerPolicy).
    private bool _dealerSawShell; // he used a magnifier or an inverter on the shell now chambered
    private bool _dealerPhoned;   // he used a burner phone at some point this load

    /// <summary>
    /// Cheat mode was switched on while the panel showed a position: the shell order the bridge sends
    /// in answer redoes it (once), so the switch changes the numbers on screen without waiting for the
    /// player's or the dealer's next move.
    /// </summary>
    private bool _redoOnOrder;

    /// <summary>
    /// Runs the "why" for each advice off the listener's thread, so the next game message isn't
    /// held up. Tests swap in a synchronous runner.
    /// </summary>
    public Action<Action> RunInBackground { get; init; } = work => Task.Run(work);

    /// <summary>The first bridge protocol that can send the real shell order (see <see cref="ShellsMessage"/>).</summary>
    public const int CheatBridgeVersion = 4;

    /// <summary>
    /// The first bridge protocol that sends the achievements a phase can earn. An older bridge
    /// sends nothing about them, which isn't the same as Steam not answering: no notes then.
    /// </summary>
    public const int AchievementBridgeVersion = 9;
    /// <summary>The bridge also says which of the shotgun's achievements the player has, at the table (protocol 10).</summary>
    public const int TurnAchievementBridgeVersion = 10;
    /// <summary>The bridge's turn message also says how many items the game counts as used this turn (protocol 11).</summary>
    public const int UsedCountBridgeVersion = 11;

    /// <summary>
    /// Sends a message to the game's bridge (the cheat switch); false when no game is connected.
    /// <see cref="RunAsync"/> points it at the listener; tests watch it.
    /// </summary>
    public Func<BridgeMessage, bool> SendToGame { get; init; } = _ => false;

    /// <summary>The tracker the advice comes from: the cheat one while cheat mode is on.</summary>
    private KnowledgeTracker Active => _cheat ? _cheatTracker : _tracker;

    /// <summary>True while cheat mode is on.</summary>
    public bool Cheat { get { lock (_gate) return _cheat; } }

    /// <summary>
    /// Blind mode (the overlay's eye) went on or off: the recap notes it on each move after. Safe from any thread.
    /// </summary>
    public void SetBlind(bool on)
    {
        lock (_gate) _recap.OnBlind(on);
    }

    /// <summary>"New load" with its shell counts, which the game shows too, so blind mode keeps them.</summary>
    private void ShowLoad(LoadMessage load) => ShowStatus($"New load: {load.Live} live, {load.Blank} blank.");

    /// <summary>
    /// Switches cheat mode on or off: tells the game's bridge (which only sends the real shell order
    /// while it is on), the sinks, and the recap. If the panel shows a position (the player's advice
    /// or the dealer's turn card), it is worked out again from the other tracker: at once when
    /// switching off, or once the real shell order is in when switching on (see
    /// <see cref="_redoOnOrder"/>). Safe from any thread.
    /// </summary>
    public void SetCheat(bool on)
    {
        lock (_gate)
        {
            // Already in that mode: nothing to do.
            if (_cheat == on) return;
            _cheat = on;
            // Tell the game's bridge first.
            bool told = SendToGame(new CheatMessage(on));
            ShowShellsSeen();
            sink.ShowCheat(on);
            _recap.OnCheat(on, _shellsSeen);
            _lastProblem = Active.OutOfSyncReason;
            _redoOnOrder = false;
            // The game's bridge is older than cheat mode.
            if (on && _bridgeVersion < CheatBridgeVersion) { ShowStatus(OldBridgeStatus); return; }
            // A status is up (between loads, a phase, a flash's end): the next turn brings the advice.
            if (_lastAdvised == null) return;
            // The bridge answers at once with the real shells: redo it then, not now and again then.
            if (on && told) { _redoOnOrder = true; return; }
            RedoPosition();
        }
    }

    /// <summary>
    /// The panel shows this position now. In cheat mode with the real order in, the player has seen the
    /// load's shells: switching off doesn't undo that, so it lasts until the next load, or until they
    /// know every shell left without it (see <see cref="KnowsShellsFairly"/>).
    /// </summary>
    private void NoteShellsSeen(GameState state)
    {
        if (_shellsSeen || !_cheat || state.Known.Take(state.Remaining).Contains(ShellKnowledge.Unknown) || KnowsShellsFairly()) return;
        _shellsSeen = true;
        _recap.OnCheat(_cheat, _shellsSeen);
    }

    /// <summary>
    /// The player knows every shell left without cheat mode: from the magnifier, the phone or the counts.
    /// Having seen them in cheat mode tells them nothing more.
    /// </summary>
    private bool KnowsShellsFairly()
    {
        if (!_tracker.IsReady || _tracker.State.Remaining == 0) return false;
        var state = _tracker.State.Clone();
        state.Normalize();
        return !Advice.ShellsAsShown(state).Contains(ShellKnowledge.Unknown);
    }

    /// <summary>
    /// Tells the panel whether cheat mode has shown the shells left, for its mark. Only while a load
    /// is being played: not between loads, nor once the match is over.
    /// </summary>
    private void ShowShellsSeen()
    {
        bool shown = _shellsSeen && InPlay() && Active.State.Remaining > 0;
        if (shown == _shellsSeenShown) return;
        _shellsSeenShown = shown;
        sink.ShowShellsSeen(shown);
    }

    /// <summary>The position on the panel, worked out again: the dealer's turn card or the player's advice.</summary>
    private void RedoPosition()
    {
        ClearAdvice();
        if (DealersTurnInPlay()) ShowDealerTurn();
        else ShowAdvice();
    }

    /// <summary>
    /// The GOD hum: always for the rare form pulled from the item box, but for GOD typed on the
    /// waiver only the first time this session, so retyping it can't spam it.
    /// </summary>
    private bool GodHumWanted(bool fromBox)
    {
        // From the item box: always hum.
        if (fromBox) return true;
        // Typed on the waiver: only the first time.
        if (_typedGodHummed) return false;
        _typedGodHummed = true;
        return true;
    }

    /// <summary>
    /// How long the way to the table takes: <see cref="StatusText.SeatStatus"/> until then, just
    /// <see cref="StatusText.SeatSettledStatus"/> after it (see <see cref="SettleSeat"/>).
    /// </summary>
    public static readonly TimeSpan SeatWalkTime = TimeSpan.FromSeconds(5.5);

    /// <summary>Phases after which the game changes scene: their status stays up meanwhile.</summary>
    private static bool EndsTheMatch(string phase) => phase is "Died" or "Lost" or "Heaven" or "Ending";

    /// <summary>Phases that come after the load they belong to, so its advice is still to come.</summary>
    private static bool KeepsTheLoad(string phase) => phase is "Loading" or "Table";

    /// <summary>How long a luck flash (see <see cref="StatusText.LuckFor"/>) stays up after a shot went the unlikely way.</summary>
    public static readonly TimeSpan FlashTime = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Runs <c>work</c> after a delay, off the listener's thread (the end of a flash). Tests swap
    /// in one they trigger themselves.
    /// </summary>
    public Action<TimeSpan, Action> Schedule { get; init; } =
        (delay, work) => Task.Delay(delay).ContinueWith(_ => work(), TaskScheduler.Default);

    /// <summary>
    /// True when the dealer may have known the chambered shell, so his shot was no gamble and gets
    /// no "Dealer got lucky." / "Dealer got unlucky.":
    /// - he looked at it with a magnifier, or inverted it (the game's dealer only inverts a blank he
    ///   knows; DealerIntelligence.DealerChoice), until it leaves the gun;
    /// - in double or nothing, he used a burner phone this load: that dealer remembers the shell the
    ///   phone told him and shoots by it when it comes up (DealerIntelligence.FigureOutShell). Which
    ///   shell it was is his secret, so any of his later shots this load may be informed. In a normal
    ///   match the game's dealer never uses what his phone told him, so it doesn't count there.
    /// A dealer that knew from the counts alone (all live, all blank, the last shell) shot at 0% or
    /// 100%, which <see cref="StatusText.LuckFor"/> never flashes anyway.
    /// </summary>
    private bool DealerMayKnowShell(bool doubleOrNothing) => _dealerSawShell || (doubleOrNothing && _dealerPhoned);

    /// <summary>
    /// Keeps <see cref="_dealerSawShell"/> and <see cref="_dealerPhoned"/> up to date: a load forgets
    /// both, a shell leaving the gun (shot or racked) forgets what he saw of it.
    /// </summary>
    private void WatchDealerKnowledge(BridgeMessage message)
    {
        switch (message)
        {
            case LoadMessage:
                _dealerSawShell = _dealerPhoned = false;
                break;
            case ShotMessage or EjectMessage:
                _dealerSawShell = false;
                break;
            case ItemMessage { By: Side.Dealer } item:
                if (item.Used is Item.MagnifyingGlass or Item.Inverter) _dealerSawShell = true;
                if (item.Used == Item.BurnerPhone) _dealerPhoned = true;
                break;
        }
    }

    /// <summary>
    /// Listens for the game's bridge on 127.0.0.1:<paramref name="port"/> (newline-delimited JSON, see
    /// <see cref="Core.Bridge.BridgeListener"/>) and plays each match along: statuses between turns, advice
    /// on the player's turn. Returns the process exit code.
    /// </summary>
    /// <param name="port">The TCP port the bridge connects to.</param>
    /// <param name="overlay">Show advice in the separate overlay window.</param>
    public static async Task<int> RunAsync(int port, bool overlay)
    {
        // Status lines always go to the console; the overlay too unless --no-overlay.
        var console = new ConsoleAdviceSink();
        using var window = overlay ? OverlayProcessSink.Start() : null;
        if (window?.Problem is { } problem)
            console.ShowStatus($"No overlay window ({problem}).");
        await using var listener = new BridgeListener(port);

        // Send everything to both when there's an overlay.
        var sink = Connect(listener, console, window);

        // Take the port; a busy one means another advisor is already running.
        try { listener.Listen(); }
        catch (SocketException e)
        {
            Console.Error.WriteLine($"Port {port} is busy ({e.Message}). Is Buckshot Advisor already open?");
            return 1;
        }

        console.ShowStatus(window is { Problem: null }
            ? "Buckshot Advisor is running. Ctrl+Alt+Q (or Ctrl+C here) to quit."
            : "Buckshot Advisor is running. Ctrl+C to quit.");
        ShowFirstStatus(sink, listener, WaitingForGame);

        // Wait until Ctrl+C or Ctrl+Alt+Q.
        var quit = new TaskCompletionSource<bool>();
        QuitOnCtrlC(quit, true);
        // Ctrl+Alt+Q on the overlay quits everything, not just the window.
        QuitWithOverlay(window, quit, true);
        await quit.Task;
        Console.WriteLine("Buckshot Advisor closed.");
        return 0;
    }

    /// <summary>
    /// A live mode plugged into everything it works with: the game's messages from
    /// <paramref name="listener"/>, the cheat switch sent back to the game through it, and the switch
    /// behind the overlay's screws (<paramref name="cheatSwitch"/>, none without an overlay). Both
    /// `live` and the session the game starts (<see cref="GameSession"/>) are set up through here,
    /// so neither can miss a part.
    /// </summary>
    public static LiveMode Connect(IAdviceSink sink, BridgeListener listener, IAdviceSink console, ICheatSwitch? cheatSwitch)
    {
        // Live mode that sends the cheat switch to the game through the listener.
        var live = new LiveMode(sink) { SendToGame = listener.Send };
        live.Attach(listener, console);
        // The overlay's switches drive cheat mode and blind mode.
        if (cheatSwitch != null)
        {
            cheatSwitch.CheatSwitched += live.SetCheat;
            cheatSwitch.BlindSwitched += live.SetBlind;
        }
        return live;
    }

    /// <summary>
    /// <see cref="Connect(IAdviceSink, BridgeListener, IAdviceSink, ICheatSwitch?)"/> with everything
    /// sent to the console and, when there is one, the overlay <paramref name="window"/>. Returns that sink.
    /// </summary>
    internal static IAdviceSink Connect(BridgeListener listener, ConsoleAdviceSink console, OverlayProcessSink? window)
    {
        IAdviceSink sink = window != null ? new MultiAdviceSink(console, window) : console;
        Connect(sink, listener, console, window);
        return sink;
    }

    /// <summary>
    /// Puts up the panel's first status, and only then lets the game's messages in, so it can't cover one
    /// of them. The brain then warms up while the game starts (see <see cref="BrainWarmUp"/>).
    /// </summary>
    internal static void ShowFirstStatus(IAdviceSink sink, BridgeListener listener, string status)
    {
        sink.ShowStatus(status);
        listener.Start();
        BrainWarmUp.Start();
    }

    /// <summary>Completes <paramref name="quit"/> with <paramref name="reason"/> on Ctrl+C in the console.</summary>
    internal static void QuitOnCtrlC<T>(TaskCompletionSource<T> quit, T reason) =>
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; quit.TrySetResult(reason); };

    /// <summary>
    /// Completes <paramref name="quit"/> with <paramref name="reason"/> once the player quits the overlay
    /// with Ctrl+Alt+Q (or already has).
    /// </summary>
    internal static void QuitWithOverlay<T>(OverlayProcessSink? window, TaskCompletionSource<T> quit, T reason)
    {
        if (window == null) return;
        window.QuitByUser += () => quit.TrySetResult(reason);
        if (window.WasQuitByUser) quit.TrySetResult(reason);
    }

    /// <summary>
    /// Takes the game's messages from <paramref name="listener"/>. Unreadable lines are only
    /// mentioned on <paramref name="console"/>; a lost game shows "waiting" everywhere.
    /// </summary>
    public void Attach(BridgeListener listener, IAdviceSink console)
    {
        // A lost game: mute and show "waiting".
        listener.Disconnected += () => { lock (_gate) { sink.SetVolume(0); ShowStatus(WaitingForGame); } };
        // An unreadable line is only mentioned on the console.
        listener.BadLine += (_, error) => console.ShowStatus($"Skipped an unreadable game message ({error}).");
        // Every message goes to OnMessage.
        listener.MessageReceived += OnMessage;
    }

    /// <summary>Called on the listener's thread, one message at a time.</summary>
    public void OnMessage(BridgeMessage message)
    {
        lock (_gate)
        {
            try
            {
                Handle(message);
            }
            catch (Exception e)
            {
                // A bug in here must not take the listener down with it.
                ShowStatus($"Error reading the game ({message.GetType().Name}: {e.Message}).");
            }
        }
    }

    private void Handle(BridgeMessage message)
    {
        if (message is ReplayMessage replay)
        {
            // A new connection re-sends the load so far. Played before (the connection dropped and
            // came back), it is already in the recap; either way its shots are old news.
            _replayLeft = Math.Max(0, replay.Count);
            _replaySeenBefore = _tracker.HasLoad;
            return;
        }
        // Count down the replayed messages.
        bool replayed = _replayLeft > 0;
        if (replayed) _replayLeft--;
        switch (message)
        {
            // The game's volume: pass it to the overlay's sounds.
            case VolumeMessage volume: sink.SetVolume(volume.Level); return;
            case CompatMessage compat: OnCompat(compat); return;
            case HelloMessage hello: OnHello(hello); return;
            // Where the player is in the intro or the match. Before the table gate below: the first
            // step happens on the main menu.
            case PhaseMessage phase: OnPhase(phase); return;
            case NameMessage name: OnName(name); return;
            case PicksMessage picks: OnPicks(picks); return;
            case AimMessage { Target: Side.Player }: OnAim(); return;
        }
        // Everything else is about the table: ignore it while not at one.
        if (_atTable) OnTable(message, replayed);
    }

    private void OnCompat(CompatMessage compat)
    {
        // Before the table gate: the bridge checks the game's scripts at the main menu. The
        // pop-up comes once per session, however often the bridge (re)connects and says it.
        if (compat.Missing.Count > 0 && !_warnedGameUpdated)
        {
            _warnedGameUpdated = true;
            sink.ShowGameUpdated(compat.Missing);
        }
    }

    private void OnHello(HelloMessage hello)
    {
        // "unsupported" means no singleplayer table: the main menu, or multiplayer. Forget the
        // last match and ignore what follows (the bridge replays that old match after it) until
        // a singleplayer table appears.
        bool atTable = hello.Mode == "singleplayer";
        // Which protocol this bridge speaks (see CheatBridgeVersion and the ones after it).
        _bridgeVersion = hello.Version;
        // A new connection starts fair: tell this bridge again that cheat mode is on.
        if (_cheat) SendToGame(new CheatMessage(true));
        if (!atTable && _atTable)
        {
            // The same brain as before: another choice counts from the next time the game starts.
            _tracker = _tracker.Fresh();
            _cheatTracker = _cheatTracker.Fresh();
            ClearAdvice();
            _lastProblem = null;
            if (!_matchEnded)
            {
                // Left mid-match (quit to the menu): that match's recap is dropped, so it doesn't
                // add to the next one. After a death the match goes on after the revive: keep it.
                _recap.Take();
                // After a death or the ending the game passes through scenes with no table: keep
                // saying what happened rather than "waiting".
                ShowStatus(WaitingForGame);
            }
        }
        _atTable = atTable;
    }

    private void OnPhase(PhaseMessage phase)
    {
        string? before = _lastPhase;
        _lastPhase = phase.Phase;
        _achievements.Remember(phase.Achieved);
        // A reconnect re-sends the phase on screen. The recap was taken the first time, so taking
        // it again would come back empty: show the same status and stats again instead.
        if (_matchEnded && phase.Phase == before && phase.Phase is "Lost" or "Heaven" or "Ending" && _endStatus is { } end)
        {
            ShowStatus(end);
            if (_endStats is { } again) Show(() => sink.ShowMatchStats(again), adds: true);
            return;
        }
        // The main menu always means the match is over: one left during the death scene (whose
        // "unsupported" hello keeps the recap for the revive) must not add to the next one.
        if (phase.Phase == "Menu") _recap.Take();
        // The first box of a new round gets its own words; later boxes are "new items". The
        // last round's warning and the health counter come between the win and its box.
        bool firstBox = _afterRoundWon && phase.Phase is "Items" or "ItemsFull" or "God";
        _afterRoundWon = phase.Phase == "RoundWon" || firstBox
            || (_afterRoundWon && phase.Phase is "FinalRound" or "Rounds" or "ClearingTable");
        // Where the last move's win chance ended up, for the detailed stats.
        if (phase.Phase is "RoundWon" or "Won") _recap.OnRoundEnd(won: true);
        if (phase.Phase is "Won" or "DoubleOrNothing" or "CashOut") _recap.OnGameWon(); // double or nothing: the next moves are another game
        else if (phase.Phase is "Died" or "Lost") _recap.OnRoundEnd(won: false);
        // Show the phase's status (the first box of a round gets its own words).
        if ((firstBox && phase.Phase == "Items" ? FirstBoxStatus : PhaseStatus(phase.Phase, phase.Round)) is not { } status) return;
        // Straight back in the restroom after a lost run (double or nothing): say so there too.
        _afterLoss = phase.Phase == "Lost" || (_afterLoss && phase.Phase is "Heaven" or "Door" or "Pills" or "PillsTaken");
        if (_afterLoss && phase.Phase is "Door" or "Pills") status = AfterLoss(status, _lostBySelf);
        if (phase.Phase is "Died" or "Lost" && _hurtBySelf && _askedWhy) status = SuicideStatus;
        // Add any achievement note under it.
        if (_bridgeVersion >= AchievementBridgeVersion) status = AdviceText.WithNote(status, _achievements.PhaseNote(phase, before));
        MatchStats? stats = null;
        // Dead: only that, as the game moves on within seconds. The stats come with the next one.
        if (phase.Phase == "Lost")
        {
            _lostBySelf = _hurtBySelf;
            _deathRecap = _recap.Take(out _deathStats);
            (_endStatus, _endStats) = (status, null);
        }
        // The match goes on after the revival: its moves so far, and the recap keeps counting.
        else if (phase.Phase == "Died") _deathStats = _recap.StatsSoFar();
        else
        {
            if (phase.Phase == "Revived") stats = _recap.StatsSoFar();
            else if (phase.Phase is "Heaven" or "Door" or "Pills" or "Menu") stats = _deathStats;
            // At the gates there is time to read the recap.
            if (phase.Phase == "Heaven")
            {
                status = AfterLoss(_deathRecap ?? "", _lostBySelf).TrimEnd();
                (_endStatus, _endStats) = (status, stats);
            }
            _deathStats = null;
            _deathRecap = null;
        }
        // Got away with the cash: add the recap.
        if (phase.Phase == "Ending")
        {
            if (_recap.Take(out stats) is { } recap) status += " " + recap;
            (_endStatus, _endStats) = (status, stats);
        }
        // The round, the match or the load is over: so is its advice. Not while the dealer
        // loads the shells just counted: their advice comes with the player's turn.
        if (!KeepsTheLoad(phase.Phase)) _waitForLoad = true;
        // The waiver and the box get extra lines under the status.
        if (phase.Phase == "Waiver") ShowWaiver(status);
        else if (phase.Phase == "Items") ShowBox(status);
        else ShowStatus(status);
        if (phase.Phase == "Seat") SettleSeat(status);
        // Once back from any death, or at the ending: the button for the detailed stats window.
        if (stats != null) Show(() => sink.ShowMatchStats(stats), adds: true);
        if (phase.Phase == "God" && GodHumWanted(fromBox: before is "Items" or "ItemsFull"))
            sink.PlayCue(SoundCue.God);
        _matchEnded = EndsTheMatch(phase.Phase);
    }

    private void OnName(NameMessage name)
    {
        // Each letter typed on the waiver fills the next slot under "Sign the waiver.".
        _waiverName = name.Name;
        if (_waiverStatus is { } waiver) ShowWaiver(waiver);
    }

    private void OnPicks(PicksMessage picks)
    {
        // Each item taken counts up under the box line. When the box goes away (no count any
        // more) the items are down: "Hold on..." until the game moves on.
        bool boxGone = picks.Picks == "" && _picks != "";
        _picks = picks.Picks ?? ""; // a malformed message may carry none
        if (boxGone && _boxStatus != null) ShowStatus(HoldOnStatus);
        else if (_boxStatus is { } box) ShowBox(box);
    }

    /// <summary>
    /// The player is about to shoot themselves: "Why?" in place of the advice, if the advice was
    /// something else, a live shell would kill them, and as far as the panel knows it is live or more
    /// likely live than blank. The shot, and whatever follows it, then takes over as always.
    /// </summary>
    private void OnAim()
    {
        // Only over the player's advice.
        if (!_atTable || _lastAdvised == null || _advisedSelfShot || !PlayersTurnInPlay()) return;
        var state = Position().State;
        int damage = state.SawActive ? 2 : 1;
        if (state.PlayerHp <= damage && state.ChanceCurrentLive() > 0.5) { _askedWhy = true; ShowStatus(WhyStatus); }
    }

    /// <summary>A message about the table: the trackers, the recap, the luck flashes and the panel.</summary>
    private void OnTable(BridgeMessage message, bool replayed)
    {
        // The odds the player shot at, before the shot is counted. Not InPlay(): the new health of
        // a killing shot comes before it.
        // A dealer that may have known the shell (see DealerMayKnowShell) didn't get lucky: he knew.
        // Nor does the player in cheat mode, or who saw this load's shells in it. The dealer's luck still counts.
        string? luck = !replayed && message is ShotMessage shot && !_waitForLoad && _tracker.IsReady && _tracker.State.Remaining > 0
                && !(shot.Shooter == Side.Dealer && DealerMayKnowShell(_tracker.State.DoubleOrNothing))
                && !(shot.Shooter == Side.Player && (_cheat || _shellsSeen))
            ? LuckFor(shot, _tracker.State.ChanceCurrentLive())
            : null;
        WatchDealerKnowledge(message);
        _hurtBySelf = message switch
        {
            LoadMessage => false,
            ShotMessage { Target: Side.Player, Result: Shell.Live } hit => hit.Shooter == Side.Player,
            ItemMessage { By: Side.Player, Medicine: MedicineResult.Hurt } => true,
            _ => _hurtBySelf,
        };
        if (message is LoadMessage or TurnMessage or ShotMessage { Result: Shell.Blank }) _askedWhy = false; // survived
        _achievements.Track(message, bridgeCounts: _bridgeVersion >= UsedCountBridgeVersion);

        // A health drop in a state line is a shot about to be reported (its line follows), not news.
        bool hpDropped = message is StateMessage hp && (hp.PlayerHp < Active.State.PlayerHp || hp.DealerHp < Active.State.DealerHp);

        // New shells: nobody has seen these yet (a reconnect re-sends the load, which stays seen).
        if (message is LoadMessage && !(replayed && _replaySeenBefore))
        {
            _shellsSeen = false;
            _recap.OnCheat(_cheat);
        }

        // Count the player's action for the recap, then update both trackers.
        if (!(replayed && _replaySeenBefore)) _recap.OnAction(message);
        _tracker.Apply(message);
        _cheatTracker.Apply(message);
        // Every shell left worked out fairly: the next moves are no longer marked as shells seen.
        if (_shellsSeen && KnowsShellsFairly())
        {
            _shellsSeen = false;
            _recap.OnCheat(_cheat);
        }
        // A lucky or unlucky shot: count it and flash it.
        if (luck != null && _tracker.IsReady)
        {
            _recap.OnLuck(luck);
            Flash(luck);
        }

        // A replayed load puts nothing on the panel until it is all in: the bridge follows it with
        // the turn, if it is the player's; if it is the dealer's, his card says where things stand.
        bool show = !replayed;
        // Update the panel for what just happened.
        switch (message)
        {
            case LoadMessage load:
                _waitForLoad = false;
                _matchEnded = false;
                // The advice waits for the player's turn: the dealer loads these shells first.
                if (show) ShowLoad(load);
                break;
            // The player's turn: show the advice.
            case TurnMessage { Side: Side.Player } when show:
                ShowAdvice();
                break;
            // His phone changes what he knows and his tray, and the tray only comes in the state line
            // right behind: one card then, not one here from half the change.
            case ItemMessage { By: Side.Dealer, Used: Item.BurnerPhone }:
                break;
            // Something happened on the dealer's turn: update his card.
            case ShotMessage or ItemMessage or EjectMessage or InvertMessage when show && DealersTurnInPlay():
                ShowDealerTurn();
                break;
            // His tray and health after an item only come in the state line that follows the item's.
            case StateMessage when show && !hpDropped && DealersTurnInPlay():
                ShowDealerTurn();
                break;
            case ShellsMessage when _redoOnOrder && _cheat:
                _redoOnOrder = false;
                if (_lastAdvised != null) RedoPosition(); // unless a status took its place meanwhile
                break;
        }
        if (replayed && _replayLeft == 0 && DealersTurnInPlay()) ShowDealerTurn();

        // Tell the player once if the tracker lost count.
        if (Active.OutOfSyncReason != _lastProblem)
        {
            _lastProblem = Active.OutOfSyncReason;
            // Not between loads or after the match: a late event there must not replace the phase's
            // status (or the recap). The next load starts the count over anyway.
            if (_lastProblem != null && !_waitForLoad && !_matchEnded)
                ShowStatus($"Shells don't add up ({_lastProblem}). Advice is back at the next load.");
        }

        // Start searching the player's next position early.
        if (!replayed || _replayLeft == 0) StartEarlySolve();
    }

    /// <summary>A search started before the player's turn, for the position it was started on.</summary>
    private sealed class EarlySolve(UInt128 key, GameState state)
    {
        private readonly Solver _solver = new(), _whole = new();
        private readonly TaskCompletionSource<Advice?> _advice = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // The advice for the whole load, once the search that thinks on has it.
        private volatile Advice? _better;

        public UInt128 Key => key;

        public void Stop()
        {
            _solver.Stop();
            _whole.Stop();
        }

        /// <summary>
        /// The best advice there is now: waits only for the first search, and ends the one that thinks on. Null when
        /// the search was stopped.
        /// </summary>
        public (Advice Advice, Solver Solver)? Take()
        {
            var first = _advice.Task.GetAwaiter().GetResult();
            _whole.Stop();
            return _better is { } better ? (better, _whole) : first != null ? (first, _solver) : null;
        }

        public void Run()
        {
            try
            {
                var advice = Solve(_solver, state.Clone());
                bool done = advice == null || _solver.Exact;
                // Its results aren't needed for the reasons, and the next search needs the room.
                if (!done) _solver.Release(handBack: false);
                _advice.SetResult(advice);
                if (done) return;
            }
            catch (Exception e)
            {
                _advice.TrySetException(e);
                return;
            }
            ThinkOn();
        }

        private void ThinkOn()
        {
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; // the game goes first
            Advice? advice = null;
            try
            {
                var moves = _whole.AnalyzeWholeLoad(state, ThinkOnMs);
                if (_whole.Exact) advice = Advice.From(state, moves, _whole);
            }
            catch (Exception)
            {
                // The first advice stands.
            }
            // Stopped for the player's turn: handing back the memory halts everything for a moment, so the advice goes first.
            if (_whole.Stopped) Thread.Sleep(500);
            // The reasons come from what the search noted, not from its stored results.
            _whole.Release();
            _better = advice;
        }
    }

    /// <summary>
    /// When the game has handed the turn to the player but isn't ready for them yet (the bridge's
    /// turn message comes once the shotgun can be picked up), starts their search in the background,
    /// so <see cref="ShowAdvice"/> only has to wait for what's left of it. That includes ordering and
    /// wording the moves, which can take longer than the search. A newer position stops the older search.
    /// </summary>
    private void StartEarlySolve()
    {
        // Only when it will be the player's turn with shells left.
        if (!PlayersTurnInPlay()) return;
        var (state, key) = Position();
        // Already advised, or already being searched.
        if (key == _lastAdvised || _early?.Key == key) return;

        // Stop the older search: this position replaces it.
        _early?.Stop();
        // Not RunInBackground: the advice waits for this one, so it must always run. Its own thread,
        // not the thread pool, so it starts at once even while pool threads are busy or blocked.
        _early = new EarlySolve(key, state);
        Task.Factory.StartNew(_early.Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    // The advice for the position, or null when the search was stopped on the way.
    private static Advice? Solve(Solver solver, GameState state)
    {
        var moves = solver.Analyze(state, SolveBudgetMs);
        return solver.Stopped ? null : Advice.From(state, moves, solver);
    }

    /// <summary>The advice for <paramref name="state"/>: the early search's when it was for this position, else a new one's.</summary>
    private (Advice Advice, Solver Solver) SolvePlayerTurn(GameState state, UInt128 key)
    {
        var early = _early;
        _early = null;
        // The early search was for this position: wait for it to finish.
        if (early?.Key == key)
        {
            try { if (early.Take() is { } ready) return ready; }
            catch (Exception) { /* solve it again below */ }
        }
        else early?.Stop();
        // Otherwise search now.
        var solver = new Solver();
        return (Solve(solver, state)!, solver); // nobody else can stop this one
    }

    /// <summary>The position as the active tracker sees it, normalized, with its key.</summary>
    private (GameState State, UInt128 Key) Position()
    {
        var state = Active.State.Clone();
        state.Normalize();
        return (state, state.Key());
    }

    /// <summary>
    /// A load is being played and both are alive. The bridge sends the new health before the shot
    /// that changed it, so a killing shot never reads as the next turn.
    /// </summary>
    private bool InPlay() =>
        !_waitForLoad && Active.IsReady && Active.State.PlayerHp > 0 && Active.State.DealerHp > 0;

    /// <summary>The dealer is playing a load: his turn card is (or is about to be) on the panel.</summary>
    private bool DealersTurnInPlay() => InPlay() && Active.State.Turn == Side.Dealer && Active.State.Remaining > 0;

    /// <summary>The player is to act on a load with shells left: their advice is (or is about to be) on the panel.</summary>
    private bool PlayersTurnInPlay() => InPlay() && Active.State.Remaining != 0 && Active.State.Turn == Side.Player;

    /// <summary>The advice on screen is gone: forget it, and any reasons still on their way for it.</summary>
    private void ClearAdvice() => _lastAdvised = null;

    /// <summary>A status replaces the advice on screen, and any reasons still on their way for it.</summary>
    private void ShowStatus(string status)
    {
        // A status replaces the advice, the waiver and the box.
        _statusCount++;
        ClearAdvice();
        _waiverStatus = null;
        _boxStatus = null;
        Show(() => sink.ShowStatus(status));
    }

    /// <summary>
    /// <see cref="SeatWalkTime"/> after the walk to the table starts, drops its "Walking to the
    /// table..." line, leaving "Steady your nerves." (and any note under it). Only if nothing else
    /// has been put on the panel since.
    /// </summary>
    private void SettleSeat(string status)
    {
        int shown = _statusCount;
        Schedule(SeatWalkTime, () =>
        {
            lock (_gate)
            {
                if (_statusCount != shown || _lastPhase != "Seat") return;
                ShowStatus(status.Replace(SeatStatus, SeatSettledStatus));
            }
        });
    }

    /// <summary>
    /// The box's status with the items taken so far under it, "1 of 4 picked."; each pick updates it,
    /// up to "4 of 4 picked." while the last item is still in hand. Once the box is put away it is
    /// "Hold on..." (with the hopping dots) until the game moves on.
    /// </summary>
    private void ShowBox(string status)
    {
        // "Items ... 1 of 4 picked." when the picks are known.
        ShowStatus(_picks.Split('/') is [var picked, var allowed] ? $"{status}\n{BoxProgress(picked, allowed)}" : status);
        _boxStatus = status;
    }

    /// <summary>The waiver's status with the name typed so far in its slots; each letter updates it.</summary>
    private void ShowWaiver(string status)
    {
        ClearAdvice();
        _waiverStatus = status;
        string name = _waiverName;
        Show(() => sink.ShowWaiver(status, name));
    }

    /// <summary>
    /// Puts something on the panel: in place of what is there, or added to it (the reasons for the
    /// advice). During a flash it waits for the flash to end.
    /// </summary>
    private void Show(Action show, bool adds = false)
    {
        // No flash on screen: show it straight away.
        if (_flash == 0)
        {
            ShowShellsSeen();
            show();
            return;
        }
        // During a flash: keep it for later (replacing what was held, unless it adds).
        if (!adds) _held.Clear();
        _held.Add(show);
    }

    /// <summary>
    /// Shows <paramref name="word"/> for <see cref="FlashTime"/> at least, then whatever came
    /// meanwhile. The advice before it was for the shell just fired: it doesn't come back.
    /// </summary>
    private void Flash(string word)
    {
        // Give this flash a number and clear what was waiting.
        int flash = ++_flashCount;
        _flash = flash;
        _held.Clear();
        ClearAdvice();
        ShowShellsSeen();
        sink.ShowStatus(word);
        // The cue is for the player: the dealer's bad luck is good news, so it gets the lucky buzz.
        sink.PlayCue(word is AdviceText.LuckyFlash or AdviceText.DealerUnluckyFlash ? SoundCue.Lucky : SoundCue.Unlucky);
        // End the flash after FlashTime and show what came meanwhile.
        Schedule(FlashTime, () =>
        {
            lock (_gate)
            {
                if (_flash != flash) return; // a later flash ends itself
                _flash = 0;
                ShowShellsSeen();
                foreach (var show in _held) show();
                _held.Clear();
            }
        });
    }

    /// <summary>
    /// The dealer is playing: "Dealer's turn..." with your chance to win as things stand, the shells
    /// and the health, updated after each thing he does. A short search: he acts again soon.
    /// </summary>
    private void ShowDealerTurn()
    {
        // The dealer's position as the player sees it.
        var (state, key) = Position();
        // Already shown for this position.
        if (key == _lastAdvised) return;

        // Quick search, then show his card with the player's win chance.
        var solver = new Solver();
        double winChance = solver.Estimate(state, DealerTurnBudgetMs);
        var advice = Advice.ForDealerTurn(state, winChance, solver.DepthReached, solver.Exact);
        Show(() => sink.ShowAdvice(advice));
        NoteShellsSeen(state);
        _lastAdvised = key;
        solver.Release();
    }

    private void ShowAdvice()
    {
        // Before the first load (the game is starting, or it was already mid-load) there are no
        // shell counts to work from: keep waiting quietly for the next load. Nor once the round
        // is over.
        if (!PlayersTurnInPlay()) return;

        // The player's position, as the active tracker sees it.
        var (state, key) = Position();
        if (key == _lastAdvised) return; // same position as the advice already on screen

        // Use the early search if it was for this position.
        var (advice, solver) = SolvePlayerTurn(state, key);
        if (_bridgeVersion >= TurnAchievementBridgeVersion)
            advice = advice with { Note = _achievements.TurnNote(state) };
        Show(() => sink.ShowAdvice(advice));
        NoteShellsSeen(state);
        _lastAdvised = key; // only once it's really on screen, so a failure is retried
        // Note the advised move for the recap, then work out the reasons.
        var ranked = advice.Ranked;
        _advisedSelfShot = advice.Best?.Move == Advice.EitherShot || (ranked.Count > 0 && ranked[0].Move.Kind == MoveKind.ShootSelf);
        if (ranked.Count > 0 && advice.Best is { } best)
            _recap.OnAdvice(ranked[0].Move, eitherShot: best.Move == Advice.EitherShot, eitherEject: best.Move == Advice.EitherEject, label: best.Move, winChance: best.WinChance);
        var shown = ranked.Take(Advice.MaxOptions).ToArray();
        RunInBackground(() => Explain(state, shown, advice.Labels, key, solver));
    }

    /// <summary>Works out why each shown move scores what it does, and shows it if still current.</summary>
    private void Explain(GameState state, IReadOnlyList<MoveValue> shown, IReadOnlyDictionary<Move, string> labels, UInt128 key, Solver solver)
    {
        try
        {
            // From the advice's own search, which nothing else uses any more, so the reasons add up to
            // the win chances on the panel.
            var why = MoveExplanation.From(Explainer.ExplainTop(state, shown, shown.Count, solver), state.Turn, labels);
            lock (_gate)
            {
                if (_lastAdvised == key) Show(() => sink.ShowExplanations(why), adds: true); // otherwise the game has moved on
            }
        }
        catch (Exception)
        {
            // The reasons are extra: never let them replace the advice already on screen.
        }
        solver.Release();
    }
}
