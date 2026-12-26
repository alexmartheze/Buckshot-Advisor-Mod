using System.Text;
using BuckshotAdvisor.Core;
using BuckshotAdvisor.Core.Bridge;
using BuckshotAdvisor.Core.Overlay;

namespace BuckshotAdvisor.Overlay;

// Usage:
//   BuckshotAdvisor.Overlay --stdin        advice as JSON lines on standard input (how the advisor runs it)
// Debug builds only (previews; a release build has --stdin and --splash alone):
//   BuckshotAdvisor.Overlay --demo         cycles through example positions (also the default)
//   BuckshotAdvisor.Overlay --file s.json  shows a state file and its reasons (the info view), re-solved whenever the file changes
//   BuckshotAdvisor.Overlay --stats-demo   an example end-of-match recap, with its detailed stats button
//                                          ("--stats-demo mixed": a long match with blind and cheat mode
//                                          switched on and off at random; "repeats": highs and lows reached
//                                          again, with cheat mode only, "repeats-blind" with blind mode only
//                                          and no luck; "starts-high", "starts-low": a match that starts on
//                                          its high or low, held a move, and gets back to it later;
//                                          "layout-baseline", "layout-normal", "layout-max": the cheat-only one at the table's
//                                          baseline (no luck, a three-part move), with a little luck, and with the longest advice and luck;
//                                          "games", "games-many": a double or nothing run of 3 and of 30 games)
//   BuckshotAdvisor.Overlay --popups-demo  the mod update pop-up, then the game update one once it's closed
//   BuckshotAdvisor.Overlay --crash-demo   the pop-up after a crash, with an example crash log
//   BuckshotAdvisor.Overlay --notes-demo N an achievement note example (1 to 41), placed in cell N of a
//                                          grid so all of them can be open side by side
//   BuckshotAdvisor.Overlay --waiver-demo  the waiver, with a name typed and deleted a letter a second
//   BuckshotAdvisor.Overlay --moments-demo [N]  the pills taken ("LET IT RIDE!!!"), "Why?" and every kind of death, with
//                                          the screens around them, in turn; 1 to 13: one of them, placed in
//                                          cell N of a grid
//   BuckshotAdvisor.Overlay --alternatives-demo N  the expanded card with runner-up moves on 4, 2 and 1
//                                          lines (1-3), and the same with achievement notes (4-6);
//                                          7: the card and a status in turn, the expand button on then off
//   add --theme plain to any of these for the original flat look
//   add --rigged to any of these to open with cheat mode on (the red look)
//   add --cell N OF to put the panel in cell N of a grid of OF, to see several side by side;
//   with --stats-demo, --stats-cell N OF opens the stats window too, in cell N of a two-column grid
//   add --splash to open on the splash line ("by Møth." then "Loading...") rather than "Waiting..."
// Hotkeys: Ctrl+Alt+O show/hide, Ctrl+Alt+P move to the next corner, Ctrl+Alt+Q quit (the advisor too, asking first),
// Ctrl+Alt+E performance mode on or off, Ctrl+Alt+I the bug report pop-up. Hidden with Ctrl+Alt+O, only
// Ctrl+Alt+O works; hidden because the game is minimized or in the background, none of them do.
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Sharp text on high-DPI screens, and the usual WinForms set-up.
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        // An error nothing caught ends the overlay, with its report on the error output, rather than
        // putting up WinForms' "unhandled exception" box over the game: the advisor writes the report
        // into the session log, keeps the log for the next launch to offer to report (Core.Overlay.CrashLog),
        // and reopens the overlay.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.SetCompatibleTextRenderingDefault(false);

#if DEBUG
        // "--theme plain" (anywhere) switches back to the original flat panel.
        int themeAt = Array.IndexOf(args, "--theme");
        if (themeAt >= 0)
        {
            OverlayPainter.Theme = OverlayTheme.Named(themeAt + 1 < args.Length ? args[themeAt + 1] : null);
            args = args.Where((_, i) => i != themeAt && i != themeAt + 1).ToArray();
        }

        // "--rigged" (anywhere): open with cheat mode on, to see the red look.
        bool rigged = args.Contains("--rigged");
        args = args.Where(a => a != "--rigged").ToArray();

        // "--cell N OF" and "--stats-cell N OF" (anywhere): where a preview's panel and stats window go.
        (int, int)? Cell(string flag)
        {
            int at = Array.IndexOf(args, flag);
            if (at < 0 || at + 2 >= args.Length || !int.TryParse(args[at + 1], out int n) || !int.TryParse(args[at + 2], out int of) || n < 1 || n > of) return null;
            args = args.Where((_, i) => i < at || i > at + 2).ToArray();
            return (n - 1, of);
        }
        var panelCell = Cell("--cell");
        var statsCell = Cell("--stats-cell");
