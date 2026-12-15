namespace BuckshotAdvisor.Core;

/// <summary>
/// How the game's own dealer plays a normal (not endless) match, for <see cref="DealerModel.Realistic"/>.
///
/// Checked against the game's dealer script. It decides from what IT knows, never the player's looks:
/// <list type="bullet">
/// <item>An unknown shell is a plain coin flip between you and itself, whatever the counts say (the
/// counts only steer it in endless mode). With a handsaw the flip is "saw and shoot you" or "shoot
/// itself".</item>
/// <item>A known live (its magnifier, or the last shell): saw if it can, shoot you. A known blank:
/// invert it if it can, else shoot itself.</item>
/// <item>Items, before the shot: heal when hurt (medicine only without cigarettes and above 1 HP),
/// look when it doesn't know, rack with beer unless it knows a live, cuff you whenever more than one
/// shell is left.</item>
/// </list>
/// The real dealer goes through its items in inventory order, which isn't sent; this uses one fixed
/// order. The dealer's moves are returned one at a time (one item use, or a shot); the solver calls
/// this again after each item use.
/// </summary>
public static class DealerPolicy
{
    public static List<(double P, Move M)> Choose(GameState s)
    {
        var items = s.DealerItems;
        bool Has(Item i) => items[(int)i] > 0;
        Move Use(Item i) => new(MoveKind.UseItem, i);
        bool moreThanOne = s.Remaining > 1;

        if (Has(Item.Cigarettes) && s.DealerHp < s.MaxHp) return [(1, Use(Item.Cigarettes))];
        if (Has(Item.ExpiredMedicine) && !Has(Item.Cigarettes) && s.DealerHp > 1 && s.DealerHp < s.MaxHp)
            return [(1, Use(Item.ExpiredMedicine))];

        // It only "knows" a shell it looked at, or the last one; two lives left is still a coin flip.
        bool knows = s.Remaining == 1 || (s.DealerKnowsCurrent && s.Known[0] != ShellKnowledge.Unknown);
        double pLive = DealerChanceLive(s);
        bool knowsLive = knows && pLive == 1, knowsBlank = knows && pLive == 0;

        if (!knowsLive && !knowsBlank && moreThanOne && Has(Item.MagnifyingGlass)) return [(1, Use(Item.MagnifyingGlass))];
        if (!knowsLive && moreThanOne && Has(Item.Beer)) return [(1, Use(Item.Beer))];
        if (knowsBlank && Has(Item.Inverter)) return [(1, Use(Item.Inverter))];

        bool cuff = Has(Item.Handcuffs) && !s.PlayerCuffed && moreThanOne;
        bool canSaw = Has(Item.Handsaw) && !s.SawActive;

        if (knowsLive) return [(1, new Move(MoveKind.ShootOpponent, WithSaw: canSaw, WithCuffs: cuff))];
        if (knowsBlank) return [(1, new Move(MoveKind.ShootSelf, WithCuffs: cuff))];
        return
        [
            (0.5, new Move(MoveKind.ShootOpponent, WithSaw: canSaw, WithCuffs: cuff)),
            (0.5, new Move(MoveKind.ShootSelf, WithCuffs: cuff)),
        ];
    }

    /// <summary>
    /// The dealer's own estimate that the chambered shell is live. It ignores the player's magnifier and
    /// phone reveals; it only knows the counts, its own magnifier look, and any inverter use.
    /// </summary>
    public static double DealerChanceLive(GameState s)
    {
        if (s.Remaining == 0) return 0;
        if (s.DealerKnowsCurrent && s.Known[0] != ShellKnowledge.Unknown)
            return s.Known[0] == ShellKnowledge.Live ? 1 : 0;

        // Live/Blank count real types, except an unknown inverted shell still counts as its original type.
        // A shell the player knows has already been folded into the real counts, which is fine: the counts
        // are public. Only the per-position knowledge is private to the player.
        double p = (double)s.Live / s.Remaining;
        if (s.Known[0] != ShellKnowledge.Unknown) return p;
        return s.CurrentInverted ? 1 - p : p;
    }
}
