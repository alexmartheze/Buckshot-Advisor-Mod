using System.Drawing;
using BuckshotAdvisor.Core.Overlay; // both for the tests, which compile this file without the overlay's global usings

namespace BuckshotAdvisor.Overlay;

/// <summary>The panel's title-bar buttons.</summary>
internal enum PanelButton { Info, Blind, Expand, Minimize, Mute }

/// <summary>
/// What the panel is showing: compact or expanded advice, the info text, or the minimized tab.
/// <see cref="Locked"/>: the plain compact panel with no buttons, which can't be clicked.
/// <see cref="Blind"/>: blind mode (the eye button), which hides the moves, the shell count and the
/// next-shell %, and keeps the win chance and the shells.
/// </summary>
internal readonly record struct PanelView(bool Expanded = false, bool Info = false, bool Minimized = false, bool Locked = false, bool Blind = false)
{
    /// <summary>
    /// Set when no advice is up (a status line, the recap), by the form and by the painter: the
    /// expand button is dulled like in blind mode, since there are no other moves to show.
    /// </summary>
    public bool NoMoves { get; init; }

    /// <summary>
    /// Set by the form while the ended match's stats are on offer (the recap, then the restroom or the
    /// menu): blind mode and expand are frozen as they were, dulled and unclickable, until the next match.
    /// </summary>
    public bool AtRecap { get; init; }

    /// <summary>
    /// Set by the form outside a match: from the app's start until the match's first advice, and
    /// again from the end-of-match recap until the next match's first advice. Blind mode is dulled,
    /// so it first lights up with the expand button, on advice it can be tried on right away.
    /// </summary>
    public bool OutOfMatch { get; init; }

    /// <summary>Set by the form: every sound of the mod is off (the speaker button), drawn with a cross.</summary>
    public bool Muted { get; init; }

    /// <summary>
    /// Set by the form while cheat mode is off but has shown the shells still in the gun: a small red line
    /// under the advice or status, above any achievement notes, says so.
    /// </summary>
    public bool ShellsSeen { get; init; }

    /// <summary>The info view is open on the panel, to be read.</summary>
    public bool Reading => Info && !Minimized && !Locked;

    /// <summary>Whether <paramref name="button"/> is dulled and can't be clicked in this view.</summary>
    public bool IsOff(PanelButton button) => button switch
    {
        PanelButton.Expand => Blind || NoMoves || AtRecap, // blind hides the moves; with none up there are none to add
        PanelButton.Blind => AtRecap || OutOfMatch,       // no match on: keep whatever it was last played with
        _ => false,
    };

    /// <summary>
    /// The eye button: blind mode on or off. Either way the panel ends up compact, since the
    /// expanded view only adds moves and the expand button is off while blind.
    /// </summary>
    public PanelView ToggleBlind() => this with { Blind = !Blind, Expanded = false };
}

/// <summary>
/// A panel taller than the room on screen: the window is cut to fit and the rest scrolls with the
/// mouse wheel. All in pixels. No WinForms here, so the tests can use it.
/// </summary>
internal static class PanelScroll
{
    /// <summary>One notch of a mouse wheel, as Windows reports it.</summary>
    public const int WheelNotch = 120;

    /// <summary>How tall the window is: the whole panel if it fits, never less than <paramref name="minimum"/>.</summary>
    public static int VisibleHeight(int panelHeight, int room, int minimum) =>
        Math.Min(panelHeight, Math.Max(minimum, room));

    /// <summary>How far the panel can scroll: 0 when it fits.</summary>
    public static int Max(int panelHeight, int visibleHeight) => Math.Max(0, panelHeight - visibleHeight);

    /// <summary>
    /// The scroll after a wheel turn of <paramref name="wheelDelta"/> (positive is away from the
    /// player: back up), <paramref name="step"/> pixels a notch, kept within 0 to <paramref name="max"/>.
    /// </summary>
    public static int Wheel(int scroll, int wheelDelta, float step, int max) =>
        Math.Clamp(scroll - (int)Math.Round(step * wheelDelta / WheelNotch), 0, Math.Max(0, max));
}

