namespace BuckshotAdvisor.Core.Overlay;

/// <summary>How good a win chance is, so the overlay can colour it.</summary>
public enum Outlook { Bad, Even, Good }

/// <summary>
/// Turns <see cref="Advice"/> into the short strings the overlay draws. Kept here, away from the
/// window code, so the wording is unit tested and the overlay only has to paint.
/// </summary>
public static class AdviceText
{
    /// <summary>
    /// Starts a note line in a status (an achievement that can be earned there): the overlay draws
    /// these lines in the small font under the rest, without the prompt. Zero-width, so a console
    /// prints the note as it is.
    /// </summary>
    public const char NoteMark = '\u200B';

    /// <summary>
    /// The line under an achievement note that says what it is; the overlay draws an arrow before it
    /// that comes down from the sentence above.
    /// </summary>
    public const string SteamTag = "(Steam achievement)", SteamTags = "(Steam achievements)";

    /// <summary>True for a note line that is <see cref="SteamTag"/> or <see cref="SteamTags"/>.</summary>
    public static bool IsSteamTag(string line) => line is SteamTag or SteamTags;

    /// <summary>
    /// Starts the thanks line under the splash (see StatusText.SplashStatus): the overlay draws it
    /// small under the rest, without the prompt, slowly brightening and dimming. Invisible elsewhere.
    /// </summary>
    public const string ThanksMark = "\u2061";

    /// <summary>A status split into its own lines and its thanks line (without its mark), if any.</summary>
    public static (string Status, string? Thanks) SplitThanks(string status)
    {
        int at = status.IndexOf("\n" + ThanksMark, StringComparison.Ordinal);
        if (at < 0) return (status, null);
        int end = status.IndexOf('\n', at + 2);
        string thanks = end < 0 ? status[(at + 2)..] : status[(at + 2)..end];
        return (end < 0 ? status[..at] : status[..at] + status[end..], thanks);
    }

    /// <summary>The status with each line of <paramref name="note"/> under it as a note line.</summary>
    public static string WithNote(string status, string? note) =>
        note == null ? status : status + string.Concat(note.Split('\n').Select(line => "\n" + NoteMark + line));

    /// <summary>A status split into its own lines and its note lines (without their mark).</summary>
    public static (string Status, List<string> Notes) SplitNotes(string status)
    {
        // Note lines start with NoteMark; everything else is the status itself.
        var lines = status.Split('\n');
        var notes = lines.Where(l => l.StartsWith(NoteMark)).Select(l => l[1..]).ToList();
        return notes.Count == 0 ? (status, notes) : (string.Join("\n", lines.Where(l => !l.StartsWith(NoteMark))), notes);
    }

    /// <summary>
    /// A status as the overlay prints it: one sentence per line (see <see cref="OneSentencePerLine"/>)
    /// and no full stop at the end of a line, the panel's house style. "..." (a wait, with hopping
    /// dots), "?" and "!" stay. Paragraphs, such as the info view's, keep their punctuation.
    /// </summary>
    public static string ForDisplay(string status) =>
        string.Join("\n", OneSentencePerLine(status).Split('\n').Select(DropFullStop));

    /// <summary>A line without its closing full stop; "..." is left alone.</summary>
    public static string DropFullStop(string line) =>
        line.EndsWith('.') && !line.EndsWith("...", StringComparison.Ordinal) ? line[..^1] : line;

    /// <summary>
    /// A status with each sentence on its own line, so it reads as a short list instead of a paragraph:
    /// a break goes after . ! or ? where a space and a capital follow. "..." at the end, decimals and
    /// "50% live" stay as they are.
    /// </summary>
    public static string OneSentencePerLine(string status) =>
        System.Text.RegularExpressions.Regex.Replace(status, @"(?<=[.!?]) +(?=[A-Z])", "\n");

    // Chances as the panel writes them, e.g. "74%".
    public static string Percent(double p) => Odds.Percent(p);

    // 60% or more is good, 40% or less is bad, in between is even.
    public static Outlook OutlookOf(double winChance) =>
        winChance >= 0.6 ? Outlook.Good : winChance <= 0.4 ? Outlook.Bad : Outlook.Even;

