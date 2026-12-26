namespace BuckshotAdvisor.Core.Overlay;

/// <summary>
/// Where live mode sends what to show. Live mode calls <see cref="ShowAdvice"/> after every solve and
/// <see cref="ShowStatus"/> when there is nothing to advise (waiting for the game, between loads,
/// game over). Implementations must be safe to call from any thread and must never throw or block
/// for long: a missing or closed overlay is not live mode's problem.
/// </summary>
public interface IAdviceSink
{
    // Shows a new piece of advice (a solved position).
    void ShowAdvice(Advice advice);

    /// <summary>Replaces the advice with a one-line message, e.g. "Waiting for the game...".</summary>
    void ShowStatus(string message);

    /// <summary>
    /// Why the moves of the advice just shown get their win chances, best move first. Arrives a
    /// moment after <see cref="ShowAdvice"/> because it takes longer to work out. Sinks that don't
    /// show explanations can ignore it.
    /// </summary>
    void ShowExplanations(IReadOnlyList<MoveExplanation> explanations) { }

    /// <summary>
    /// A status with the waiver's name slots under it, filled with <paramref name="name"/> (the
    /// letters typed in the game so far, "" for none). Sent again with each letter. Sinks that
    /// don't draw the slots just show the status.
    /// </summary>
    void ShowWaiver(string status, string name) => ShowStatus(status);

    /// <summary>
    /// Cheat mode was switched on or off (by the switch behind the overlay's screws). The overlay
    /// shows that it is on; sinks with nothing to show for it can ignore it.
    /// </summary>
    void ShowCheat(bool on) { }

    /// <summary>
    /// Whether moves still count as cheat mode once it is off, since it showed this load's shells. Sent
    /// before the advice or status it goes with; the overlay marks it while cheat mode is off.
    /// </summary>
    void ShowShellsSeen(bool on) { }

    /// <summary>The game's volume, 0 to 1 (0 also while no game is connected): sounds follow it.</summary>
    void SetVolume(double volume) { }

    /// <summary>Plays one of the overlay's sounds; sinks without sound ignore it.</summary>
    void PlayCue(SoundCue cue) { }

    /// <summary>
    /// The game is newer than the mod: it lacks <paramref name="missing"/> (see
    /// <see cref="Bridge.CompatMessage"/>). The overlay puts up its pop-up over the game until the
    /// player acknowledges it; the console logs the list. Live mode calls it once per session.
    /// </summary>
    void ShowGameUpdated(IReadOnlyList<string> missing) { }

    /// <summary>
    /// The moves of the match just ended, sent right after the status with its recap (a win) or the
    /// restroom's (a loss), or of the match so far after the defibrillator. The overlay
    /// offers them in its detailed stats window while that status is up, and after it in the
    /// restroom and the menu (<see cref="StatusText.KeepsStats"/>); any other status or advice
    /// drops them. Sinks without the window ignore it.
    /// </summary>
    void ShowMatchStats(MatchStats stats) { }
}

/// <summary>Sends to several sinks at once, e.g. the console and the overlay.</summary>
public sealed class MultiAdviceSink(params IAdviceSink[] sinks) : IAdviceSink
{
    // Each method just passes the call on to every sink.
    public void ShowAdvice(Advice advice) { foreach (var s in sinks) s.ShowAdvice(advice); }
    public void ShowStatus(string message) { foreach (var s in sinks) s.ShowStatus(message); }
    public void ShowExplanations(IReadOnlyList<MoveExplanation> e) { foreach (var s in sinks) s.ShowExplanations(e); }
    public void ShowWaiver(string status, string name) { foreach (var s in sinks) s.ShowWaiver(status, name); }
    public void ShowCheat(bool on) { foreach (var s in sinks) s.ShowCheat(on); }
    public void ShowShellsSeen(bool on) { foreach (var s in sinks) s.ShowShellsSeen(on); }
    public void SetVolume(double volume) { foreach (var s in sinks) s.SetVolume(volume); }
    public void PlayCue(SoundCue cue) { foreach (var s in sinks) s.PlayCue(cue); }
    public void ShowGameUpdated(IReadOnlyList<string> missing) { foreach (var s in sinks) s.ShowGameUpdated(missing); }
    public void ShowMatchStats(MatchStats stats) { foreach (var s in sinks) s.ShowMatchStats(stats); }
}

/// <summary>
/// The overlay's switches (<see cref="OverlayProcessSink"/>): cheat mode, behind its screws, and blind
/// mode. Both events are raised from a background thread.
/// </summary>
public interface ICheatSwitch
{
    // Raised with true when cheat mode is switched on, false when off.
    event Action<bool>? CheatSwitched;

    /// <summary>The player turned blind mode (the overlay's eye button) on or off; false again when the overlay restarts.</summary>
    event Action<bool>? BlindSwitched;
}