#endif

        // "--splash" (the advisor adds it when the game started it): open on the splash line instead
        // of the usual "waiting" one, so the first frame is already the one the game is at.
        bool splash = args.Contains(OverlayProcessSink.SplashArgument);
        args = args.Where(a => a != OverlayProcessSink.SplashArgument).ToArray();

        // The panel window itself.
        using var form = new OverlayForm(startedByGame: splash);
        if (splash && StatusText.PhaseStatus("Splash") is { } splashLine) form.ShowStatus(splashLine); // before the window exists: just sets it
        IDisposable? source = null;
#if DEBUG
        // Pick the mode from the first argument (default: the demo).
        string mode = args.Length > 0 ? args[0] : "--demo";
#else
        string mode = args.Length > 0 ? args[0] : "";
#endif
        switch (mode)
        {
            case "--stdin": form.Shown += (_, _) => StartStdin(form); break;
#if DEBUG
            case "--demo": form.Shown += (_, _) => StartDemo(form); break;
            case "--stats-demo": form.Shown += (_, _) => ShowStatsDemo(form, args.Length > 1 ? args[1] : ""); break;
            case "--popups-demo": form.Shown += (_, _) => { form.ShowModOutdated(new Version(9, 9, 9)); form.Post(OverlayMessage.GameUpdated()); }; break;
            case "--waiver-demo": form.Shown += (_, _) => StartWaiverDemo(form); break;
            case "--moments-demo" when args.Length > 1 && int.TryParse(args[1], out int moment) && moment >= 1 && moment <= MomentsDemo.Length:
                form.PlaceInGrid(moment - 1, MomentsDemo.Length);
                form.Shown += (_, _) => MomentsDemo[moment - 1](form);
                break;
            case "--moments-demo":
                form.Shown += (_, _) => StartBackground("moments demo", () =>
                {
                    for (int i = 0; ; i++) { MomentsDemo[i % MomentsDemo.Length](form); Thread.Sleep(3500); }
                });
                break;
            case "--crash-demo": form.Shown += (_, _) => form.ShowCrashNotice(CrashDemoLog); break;
            case "--alternatives-demo" when args.Length > 1 && args[1] == "7":
                // The expanded card, then a status with the view still expanded (the button is off), in turn.
                form.Shown += (_, _) =>
                {
                    form.Expand();
                    StartBackground("expand button demo", () =>
                    {
                        for (int i = 0; ; i++)
                        {
                            if (i % 2 == 0) form.ShowAdvice(AlternativesDemo(1, notes: false));
                            else form.ShowStatus("Walking to the table...");
                            Thread.Sleep(3000);
                        }
                    });
                };
                break;
            case "--alternatives-demo" when args.Length > 1 && int.TryParse(args[1], out int a) && a >= 1 && a <= 6:
                // 1-3: runner-up moves on several lines, two lines and one line; 4-6: the same with
                // achievement notes over them.
                form.PlaceInGrid(a - 1, 6);
                form.Shown += (_, _) => { form.ShowAdvice(AlternativesDemo((a - 1) % 3, notes: a > 3)); form.Expand(); };
                break;
            case "--notes-demo" when args.Length > 1 && int.TryParse(args[1], out int n) && n >= 1 && n <= NotesDemos.Length:
                // "--notes-demo N CELL CELLS": a few of them on their own, in cell CELL of a grid of CELLS.
                if (args.Length > 3 && int.TryParse(args[2], out int cell) && int.TryParse(args[3], out int cells) && cell >= 1 && cell <= cells)
                    form.PlaceInGrid(cell - 1, cells);
                else
                    form.PlaceInGrid(n - 1, NotesDemos.Length);
                form.Shown += (_, _) => NotesDemos[n - 1](form);
                break;
            case "--file" when args.Length > 1: source = WatchFile(form, Path.GetFullPath(args[1])); break;
            default:
                MessageBox.Show("Usage: BuckshotAdvisor.Overlay [--stdin | --demo | --stats-demo [mixed] | --popups-demo | --crash-demo | --notes-demo 1-41 | --waiver-demo | --moments-demo [1-13] | --alternatives-demo 1-7 | --file state.json] [--theme plain] [--rigged]", "Buckshot Advisor overlay");
                return 1;
#else
            default:
                MessageBox.Show("Usage: BuckshotAdvisor.Overlay --stdin (the advisor starts it this way)", "Buckshot Advisor overlay");
                return 1;
#endif
        }
#if DEBUG
        if (rigged) form.Shown += (_, _) => form.Post(OverlayMessage.ForCheat(true));
        if (panelCell is var (slot, of)) form.PlaceInGrid(slot, of);
        if (statsCell is var (statsSlot, statsOf) && mode == "--stats-demo")
        {
            form.PlaceStatsInGrid(statsSlot, statsOf);
            form.Shown += (_, _) => form.OpenStats(); // after the demo's own Shown: its stats are in
        }