    /// <summary>Top line: the move to make, or what the dealer is likely to do.</summary>
    public static string Headline(Advice a) => a.Best switch
    {
        // No move at all.
        null => "Nothing to do",
        // The dealer is playing: "Dealer's turn...".
        _ when a.DealerPlaying => Advice.DealerPlayingHeadline,
        // Player's turn: the move itself.
        var b when a.Turn == Side.Player => b.Move,
        // Dealer's turn: what it will probably do.
        var b => "Dealer's best: " + Lower(b.Move),
    };

    /// <summary>How sure the win chance is: "exact" or "~2 shots ahead".</summary>
    public static string Certainty(Advice a) =>
        a.Exact ? "exact" : $"~{a.Depth} shot{(a.Depth == 1 ? "" : "s")} ahead";

    /// <summary>"Next shell: 67% live" with notes for inverter / handsaw.</summary>
    public static string ShellLine(Advice a)
    {
        // No shells left.
        if (a.Live + a.Blank == 0) return "Gun empty";
        string line = $"Next shell: {Percent(a.ChanceLive)} live";
        if (a.CurrentInverted) line += " (inverted)";
        if (a.SawActive) line += ", saw on";
        return line;
    }

    /// <summary>"2 live, 1 blank": shown after the shells.</summary>
    public static string CountLine(Advice a) => $"{a.Live} live, {a.Blank} blank";

    /// <summary>One character per shell, chambered first: L live, B blank, ? unknown.</summary>
    public static string ShellStrip(Advice a) =>
        new(a.Shells.Select(k => k switch { ShellKnowledge.Live => 'L', ShellKnowledge.Blank => 'B', _ => '?' }).ToArray());

    /// <summary>What the numbers mean, for an info screen: one labelled point per entry, its term and the explanation.</summary>
    public static IReadOnlyList<(string Term, string Text)> HowItWorks { get; } =
    [
        ("Next shell %", "Only the chance the shell in the chamber is live. It comes from the shells loaded, the shots fired and anything you have seen (magnifier, phone)."),
        ("Win %", "Your chance to win from here if you make that move and keep playing the best moves after it. It plays out every shell, item and dealer reply left, so it can be far from the next-shell %: a blank keeps your turn, a saw shot can end it, items can swing it."),
        ("The dealer", "The dealer plays by the same rules as the game's own dealer, taken from the game's scripts. He goes by what he can know, never the hidden shells."),
        ("Exact / ~2 shots ahead", "\"Exact\" means every shell in this load was played out. \"~2 shots ahead\" means it ran out of time and judged the rest by health and items."),
        ("The next load", "The next load isn't played out: when the gun runs empty the position is judged by health and items left."),
        ("Final round (not double or nothing)", "Once you or the dealer drop to 2 HP or less, that side's defibrillator wire is cut. They go to 1 HP and can't heal any more (cigarettes and medicine do nothing). The odds count this in."),
        ("If you do this instead", "The lines under \"If you do this instead\" are not advice: they show your win % if you picked that move."),
        ("Lucky / Unlucky", "A shot that went a way it had a 30% chance or less of going (from the next-shell % before it). \"Lucky.\" or \"Unlucky.\" for yours, \"Dealer got lucky.\" or \"Dealer got unlucky.\" for his. Above 30%, nothing shows. Nor when the dealer knew the shell: he looked at it with his magnifier or turned it with his inverter (or, in double or nothing, used a phone earlier in the load)."),
    ];

    /// <summary>
    /// The info view's note on the eye button next to [i], one paragraph per entry, some with a label. The
    /// first one ends by saying what pressing the eye does now: turn blind mode on, or (while it's on) off again.
    /// </summary>
    public static IReadOnlyList<(string? Term, string Text)> BlindMode(bool on) =>
    [
        (null, "The eye hides the advice so you play on your own read. A stripe through the eye means blind mode is on. "
            + (on ? "Press it again to turn it off." : "Press it to turn it on.")),
        ("Hidden", "The best move, the dealer's likely move, the other moves and the reasons on this screen. The panel stays compact while it's on."),
        ("Still shown", "Your chance to win and the shells left, each a \"?\" (in cheat mode, in their colours). No count or next-shell %: you work those out."),
        (null, "It can be switched from the first advice of a match until you beat the dealer or get shot down."),
    ];