/// <summary>
/// The slim scroll thumb at the right of a scrolled area, and dragging it with the mouse (for anyone
/// without a working wheel). <c>from</c> and <c>to</c> run 0 to 1 over the whole content; the thumb
/// runs from <c>top</c> to the area's bottom. All in pixels, times <c>scale</c> for the 96-dpi sizes.
/// No WinForms here, so the tests can use it.
/// </summary>
internal static class ScrollThumb
{
    // Thumb width, inset from the edge, shortest length, and how wide a strip catches the mouse (96-dpi pixels).
    public const float Width96 = 3, Inset96 = 2, MinLength96 = 8, Grab96 = 14;

    // Height the thumb can run in.
    private static float Track(RectangleF area, float top, float scale) => area.Bottom - top - 2 * Inset96 * scale;

    /// <summary>The thumb's length: its share of the track, but never under the minimum (a long table or panel).</summary>
    private static float Length(float track, float span, float scale) => Math.Max(MinLength96 * scale, span * track);

    /// <summary>
    /// How far the thumb's top moves from one end to the other: the track less the thumb. When the
    /// minimum length makes the thumb longer than its share, that much less, so it never runs past the bottom.
    /// </summary>
    private static float Travel(float track, float span, float scale) => Math.Max(0, track - Length(track, span, scale));

    /// <summary>The track the thumb runs along, drawn faintly behind it.</summary>
    public static RectangleF TrackRect(RectangleF area, float top, float scale) =>
        new(area.Right - (Width96 + Inset96) * scale, top + Inset96 * scale, Width96 * scale, Track(area, top, scale));

    /// <summary>Where the thumb is drawn; empty when there is no room for it.</summary>
    public static RectangleF Rect(RectangleF area, float top, float from, float to, float scale)
    {
        // No room for a thumb.
        float track = Track(area, top, scale);
        if (track <= 0) return RectangleF.Empty;
        float w = Width96 * scale, span = to - from, rest = 1 - span; // rest: how far the content scrolls, 0 to 1
        float at = rest > 0 ? from / rest * Travel(track, span, scale) : 0;
        return new RectangleF(area.Right - w - Inset96 * scale, top + Inset96 * scale + at, w, Length(track, span, scale));
    }

    /// <summary>True when <paramref name="p"/> is on the strip the thumb runs in: wider than the thumb, so it is easy to catch.</summary>
    public static bool InStrip(PointF p, RectangleF area, float top, float scale) =>
        p.X >= area.Right - Grab96 * scale && p.X <= area.Right && p.Y >= top && p.Y <= area.Bottom;

    /// <summary>
    /// Where the mouse holds the thumb, from its top, when pressed at <paramref name="y"/>: where it
    /// was caught, or its middle when the press was beside it (the thumb jumps there).
    /// </summary>
    public static float Grab(float y, RectangleF thumb) => y >= thumb.Top && y <= thumb.Bottom ? y - thumb.Top : thumb.Height / 2;

    /// <summary>
    /// The <c>from</c> (0 to 1, not clamped) with the thumb held <paramref name="grab"/> below its top
    /// at <paramref name="y"/>; <paramref name="span"/> is the part in view (<c>to - from</c>), which sets the
    /// thumb's length. The reverse of <see cref="Rect"/>.
    /// </summary>
    public static float FromAt(float y, float grab, RectangleF area, float top, float span, float scale)
    {
        // Same maths as Rect, run backwards.
        float track = Track(area, top, scale);
        float travel = track <= 0 ? 0 : Travel(track, span, scale);
        return travel <= 0 ? 0 : (y - grab - top - Inset96 * scale) / travel * (1 - span);
    }
}

/// <summary>
/// The rhythm of a title-bar button's bloom: two strong swells back to back
/// (<see cref="FirstStrength"/>), a pause, then single slow, faint swells (<see cref="LaterStrength"/>)
/// with a rest between them, repeating: pulse, gone, pulse, gone. Times are in milliseconds.
/// No WinForms here, so the tests can use it.
/// </summary>
internal static class BloomPulse
{
    public const int PulseMs = 600, PauseMs = 1800;
    public const float FirstStrength = 1.1f; // the first pair blooms a little past the usual full glow
    public const float LaterStrength = 0.6f; // the later swells are faint
    public const int LaterCycleMs = 5040, LaterPulseMs = LaterCycleMs / 2; // one slow swell for half the cycle, rest for the other half

    /// <summary>The first pair and its pause.</summary>
    public const int FirstCycleMs = 2 * PulseMs + PauseMs;

