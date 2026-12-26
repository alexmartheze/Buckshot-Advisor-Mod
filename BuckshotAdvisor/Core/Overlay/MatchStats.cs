using System.Text.Json.Serialization;

namespace BuckshotAdvisor.Core.Overlay;

/// <summary>
/// One of the player's moves in the match just ended, as the detailed stats window lists it: what
/// the advice was, whether the player followed it, any luck on the shots that came after, and the
/// player's win chance at that move (<see cref="Before"/>) and at their next one, or 0 or 1 when the
/// round ended first (<see cref="After"/>), and whether blind mode and cheat mode were on when they played it. <see cref="Seen"/>: cheat mode was off, but had
/// shown them this load's shells.
/// Chances run 0 to 1.
/// </summary>
public sealed record MoveStat(string Advice, bool Followed, double Before, double After, string? Luck = null, bool Blind = false, bool Cheat = false, bool Seen = false)
{
    /// <summary>How much the win chance moved from this move to the next: ignoring the advice and bad luck pull it down.</summary>
    public double Change => After - Before;
}

/// <summary>
/// The moves of one match, for the detailed stats window at its end. Only the match just played:
/// nothing is kept once the next one starts, and nothing is written to disk. A double or nothing
/// run is one match of several games: <paramref name="GameStarts"/> is the first move of each game
/// after the first, in order (none for a single game), so the window can show them one at a time.
/// </summary>
public sealed record MatchStats(IReadOnlyList<MoveStat> Moves, IReadOnlyList<int>? GameStarts = null)
{
    /// <summary>How many games the match had: 1, or more in double or nothing.</summary>
    [JsonIgnore] public int Games => (GameStarts?.Count ?? 0) + 1;

    /// <summary>One game's moves on their own (0 is the first game); the match itself when it had just one.</summary>
    public MatchStats Game(int index)
    {
        if (Games == 1) return this;
        int from = index == 0 ? 0 : GameStarts![index - 1], to = index + 1 < Games ? GameStarts![index] : Moves.Count;
        return new MatchStats(Moves.Skip(from).Take(to - from).ToArray());
    }

    /// <summary>
    /// The points of the trace, in order: each move's chance, then where the round ended (or the next
    /// round started) wherever that isn't the next move's chance. Each point has the move it belongs to.
    /// </summary>
    public IReadOnlyList<(int Move, double Chance)> Trace()
    {
        var points = new List<(int, double)>();
        for (int i = 0; i < Moves.Count; i++)
        {
            // Where this move started.
            points.Add((i, Moves[i].Before));
            // Does the next move start exactly where this one ended?
            bool joins = i + 1 < Moves.Count && Math.Abs(Moves[i + 1].Before - Moves[i].After) < 1e-9;
            // If not, add the end point too.
            if (!joins) points.Add((i + 1, Moves[i].After));
        }
        return points;
    }
}