    /// <summary>The info view's hotkey list: the keys, then what they do.</summary>
    public static IReadOnlyList<(string Keys, string What)> Hotkeys { get; } =
    [
        ("Ctrl+Alt+P", "Move it to the next corner"),
        ("Ctrl+Alt+O", "Hide or show the overlay"),
        (ModeHotkey, "Switch original/optimized mode"),
        ("Ctrl+Alt+I", "Report a bug"),
        ("Ctrl+Alt+Q", "Close the advisor"),
    ];

    /// <summary>
    /// The mode hotkey: on the info view its line shows a switch, <see cref="OriginalMode"/> or
    /// <see cref="OptimizedMode"/> lit, instead of its text.
    /// </summary>
    public const string ModeHotkey = "Ctrl+Alt+E";
    public const string OriginalMode = "Original", OptimizedMode = "Optimized";

    /// <summary>The info view's last line, set apart in italics: the only clue to the cheat switch.</summary>
    public const string ScrewsHint = "Those four screws in the corners aren't only holding the panel together.\nSome things are worth a closer look.";

    /// <summary>The cheat switch on the board behind the panel: its title, by what flipping it does.</summary>
    public static string CheatSwitchTitle(bool on) => on ? "Disable cheat mode" : "Enable cheat mode";

    /// <summary>Under the advice or status while cheat mode is off but has shown the shells still in the gun.</summary>
    public const string ShellsSeenMark = "Shells seen in cheat mode";

    /// <summary>What cheat mode does, in brackets under the switch's title.</summary>
    public const string CheatSwitchWhat = "(The advisor also sees what the dealer knows: the real shells in the gun)";

    /// <summary>
    /// How much it helps, from the bench's simulated matches: without it, the success rates in the README's
    /// "How well it plays"; with it, 20,000 matches per mode with "--cheat yes". Update when they are run again.
    /// </summary>
    public const string CheatSwitchNote = "Note: in testing it won 99.9% of normal matches instead of 97.0%, and 99.3% of double or nothing runs instead of 84.7%";

    /// <summary>How many letters the game's waiver takes (SignatureManager has six slots).</summary>
    public const int WaiverNameSlots = 6;

    /// <summary>
    /// The waiver's name slots as the overlay draws them: one character per slot, the letters in
    /// upper case (as the game prints them on the signed waiver), a space for each empty slot.
    /// </summary>
    public static string WaiverSlots(string? name)
    {
        // Upper case, at most six letters, padded with spaces.
        string letters = (name ?? "").Trim().ToUpperInvariant();
        if (letters.Length > WaiverNameSlots) letters = letters[..WaiverNameSlots];
        return letters.PadRight(WaiverNameSlots);
    }

    /// <summary>
    /// The version beside the panel's name, "v1.2.1", from the running build's version (set in
    /// BuckshotAdvisor/Directory.Build.props, or by packaging/build-release.ps1 for a release). Null
    /// for no version. Lower case like the rest of it: the painter doesn't put it in capitals.
    /// </summary>
    public static string? VersionLabel(Version? version)
    {
        if (version == null) return null;
        int patch = Math.Max(0, version.Build); // -1 when the version has only two parts
        return (version.Major, version.Minor, patch) == (0, 0, 0) ? null : $"v{version.Major}.{version.Minor}.{patch}";
    }

    /// <summary>The pop-up after a game update that the bridge can't fully read (see CompatMessage).</summary>
    public const string GameUpdatedTitle = "Game updated";

    /// <summary>What the game-updated pop-up says.</summary>
    public const string GameUpdatedText = "Buckshot Roulette is running a newer version than this mod. The advice might be slightly off, or blank, until the mod is updated.";

    /// <summary>The game-updated pop-up's only button, which closes it.</summary>
    public const string AcknowledgeLabel = "Acknowledge";

    /// <summary>The pop-up when a newer release of the mod is on GitHub (see ModUpdate).</summary>
    public const string ModOutdatedTitle = "Update available";