    /// <summary>How strongly it blooms <paramref name="t"/> ms into the rhythm, 0 to <see cref="FirstStrength"/> (0 before it starts).</summary>
    public static float Amount(long t)
    {
        if (t < 0) return 0;
        // The first pair: strongest.
        if (t < FirstCycleMs) return t < 2 * PulseMs ? FirstStrength * Swell(t % PulseMs, PulseMs) : 0;
        // Then one faint, slow swell per cycle.
        long c = (t - FirstCycleMs) % LaterCycleMs;
        return c < LaterPulseMs ? LaterStrength * Arch(c, LaterPulseMs) : 0;
    }

    // A plain sine arch: unlike sin² it doesn't linger near zero, so the glow really fills its half.
    private static float Arch(long t, int length) => (float)Math.Sin(Math.PI * t / length);

    // sin² gives each pulse a smooth swell and fade.
    private static float Swell(long t, int length)
    {
        double s = Math.Sin(Math.PI * t / length);
        return (float)(s * s);
    }
}

/// <summary>
/// The one <see cref="BloomPulse"/> rhythm every bloom on the panel follows, so they all swell
/// together. It starts over, with the full first pair after <see cref="DelayMs"/>, whenever any
/// bloom comes into view; the others already showing start over with it, in step.
/// </summary>
internal sealed class PulseRhythm
{
    public const int DelayMs = 300; // lets the new advice print in first

    private long _from; // when the rhythm started

    /// <summary>A bloom came into view: everyone starts over from the first pair.</summary>
    public void Restart(long now) => _from = now + DelayMs;

    /// <summary>Performance mode: no pulses, just lit for as long as the bloom is on (after the delay).</summary>
    public bool Steady { get; set; }

    /// <summary>How lit a <see cref="Steady"/> bloom is: the swells' full glow.</summary>
    public const float SteadyStrength = 1f;

    /// <summary>How strongly a bloom that is showing swells now.</summary>
    public float Amount(long now)
    {
        long t = now - _from;
        if (Steady) return t >= 0 ? SteadyStrength : 0; // still after the delay, so the advice prints in first
        return BloomPulse.Amount(t);
    }
}

/// <summary>
/// One bloom's place in the shared <see cref="PulseRhythm"/>. Each time it comes into view (its
/// button shown and lit again) the rhythm starts over, with the full first pair.
/// </summary>
internal sealed class PulseClock(PulseRhythm rhythm)
{
    private bool _shown; // in view on the last call

    /// <summary>Out of view: the next showing starts over.</summary>
    public void Reset() => _shown = false;

    /// <summary>How strongly it blooms now. <paramref name="shown"/> false: out of view, 0.</summary>
    public float Amount(bool shown, long now)
    {
        if (!shown) { _shown = false; return 0; }
        if (!_shown) { _shown = true; rhythm.Restart(now); }
        return rhythm.Amount(now);
    }
}

/// <summary>
/// The reasons the info view shows: the ones there were when it opened, held until it closes, so the
/// text doesn't change or move while it is being read. No WinForms here, so the tests can use it.
/// </summary>
internal sealed class InfoReasons
{
    private IReadOnlyList<MoveExplanation>? _held;

    /// <summary>The info view is open, holding its reasons.</summary>
    public bool Held => _held != null;

    /// <summary>The reasons to paint <paramref name="view"/> with, given the <paramref name="latest"/> ones.</summary>
    public IReadOnlyList<MoveExplanation> For(PanelView view, IReadOnlyList<MoveExplanation> latest)
    {
        _held = view.Reading ? _held ?? latest : null;
        return _held ?? latest;
    }
}

/// <summary>
/// The info button blooms (see <see cref="BloomPulse"/>) whenever new reasons arrive (what the
/// info view explains changed), a quiet hint that they are behind it, until it opens. Hidden for a
/// while (blind mode, the info view, the tab), it starts over with the full pair when it's back.
/// Times are in milliseconds on any steady clock. No WinForms here, so the tests can use it.
/// </summary>
internal sealed class InfoBloom(PulseRhythm? rhythm = null)
{
    public const int DelayMs = PulseRhythm.DelayMs; // the shared rhythm's, kept here for the tests

    // The move on screen, the reasons that last arrived, and whether the bloom is on.
    private string? _headline, _reasons;
    private bool _on;
    private readonly PulseClock _clock = new(rhythm ?? new PulseRhythm());

    /// <summary>
    /// A new advice is on screen. It doesn't bloom by itself (its reasons come a moment later, see
    /// <see cref="OnReasons"/>), but a bloom for another move stops: those reasons are gone.
    /// </summary>
    public void OnNewAdvice(string headline)
    {
        // A different move: the old bloom no longer applies.
        if (headline != _headline) _on = false;
    }

