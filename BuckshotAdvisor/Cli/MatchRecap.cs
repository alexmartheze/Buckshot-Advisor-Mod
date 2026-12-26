using BuckshotAdvisor.Core;
using BuckshotAdvisor.Core.Bridge;
using BuckshotAdvisor.Core.Overlay;

namespace BuckshotAdvisor.Cli;

/// <summary>
/// Counts, over one match, how often the player's next action was the advised move's first step,
/// and the lucky and unlucky breaks on both sides. <see cref="Take()"/> words it and starts over.
/// Each advised move is also kept for the detailed stats window (<see cref="MatchStats"/>), only
/// until the match ends: a few short records, never saved anywhere.
/// </summary>
public sealed class MatchRecap
{
    private string[]? _expected; // the advised move's possible first steps, until the player acts
    // Counts: advised moves, followed ones, and luck on both sides.
    private int _advised, _followed, _lucky, _unlucky, _dealerLucky, _dealerUnlucky;
    private int _cheated;  // advised moves played with cheat mode on
    private bool _cheatOn; // cheat mode is on now, for each move's line in the stats; it carries over to the next match
    private bool _shellsSeen; // cheat mode showed this load's shells, which counts for the moves played once it is off
    private bool _blind;   // blind mode is on now, for each move's line in the stats
    private bool _adviceSeen; // the advice for the move to come was on screen at some point: that move isn't blind
    private string _expectedLabel = ""; // the advice as the panel worded it
    private double _expectedChance;     // and its win chance
    // Moves of this match, for the stats window, and where each game after the first starts (double or nothing).
    private readonly List<Row> _moves = [];
    private readonly List<int> _gameStarts = [];

    /// <summary>A move of <see cref="MatchStats"/> still being filled in: its After comes with the next advice or the round's end.</summary>
    private sealed class Row(string advice, bool followed, double before, bool blind, bool cheat, bool seen)
    {
        // Win chance after this move, filled in later.
        public double? After;
        public readonly List<string> Luck = []; // in the order it came
        // Turns the row into the finished record.
        public MoveStat ToStat() => new(advice, followed, before, After ?? before, LuckText(Luck), blind, cheat, seen);
    }

    /// <summary>The last move, while its After is still to come; null when there is none.</summary>
    private Row? Open => _moves.Count > 0 && _moves[^1].After == null ? _moves[^1] : null;

    /// <summary>
    /// The luck after a move, each kind once in the order it first came, with a count when it came
    /// more than once: "Unlucky, Dealer lucky x3". Null for none.
    /// </summary>
    public static string? LuckText(IReadOnlyList<string> luck) => luck.Count == 0 ? null
        : string.Join(", ", luck.GroupBy(l => l).Select(g => g.Count() > 1 ? $"{g.Key} x{g.Count()}" : g.Key));

    /// <summary>
    /// The advice now on screen. With <paramref name="eitherShot"/> ("Shoot yourself / the dealer")
    /// a shot at either side counts as following it. <paramref name="label"/> and
    /// <paramref name="winChance"/> are the best move as the panel shows it, for the detailed stats;
    /// the chance also closes the move before, if it is still open.
    /// </summary>
    public void OnAdvice(Move move, bool eitherShot = false, bool eitherEject = false, string label = "", double winChance = 0)
    {
        // Hidden by blind mode? The same move's advice worked out again (no action since) stays seen if it was.
        _adviceSeen = !_blind || (_expected != null && _adviceSeen);
        // Remember the advice as shown, for the stats.
        _expectedLabel = label;
        _expectedChance = winChance;
        // Close the previous move with this advice's chance.
        Open?.After = winChance;
        // What the player's next action should look like to count as followed.
        _expected = eitherEject ? [Step(Item.Beer), Step(Item.Inverter)] : FirstSteps(move, eitherShot);
    }

    // The player's possible first actions when following a move.
    private static string[] FirstSteps(Move move, bool eitherShot) => eitherShot ? [Shot(Side.Player), Shot(Side.Dealer)] : move switch
    {
        // A steal is matched on what is stolen, any other item move on the item.
        { Kind: MoveKind.UseItem, Item: Item.Adrenaline } => [Steal(move.Stolen)],
        { Kind: MoveKind.UseItem } => [Step(move.Item)],
        // A shot with items riding along starts with the first item used.
        { WithSmoke: true } => [Step(Item.Cigarettes)],
        { WithCuffs: true, WithSaw: true } => [Step(Item.Handcuffs), Step(Item.Handsaw)],
        { WithCuffs: true } => [Step(Item.Handcuffs)],
        { WithSaw: true } => [Step(Item.Handsaw)],
        // A plain shot, at the dealer or at yourself.
        _ => [Shot(move.Kind == MoveKind.ShootOpponent ? Side.Dealer : Side.Player)],
    };