    /// <summary>What the mod-update pop-up says, with the newest release's version and the running one.</summary>
    public static string ModOutdatedText(Version latest, Version? current)
    {
        string now = VersionLabel(current) is { } label ? $" You have {label}." : "";
        return $"Buckshot Advisor {VersionLabel(latest)} is out.{now} Installing it over this one is fine.";
    }

    /// <summary>The mod-update pop-up's buttons: open the releases page, or close it until the next launch.</summary>
    public const string GetUpdateLabel = "Get it", LaterLabel = "Later";

    /// <summary>The panel's buttons under the end-of-match recap: open the stats window, and close it again.</summary>
    public const string ShowStatsLabel = "Show detailed stats", HideStatsLabel = "Hide detailed stats",
        MaximizeStatsLabel = "Maximize detailed stats";

    /// <summary>The stats window's title, and what its trace shows.</summary>
    public const string StatsTitle = "Match stats", StatsTraceLabel = "Your win chance, move by move";

    /// <summary>The heading of the stats window's info page (its [i] button).</summary>
    public const string StatsInfoTitle = "How to read this panel";

    /// <summary>The info page's two sections, and the heading over the graph's marks.</summary>
    public const string StatsGraphTitle = "The graph", StatsTableTitle = "The table",
        StatsGraphMarksTitle = "These marks only show up if they happened in that game";

    /// <summary>The info page's text about the graph.</summary>
    public const string StatsGraphText = "Your chance to win the round at each move, from your first move on the left to the last on the right, if you keep playing the best moves. "
            + "It reaches 100% when you win a round and 0% when you lose one. A straight jump up or down after that is the next round starting. "
            + "The arrows mark the highest and lowest points, and the dot is where it ended. "
            + "Point at a move, on the graph or in the table, to see its details.";

    /// <summary>The info page's table section: each column, in the table's order.</summary>
    public static IReadOnlyList<(string Term, string Text)> StatsColumnsHelp { get; } =
    [
        ("#", "The move's number, in the order you played them."),
        ("Advice", "The best move at that point, as the advisor showed it."),
        ("You", "\"Followed\" means you played the advice. \"Ignored\" means you did something else."),
        ("Blind", "Ticked if blind mode hid the advice for that whole move. If you saw the advice first, it doesn't count."),
        ("Cheat", "Ticked if cheat mode was on for that move."),
        ("Luck", "A shot that went a way it had a 30% chance or less of going. \"Lucky\" and \"Unlucky\" are your shots, \"Dealer lucky\" and \"Dealer unlucky\" are his. "
            + "It doesn't count when the shooter could know the shell, like you in cheat mode or after it showed you the shells."),
        ("+/-", "How far your win chance moved by your next move, or by the end of the round. Green is up, red is down."),
    ];

    /// <summary>Under the info page's graph text: the graph's marks, in the order of their keys above it, each drawn beside its line.</summary>
    public static IReadOnlyList<(string Label, string Text)> StatsGraphMarks { get; } =
    [
        (BlindLabel, "Blind mode hid the advice."),
        (CheatLabel, "Cheat mode was on."),
        (SeenLabel, "Cheat mode was off, but had already shown you the shells."),
    ];

    /// <summary>The button at the bottom of the stats window when its table doesn't fit: make it taller, or back to shorter.</summary>
    public const string StatsTallerLabel = "Taller", StatsShorterLabel = "Shorter";

    /// <summary>The heading of the box that comes up over the stats window's trace or table for the move under the mouse.</summary>
    public static string MoveLabel(int number) => $"Move {number}";

    /// <summary>The win chance at a move and at the next one, in that box: "Win chance 58% -> 64%".</summary>
    public static string ChanceStep(double before, double after) => $"Win chance {Percent(before)} -> {Percent(after)}";

    /// <summary>In the stats: the move was played with blind mode on (the trace's key, the move's box).</summary>
    public const string BlindLabel = "Blind mode";

    /// <summary>In the stats: the move was played with cheat mode on (the trace's key, the move's box).</summary>
    public const string CheatLabel = "Cheat mode";

    /// <summary>In the stats: cheat mode was off for the move, but had shown the load's shells (the trace's key, the move's box).</summary>
    public const string SeenLabel = "Shells seen";