    /// <summary>
    /// The reasons for the advice on screen arrived, so the info view now says more than its usual
    /// help: blooms, from the full pair, if they differ from the last reasons (<paramref name="reasons"/>
    /// is their text; null: the move alone), even after a click. With the info view open, which holds
    /// the reasons it opened with, it blooms once that closes.
    /// </summary>
    public void OnReasons(string headline, string? reasons = null)
    {
        reasons ??= headline;
        // The same reasons as before: nothing new to point at.
        if (reasons == _reasons) return;
        _headline = headline;
        _reasons = reasons;
        // Bloom, from the full pair.
        _on = true;
        _clock.Reset();
    }

    /// <summary>The info view opened: no need to point at it any more.</summary>
    public void Stop() => _on = false;

    /// <summary>Whether it is blooming (or waiting to, while hidden).</summary>
    public bool Active => _on;

    /// <summary>
    /// How strongly it blooms right now, 0 to <see cref="BloomPulse.FirstStrength"/>.
    /// <paramref name="shown"/> false: hidden for now, 0. Call it every frame, so it knows when it's back.
    /// </summary>
    public float Amount(long now, bool shown = true) => _clock.Amount(shown && _on, now);
}

/// <summary>
/// The blind and expand buttons bloom (see <see cref="BloomPulse"/>) from the first advice of the
/// app's run, when they first light up, to show they can be used now. Each keeps blooming until it
/// is clicked once, then never again until the app starts over. A dulled button doesn't bloom; when
/// it lights up again it starts over with the full pair.
/// Times are in milliseconds on any steady clock. No WinForms here, so the tests can use it.
/// </summary>
internal sealed class NewButtonsBloom
{
    /// <summary>The buttons it points at.</summary>
    public static readonly IReadOnlyList<PanelButton> Buttons = [PanelButton.Blind, PanelButton.Expand];

    private bool _started; // the first advice came
    private readonly HashSet<PanelButton> _clicked = [];
    private readonly Dictionary<PanelButton, PulseClock> _clocks;

    /// <param name="rhythm">The rhythm the panel's blooms share (null: one of its own).</param>
    public NewButtonsBloom(PulseRhythm? rhythm = null)
    {
        var shared = rhythm ?? new PulseRhythm();
        _clocks = Buttons.ToDictionary(b => b, _ => new PulseClock(shared));
    }

    /// <summary>Advice is on screen: the first one starts the bloom; later ones change nothing.</summary>
    public void OnAdvice() => _started = true;

    /// <summary>The player clicked <paramref name="button"/>: it has been found, so it stops for good.</summary>
    public void OnClick(PanelButton button)
    {
        if (Buttons.Contains(button)) _clicked.Add(button);
    }

    /// <summary>Whether <paramref name="button"/> is still waiting for its first click (whether or not it's dulled now).</summary>
    public bool Waiting(PanelButton button) => _started && Buttons.Contains(button) && !_clicked.Contains(button);

    /// <summary>Whether any button is still waiting for its first click.</summary>
    public bool Active => Buttons.Any(Waiting);

    /// <summary>
    /// How strongly <paramref name="button"/> blooms right now, 0 to <see cref="BloomPulse.FirstStrength"/>: 0 while it is dulled or out
    /// of sight (<paramref name="off"/>). Call it every frame, so it knows when the button is back.
    /// </summary>
    public float Amount(PanelButton button, long now, bool off) =>
        _clocks.TryGetValue(button, out var clock) ? clock.Amount(!off && Waiting(button), now) : 0;
}

/// <summary>
/// The glow a button gets under the mouse outside performance mode, as the stats window's game
/// buttons have it: it lights at once at the top of a swell, then breathes with the panel's later
/// swells (<see cref="BloomPulse"/>, <see cref="Speed"/> times as fast) between <see cref="Low"/> and
/// all of its glow. Once the mouse leaves, it fades from wherever it was to nothing, twice as quickly as it dims.
/// One button at a time is under the mouse; any number can still be fading. <see cref="Amount"/> is 0 to 1.
/// Times are in milliseconds on any steady clock. No WinForms here, so the tests can use it.
/// </summary>
internal sealed class HoverGlow<T> where T : notnull
{
    /// <summary>How many times faster than the panel's later swells it breathes.</summary>
    public const int Speed = 2;
    /// <summary>The share of its full glow it dims to between swells while under the mouse.</summary>
    public const float Low = 0.53f;
    /// <summary>
    /// How much of the glow a fading button loses each millisecond: the fade out takes half the time
    /// it would at the speed the swell dims.
    /// </summary>
    public const float FadePerMs = (1 - Low) / (BloomPulse.LaterPulseMs / 2f / Speed) / 0.5f;