#endif
        // Run the window until it closes.
        using (source) Application.Run(form);
        // Tells the advisor the player asked to quit, so it stops too instead of reopening the window.
        return form.QuitByUser ? OverlayProcessSink.QuitByUserExitCode : 0;
    }

    /// <summary>Reads messages from the advisor until it says quit or goes away (EOF), then closes.</summary>
    private static void StartStdin(OverlayForm form) => StartBackground("overlay stdin", () =>
    {
        // UTF-8 regardless of console code page; a BOM, if the writer sends one, is skipped.
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        try
        {
            // One message per line until the pipe closes.
            while (input.ReadLine() is { } line)
            {
                // Skip anything that isn't a valid message.
                if (OverlayMessage.TryParse(line) is not { } m) continue;
                if (m.Type == OverlayMessage.QuitType) break;
                // Hand it to the window's UI thread.
                form.Post(m);
            }
        }
        catch (IOException) { /* pipe broken: the advisor died */ }
        // The advisor is gone: close the window.
        form.CloseSoon();
    });

#if DEBUG
    /// <summary>Shows each example for 3 s, round and round. Each is solved once and then reused.</summary>
    private static void StartDemo(OverlayForm form) => StartBackground("overlay demo", () =>
    {
        // Solved advice for each example, filled in the first time round.
        var solved = new Advice?[DemoStates.Length];
        for (int i = 0; ; i = (i + 1) % DemoStates.Length)
        {
            solved[i] ??= Advice.Solve(StateDto.Parse(DemoStates[i]), 300);
            form.ShowAdvice(solved[i]!);
            Thread.Sleep(3000);
        }
    });

    /// <summary>
    /// The achievement notes as the advisor words them, each where Steam says the player lacks it,
    /// then where Steam didn't answer: the statuses with their notes (and the waiver's name so far),
    /// then the player's turns with theirs.
    /// </summary>
    private static readonly Action<OverlayForm>[] NotesDemos =
    [
        // The door and the pills, with and without answers.
        Note(new PhaseMessage("Door", Achieved: Answers((Achievements.HighRollers, false)))),
        Note(new PhaseMessage("Door")),
        Note(new PhaseMessage("Pills", Achieved: Answers((Achievements.ChasingLosses, false), (Achievements.HighRollers, true)))),
        Note(new PhaseMessage("Pills", Achieved: Answers((Achievements.ChasingLosses, false), (Achievements.HighRollers, false)))),
        Note(new PhaseMessage("Pills")),
        Note(new PhaseMessage("Hallway", Achieved: Answers((Achievements.SoakItIn, false)))),
        Note(new PhaseMessage("Hallway")),
        Note(new PhaseMessage("Waiver", Achieved: Answers((Achievements.NameTaken, false))), "MO"),
        Note(new PhaseMessage("Waiver"), "MO"),
        // Double or nothing, cashing out at each amount: each on its own, then 70K with Nope! or 140K,
        // then with 1000K too; each lacking, then unanswered.
        CashOut(70_000, false, Answers((Achievements.Cash70K, false), (Achievements.Nope, true))),
        CashOut(70_000, false, Answers((Achievements.Nope, true))),
        CashOut(70_000, false, Answers((Achievements.Cash70K, true), (Achievements.Nope, false))),
        CashOut(70_000, false, Answers((Achievements.Cash70K, true))),
        CashOut(280_000, true, Answers((Achievements.Cash70K, true), (Achievements.Doubled140K, false))),
        CashOut(280_000, true, Answers((Achievements.Cash70K, true))),
        CashOut(1_120_000, true, Answers((Achievements.Cash70K, true), (Achievements.Doubled140K, true), (Achievements.Million1000K, false))),
        CashOut(1_120_000, true, Answers((Achievements.Cash70K, true), (Achievements.Doubled140K, true))),
        CashOut(70_000, false, Answers((Achievements.Cash70K, false), (Achievements.Nope, false))),
        CashOut(70_000, false, null),
        CashOut(280_000, true, Answers((Achievements.Cash70K, false), (Achievements.Doubled140K, false))),
        CashOut(280_000, true, null),
        CashOut(1_120_000, true, Answers((Achievements.Cash70K, false), (Achievements.Doubled140K, false), (Achievements.Million1000K, false))),
        CashOut(1_120_000, true, null),
        // Know When To Quit, on the between-round statuses: at the run's start, after round 1, after
        // round 2; lacking, then unanswered.
        Status(StatusText.PhaseStatus("Rounds")!, Achievements.KnowWhenToQuitNote(false)),
        Status(StatusText.PhaseStatus("Rounds")!, Achievements.KnowWhenToQuitNote(null)),
        Status(StatusText.PhaseStatus("RoundWon", 1)!, Achievements.KnowWhenToQuitNote(false, 1)),
        Status(StatusText.PhaseStatus("RoundWon", 1)!, Achievements.KnowWhenToQuitNote(null, 1)),
        Status(StatusText.PhaseStatus("RoundWon", 2)!, Achievements.KnowWhenToQuitNote(false, 2)),
        Status(StatusText.PhaseStatus("RoundWon", 2)!, Achievements.KnowWhenToQuitNote(null, 2)),
        // The player's turns: each hint, then with no answers.
        Turn(Table(3, 2, lastRound: true), [], Lacks(Achievements.BronzeGates)),
        Turn(Table(3, 2, lastRound: true), [], Unknown),
        Turn(Table(2, 2), [], Lacks(Achievements.CoinFlip)),
        Turn(Table(2, 2), [], Unknown),
        Turn(Table(2, 1, Item.MagnifyingGlass), [], Lacks(Achievements.Why)),
        Turn(Table(2, 1, known: ShellKnowledge.Live), [Item.MagnifyingGlass], Unknown),
        Turn(Table(2, 1, Item.Handsaw), [], Lacks(Achievements.GoingOutWithStyle)),
        Turn(Table(2, 1), [Item.Handsaw], Unknown),
        Turn(Table(2, 1, Item.Cigarettes, Item.Beer, Item.Handcuffs, Item.BurnerPhone, Item.Inverter, Item.Adrenaline, Item.ExpiredMedicine), [], Lacks(Achievements.FullHouse)),
        Turn(Table(2, 1, Item.Cigarettes, Item.Beer, Item.Handcuffs, Item.Inverter, Item.Adrenaline, Item.ExpiredMedicine), [Item.BurnerPhone, Item.MagnifyingGlass], Unknown),
        Turn(Table(2, 2, lastRound: true, Item.MagnifyingGlass, Item.Handsaw), [], Lacks(Achievements.BronzeGates, Achievements.CoinFlip, Achievements.Why, Achievements.GoingOutWithStyle)),
        Turn(Table(2, 2, lastRound: true, Item.MagnifyingGlass, Item.Handsaw), [], Unknown),
    ];

    // Builds the "has it / doesn't" answers Steam would give.
    private static Dictionary<string, bool> Answers(params (string Id, bool Has)[] answers) =>
        answers.ToDictionary(a => a.Id, a => a.Has);

    // Shows the status and note the advisor would show for this phase.
    private static Action<OverlayForm> Note(PhaseMessage phase, string? name = null) =>
        Status(StatusText.PhaseStatus(phase.Phase)!, Achievements.Note(phase), name);

    // The double or nothing screen with what cashing out now would pay, and whether it was doubled.
    private static Action<OverlayForm> CashOut(long cash, bool doubled, Dictionary<string, bool>? answers) =>
        Note(new PhaseMessage("DoubleOrNothing", Cash: cash, Doubled: doubled, Achieved: answers));

    // Puts the note under the status; the waiver also gets its name slots.
    private static Action<OverlayForm> Status(string status, string? note, string? name = null) => form =>
    {
        status = AdviceText.WithNote(status, note);
        if (name != null) form.ShowWaiver(status, name);
        else form.ShowStatus(status);
    };

    /// <summary>Steam says they lack these and have every other one.</summary>
    private static Achievements.Answers Lacks(params string[] ids) => id => !ids.Contains(id);
    private static Achievements.Answers Unknown => _ => null; // a property: the demos above are built before any field below them

    // A table for the turn notes: these shells, the player holding these items (each once), and in
    // the last round the player down to 1 HP. Known: what the player knows of the chambered shell.
    private static GameState Table(int live, int blank, params Item[] holding) => Table(live, blank, false, ShellKnowledge.Unknown, holding);
    private static GameState Table(int live, int blank, bool lastRound, params Item[] holding) => Table(live, blank, lastRound, ShellKnowledge.Unknown, holding);
    private static GameState Table(int live, int blank, ShellKnowledge known) => Table(live, blank, false, known);

    private static GameState Table(int live, int blank, bool lastRound, ShellKnowledge known, params Item[] holding)
    {
        var state = new GameState { Live = live, Blank = blank, PlayerHp = lastRound ? 1 : 3, DealerHp = 3, MaxHp = 4, SuddenDeath = lastRound };
        foreach (var item in holding) state.PlayerItems[(int)item]++;
        state.Normalize();
        state.Known[0] = known;
        return state;
    }

    /// <summary>The player's turn, solved, with the note for what they hold and used this turn.</summary>
    private static Action<OverlayForm> Turn(GameState state, Item[] used, Achievements.Answers has) => form =>
        StartBackground("turn demo", () => form.ShowAdvice(Advice.Solve(state, 300) with
        {
            Note = Achievements.TurnNote(state, used.ToHashSet(), has),
        }));

    /// <summary>An expanded card whose runner-up moves take three, two or one line (<paramref name="which"/> 0, 1, 2).</summary>
    private static Advice AlternativesDemo(int which, bool notes)
    {
        string[] first =
        [
            "Use the handsaw, then the magnifying glass, then the handcuffs, then the beer, then shoot the dealer",
            "Use the handcuffs, then shoot the dealer",
            "Shoot yourself",
        ];
        return new Advice
        {
            Turn = Side.Player,
            Options =
            [
                new("Shoot the dealer", 0.87), new(first[which], 0.79), new("Use the beer", 0.62),
                new("Use the magnifying glass", 0.58), new("Use the cigarettes", 0.51), new("Shoot yourself", 0.34),
            ],
            ChanceLive = 2 / 3.0, Live = 2, Blank = 1,
            Shells = [ShellKnowledge.Unknown, ShellKnowledge.Unknown, ShellKnowledge.Unknown],
            PlayerHp = 3, DealerHp = 3, MaxHp = 4, Depth = 3, Exact = true,
            Note = notes ? Achievements.Compose(
                new Achievements.Hint("Use the magnifying glass, then shoot yourself with a live round for \"Why?\"", Unknown: false),
                new Achievements.Hint("Saw off the barrel, then shoot yourself with a live round for \"Going Out With Style!\"", Unknown: true)) : null,
        };
    }

    /// <summary>The --moments-demo: the restroom before and after the pills, then an advice, the shot at yourself against it, the death on purpose and not, the restroom after each kind of death, a win, and the gates after each kind of death.</summary>
    private static readonly Action<OverlayForm>[] MomentsDemo =
    [
        form => form.ShowStatus(StatusText.PillsStatus),
        form => form.ShowStatus(StatusText.PillsTakenStatus),
        form => form.ShowStatus(StatusText.DoorStatus),
        form => form.ShowAdvice(new Advice
        {
            Turn = Side.Player,
            Options = [new("Shoot the dealer", 0.74), new("Shoot yourself", 0.21)],
            ChanceLive = 2 / 3.0, Live = 2, Blank = 1,
            Shells = [ShellKnowledge.Unknown, ShellKnowledge.Unknown, ShellKnowledge.Unknown],
            PlayerHp = 1, DealerHp = 2, MaxHp = 4, Depth = 3, Exact = true,
        }),
        form => form.ShowStatus(StatusText.WhyStatus),
        form => form.ShowStatus(StatusText.SuicideStatus),
        form => form.ShowStatus(StatusText.PhaseStatus("Died")!),
        form => BackInTheRestroom(form, StatusText.AfterLoss(StatusText.PillsStatus, bySelf: true)),
        form => BackInTheRestroom(form, StatusText.AfterLoss(StatusText.PillsStatus)),
        form => BackInTheRestroom(form, StatusText.PhaseStatus("Revived", 1)!),
        form => ShowStatsDemo(form, ""),
        form => ShowStatsDemo(form, "gates-self"),
        form => ShowStatsDemo(form, "gates"),
    ];

    /// <summary>The restroom's status after a death, with the stats button under it.</summary>
    private static void BackInTheRestroom(OverlayForm form, string status)
    {
        form.ShowStatus(status);
        form.ShowMatchStats(new MatchStats(DefaultStatsDemo));
    }

    /// <summary>The --crash-demo's crash log: a few status lines, then the overlay's crash.</summary>
    private const string CrashDemoLog = """
        Walking to the table...
        Round 1: 2 live, 2 blank.
        Shoot the dealer (64.21%)

        The overlay crashed at 2026-12-21 21:04:15 (v1.7.0):
        Unhandled exception. System.NullReferenceException: Object reference not set to an instance of an object.
           at BuckshotAdvisor.Overlay.OverlayForm.Tick()
           at System.Windows.Forms.Timer.OnTick(EventArgs e)
        """;

    /// <summary>Types MOTH on the waiver and deletes it again, a letter a second, round and round.</summary>
    private static void StartWaiverDemo(OverlayForm form) => StartBackground("waiver demo", () =>
    {
        string status = StatusText.PhaseStatus("Waiver")!;
        string[] steps = ["", "M", "MO", "MOT", "MOTH", "MOT", "MO", "M"];
        for (int i = 0; ; i = (i + 1) % steps.Length)
        {
            form.ShowWaiver(status, steps[i]);
            Thread.Sleep(1000);
        }
    });

    /// <summary>
    /// An example match's end: its recap, and the moves behind the detailed stats button, some played
    /// blind and some with cheat mode on. <paramref name="variant"/> picks another match: "mixed", a long
    /// match with both switched on and off all the way through, overlapping every way they can;
    /// "repeats" and "repeats-blind", a trace that gets back to its high and low (see
    /// <see cref="RepeatsStatsDemo"/>); "layout-baseline", "layout-normal" and "layout-max", the table's sizes;
    /// "games" and "games-many", a double or nothing run of 3 and of 30 games; "restroom" and "revived",
    /// the usual match with the panel back in the restroom, after a lost run and after the defibrillator;
    /// "gates" and "gates-self", the recap at the gates, killed by the dealer and by the player.
    /// </summary>
    private static void ShowStatsDemo(OverlayForm form, string variant)
    {
        MoveStat[] moves = variant switch
        {
            "mixed" => MixedStatsDemo(),
            "repeats" => RepeatsStatsDemo(blind: false),
            "repeats-blind" => RepeatsStatsDemo(blind: true, luck: StatsDemoLuck.None),
            "starts-high" => StartsStatsDemo(high: true),
            "starts-low" => StartsStatsDemo(high: false),
            "layout-baseline" => RepeatsStatsDemo(blind: false, luck: StatsDemoLuck.Baseline),
            "layout-normal" => RepeatsStatsDemo(blind: false, luck: StatsDemoLuck.Normal),
            "layout-max" => RepeatsStatsDemo(blind: false, luck: StatsDemoLuck.Max),
            "seen" => [.. SeenStatsDemo.SelectMany(m => m)],
            "games" or "games-many" => [.. Enumerable.Repeat(DefaultStatsDemo, variant == "games" ? 3 : 30).SelectMany(m => m)],
            _ => DefaultStatsDemo,
        };
        // A double or nothing run: each game the usual match again.
        int[]? games = variant is "games" or "games-many"
            ? [.. Enumerable.Range(1, moves.Length / DefaultStatsDemo.Length - 1).Select(g => g * DefaultStatsDemo.Length)]
            : variant == "seen" ? [.. Enumerable.Range(1, SeenStatsDemo.Length - 1).Select(g => SeenStatsDemo.Take(g).Sum(m => m.Length))] : null;
        int followed = moves.Count(m => m.Followed), cheated = moves.Count(m => m.Cheat);
        form.ShowStatus(variant switch
            {
                "gates" => StatusText.LostStatus,
                "gates-self" => StatusText.SelfLostStatus,
                _ => StatusText.PhaseStatus("Ending")!,
            } + " " + AdviceText.RecapLine(followed, moves.Length)
            + (cheated > 0 ? "\n" + AdviceText.CheatCountMark + AdviceText.CheatCount(cheated) : "")
            + "\n\nYou\nLucky 1\nUnlucky 1\n\nDealer\nLucky 2\nUnlucky 0");
        form.ShowMatchStats(new MatchStats(moves, games));
        // The stats stay on offer under the restroom's status.
        if (variant == "restroom") form.ShowStatus(StatusText.AfterLoss(StatusText.PhaseStatus("Pills")!));
        if (variant == "revived") form.ShowStatus(StatusText.PhaseStatus("Revived", 1)!);
    }

    /// <summary>
    /// A double or nothing run for the shells seen mark: cheat mode, off again with its shells known, then
    /// neither; the same with blind mode over part of it; the shells seen without a move in cheat mode; and
    /// a game with no mode at all.
    /// </summary>
    private static readonly MoveStat[][] SeenStatsDemo =
    [
        [
            new("Use the magnifying glass", true, 0.62, 0.68),
            new("Shoot the dealer", true, 0.68, 0.74, "Lucky"),
            new("Shoot the dealer", true, 0.74, 0.86, Cheat: true),
            new("Use the handsaw, then shoot the dealer", true, 0.86, 0.93, Cheat: true),
            new("Shoot yourself", false, 0.71, 0.8, Seen: true),
            new("Shoot the dealer", false, 0.8, 0.9, Seen: true),
            new("Use the beer", true, 0.78, 0.7),
            new("Shoot the dealer", true, 0.7, 1, "Dealer unlucky"),
        ],
        [
            new("Shoot yourself", true, 0.55, 0.6, Blind: true),
            new("Use the handcuffs", true, 0.6, 0.72, Blind: true, Cheat: true),
            new("Shoot the dealer", true, 0.72, 0.81, Blind: true, Cheat: true),
            new("Shoot yourself", false, 0.58, 0.7, Blind: true, Seen: true),
            new("Shoot the dealer", true, 0.7, 0.64, "Dealer lucky", Blind: true, Seen: true),
            new("Use the inverter", false, 0.64, 0.77, Seen: true),
            new("Shoot the dealer", true, 0.77, 1),
        ],
        [
            new("Use the beer", true, 0.6, 0.57),
            new("Shoot the dealer", false, 0.57, 0.69, Seen: true),
            new("Shoot yourself", false, 0.69, 0.75, Seen: true),
            new("Shoot the dealer", true, 0.75, 0.52, "Unlucky"),
            new("Use the cigarettes", true, 0.52, 0.66),
            new("Shoot the dealer", true, 0.66, 1, "Lucky"),
        ],
        [
            new("Shoot the dealer", true, 0.59, 0.67),
            new("Use the magnifying glass", true, 0.67, 0.73),
            new("Shoot yourself", true, 0.73, 0.41, "Unlucky"),
            new("Shoot the dealer", true, 0.41, 0, "Dealer lucky"),
        ],
    ];

    /// <summary>The stats demo's usual match: blind mode, then both, then cheat mode alone.</summary>
    private static readonly MoveStat[] DefaultStatsDemo =
    [
        new("Use the magnifying glass", true, 0.58, 0.64),
        new("Shoot the dealer", true, 0.64, 0.71, "Lucky"),
        new("Shoot yourself", true, 0.71, 0.55, "Unlucky", Blind: true),
        new("Use the beer", false, 0.55, 0.49, Blind: true),
        new("Shoot the dealer", true, 0.49, 0.44, "Dealer lucky", Blind: true),
        new("Shoot the dealer", true, 0.82, 0.91, Blind: true, Cheat: true),
        new("Use the handsaw, then shoot the dealer", true, 0.91, 1, Blind: true, Cheat: true),
        new("Shoot yourself", true, 1, 1, Blind: true, Cheat: true),
        new("Use the handcuffs", true, 0.88, 0.94, Cheat: true),
        new("Shoot the dealer", false, 0.94, 0.79, Cheat: true),
        new("Shoot the dealer", true, 0.79, 0, "Dealer lucky", Cheat: true),
    ];

    /// <summary>
    /// A match whose trace gets back to its high and its low: 85% three times (once held for two moves,
    /// marked once), 20% twice (once held), with one mode on for a stretch and the other never used.
    /// <paramref name="luck"/>: the usual short luck, or none at all (an empty Luck column); or the
    /// table's sizes: its baseline (no luck, a three-part move), the same with one Lucky and one
    /// Unlucky, and the longest advice and luck a match gets (the dealer's luck both ways, several
    /// times over).
    /// </summary>
    private static MoveStat[] RepeatsStatsDemo(bool blind, StatsDemoLuck luck = StatsDemoLuck.Short)
    {
        (string Advice, double Before, double After, string? Luck)[] steps =
        [
            ("Use the magnifying glass", 0.55, 0.85, null),
            ("Shoot the dealer", 0.85, 0.85, null),
            ("Shoot the dealer", 0.85, 0.85, null),
            ("Use the beer", 0.85, 0.6, null),
            ("Shoot yourself", 0.6, 0.2, "Unlucky"),
            ("Use the cigarettes", 0.2, 0.2, null),
            ("Shoot the dealer", 0.2, 0.5, "Lucky"),
            ("Use the handcuffs", 0.5, 0.85, null),
            ("Shoot the dealer", 0.85, 0.4, "Dealer lucky"),
            ("Shoot yourself", 0.4, 0.2, "Unlucky"),
            ("Use the handsaw, then shoot the dealer", 0.2, 0.7, null),
            ("Shoot the dealer", 0.7, 0.85, null),
            ("Shoot the dealer", 0.85, 0, "Dealer lucky"),
        ];
        return [.. steps.Select((s, i) =>
        {
            bool on = i >= 3 && i <= 9; // the mode's stretch
            string? luckHere = luck switch
            {
                StatsDemoLuck.None or StatsDemoLuck.Baseline => null,
                StatsDemoLuck.Normal => i is 4 or 6 ? s.Luck : null,
                StatsDemoLuck.Max when i == 8 => "Dealer unlucky x3, Dealer lucky x2",
                _ => s.Luck,
            };
            string advice = (luck, i) switch
            {
                (StatsDemoLuck.Baseline or StatsDemoLuck.Normal, 7) => "Use Handcuffs, then use Handsaw, then shoot the dealer",
                (StatsDemoLuck.Max, 7) => "Adrenaline: steal Cigarettes, then use Handcuffs, then use Handsaw, then shoot the dealer",
                (StatsDemoLuck.Max, 10) => "Use Cigarettes, then use Handcuffs, then use Handsaw, then shoot the dealer",
                _ => s.Advice,
            };
            return new MoveStat(advice, i != 3, s.Before, s.After, luckHere, Blind: blind && on, Cheat: !blind && on);
        })];
    }

    /// <summary>
    /// A match whose first move is on its high (<paramref name="high"/>) or its low: held for a second
    /// move, then left and come back to later. The start, at the trace's left edge, has no mark; the
    /// return does.
    /// </summary>
    private static MoveStat[] StartsStatsDemo(bool high)
    {
        (string Advice, double Before, double After, string? Luck)[] steps =
        [
            ("Shoot the dealer", 1, 1, null),
            ("Shoot the dealer", 1, 0.75, "Dealer lucky"),
            ("Use the beer", 0.75, 0.5, null),
            ("Shoot yourself", 0.5, 0.35, "Unlucky"),
            ("Use the handcuffs", 0.35, 0.6, null),
            ("Use the handsaw, then shoot the dealer", 0.6, 1, "Lucky"),
            ("Shoot the dealer", 1, 0.8, null),
            ("Shoot the dealer", 0.8, 1, null),
        ];
        // The low: the same trace upside down, between 20% and 59%, with no luck, and lost at the end (the finish
        // isn't a move, so its 0% isn't the low).
        return [.. steps.Select((s, i) => high
            ? new MoveStat(s.Advice, true, s.Before, s.After, s.Luck)
            : new MoveStat(s.Advice, true, Low(s.Before), i == steps.Length - 1 ? 0 : Low(s.After)))];
        static double Low(double chance) => 0.2 + 0.6 * (1 - chance);
    }

    private enum StatsDemoLuck { Short, None, Baseline, Normal, Max }

    /// <summary>
    /// A long match, 45 moves over five rounds, with blind and cheat mode flipped on and off at random
    /// (the same every time): blind alone, cheat alone, either inside a stretch of the other, both
    /// starting or ending together, single moves, and every switch in between.
    /// </summary>
    private static MoveStat[] MixedStatsDemo()
    {
        var rng = new Random(20261219);
        string[] advice = ["Shoot the dealer", "Shoot yourself", "Use the magnifying glass", "Use the beer", "Use the handsaw, then shoot the dealer", "Use the handcuffs", "Use the cigarettes"];
        var moves = new List<MoveStat>();
        bool blind = true, cheat = false;
        double chance = 0.55;
        for (int i = 0; i < 45; i++)
        {
            // Each switch flips now and then: often enough for stretches of one, two or several moves.
            if (i > 0 && rng.NextDouble() < 0.35) blind = !blind;
            if (i > 0 && rng.NextDouble() < 0.3) cheat = !cheat;
            // Every ninth move ends its round, won or lost; the next round starts near even.
            bool roundEnds = i % 9 == 8;
            double next = roundEnds ? (i % 2 == 0 ? 1 : 0)
                : Math.Clamp(chance + (rng.NextDouble() - 0.5) * 0.4 + (cheat ? 0.06 : -0.03), 0.04, 0.98);
            string? luck = rng.NextDouble() switch { < 0.12 => "Lucky", < 0.22 => "Unlucky", < 0.28 => "Dealer lucky", _ => null };
            moves.Add(new MoveStat(advice[rng.Next(advice.Length)], rng.NextDouble() < 0.8, chance, next, luck, blind, cheat));
            chance = roundEnds ? 0.35 + rng.NextDouble() * 0.3 : next;
        }
        return [.. moves];
    }

    /// <summary>Solves the file now and again after each change (debounced: editors save in bursts).</summary>
    private static IDisposable WatchFile(OverlayForm form, string path)
    {
        var gate = new object();
        void Solve()
        {
            lock (gate) // one solve at a time; a burst of changes queues behind it
            {
                try
                {
                    // The advice, then its reasons for the info view, as the advisor works them out.
                    var state = StateDto.Parse(File.ReadAllText(path));
                    var solver = new Solver();
                    var moves = solver.Analyze(state, 1500);
                    var advice = Advice.From(state, moves, solver);
                    form.ShowAdvice(advice);
                    var shown = advice.Ranked.Take(Advice.MaxOptions).ToArray();
                    form.ShowExplanations(MoveExplanation.From(Explainer.ExplainTop(state, shown, shown.Length, solver), state.Turn, advice.Labels));
                }
                catch (Exception e) { form.ShowStatus($"{Path.GetFileName(path)}: {e.Message}"); }
            }
        }

        // Re-solve 150 ms after the last change.
        var debounce = new System.Threading.Timer(_ => Solve());
        var watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
        };
        void Changed(object? _, FileSystemEventArgs __) => debounce.Change(150, Timeout.Infinite);
        watcher.Changed += Changed;
        watcher.Created += Changed;
        watcher.Renamed += (s, e) => Changed(s, e); // editors that save by renaming a temp file
        watcher.EnableRaisingEvents = true;
        // Solve once as soon as the window is up.
        form.Shown += (_, _) => debounce.Change(0, Timeout.Infinite);
        return new Disposables(watcher, debounce);
    }