    /// <summary>How the end-of-match recap line starts: the panel wraps it without the hang's nudge.</summary>
    public const string RecapLead = "Recap: ";

    /// <summary>
    /// A break the panel always wraps at, within one prompt line: what follows goes on the next
    /// line, hung under the text like any wrapped line.
    /// </summary>
    public const char WrapHere = '\u2028';

    /// <summary>The recap line: the count always on a line of its own, under "advice on".</summary>
    public static string RecapLine(int followed, int advised) =>
        $"{RecapLead}you followed the advice on{WrapHere}{followed} of {advised} moves.";

    /// <summary>
    /// Marks the recap's cheat mode line (see <see cref="CheatCount"/>): the panel draws it one size
    /// smaller, in red and without a prompt, under the recap line it belongs to. Invisible elsewhere.
    /// </summary>
    public const char CheatCountMark = '\u2060';

    /// <summary>Under the recap line: how many of the moves it counts were played with cheat mode on.</summary>
    public static string CheatCount(int moves) => $"(Cheat mode on for {moves} of them)";

    /// <summary>Beside the stats trace's heading: how many of the match's moves were played with cheat mode on.</summary>
    public static string CheatMoves(int cheated, int moves) => $"Cheat mode on for {cheated} of {moves} moves";

    /// <summary>Whether a move in the stats table followed the advice.</summary>
    public static string FollowedLabel(bool followed) => followed ? "Followed" : "Ignored";

    /// <summary>How far the win chance moved, with its sign: "+8%", "-12%", "0%".</summary>
    public static string Change(double change)
    {
        // The change in whole percentage points.
        int points = (int)Math.Round(change * 100, MidpointRounding.AwayFromZero);
        return points > 0 ? $"+{points}%" : $"{points}%";
    }

    // Lowercases the first letter.
    private static string Lower(string s) => s.Length == 0 ? s : char.ToLower(s[0]) + s[1..];

    /// <summary>The hover box on the version's update mark, or null when no mark is shown.</summary>
    public static string? UpdateTip(ModUpdateState state) => state switch
    {
        ModUpdateState.UpToDate => "Mod is up to date",
        ModUpdateState.Outdated => "Update available",
        _ => null,
    };

    /// <summary>
    /// The hover box on a side's charges: "Health 3/4", or, once its wire is cut, that it is on its
    /// last life (the game counts 2 or less as 1 then, and nothing heals it).
    /// </summary>
    public static string HealthTip(int hp, int max, bool wireCut = false) =>
        wireCut ? "Last life, can't heal" : $"Health {hp}/{max}";

    /// <summary>
    /// The hover box on the win meter: the chance to two decimals, "90.07% win chance". Like the
    /// panel's percentages (see <see cref="Odds.Percent"/>), only a certainty reads 100.00% or 0.00%:
    /// anything short of it stops at 99.99% / 0.01%.
    /// </summary>
    public static string ExactChanceTip(double chance)
    {
        // Only true certainties read 100.00% or 0.00%.
        double shown = Odds.IsSureWin(chance) ? 100
            : Odds.IsSureLoss(chance) ? 0
            : Math.Clamp(Math.Round(chance * 100, 2, MidpointRounding.AwayFromZero), 0.01, 99.99);
        return shown.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "% win chance";
    }

    /// <summary>
    /// The hover box on a shell of the panel's row, by its place in it counted from 1: the first,
    /// the one in the chamber, is the current round; the others go by their number ("Round 2").
    /// </summary>
    public static string ShellTip(ShellKnowledge kind, int number, bool hidden = false) => (number == 1 ? "Current round" : $"Round {number}") + kind switch
    {
        not ShellKnowledge.Unknown when hidden => " hidden", // known, but blind mode hides it
        ShellKnowledge.Live => " is live",
        ShellKnowledge.Blank => " is blank",
        _ => " unknown",
    };

    /// <summary>The flashes on the panel when a shot goes the unlikely way (see LiveMode).</summary>
    public const string LuckyFlash = "Lucky.", UnluckyFlash = "Unlucky.", DealerLuckyFlash = "Dealer got lucky.", DealerUnluckyFlash = "Dealer got unlucky.";