    private readonly Dictionary<T, float> _glow = [];
    private bool _over;   // a button is under the mouse
    private T _on = default!;
    private long _since, _last;

    /// <summary>Whether anything is glowing or fading: frames are needed while it is.</summary>
    public bool Active => _over || _glow.Count > 0;

    /// <summary>The mouse is on <paramref name="button"/> now: a new one starts at the top of a swell; the one it left starts fading.</summary>
    public void Hover(T button, long now)
    {
        if (_over && EqualityComparer<T>.Default.Equals(button, _on)) return;
        if (!Active) _last = now; // nothing was moving: the fades start from here
        (_over, _on, _since) = (true, button, now);
        _glow[button] = 1;
    }

    /// <summary>The mouse is on none of the buttons now: the one it left starts fading.</summary>
    public void Leave() => _over = false;

    /// <summary>Works out every glow for <paramref name="now"/>: the one under the mouse swells, the rest fade.</summary>
    public void Advance(long now)
    {
        float fade = Math.Max(0, now - _last) * FadePerMs;
        _last = now;
        foreach (var button in _glow.Keys.ToArray())
        {
            if (_over && EqualityComparer<T>.Default.Equals(button, _on))
                _glow[button] = Low + (1 - Low) * BloomPulse.Amount(Speed * (now - _since) + BloomPulse.FirstCycleMs + BloomPulse.LaterPulseMs / 2) / BloomPulse.LaterStrength;
            else if ((_glow[button] -= fade) <= 0)
                _glow.Remove(button);
        }
    }

    /// <summary>How lit <paramref name="button"/> is, 0 to 1, as of the last <see cref="Advance"/>.</summary>
    public float Amount(T button) => _glow.TryGetValue(button, out float glow) ? glow : 0;

    /// <summary>Everything that is glowing or fading, with how much.</summary>
    public IEnumerable<KeyValuePair<T, float>> Glowing => _glow;

    /// <summary>Nothing glows any more, at once (performance mode went on, or the window hid).</summary>
    public void Clear()
    {
        _glow.Clear();
        _over = false;
        _on = default!;
    }
}

/// <summary>
/// The GOD moment: while the status is exactly one of <see cref="FlashStatuses"/>, the panel is
/// forced into the locked compact view; the next message puts back the view the player had chosen.
/// The luck flashes leave the panel and its buttons alone.
/// No WinForms here, so the tests can use it.
/// </summary>
internal sealed class PanelViewLock
{
    public const string GodStatus = "GOD";

    /// <summary>The statuses that lock the panel.</summary>
    public static readonly IReadOnlySet<string> FlashStatuses = new HashSet<string> { GodStatus };

    private PanelView? _saved;

    /// <summary>The view to use for a new message, given the one on screen now.</summary>
    public PanelView OnMessage(PanelView current, string? status)
    {
        // A locking status: remember the player's view and lock the panel.
        if (status != null && FlashStatuses.Contains(status))
        {
            _saved ??= current;
            return new PanelView(Locked: true, Blind: current.Blind);
        }
        // Nothing saved: keep the view as it is.
        if (_saved is not { } saved) return current;
        // Back to the view the player had.
        _saved = null;
        return saved;
    }
}

/// <summary>
/// A cue asked for before the game's volume is known, so it would play silent: held, and played when
/// the volume comes, unless that is more than <see cref="KeepMs"/> later and the moment has passed.
/// Times are in milliseconds on any steady clock. No WinForms here, so the tests can use it.
/// </summary>
internal sealed class EarlyCue
{
    public const int KeepMs = 10_000;

    private long _at = -1; // when it was asked for, -1 for none held

    // Holds a cue asked for at this time.
    public void Hold(long now) => _at = now;

    /// <summary>The volume came: true when the held cue should play now. Either way it is no longer held.</summary>
    public bool Release(long now)
    {
        // Play it only if it hasn't waited too long.
        bool play = _at >= 0 && now - _at <= KeepMs;
        _at = -1;
        return play;
    }
}