#endif

    // Runs work on a background thread that won't keep the app open.
    private static void StartBackground(string name, Action work) =>
        new Thread(() => work()) { IsBackground = true, Name = name }.Start();

#if DEBUG
    private sealed class Disposables(params IDisposable[] items) : IDisposable
    {
        public void Dispose() { foreach (var d in items) d.Dispose(); }
    }

    // Example positions for --demo, in the same JSON the bridge sends (see README.md).
    private static readonly string[] DemoStates =
    [
        """
        { "live": 2, "blank": 2, "known": ["Unknown", "Unknown", "Blank", "Unknown"],
          "playerHp": 2, "dealerHp": 3, "maxHp": 4,
          "playerItems": { "MagnifyingGlass": 1, "Handsaw": 1, "Beer": 1 },
          "dealerItems": { "Cigarettes": 1, "Handcuffs": 1 }, "turn": "Player" }
        """,
        """
        { "live": 3, "blank": 1, "known": ["Live", "Unknown", "Unknown", "Unknown"],
          "playerHp": 3, "dealerHp": 2, "maxHp": 4,
          "playerItems": { "Handsaw": 1, "Cigarettes": 1 },
          "dealerItems": { "Beer": 1 }, "turn": "Player" }
        """,
        """
        { "live": 1, "blank": 3, "known": ["Unknown", "Blank", "Unknown", "Unknown"],
          "playerHp": 2, "dealerHp": 4, "maxHp": 4,
          "playerItems": { "Inverter": 1, "BurnerPhone": 1 },
          "dealerItems": { "MagnifyingGlass": 1, "Handsaw": 1 }, "turn": "Player" }
        """,
        """
        { "live": 2, "blank": 1, "known": ["Unknown", "Unknown", "Unknown"],
          "playerHp": 1, "dealerHp": 3, "maxHp": 4,
          "playerItems": { "Beer": 1 },
          "dealerItems": { "Handsaw": 1, "MagnifyingGlass": 1 }, "turn": "Dealer" }
        """,
    ];
#endif
}