    /// <summary>
    /// How a luck flash is coloured, like the stats table's luck: your way (your Lucky, which also
    /// glows, and the dealer's Unlucky) or against you (your Unlucky, the dealer's Lucky). Null for any other status.
    /// Matches the status as sent or as shown (<see cref="ForDisplay"/> drops the full stop).
    /// </summary>
    public static (bool YourWay, bool Glow)? LuckFlash(string status) => (status.EndsWith('.') ? status : status + ".") switch
    {
        LuckyFlash => (true, true),
        DealerUnluckyFlash => (true, false),
        UnluckyFlash or DealerLuckyFlash => (false, false),
        _ => null,
    };

    // ---- the bug report pop-up (Ctrl+Alt+I) ----

    public const string BugReportTitle = "Report a bug";
    /// <summary>The note under the title: what to report here, and what to rule out first.</summary>
    public const string BugReportNote = "For Buckshot Advisor bugs only, not the game's.\nUsing other mods? Check it still happens without them.";
    public const string BugReportWithTable = "Opens a bug report on GitHub with this table filled in: the shells, both sides' items and health, and the advice.";
    public const string BugReportNoTable = "Opens a bug report on GitHub. You're not in a match, so there's no table to fill in.";
    public const string BugReportBoxLabel = "What went wrong? (optional)";
    public const string BugReportBoxHint = "Click to type, or write it on GitHub";
    public const string LogIncluded = "Session log included", LogNotIncluded = "Session log not included", NoLog = "No session log found";
    public const string AddLog = "Click to add this game's advice and status lines.", RemoveLog = "Click to remove this game's advice and status lines.";
    public const string NoLogWhy = "(It's written when the game starts the advisor.)";
    /// <summary>The bug report's session log line when the log is there but empty or can't be read (another program has it locked).</summary>
    public const string LogUnreadable = "Session log can't be read";
    /// <summary>The red warning under a session log box that can't be ticked: why it can't go in.</summary>
    public const string LogMissingWarning = "Couldn't find this game's session log, so it can't be added.";
    public const string LogUnreadableWarning = "Couldn't read this game's session log, so it can't be added.";
    public const string ModsIncluded = "Mods list included", ModsNotIncluded = "Mods list not included", NoMods = "No other mods found";
    /// <summary>The line under the mods list's box: click to add or remove the mods found.</summary>
    public static string ModsHint(bool included, int count) =>
        $"Click to {(included ? "remove" : "add")} the {(count == 1 ? "other mod" : $"{count} other mods")} found.";
    public const string ModsMaySkip = "(Not every mod can be spotted, so this list may miss some.)";
    public const string ReportLabel = "Report to GitHub repo", CancelLabel = "Cancel";
    /// <summary>The small line under Report: "(1 of 3 reports used this match)".</summary>
    public static string ReportsUsed(int used, int allowed, bool inMatch) =>
        $"({Math.Min(used, allowed)} of {allowed} reports used{(inMatch ? " this match" : "")})";
    /// <summary>The pop-up that asks before the bug report closes with something typed in it.</summary>
    public const string BugDiscardTitle = "Close the bug report?";
    public const string BugDiscardText = "What you typed under \"What went wrong?\" will be lost.";
    public const string CloseAnywayLabel = "Close anyway", KeepEditingLabel = "Keep editing";

    // ---- before the advisor closes (Ctrl+Alt+Q) ----

    /// <summary>The pop-up that asks before the whole advisor closes.</summary>
    public const string CloseAdvisorTitle = "Close Buckshot Advisor?";
    public const string CloseAdvisorNote = "If you close Buckshot Advisor, you'll have to restart the game (Buckshot Roulette) to get it back.";
    public const string CloseAdvisorLabel = "Close", NeverMindLabel = "Never mind";

    // ---- after a crash (see CrashLog) ----

    /// <summary>The pop-up at the launch after a crash: asks whether to report it.</summary>
    public const string CrashTitle = "It crashed last time";
    public const string CrashText = "The advisor seems to have crashed last time. Do you want to report this crash?";
    public const string ReportCrashLabel = "Yes, report it", NoThanksLabel = "No thanks";
}