    /// <summary>The player's first action after advice counts as followed or not.</summary>
    public void OnAction(BridgeMessage message)
    {
        // Turn the player's action into the same form as the expected steps.
        string? step = message switch
        {
            ShotMessage { Shooter: Side.Player } shot => Shot(shot.Target),
            ItemMessage { By: Side.Player, Item: Item.Adrenaline } item => Steal(item.Stolen), // the advised item, not just any steal
            ItemMessage { By: Side.Player } item => Step(item.Item),
            _ => null,
        };
        // Not a player action, or no advice to compare against.
        if (step == null || _expected == null) return;
        _advised++;
        // Did the action match the advice?
        bool followed = _expected.Contains(step);
        if (followed) _followed++;
        if (_cheatOn) _cheated++;
        Open?.After = _expectedChance; // no new advice in between
        // Record the move for the stats.
        _moves.Add(new Row(_expectedLabel, followed, _expectedChance, _blind && !_adviceSeen, _cheatOn, _shellsSeen && !_cheatOn));
        // Only the first action after advice counts.
        _expected = null;
    }

    /// <summary>
    /// Blind mode was turned on or off. A move only counts as blind if its advice stayed hidden all along:
    /// one whose advice was seen before switching on, or by switching off for a moment, doesn't; the next
    /// one can again. It carries over to the next match.
    /// </summary>
    public void OnBlind(bool on)
    {
        _blind = on;
        if (!on) _adviceSeen = true; // the advice for this move, if there is any yet, shows now
    }

    /// <summary>
    /// Cheat mode was switched on or off: the moves played from now on count as played with it, in
    /// the recap and in the stats. It carries over to the next match. <paramref name="seen"/>: it has shown
    /// this load's shells, which the stats mark on the moves played with it off.
    /// </summary>
    public void OnCheat(bool on, bool seen = false) => (_cheatOn, _shellsSeen) = (on, seen);

    /// <summary>
    /// The round is over: won (the dealer is down) or not (the player is). The open move's chance
    /// ends at 1 or 0 there, so a death after a good move shows as the loss it was.
    /// </summary>
    public void OnRoundEnd(bool won)
    {
        Open?.After = won ? 1 : 0;
        _expected = null;
    }

    /// <summary>
    /// A game was won (the dealer down in its last round): any moves after this belong to the next
    /// game, if the player goes on with double or nothing. Said again for the same game, nothing changes.
    /// </summary>
    public void OnGameWon()
    {
        int start = _moves.Count;
        if (start > 0 && (_gameStarts.Count == 0 || _gameStarts[^1] < start)) _gameStarts.Add(start);
    }

    public void OnLuck(string word)
    {
        // The luck belongs to the move it came after (the player's shot, or the dealer's turn after it).
        Open?.Luck.Add(LuckLabel(word));
        // Count it on the right side.
        switch (word)
        {
            case AdviceText.LuckyFlash: _lucky++; break;
            case AdviceText.UnluckyFlash: _unlucky++; break;
            case AdviceText.DealerLuckyFlash: _dealerLucky++; break;
            case AdviceText.DealerUnluckyFlash: _dealerUnlucky++; break;
        }
    }

    /// <summary>The recap line, or null when nothing was counted; either way the count starts over.</summary>
    public string? Take() => Take(out _);

    /// <summary>
    /// The recap line, and the match's moves for the detailed stats window (null when no advised
    /// move was played); either way the count starts over.
    /// </summary>
    public string? Take(out MatchStats? stats)
    {
        // Build the stats from the recorded moves, then clear them.
        stats = StatsSoFar();
        _moves.Clear();
        _gameStarts.Clear();
        // No recap if nothing was counted.
        string? recap = _advised == 0 && _lucky + _unlucky + _dealerLucky + _dealerUnlucky == 0
            ? null
            : AdviceText.RecapLine(_followed, _advised)
              + (_cheated > 0 ? "\n" + AdviceText.CheatCountMark + AdviceText.CheatCount(_cheated) : "")
              + $"\n\nYou\nLucky {_lucky}\nUnlucky {_unlucky}"
              + $"\n\nDealer\nLucky {_dealerLucky}\nUnlucky {_dealerUnlucky}";
        // Start over; cheat mode still on carries into the next match.
        _expected = null;
        _advised = _cheated = _followed = _lucky = _unlucky = _dealerLucky = _dealerUnlucky = 0;
        return recap;
    }

    /// <summary>
    /// The match's moves up to now for the detailed stats window, or null when no advised move was
    /// played. Nothing starts over: the match goes on (the defibrillator brings the player back).
    /// </summary>
    public MatchStats? StatsSoFar()
    {
        // A game only counts with moves in it: a run cashed out right after a win has no next game.
        int[] starts = _gameStarts.Where(s => s < _moves.Count).ToArray();
        return _moves.Count > 0 ? new MatchStats(_moves.Select(m => m.ToStat()).ToArray(), starts.Length > 0 ? starts : null) : null;
    }

    private static string LuckLabel(string word) => word switch
    {
        AdviceText.LuckyFlash => "Lucky",
        AdviceText.UnluckyFlash => "Unlucky",
        AdviceText.DealerLuckyFlash => "Dealer lucky",
        AdviceText.DealerUnluckyFlash => "Dealer unlucky",
        _ => word,
    };

    // Short tags that the advice steps and the player's actions are compared by.
    private static string Step(Item? item) => $"item:{item}";
    private static string Steal(Item? stolen) => $"steal:{stolen}"; // nothing taken: "steal:"
    private static string Shot(Side target) => $"shot:{target}";
}
