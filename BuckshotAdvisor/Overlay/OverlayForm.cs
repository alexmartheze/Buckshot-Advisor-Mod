using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using BuckshotAdvisor.Core.Overlay;
using BuckshotAdvisor.Installer;
using static BuckshotAdvisor.Overlay.NativeMethods;

namespace BuckshotAdvisor.Overlay;

/// <summary>Screen corners in the order Ctrl+Alt+P cycles through them.</summary>
internal enum Corner { TopRight, BottomRight, BottomLeft, TopLeft }

/// <summary>
/// The overlay window: borderless, topmost, never focused, not in the taskbar or Alt+Tab. It is only on
/// screen while the game is in front (see <see cref="GameWindowTracker"/>), or while there is no game
/// window yet.
///
/// It is a layered window whose pixels come from <see cref="OverlayPainter"/> through UpdateLayeredWindow.
/// After each change the box glides to its new size and the screen switches back on in jittery sections
/// (see <see cref="RefreshJitter"/>).
/// While the panel is up, a ~14 fps timer keeps the charges breathing (the last one flickers), the
/// text wavering slightly and a faint scan bar rolling, like an old screen. Only the frame is
/// recomposed for that: the text is painted once per change and the frame/screen once per size.
/// Minimized to its tab or hidden, the timer stops.
/// A panel taller than the screen's working area (the info view, on a small or zoomed screen) is
/// cut to fit and scrolls with the mouse wheel under a fixed title bar; the text is never shrunk.
/// Its buttons (info, mute, blind mode, expand, minimize to a small tab) can be clicked without taking focus
/// from the game; the rest is on global hotkeys, which the info view's list can also be clicked for.
///
/// The four corner screws hide the cheat switch (see <see cref="CheatHatch"/>): each comes out after a few
/// clicks and drops off the screen, the panel swings on the last one (<see cref="HatchStage"/>) and the
/// circuit board behind it (<see cref="HatchPainter"/>) has the switch. Flipping it tells the advisor on
/// standard output, the board goes dark and the panel fades back in, red while cheat mode is on.
///
/// After a game update the bridge can't fully read, a pop-up (<see cref="NoticeWindow"/>) sits
/// in the middle of the screen, over the game and the panel, until the player acknowledges it. At
/// start-up the overlay asks GitHub once for the mod's newest release (<see cref="ModUpdate"/>): a small
/// mark after the version says whether this is it, and if a newer one is out a pop-up says so, once per
/// launch. The launch after a crash asks whether to report it. The pop-ups take turns: never two on screen
/// at once. The bug report (Ctrl+Alt+I) is one of its own, see <see cref="OpenBugReport"/>.
///
/// At the end of a match the recap gets a button that opens the detailed stats window (a
/// <see cref="NoticeWindow"/> with the match's moves, see <see cref="OverlayPainter.PaintMatchStats"/>) in
/// the middle of the screen; while it is open the same button hides it, and while it is tucked into its tab
/// the button maximizes it. A double or nothing run shows one game at a time, picked with the window's game
/// buttons under its title. The button outlasts the recap in the restroom and the menu, until the next match.
///
/// <see cref="ShowAdvice"/>, <see cref="ShowStatus(string)"/> and <see cref="Post"/> may be called from any thread.
/// </summary>
internal sealed class OverlayForm : LayeredForm, IAdviceSink
{
    // Ids for the five global hotkeys.
    private const int HotkeyToggle = 1, HotkeyCorner = 2, HotkeyQuit = 3, HotkeyPerformance = 4, HotkeyBugReport = 5;
    // Each hotkey's id and its key, with Ctrl+Alt.
    private static readonly (int Id, Keys Key)[] Hotkeys = [(HotkeyToggle, Keys.O), (HotkeyCorner, Keys.P), (HotkeyQuit, Keys.Q), (HotkeyPerformance, Keys.E), (HotkeyBugReport, Keys.I)];
    /// <summary>The least room left between the stats window and the screen's edges, in 96-dpi pixels.</summary>
    private const float StatsMargin96 = 16;
    /// <summary>The panel's gap to the screen's corner, every corner alike: tucked in close, as the panel has grown wider.</summary>
    private const float CornerMargin96 = 4;

    // What the panel shows: advice, or a status line when there is none.
    private Advice? _advice;
    private string? _shownKey; // the advice on screen, as sent: the same again isn't replayed
    private string _status = "Waiting for the game to start...";
    private string? _waiverName; // with the status: the name typed on the waiver, drawn in its slots
    private Corner _corner = (Corner)CornerMemory.Load(); // where Ctrl+Alt+P left it last time
    private PanelView _view;
    private readonly PanelViewLock _viewLock = new(); // GOD: plain compact panel, no buttons
    private IReadOnlyList<MoveExplanation> _explanations = [];
    private readonly InfoReasons _infoReasons = new(); // the info view's, kept as they were when it opened
    private PanelImage? _panel;

    // ---- animation state ----
    // Animation lengths in ms: the box glide and the charges' flare after expanding.
    private const int GlideMs = 170, BloomStartMs = 120, BloomMs = 650;
    /// <summary>Frame times: smooth during a transition, slow for the steady glow and flicker.</summary>
    private const int FastFrameMs = 15, IdleFrameMs = 70;
    /// <summary>
    /// Performance mode's frame times: about half as many during the few transitions it still has (it has
    /// no glide, refresh or glow), and at rest only a check now and then that the panel is still where it
    /// should be (nothing moves, so nothing is drawn).
    /// </summary>
    private const int LiteFastFrameMs = 33, LiteRestMs = 250;

    /// <summary>
    /// Performance mode (Ctrl+Alt+E), the optimized mode: the same panel with the effects that cost frames
    /// left out. A change just appears (no screen switching on, no glow, no glide to the new size, no
    /// flare of the charges); nothing flickers, breathes or rolls at rest, so nothing is drawn then, the
    /// cheat board included; a button with something new stays lit instead of pulsing, and so do a tab's
    /// "click to open", the waiver's next slot and the splash's thanks line; the waiting dots rest. A button
    /// under the mouse just lights, and goes out the moment the mouse leaves. The cheat switch swaps the
    /// panel at once, and pop-ups appear without fading in. Everything still works the same. Every start
    /// is in the original mode.
    /// </summary>
    internal static bool Performance { get; private set; }

    /// <summary>The frame time during a transition, for the panel and the pop-ups.</summary>
    internal static int TransitionFrameMs => Performance ? LiteFastFrameMs : FastFrameMs;

    /// <summary>The frame time at rest, for the panel and the pop-ups.</summary>
    internal static int RestFrameMs => Performance ? LiteRestMs : IdleFrameMs;
    // How long the charges take to breathe once, and the scan bar to roll down (the pop-ups' too).
    private const double PulseSeconds = 2.6;
    internal const double ScanBarSeconds = 7;
    private Bitmap? _chrome; // frame and screen for the current size, drawn once per size
    private (Size Size, bool Tab, int Screws, int LeftOut) _chromeKey;
    // Whether the flickering last charge was lit on the previous frame.
    private bool _lastChargeOn = true;
    // Performance mode: the mouse is on the show/hide stats button, so it is lit (otherwise it glows, see _hoverGlow).
    private bool _statsHover;
    private int _hoverTip = -1;       // the hover spot under the mouse (shell, health, meter, update mark), its box shown, -1 for none
    private object? _hoverTarget;     // what the mouse is over that ticks: a button, the stats button or a hover spot
    private long _lastHoverTick = -HoverTickMs;
    // The text's brightness this frame (it wavers slightly).
    private float _flicker = 1f;
    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    // When the current transition started, and the size it glides from and to.
    private long _animStart = -1_000_000;
    private SizeF _fromSize, _shownSize;
    private RefreshJitter? _refresh; // how the screen switches back on for the current transition (none: no refresh)
    private bool _wasAnimating; // the last frame moved: the next one is drawn too, so it ends where it should
    private (Point At, Size Size) _presented; // where the last frame went and how big it was
    private (float Info, float New) _presentedBlooms; // how lit the buttons were on it
    private bool _bloom;
    private static readonly PulseRhythm BloomRhythm = new(); // one rhythm, so every bloom swells in step
    private readonly InfoBloom _infoBloom = new(BloomRhythm); // the i button, whenever new reasons arrive
    private readonly NewButtonsBloom _newButtons = new(BloomRhythm); // blind and expand, from the first advice until each is clicked
    private bool _inMatch; // from a match's first advice until its recap: blind mode can be switched

    // ---- scrolling a panel taller than the screen (the info view) ----
    private const float WheelStep96 = 48;
    private int _scroll; // pixels of content scrolled up under the title bar
    private float? _thumbGrab; // while the scroll thumb is dragged: where the mouse holds it, from its top

    // ---- following the game window ----
    private GameWindowTracker? _tracker;
    private bool _followShow = true; // what the tracker wants: shown unless the game is minimized or not in front
    private bool _userHidden;        // Ctrl+Alt+O

    // The game started the advisor: the panel stays up while the game starts, even before the game
    // window is in front (see GameWindowTracker).
    private readonly bool _startedByGame;

    // ---- the cheat hatch behind the screws ----
    private const int LeverMs = 220, HoldMs = 280, DarkMs = 480;
    /// <summary>How long the panel, and any pop-up, takes to fade back in once cheat mode was switched.</summary>
    internal const int FadeInMs = 700;
    private const float ScrewHit96 = 8; // click slack around a screw's centre: the heads are tiny
    private readonly CheatHatch _hatch = OverlayPainter.Screws;
    private readonly ScrewWiggle _wiggle = new(); // a screw twitching as the mouse comes onto it (original mode only)
    private int? _screwUnderMouse;
    private readonly OverlayTheme _baseTheme = OverlayPainter.Theme; // the look with cheat mode off
    private HatchStage? _stage;
    private bool _cheat;
    private bool _shellsSeen; // cheat mode showed this load's shells: moves still count as cheat mode once it's off
    private float _leverFrom;      // the switch's position when it was flipped (1: was on)
    private bool _puttingBack;     // the put-back button, not the switch: the mode stays as it is
    private bool _putBackHeld;     // the put-back button is held down: its cap stays in until let go
    private long _putBackInAt;     // when it was pressed
    private long _putBackOutAt;    // when its cap starts back out (and its release clicks)
    // The shortest the cap stays in, from press to release click, and how long it takes to go in and out.
    private const int PutBackMinHoldMs = 150, CapInMs = 40, CapOutMs = 90;
    // The gaps before the sound that follows a click: the switch's crackle after its snap, the
    // put-back button's reverse clang after its release.
    private const int CrackleGapMs = 47, ReverseGapMs = 30;
    private Size _boardSize;
    private PointF _pivotOnScreen; // the screw the panel hangs on
    private long _flipStart, _fadeInStart;
    // What the board last showed in performance mode, and where: the same again isn't drawn.
    private (bool, float, OverlayTheme, Size, Point, float)? _boardPresented;

    // ---- sounds, at the game's volume (see SoundOut) ----
    private readonly SoundOut _sound = new() { Muted = MuteMemory.Load() }; // the mute button, as it was left

    // ---- the pop-ups (see NoticeWindow): game updated, mod update available, after a crash ----
    private NoticeWindow? _notice;                            // on screen (or waiting for the panel) until a button is clicked
    private readonly NoticeOrder<Func<NoticeWindow>> _notices = new(); // the next ones, one at a time: the mod update first
    private bool _gameUpdatedPutUp, _modOutdatedPutUp;        // each once per overlay: dismissed stays dismissed
    private readonly CancellationTokenSource _closing = new(); // stops the update check if we close first

    // ---- the bug report pop-up (Ctrl+Alt+I), see OpenBugReport ----
    private NoticeWindow? _bugWindow;   // open until Report, Cancel, Esc or Ctrl+Alt+I again
    private BugReportView? _bugView;    // what it shows, while open
    private Action? _bugCaretMode;      // performance mode switched: the caret blinks again, or holds still
    private Action? _bugAskClose;       // closes it, asking first if something is typed in it
    private NoticeWindow? _bugConfirm;  // that question, over it, while it is asked
    private int _reportsUsed;           // reports made this match (outside a match, since the last one)
    private bool _matchOver = true;     // the next advice starts a new match: the reports start over
    private const int CaretBlinkMs = 530;
    private readonly System.Windows.Forms.Timer _caretBlink = new() { Interval = CaretBlinkMs };

    private NoticeWindow? _closeConfirm; // asks before the advisor closes, until a button or Ctrl+Alt+Q again

    // ---- the detailed stats window, offered with the end-of-match recap ----
    private MatchStats? _stats;         // the match just ended, until the next one (see StatusText.KeepsStats)
    private NoticeWindow? _statsWindow; // open until the button hides it, or the stats go
    private StatsView? _statsView;      // how it is set (taller, scrolled, minimized), while open
    private System.Windows.Forms.Timer? _gameAnim; // its game buttons fading or blooming, while they are
    private long _gameFadeStart = -GameFadeMs, _gameHoverStart; // when the last game was picked, and the mouse came onto a game button
    private const int GameFadeMs = 140; // a game button's light handing over, outside performance mode
    private const int StatsWheelRows = 1; // table lines the stats window scrolls per notch of the wheel: one, so none is skipped

    // ---- the buttons under the mouse ----
    private const int HoverTickMs = 35;   // the closest two hover ticks may come
    // Outside performance mode: the title-bar button or stats button under the mouse glows like the
    // stats window's game buttons, and fades once the mouse leaves (in performance mode the stats
    // button just lights, see _statsHover). Keyed by the PanelButton, or StatsGlow and the stats button's index.
    private readonly HoverGlow<object> _hoverGlow = new();
    private object? _glowTarget; // what is glowing under the mouse now, null for nothing
    private PanelButton[] _blooming = []; // the buttons blooming this frame: they keep their bloom, without the hover glow
    private const string StatsGlow = "stats";
    private const string HotkeyGlow = "hotkey"; // with a line of the info view's hotkey list

    /// <param name="startedByGame">The game started the advisor (the overlay opened with --splash).</param>
    public OverlayForm(bool startedByGame = false) : base(noActivateOnClick: true)
    {
        _startedByGame = startedByGame;
        Text = "Buckshot Advisor";
        // Every timer tick draws the next frame.
        _timer.Tick += (_, _) => Tick(fromTimer: true);
    }

    // ---- content, callable from any thread ----

    /// <summary>For the demos: opens the expanded view, as its button does.</summary>
    internal void Expand() => OnUi(() =>
    {
        _view = new PanelView(Expanded: true);
        Render(Animate.Change);
    });

    public void ShowAdvice(Advice advice) => OnUi(() =>
    {
        // The same advice again (e.g. resent after a reconnect) shouldn't replay the animation.
        string key = OverlayMessage.ForAdvice(advice).ToLine();
        // Same advice as on screen: nothing to do.
        if (key == _shownKey) return;
        _shownKey = key;
        bool wasSplash = Splashing;
        DropStats();
        _view = _viewLock.OnMessage(_view, null);
        _infoBloom.OnNewAdvice(AdviceText.Headline(advice)); // it blooms when the reasons arrive, not before
        // The match is on: blind and expand light up, and bloom the first time. A new match: its bug reports start over.
        if (_matchOver) { _reportsUsed = 0; _matchOver = false; }
        _inMatch = true;
        // A bug report that's open counts from here too.
        if (_bugView is { } bug && (bug.ReportsUsed != _reportsUsed || !bug.InMatch))
        {
            (bug.ReportsUsed, bug.InMatch) = (_reportsUsed, true);
            _bugWindow?.Repaint();
            _bugWindow?.Rehover(); // Report may be back
        }
        _newButtons.OnAdvice();
        // Show the new advice; its reasons come later.
        _advice = advice;
        if (wasSplash) ShowNextNotice(); // the pop-ups held back by the splash
        _explanations = [];
        RenderUpdate();
    });

    /// <summary>Keeps the explanations if they are for the advice on screen (they arrive a moment later).</summary>
    public void ShowExplanations(IReadOnlyList<MoveExplanation> explanations) => OnUi(() =>
    {
        // Only reasons for the advice now on screen.
        if (_advice?.Best is not { } best || explanations.Count == 0 || explanations[0].Move != best.Move) return;
        _explanations = explanations;
        // The info view has this move's reasons the next time it opens, beyond its usual help: point at the button.
        // Keyed on what the reasons say, so it blooms again whenever they change, even for the same move.
        string reasons = string.Join("\n", explanations.Select(e => $"{e.Move}|{e.WinPercent}|{string.Join("|", e.Lines)}"));
        if (!_advice.DealerPlaying) _infoBloom.OnReasons(AdviceText.Headline(_advice), reasons);
    });

    public void ShowStatus(string message) => ShowStatus(message, null);

    /// <summary>The waiver's status with the name typed so far in its slots.</summary>
    public void ShowWaiver(string status, string name) => ShowStatus(status, name);

    private void ShowStatus(string message, string? waiverName) => OnUi(() =>
    {
        bool sameStatus = _advice == null && message == _status && _panel != null;
        if (sameStatus && waiverName == _waiverName) return; // already showing it
        // A letter typed on the waiver lands in its slot at once, like a key strike: no print-in.
        bool typing = sameStatus && waiverName != null && _waiverName != null;
        if (!sameStatus)
        {
            // Back in the restroom after a death, or in the menu, the stats (and their window) stay.
            if (!StatusText.KeepsStats(message, _status)) DropStats();
            // Their button moves with the new text: unlit until the mouse is on it again.
            _statsHover = false;
            if (_glowTarget is (StatsGlow, int)) GlowUnder(null);
        }
        // Back at the menu, or the game is gone: no match on, and the next match's bug reports start over.
        if (StatusText.IsOutOfMatch(message)) { _inMatch = false; _matchOver = true; }
        if (StatusText.EndsPlay(message)) _inMatch = false; // shot down, or the dealer beaten: blind mode dulls until the next advice
        // Unlock the GOD view, if it was locked, then show the status.
        _view = _viewLock.OnMessage(_view, message);
        _shownKey = null;
        _advice = null;
        _explanations = [];
        bool wasSplash = Splashing;
        _status = message;
        _waiverName = waiverName;
        if (typing) Render(); else RenderUpdate();
        if (wasSplash && !Splashing) ShowNextNotice(); // the pop-ups held back by the splash
    });

    /// <summary>The splash ("by Møth", the thanks line) is on the panel: no pop-up goes up over it.</summary>
    private bool Splashing => _advice == null && _status == StatusText.SplashStatus;

    /// <summary>Acts on one message from the advisor.</summary>
    public void Post(OverlayMessage m)
    {
        // Hand each message to the right method.
        switch (m.Type)
        {
            case OverlayMessage.AdviceType when m.Advice != null: ShowAdvice(m.Advice); break;
            case OverlayMessage.StatusType: ShowStatus(m.Status ?? "", m.Name); break;
            case OverlayMessage.ExplainType when m.Explanations != null: ShowExplanations(m.Explanations); break;
            case OverlayMessage.QuitType: CloseSoon(); break;
            case OverlayMessage.CheatType when m.On is { } on: OnUi(() => SetCheat(on)); break;
            case OverlayMessage.ShellsSeenType when m.On is { } seen: OnUi(() => _shellsSeen = seen); break; // drawn with the advice or status that follows
            case OverlayMessage.VolumeType when m.Volume is { } volume: OnUi(() => _sound.Volume = volume); break;
            case OverlayMessage.CueType when m.Cue is { } cue: OnUi(() => _sound.Play(cue)); break;
            case OverlayMessage.GameUpdatedType: OnUi(ShowGameUpdated); break;
            case OverlayMessage.StatsType when m.Stats != null: ShowMatchStats(m.Stats); break;
        }
    }

    /// <summary>
    /// The moves of the match whose recap is on the panel: the button for the stats window appears
    /// under it, in place, without printing the recap in again.
    /// </summary>
    public void ShowMatchStats(MatchStats stats) => OnUi(() =>
    {
        // Advice took over: the stats are for a recap that's gone.
        if (_advice != null) return; // the recap is gone already
        _stats = stats;
        _inMatch = false; // the match is over: blind mode stays dulled until the next one's first advice
        if (!StatusText.MatchGoesOn(_status)) _matchOver = true; // and the next one's bug reports start over
        if (IsHandleCreated && Visible) { Repaint(); Tick(); }
    });

    /// <summary>Forgets the stats and closes their window: the match they belong to is no longer the last one.</summary>
    private void DropStats()
    {
        _stats = null;
        _statsHover = false;
        CloseStatsWindow();
    }

    /// <summary>
    /// The stats window and the pop-ups are drawn this much bigger than the panel's scale, everything
    /// together: they are read rather than glanced at, and at the panel's size their text was small.
    /// They still fit the screen (their room is given in pixels).
    /// </summary>
    private const float NoticeZoom = 1.25f;

    /// <summary>Opens the stats window in the middle of the screen, or brings it back on top if it is open.</summary>
    private void OpenStatsWindow()
    {
        if (_stats is not { } stats) return;
        // Already open: bring it back up instead of opening another.
        if (_statsWindow is { IsDisposed: false } open)
        {
            if (_statsView is { Minimized: true } tucked) { tucked.Minimized = false; open.Repaint(); } // out of its tab
            open.KeepOnTop();
            return;
        }
        // Its zones are the moves to hover on the trace, the Taller/Shorter button, the [i] button (and
        // its page's line that goes back) and the minimize button (on the tab, the whole tab); the panel's button (Hide detailed stats by then) closes it.
        // It can be dragged anywhere, and opens in the middle of the screen.
        var view = _statsView = new StatsView();
        int button = -1, minimize = -1, scroll = -1;
        StatsLayout place = default;
        float grab = 0;
        int overZone = -1; // the zone under the mouse: over the game buttons, the wheel scrolls them sideways
        int GameUnderMouse() => place.Game(overZone);
        var window = new NoticeWindow(AdviceText.StatsTitle, (int hover, float scale, out RectangleF[] zones) =>
        {
            var area = GameWorkArea();
            int margin = 2 * (int)(StatsMargin96 * scale);
            view.Framed = !Performance;
            var image = OverlayPainter.PaintMatchStats(stats, view, scale, new Size(area.Width - margin, area.Height - margin), hover, out var layout, NoticeZoom);
            zones = layout.Zones;
            button = layout.Button;
            minimize = layout.Minimize;
            scroll = layout.Scroll;
            place = layout;
            return image;
        }, zones: true, isButton: i => i == button || i == minimize || place.TogglesInfo(i) || place.Game(i) >= 0, wheel: delta =>
        {
            if (view.Info) return false; // the info page has nothing to scroll
            if (place.Games.MaxScroll > 0 && (place.Game(overZone) >= 0 || overZone == place.Games.BarZone))
            {
                float before = view.GameScroll;
                view.GameScroll = Math.Clamp(before - Math.Sign(delta) * place.Games.Bar.Width / 4, 0, place.Games.MaxScroll);
                return view.GameScroll != before;
            }
            int was = view.FirstRow;
            view.FirstRow = Math.Clamp(was - Math.Sign(delta) * StatsWheelRows, 0, place.MaxFirst); // a table that fits doesn't scroll
            return view.FirstRow != was; // nothing to paint again at either end
        }, movable: true, isDragZone: i => i == scroll || (i == place.Games.BarZone && place.Games.MaxScroll > 0), dragZone: (zone, p, pressed, scale) =>
        {
            // The games' bar, dragged: the strip follows the thumb sideways.
            if (zone == place.Games.BarZone)
            {
                var thumb = place.Games.Thumb;
                if (pressed) grab = p.X >= thumb.Left && p.X <= thumb.Right ? p.X - thumb.Left : thumb.Width / 2;
                view.GameScroll = place.Games.ScrollAt(p.X, grab);
                return;
            }
            // The table's thumb, dragged: the line at its top follows the mouse. At the stats
            // window's own scale, which differs from the panel's on a screen with other scaling.
            if (place.ScrollArea.IsEmpty) return;
            if (pressed) grab = ScrollThumb.Grab(p.Y, ScrollThumb.Rect(place.ScrollArea, place.ScrollTop, place.From, place.To, scale));
            float from = ScrollThumb.FromAt(p.Y, grab, place.ScrollArea, place.ScrollTop, place.To - place.From, scale);
            view.FirstRow = Math.Max(0, (int)Math.Round(from * place.Rows)); // the game on show's lines; the painter keeps it within the table
        }) { HomeArea = StatsHomeArea, Zoom = NoticeZoom, GlowsOnHover = i => i == button || i == minimize || place.TogglesInfo(i) }; // the game buttons glow their own way
        // A tiny tap each time the hover lands on another move, on the trace or in the table. Only on
        // a change of move, and never closer together than HoverTickMs, so a quick sweep stays a patter.
        // Its Taller/Shorter, [i] and minimize buttons tap the same way, like every button.
        int ticked = -1;
        window.Hovered += zone =>
        {
            // Onto another game button: it starts lit, at the top of a swell.
            if (place.Game(zone) >= 0 && zone != overZone)
            {
                _gameHoverStart = _clock.ElapsedMilliseconds;
                if (!Performance) AnimateGameButtons(window, view, place.Games.Count, GameUnderMouse);
            }
            overZone = zone;
            // Which move (or button) the mouse is on now.
            int move = place.Move(zone);
            int target = move >= 0 ? move : zone == button || zone == minimize || place.TogglesInfo(zone) || place.Game(zone) >= 0 ? stats.Moves.Count + zone : -1;
            if (target == ticked) return;
            ticked = target;
            if (target >= 0) HoverTick();
        };
        window.TipEntered += HoverTick;
        window.Clicked += i =>
        {
            // Only the Taller/Shorter, minimize, [i] (and its page's line that goes back) and game buttons do anything here.
            int game = place.Game(i);
            if (i != button && i != minimize && !place.TogglesInfo(i) && game < 0) return;
            _sound.Play(SoundCue.Button);
            if (game >= 0)
            {
                // Another game of the run: its trace and table, from the top.
                if (game == view.Game) return;
                (view.LastGame, view.Game) = (view.Game, game);
                view.FirstRow = 0;
                // The light moves over with a quick fade; in performance mode it just switches.
                _gameFadeStart = _clock.ElapsedMilliseconds;
                view.GameLight = Performance ? 1 : 0;
                if (!Performance) AnimateGameButtons(window, view, place.Games.Count, GameUnderMouse);
            }
            else if (i == button) view.Tall = !view.Tall;
            else if (place.TogglesInfo(i))
            {
                view.Info = !view.Info;
                window.TurnPage(away: view.Info);
            }
            else
            {
                view.Minimized = !view.Minimized;
                if (!IsDisposed && _panel != null) BeginInvoke(RenderUpdate); // the panel's button reads Maximize while it is tucked away
            }
        };
        // Closed: forget it, and redraw the panel's button.
        window.FormClosed += (_, _) =>
        {
            if (_statsWindow != window) return;
            _statsWindow = null;
            _statsView = null;
            if (!IsDisposed && _panel != null) BeginInvoke(RenderUpdate); // the button reads Show again
        };
        _statsWindow = window;
        window.Show();
        window.KeepOnTop();
    }

    /// <summary>
    /// Animates the stats window's game buttons outside performance mode: the light easing over to
    /// a newly picked game in <see cref="GameFadeMs"/>, and the hover glow every other button gets (see
    /// <see cref="HoverGlow{T}"/>). Paints the window again each frame while any of that is going; stops
    /// once none is.
    /// </summary>
    private void AnimateGameButtons(NoticeWindow window, StatsView view, int games, Func<int> underMouse)
    {
        if (view.Glow.Length != games) view.Glow = new float[games];
        if (_gameAnim != null) return; // already going: it picks up the change
        var glow = new HoverGlow<int>(); // by game
        long since = _gameHoverStart;
        var timer = _gameAnim = new System.Windows.Forms.Timer { Interval = FastFrameMs };
        timer.Tick += (_, _) =>
        {
            long now = _clock.ElapsedMilliseconds;
            view.GameLight = RefreshJitter.Ease((now - _gameFadeStart) / (float)GameFadeMs);
            // The swell counts from when the mouse came on, not from this frame, also when it left and came back in between.
            if (since != _gameHoverStart) glow.Leave();
            since = _gameHoverStart;
            if (!Performance && underMouse() is >= 0 and var hovered) glow.Hover(hovered, since);
            else glow.Leave();
            glow.Advance(now);
            for (int i = 0; i < view.Glow.Length; i++) view.Glow[i] = glow.Amount(i);
            if (window.IsDisposed || (view.GameLight >= 1 && !glow.Active))
            {
                view.GameLight = 1;
                Array.Clear(view.Glow);
                timer.Dispose();
                _gameAnim = null;
            }
            if (!window.IsDisposed) window.Repaint();
        };
        timer.Start();
    }

    /// <summary>The stats window is open but tucked into its tab: the panel's button reads Maximize.</summary>
    private bool StatsWindowTucked => _statsWindow is { IsDisposed: false } && _statsView is { Minimized: true };
    /// <summary>The stats window is open and not tucked into its tab: the panel's button reads Hide.</summary>
    private bool StatsWindowInSight => _statsWindow is { IsDisposed: false } && _statsView is not { Minimized: true };

    private void CloseStatsWindow()
    {
        var window = _statsWindow;
        _statsWindow = null; // before Close: its FormClosed sees it is already let go
        window?.Close();
    }

    /// <summary>
    /// Puts up the game-updated pop-up in the middle of the screen, over the game and the panel (which
    /// carries on as usual). Once: after Acknowledge it doesn't come back for this overlay. It waits for the
    /// splash and the start-up release check, and if that finds a newer mod it goes up after the mod-update
    /// pop-up is closed (see <see cref="ShowNextNotice"/>).
    /// </summary>
    private void ShowGameUpdated()
    {
        // Only once per overlay.
        if (_gameUpdatedPutUp || IsDisposed) return;
        _gameUpdatedPutUp = true;
        // Built when its turn comes.
        QueueNotice(NoticeKind.GameUpdated, () => Popup(AdviceText.GameUpdatedTitle,
            (int hover, float scale, out RectangleF[] buttons) => OverlayPainter.PaintGameUpdated(hover, scale, out buttons, NoticeZoom)));
    }

    /// <summary>
    /// Asks GitHub for the newest release, off the UI thread, then shows the mark after the version and,
    /// when a newer release is out, the update pop-up. Silent if the check fails.
    /// </summary>
    private async void CheckForModUpdate()
    {
        // All of it on a pool thread, setting up the web request included, so the panel's first
        // messages aren't kept waiting behind it; the rest comes back here, on the UI thread.
        var cancel = _closing.Token;
        var result = await Task.Run(() => ModUpdate.CheckAsync(OverlayPainter.BuildVersion, cancel));
        if (IsDisposed || _closing.IsCancellationRequested) return;
        // Show the mark after the version, and the pop-up if a newer one is out.
        if (result.State != ModUpdateState.Unknown)
        {
            OverlayPainter.UpdateState = result.State;
            if (IsHandleCreated && Visible) { Repaint(); Tick(); } // the mark appears in place: a running print-in carries on
            if (ModUpdate.ShouldNotify(result)) ShowModOutdated(result.Latest!);
        }
        _notices.CheckDone = true; // a game warning that came first may go up now, after the mod update
        ShowNextNotice();
    }

    /// <summary>
    /// Puts up the pop-up that a newer release is out: Get it opens the releases page, Later closes it.
    /// Once per overlay, so once per launch.
    /// </summary>
    internal void ShowModOutdated(Version latest)
    {
        if (_modOutdatedPutUp || IsDisposed) return;
        _modOutdatedPutUp = true;
        QueueNotice(NoticeKind.ModUpdate, () => Popup(AdviceText.ModOutdatedTitle,
            (int hover, float scale, out RectangleF[] buttons) => OverlayPainter.PaintModOutdated(latest, hover, scale, out buttons, NoticeZoom),
            clicked: button => { if (button == 0) OpenReleasesPage(); }));
    }

    /// <summary>
    /// A pop-up on the game's screen, at the pop-ups' zoom: its buttons click and tick like the panel's,
    /// then do <paramref name="clicked"/>, if anything.
    /// </summary>
    private NoticeWindow Popup(string title, NoticeWindow.Painter paint, Action<int>? clicked = null)
    {
        var popup = new NoticeWindow(title, paint) { HomeArea = GameWorkArea, Zoom = NoticeZoom };
        popup.Clicked += button =>
        {
            _sound.Play(SoundCue.Button);
            clicked?.Invoke(button);
        };
        popup.Hovered += button => { if (button >= 0) HoverTick(); };
        popup.TipEntered += HoverTick;
        return popup;
    }

    /// <summary>
    /// Ctrl+Alt+I: opens the bug report pop-up, brings it back out of its tab if it is tucked away,
    /// or closes it if it is open (asking first if something is typed in it).
    /// </summary>
    private void ToggleBugReport()
    {
        if (_bugConfirm is { IsDisposed: false } asking) { asking.KeepOnTop(); return; } // already asking whether to close
        if (_bugWindow is { IsDisposed: false } open)
        {
            if (_bugView is { Minimized: true } tucked) { tucked.Minimized = false; open.Repaint(); open.KeepOnTop(); }
            else _bugAskClose?.Invoke();
            return;
        }
        OpenBugReport();
    }

    /// <summary>
    /// The bug report pop-up, in the middle of the game's screen, over everything: what Report to
    /// GitHub repo sends (the table on the panel right now, kept as it is even if the game moves on), a box
    /// to type what went wrong, and a tick box each for the session log and the other mods found,
    /// both unticked. Report opens GitHub's bug form in the browser with all of it filled in
    /// (<see cref="BugReport.Url"/>); nothing is sent until the player submits it there. With nothing
    /// typed or ticked, or once <see cref="BugReport.MaxPerMatch"/> reports were made this match, Report
    /// is greyed out, and the count under it turns red once they are all used. A crash is reported from
    /// its own pop-up instead (<see cref="ShowCrashNotice"/>), which doesn't count.
    /// Unlike the other pop-ups, a click on it takes the keyboard, so the box can be typed in once it
    /// is clicked: the arrows, Home, End and a click in the box move the caret (Ctrl jumps by words, or
    /// to either end), Backspace and Delete take out a character (Ctrl+Backspace a word), Enter starts
    /// a new line, and the wheel scrolls it. Nothing can be pasted in: every report is typed. A click
    /// anywhere else on it, its scroll bar included, stops the typing until the box is clicked again.
    /// When it closes, or is tucked into its tab by its minimize button, the game gets the keyboard
    /// back. Esc closes it too. Closing it with something typed in the box (Cancel, Esc, Ctrl+Alt+I)
    /// asks first, in a pop-up over it.
    /// </summary>
    private void OpenBugReport()
    {
        // What the report is about, as it is now.
        var advice = _advice;
        bool cheat = _cheat, blind = _view.Blind, performance = Performance;
        var mods = BugReport.FindOtherMods(GameFolderMemory.Load());
        var view = _bugView = new BugReportView
        {
            HasTable = advice?.State != null,
            // Offered only when it is there and can be read, so a tick does add it; otherwise a red line says why not.
            LogFound = BugReport.ReadSessionLog() != null,
            LogMissing = !File.Exists(AdvisorData.SessionLogPath),
            ModsFound = mods.Count,
            ReportsUsed = _reportsUsed, InMatch = _inMatch,
        };
        static bool IsButton(int zone) => zone is OverlayPainter.BugLogZone or OverlayPainter.BugModsZone
            or OverlayPainter.BugReportZone or OverlayPainter.BugCancelZone or OverlayPainter.BugMinimizeZone;
        float grab = 0; // where the box's scroll thumb is held, from its top
        NoticeWindow window = null!;
        window = new NoticeWindow(AdviceText.BugReportTitle, (int hover, float scale, out RectangleF[] zones) =>
                OverlayPainter.PaintBugReport(view, hover, scale, out zones, NoticeZoom),
            zones: true, isButton: IsButton, wheel: delta =>
            {
                // The wheel scrolls the box, when its text runs past it.
                int was = view.Top;
                view.Top = Math.Clamp(was - Math.Sign(delta), 0, view.MaxTop);
                return view.Top != was;
            }, movable: true, typing: true,
            isDragZone: i => i is OverlayPainter.BugTextZone or OverlayPainter.BugScrollZone,
            dragZone: (zone, p, pressed, scale) =>
            {
                // Pressed (or dragged) in the box: the caret goes there (the press started the typing, see MouseDown).
                if (zone == OverlayPainter.BugTextZone)
                {
                    view.ClickAt = p;
                    return;
                }
                // The box's scroll thumb, dragged: the line at the top follows the mouse.
                if (view.ScrollArea.IsEmpty) return;
                if (pressed) grab = ScrollThumb.Grab(p.Y, ScrollThumb.Rect(view.ScrollArea, view.ScrollArea.Y, view.From, view.To, scale));
                float from = ScrollThumb.FromAt(p.Y, grab, view.ScrollArea, view.ScrollArea.Y, view.To - view.From, scale);
                view.Top = Math.Clamp((int)Math.Round(from * view.Lines.Count), 0, view.MaxTop);
            })
        {
            HomeArea = GameWorkArea, Zoom = NoticeZoom,
            GlowsOnHover = i => i is OverlayPainter.BugReportZone or OverlayPainter.BugCancelZone or OverlayPainter.BugMinimizeZone,
            ZoneCursor = i => i == OverlayPainter.BugTextZone ? Cursors.IBeam : null,
        };
        bool reported = false;
        // Close after the click or key that asked for it is done with the window.
        void CloseSoon() => BeginInvoke(() => { if (!window.IsDisposed) window.Close(); });
        // Cancel, Esc or Ctrl+Alt+I: with something typed, ask first in a pop-up over it; the ticks don't count.
        void AskClose()
        {
            if (!view.HasNote) { CloseSoon(); return; }
            if (_bugConfirm is { IsDisposed: false } asking) { asking.KeepOnTop(); return; }
            var confirm = _bugConfirm = Popup(AdviceText.BugDiscardTitle,
                (int hover, float scale, out RectangleF[] buttons) => OverlayPainter.PaintBugDiscard(hover, scale, out buttons, NoticeZoom),
                clicked: button => { if (button == 0) CloseSoon(); });
            confirm.Shown += (_, _) => _sound.Play(SoundCue.Popup);
            confirm.FormClosed += (_, _) => { if (_bugConfirm == confirm) _bugConfirm = null; };
            if (Visible) { confirm.Show(); confirm.KeepOnTop(); }
        }
        _bugAskClose = AskClose;
        // The game gets the keyboard back, if the pop-up has it, so the player can carry on playing.
        void BackToGame()
        {
            if (window.IsHandleCreated && GetForegroundWindow() == window.Handle && (_tracker?.GameWindow ?? IntPtr.Zero) is var game && game != IntPtr.Zero)
                SetForegroundWindow(game);
        }
        window.Hovered += zone => { if (IsButton(zone)) HoverTick(); }; // a greyed-out Report has no zone, so no tick
        window.TipEntered += HoverTick;
        window.Clicked += zone =>
        {
            switch (zone)
            {
                case OverlayPainter.BugLogZone: view.Log = !view.Log; break;
                case OverlayPainter.BugModsZone: view.Mods = !view.Mods; break;
                case OverlayPainter.BugReportZone:
                    if (!view.CanReport) return;
                    reported = true; // the browser comes to the front, not the game
                    _reportsUsed++;
                    OpenInBrowser(new BugReport
                    {
                        Version = OverlayPainter.VersionLabel,
                        Advice = advice, Cheat = cheat, Blind = blind, Performance = performance,
                        Note = view.Text,
                        SessionLog = view.Log ? BugReport.ReadSessionLog() : null,
                        Mods = view.Mods ? mods : null,
                    }.Url());
                    CloseSoon();
                    break;
                case OverlayPainter.BugCancelZone: AskClose(); break;
                case OverlayPainter.BugMinimizeZone:
                    view.Minimized = !view.Minimized;
                    Typing(false); // the press already stopped the typing; the box is clicked to go on
                    if (view.Minimized) BackToGame(); // tucked away: back to playing
                    break;
                default: return;
            }
            _sound.Play(SoundCue.Button);
        };
        // With the keyboard, the box shows its caret, blinking (steady in performance mode, which
        // paints nothing it doesn't have to); without it, the hint.
        void Typing(bool on)
        {
            view.Typing = on && view.Focused && !view.Minimized;
            view.Caret = true;
            _caretBlink.Stop();
            if (view.Typing && !Performance) _caretBlink.Start();
            window.Repaint();
        }
        _bugCaretMode = () => Typing(view.Typing);
        window.Activated += (_, _) => Typing(true);
        window.Deactivate += (_, _) => Typing(false);
        // A press in the box's text starts the typing; anywhere else on the pop-up (its scroll bar,
        // a tick box, a button, the frame) stops it, so a stray key can't land in the box.
        window.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            view.Focused = !view.Minimized && view.TextArea.Contains(e.Location);
            Typing(ActiveForm == window);
        };
        // An edit or a caret move: the caret's line comes into sight, its blink starts over, and
        // Report greys out or comes back as there is something to send or not.
        void Edited((string Text, int At) to)
        {
            (view.Text, view.At) = to;
            view.FollowCaret = true;
            Typing(true);
            window.Rehover();
        }
        window.Typed += c =>
        {
            // While it asks whether to close, Esc means keep editing; nothing else is typed.
            if (_bugConfirm is { IsDisposed: false } asking) { if (c == '\u001b') asking.Close(); return; }
            if (c == '\u001b') { AskClose(); return; } // Esc
            if (!view.Typing) return; // the box wasn't clicked: keys go nowhere
            int at = Math.Clamp(view.At, 0, view.Text.Length);
            switch (c)
            {
                case '\b': Edited(TypingBox.Backspace(view.Text, at)); break;
                case '\u007f': Edited(TypingBox.BackspaceWord(view.Text, at)); break; // Ctrl+Backspace: the word before
                case '\r': Edited(TypingBox.Insert(view.Text, at, "\n", BugReport.MaxNoteLength)); break; // Enter: a new line
                default: if (!char.IsControl(c)) Edited(TypingBox.Insert(view.Text, at, c.ToString(), BugReport.MaxNoteLength)); break;
            }
        };
        window.CaretKey += key =>
        {
            if (!view.Typing || _bugConfirm is { IsDisposed: false }) return;
            string text = view.Text;
            int at = Math.Clamp(view.At, 0, text.Length);
            bool word = (key & Keys.Control) != 0;
            var lines = view.Lines; // as last painted: the same text
            Edited((key & Keys.KeyCode) switch
            {
                Keys.Left => (text, word ? TypingBox.WordLeft(text, at) : Math.Max(0, at - 1)),
                Keys.Right => (text, word ? TypingBox.WordRight(text, at) : Math.Min(text.Length, at + 1)),
                Keys.Up => (text, TypingBox.Vertical(lines, at, -1)),
                Keys.Down => (text, TypingBox.Vertical(lines, at, +1)),
                Keys.Home => (text, word ? 0 : TypingBox.LineStart(lines, at)),
                Keys.End => (text, word ? text.Length : TypingBox.LineEnd(lines, at)),
                Keys.Delete => TypingBox.Delete(text, at),
                _ => (text, at),
            });
        };
        EventHandler blink = (_, _) => { view.Caret = !view.Caret; window.Repaint(); };
        _caretBlink.Tick += blink;
        window.Shown += (_, _) => _sound.Play(SoundCue.Popup);
        // Closing with the keyboard: hand it back to the game.
        window.FormClosing += (_, _) => { if (!reported) BackToGame(); };
        window.FormClosed += (_, _) =>
        {
            _caretBlink.Stop();
            _caretBlink.Tick -= blink;
            if (_bugWindow != window) return;
            _bugWindow = null;
            _bugView = null;
            _bugCaretMode = null;
            _bugAskClose = null;
            if (_bugConfirm is { IsDisposed: false } asking) asking.Close(); // nothing left to ask about
        };
        _bugWindow = window;
        if (Visible) { window.Show(); window.KeepOnTop(); }
    }

    /// <summary>
    /// Ctrl+Alt+Q: asks in a pop-up before the whole advisor closes, since only the game's next start
    /// brings it back. Pressed again, it takes the question away, like Ctrl+Alt+I its pop-up.
    /// </summary>
    private void ToggleCloseConfirm()
    {
        if (_closeConfirm is { IsDisposed: false } open) { open.Close(); return; }
        var confirm = _closeConfirm = Popup(AdviceText.CloseAdvisorTitle,
            (int hover, float scale, out RectangleF[] buttons) => OverlayPainter.PaintCloseAdvisor(hover, scale, out buttons, NoticeZoom),
            clicked: button => { if (button == 0) { QuitByUser = true; BeginInvoke(Close); } });
        confirm.Shown += (_, _) => _sound.Play(SoundCue.Popup);
        confirm.FormClosed += (_, _) => { if (_closeConfirm == confirm) _closeConfirm = null; };
        if (Visible) { confirm.Show(); confirm.KeepOnTop(); }
    }

    /// <summary>
    /// The pop-up at the launch after a crash (<paramref name="log"/>: the crashed session's log, or
    /// null for no crash). It is for the crash alone, apart from the bug report (Ctrl+Alt+I): Yes,
    /// report it opens GitHub's bug form straight away with the crash log filled in, and doesn't count
    /// towards the bug report's reports per match. Either answer lets the crash go, so only a new one
    /// is asked about.
    /// </summary>
    internal void ShowCrashNotice(string? log)
    {
        if (log == null || IsDisposed) return;
        QueueNotice(NoticeKind.Crash, () => Popup(AdviceText.CrashTitle,
            (int hover, float scale, out RectangleF[] buttons) => OverlayPainter.PaintCrashNotice(hover, scale, out buttons, NoticeZoom),
            clicked: button =>
            {
                if (button == 0)
                    OpenInBrowser(new BugReport
                    {
                        Version = OverlayPainter.VersionLabel,
                        CrashLog = log,
                    }.Url());
                CrashLog.Forget(); // reported or let go: only a new crash is asked about
            }));
    }

    private static void OpenInBrowser(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception) { /* no browser to open it with: nothing more to do */ }
    }

    private static void OpenReleasesPage() => OpenInBrowser(ModUpdate.ReleasesPage);

    private void QueueNotice(NoticeKind kind, Func<NoticeWindow> make)
    {
        _notices.Add(kind, make);
        ShowNextNotice();
    }

    /// <summary>
    /// Shows the next waiting pop-up once none is up, so two never overlap: nothing before the release
    /// check is done or while the splash is on the panel (they wait for the menu's "Waiting for a
    /// singleplayer game..."), then the mod update, the crash and the game warning in that order
    /// (<see cref="NoticeOrder{T}"/>). If the overlay is hidden right now (game not in front, Ctrl+Alt+O), it
    /// shows when the overlay does (see <see cref="ApplyVisibility"/>).
    /// </summary>
    private void ShowNextNotice()
    {
        // Not while one is up, during the splash, or before its turn.
        if (_notice is { IsDisposed: false } || IsDisposed || Splashing || !_notices.TryNext(out var make)) return;
        var popup = make();
        popup.Shown += (_, _) => _sound.Play(SoundCue.Popup); // the first time only, not when it comes back with the overlay
        popup.FormClosed += (_, _) =>
        {
            _notice = null;
            if (!IsDisposed) BeginInvoke(ShowNextNotice); // after this one is fully gone
        };
        _notice = popup;
        if (Visible) popup.Show();
    }

    /// <summary>Closes the overlay from any thread.</summary>
    public void CloseSoon() => OnUi(Close);

    /// <summary>True when the player closed it with Ctrl+Alt+Q, which quits the whole advisor.</summary>
    public bool QuitByUser { get; private set; }

    private void OnUi(Action action)
    {
        // Closed or closing: its handle is gone, so InvokeRequired would say false on any thread.
        if (_closing.IsCancellationRequested || IsDisposed || Disposing) return;
        // Already on the UI thread: run it now; otherwise queue it there.
        if (!InvokeRequired) { action(); return; }
        try { BeginInvoke(action); }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException) { /* closing */ }
    }

    // ---- drawing ----

    private float DpiScale => Math.Max(1f, DeviceDpi / 96f);

    private enum Animate { None, Change, Expand }

    /// <summary>
    /// Repaints the content for the current state. With <paramref name="animate"/>, the box glides
    /// from its old size and the screen switches back on in jittery sections (see <see cref="RefreshJitter"/>;
    /// and on expand, the charges flare);
    /// without, the new picture just appears (first show, corner or DPI change).
    /// </summary>
    private void Render(Animate animate = Animate.None)
    {
        if (!IsHandleCreated || !Visible) return; // redrawn when shown again
        bool wasShown = _panel != null;
        Repaint();
        // A redraw without animation (a letter typed on the waiver) lets a refresh that is still playing
        // finish, gliding to the new size, rather than cutting it off.
        bool refreshing = _refresh is { } playing && !playing.Done(_clock.ElapsedMilliseconds - _animStart);
        if (animate == Animate.None && wasShown && refreshing) { Tick(); return; }
        // No animation asked for, the first show, or performance mode: no glide and no flare, the new
        // size is just there.
        if (animate == Animate.None || !wasShown || Performance)
        {
            _animStart = -1_000_000;
            _shownSize = WindowSize();
            _refresh = null;
        }
        else
        {
            // Otherwise glide from the size on screen now.
            _fromSize = _shownSize;
            _animStart = _clock.ElapsedMilliseconds;
            _bloom = animate == Animate.Expand;
            // Planned for the size it glides to, sections and lines alike: going from a tall box to a small one
            // (the advice panel to the waiver), nothing waits on sections below the small box. While the
            // box is still shrinking, the last section reaches down to its bottom (see RefreshEffect).
            _refresh = RefreshJitter.Plan(WindowSize().Height, 3 * DpiScale, DpiScale, Random.Shared);
        }
        Tick();
    }

    /// <summary>
    /// <see cref="Render"/> for a change the player didn't make on the panel (new advice, a status, the
    /// stats window closing): the refresh plays, except over an open info view, which holds still to be read.
    /// </summary>
    private void RenderUpdate() => Render(_view.Reading && _infoReasons.Held ? Animate.None : Animate.Change);

    private bool _keepScroll; // shown again after Ctrl+Alt+O: the same picture, scrolled where it was

    private void Repaint()
    {
        _panel?.Dispose();
        if (!_view.Info && !_keepScroll) _scroll = 0; // only the info view keeps its place while it updates
        bool wasReading = _infoReasons.Held;
        var reasons = _infoReasons.For(_view, _explanations);
        if (!wasReading && _infoReasons.Held) _infoBloom.Stop(); // the info view opened: these reasons are found
        _panel = OverlayPainter.Paint(_advice, _status, reasons, ShownView, DpiScale, new Effects(_clock.Elapsed.TotalSeconds, Still: Performance), _waiverName,
            new StatsButtons(_stats != null, StatsWindowInSight, _statsHover, StatsWindowTucked));
        // The spots may have moved or changed (new advice under a still mouse): the box follows what is under it now.
        if (_hoverTip >= 0 && IsHandleCreated) _hoverTip = TipAt(PointToClient(MousePosition));
    }

    /// <summary>
    /// One animation frame; also schedules the next one. While the panel is shown (its tab
    /// too) it keeps running at a low frame rate for the glow and flicker; only the frame is
    /// recomposed then, the text is not repainted. Hidden, the timer stops; minimized, it keeps the tab's "click to open" pulsing.
    /// In performance mode nothing moves at rest, so a <paramref name="fromTimer"/> frame then is only drawn if the panel
    /// has to move (the game went to another screen).
    /// </summary>
    private void Tick(bool fromTimer = false)
    {
        // Nothing to draw, or hidden: stop the frames.
        if (_panel == null || !Visible) { _timer.Stop(); return; }
        // The circuit board has its own frames.
        if (_hatch.BoardShown) { TickBoard(); return; }
        long t = _clock.ElapsedMilliseconds - _animStart;
        double seconds = _clock.Elapsed.TotalSeconds;

        // Moved every frame: the hopping dots, and the waiver's pulsing next slot. Only they are drawn
        // again, over the rest of the content as it was painted (see PanelImage.Animate).
        bool dots = !_view.Minimized && !_view.Info && (_advice == null ? OverlayPainter.HasWaitingDots(_status) || _waiverName != null : _advice.DealerPlaying);
        bool settled = _refresh?.Settled(t) ?? true;
        if (dots && settled) _panel.Animate(seconds); // performance mode: nothing in it moves

        // Charges: a slow breathe all the time (in performance mode, held halfway), plus a flare right after expanding.
        float breathe = 0.35f * (Performance ? 0.5f : (float)Pulse(seconds));
        float flare = _bloom && t >= BloomStartMs && t < BloomStartMs + BloomMs ? (float)Math.Sin(Math.PI * (t - BloomStartMs) / BloomMs) : 0;
        if (_bloom && t >= BloomStartMs + BloomMs) _bloom = false;
        float bloom = Math.Max(breathe, flare);

        // A last charge stutters like a failing bulb: mostly on, dropping out now and then (steady in performance mode).
        _lastChargeOn = Performance || Random.Shared.NextDouble() > (_lastChargeOn ? 0.18 : 0.55);
        // Old-screen flicker: the text brightness wavers a little, with the odd dip.
        _flicker = NextFlicker();

        // The box's size this frame, gliding to its target.
        float glide = RefreshJitter.Ease(t / (float)GlideMs);
        var target = WindowSize();
        _shownSize = new SizeF(Lerp(_fromSize.Width, target.Width, glide), Lerp(_fromSize.Height, target.Height, glide));
        // Where the scan bar is.
        float scanBar = (float)(seconds / ScanBarSeconds % 1.0);

        long now = _clock.ElapsedMilliseconds;
        // The info button's bloom, out of sight in blind mode (the reasons are hidden), the info view and the tab.
        bool buttonsShown = !_view.Locked && !_view.Minimized;
        bool infoBloom = _infoBloom.Active && buttonsShown && !_view.Info && !_view.Blind;
        float infoAmount = _infoBloom.Amount(now, shown: infoBloom); // every frame, so it starts over when back in sight
        // Blind and expand, until each is first clicked; a dulled one rests and starts over when it lights up again.
        var shown = ShownView;
        var newButtons = NewButtonsBloom.Buttons.Select(b => (b, _newButtons.Amount(b, now, off: !buttonsShown || shown.IsOff(b)))).ToArray();
        bool newButtonsBloom = buttonsShown && NewButtonsBloom.Buttons.Any(b => _newButtons.Waiting(b) && !shown.IsOff(b));
        // A button that blooms to say it has something keeps its bloom; the hover glow is for the rest.
        _blooming = [.. NewButtonsBloom.Buttons.Where(b => buttonsShown && _newButtons.Waiting(b) && !shown.IsOff(b)), .. infoBloom ? [PanelButton.Info] : Array.Empty<PanelButton>()];
        _hoverGlow.Advance(now);

        bool moving = t < Math.Max(GlideMs, _refresh?.EndMs ?? 0) || _bloom || _hatch.Phase == HatchPhase.FadingIn
            || (!Performance && (infoBloom || newButtonsBloom || _wiggle.Active(now))) || _hoverGlow.Active;
        // In performance mode the dots rest and the blooms stay lit: nothing moves, so a frame is only
        // drawn when a bloom comes on or goes off, or the panel has to go somewhere else.
        bool animating = moving || (!Performance && (dots || infoBloom || newButtonsBloom));
        var frameSize = Size.Round(_shownSize);
        var blooms = (infoAmount, newButtons.Sum(b => b.Item2));
        bool idle = Performance && fromTimer && !animating && !_wasAnimating && _presented == (CornerPosition(frameSize), frameSize) && blooms == _presentedBlooms;
        _presentedBlooms = blooms;
        _wasAnimating = animating;
        if (idle) { _timer.Interval = LiteRestMs; _timer.Start(); return; }

        using (var frame = ComposeFrame(frameSize, t, bloom, scanBar, infoAmount, newButtons))
        {
            // Back from the cheat switch: the panel fades in out of the dark (in performance mode, it's just there).
            float light = _hatch.Phase == HatchPhase.FadingIn && !Performance ? RefreshJitter.Ease((_clock.ElapsedMilliseconds - _fadeInStart) / (float)FadeInMs) : 1;
            Present(frame, CornerPosition(frame.Size), light);
            _presented = (CornerPosition(frame.Size), frame.Size);
            _boardPresented = null; // the panel is up: the board is drawn afresh when it shows again
            if (_hatch.Phase == HatchPhase.FadingIn && light >= 1) _hatch.Settle();
        }

        // Always on while shown: the panel flickers and the tab's "click to open" pulses (in performance
        // mode, it only checks that the panel is still where it should be).
        _timer.Interval = moving ? TransitionFrameMs : RestFrameMs;
        _timer.Start();
    }

    /// <summary>
    /// The frame and screen at <paramref name="size"/>, the content flickering slightly, then the
    /// glowing charges and the scan bar; <paramref name="t"/> ms into a refresh, the screen switching
    /// back on over it all (see <see cref="RefreshJitter"/>).
    /// </summary>
    private Bitmap ComposeFrame(Size size, long t, float bloom, float scanBar, float infoBloom = 0, (PanelButton Button, float Amount)[]? buttonBlooms = null)
    {
        // Draw the frame and screen, then the content on top.
        size = new Size(Math.Max(1, size.Width), Math.Max(1, size.Height));
        var frame = OverlayPainter.Blank(size.Width, size.Height, out var graphics);
        using var g = graphics;
        // A screw twitching under the mouse (original mode only): the frame is kept without it, and it
        // is drawn here, turned off its angle. Worked out once, so the two always agree.
        long now = _clock.ElapsedMilliseconds;
        int twitching = !_panel!.Tab && _wiggle.Active(now) ? _wiggle.Screw : -1;
        g.DrawImageUnscaled(Chrome(size, _panel.Tab, twitching), 0, 0);
        if (twitching >= 0) OverlayPainter.DrawPanelScrew(g, size, twitching, _wiggle.Offset(now), DpiScale);
        // Minimized tab: just the content and its pulsing hint, and the refresh's glow as it appears
        // (too small for the jitter and the lines).
        if (_panel.Tab)
        {
            g.DrawImageUnscaled(_panel.Content, 0, 0);
            if (_panel.Hint is { } hint) OverlayPainter.DrawTabHint(g, hint, TabPulse(), DpiScale);
            float tabGlow = _refresh != null ? RefreshJitter.Glow(t) : 0;
            if (tabGlow > 0)
            {
                var tabScreen = OverlayPainter.ScreenRect(size, true, DpiScale);
                RefreshEffect.DrawBloom(frame, g, Rectangle.Round(tabScreen), OverlayPainter.ScreenRadius(tabScreen, DpiScale), tabGlow);
            }
            return frame;
        }

        var screen = OverlayPainter.ScreenRect(size, false, DpiScale);
        g.SetClip(screen);
        using (var fade = new ImageAttributes())
        {
            // The content flickers a little.
            fade.SetColorMatrix(new ColorMatrix { Matrix33 = _flicker });
            // How far the content is scrolled (0 when it fits).
            int width = _panel.Size.Width, height = _panel.Size.Height, scroll = ShownScroll;
            if (scroll == 0)
                g.DrawImage(_panel.Content, new Rectangle(0, 0, width, height), 0, 0, width, height, GraphicsUnit.Pixel, fade);
            else
            {
                // The title bar stays; the rows scroll up beneath it.
                int header = (int)Math.Ceiling(OverlayPainter.HeaderHeight(DpiScale));
                g.DrawImage(_panel.Content, new Rectangle(0, 0, width, header), 0, 0, width, header, GraphicsUnit.Pixel, fade);
                g.SetClip(RectangleF.FromLTRB(screen.Left, header, screen.Right, screen.Bottom));
                g.DrawImage(_panel.Content, new Rectangle(0, header, width, height - header - scroll), 0, header + scroll, width, height - header - scroll, GraphicsUnit.Pixel, fade);
                // Rows hidden above: a fade under the title bar says so.
                OverlayPainter.DrawScrollFade(g, screen, header, DpiScale);
            }
            // A scroll thumb when the panel doesn't fit.
            if (MaxScroll() > 0)
                OverlayPainter.DrawScrollThumb(g, screen, OverlayPainter.HeaderHeight(DpiScale),
                    scroll / (float)height, (scroll + size.Height) / (float)height, DpiScale);
            g.SetClip(screen);
        }
        // The title-bar buttons' blooms (info, and blind and expand the first time), then the glowing charges.
        OverlayPainter.DrawButtonBloom(g, PanelButton.Info, _panel.Size.Width, infoBloom, DpiScale);
        foreach (var (button, amount) in buttonBlooms ?? [])
            OverlayPainter.DrawButtonBloom(g, button, _panel.Size.Width, amount, DpiScale);
        DrawHoverGlows(g, screen);
        OverlayPainter.DrawBolts(g, _panel.Bolts, bloom, _lastChargeOn, DpiScale);
        // A refresh swells and fades a soft glow on the screen.
        var refresh = _refresh;
        float glow = refresh != null ? RefreshJitter.Glow(t) : 0;
        if (glow > 0) RefreshEffect.DrawBloom(frame, g, Rectangle.Round(screen), OverlayPainter.ScreenRadius(screen, DpiScale), glow);
        // The hover box for the spot under the mouse, once the refresh has settled.
        if (_hoverTip >= 0 && _hoverTip < _panel.Tips.Count && (refresh?.Settled(t) ?? true))
        {
            var spot = _panel.Tips[_hoverTip];
            var box = spot.Box;
            if (!spot.Header) box.Offset(0, -ShownScroll); // the rows scroll under the title bar
            OverlayPainter.DrawHoverTip(g, box, spot, screen, DpiScale);
        }
        if (!Performance) OverlayPainter.DrawScanBar(g, screen, scanBar, DpiScale);
        // The screen switching back on, over everything on it.
        if (refresh != null && !refresh.Done(t)) RefreshEffect.Apply(frame, g, screen, refresh, t, DpiScale);
        return frame;
    }

    /// <summary>
    /// The hover glows, outside performance mode: on the title-bar buttons (not one that is blooming),
    /// on the stats button and on the info view's hotkey lines, which scroll with the rows under the title bar.
    /// </summary>
    private void DrawHoverGlows(Graphics g, RectangleF screen)
    {
        if (!_hoverGlow.Active || _panel == null) return;
        foreach (var (target, amount) in _hoverGlow.Glowing)
        {
            if (target is PanelButton button)
            {
                if (!_view.Locked && !ShownView.IsOff(button) && !_blooming.Contains(button))
                    OverlayPainter.DrawButtonHover(g, button, _panel.Size.Width, amount, DpiScale);
                continue;
            }
            // A spot in the rows: the stats button (not in the info view), or a hotkey line (only in it).
            RectangleF? spot = target switch
            {
                (StatsGlow, int i) when i < _panel.StatsButtons.Length && !_view.Info => _panel.StatsButtons[i],
                (HotkeyGlow, int i) when i < _panel.HotkeyLines.Count && _view.Info => _panel.HotkeyLines[i].At,
                _ => null,
            };
            if (spot is { } r)
            {
                r.Offset(0, -ShownScroll);
                var clip = g.Clip;
                g.SetClip(RectangleF.FromLTRB(screen.Left, OverlayPainter.HeaderHeight(DpiScale), screen.Right, screen.Bottom));
                // The mode switch on the Ctrl+Alt+E line is its own button: the line's glow goes around it, leaving it as it looks.
                if (target is (HotkeyGlow, _) && !_panel.ModeSwitch.IsEmpty && _panel.ModeSwitch.IntersectsWith(spot.Value))
                {
                    var under = _panel.ModeSwitch;
                    under.Offset(0, -ShownScroll);
                    using var path = OverlayPainter.Rounded(under, 3 * DpiScale);
                    using var hole = new Region(path);
                    g.ExcludeClip(hole);
                }
                OverlayPainter.DrawHoverLift(g, r, amount, DpiScale);
                g.Clip = clip;
            }
        }
    }

    /// <summary>
    /// The frame and screen for a size, kept until the size changes (only during a glide), a screw
    /// comes out, or a screw starts or stops twitching.
    /// </summary>
    /// <param name="leaveOut">The screw twitching under the mouse, left off (ComposeFrame draws it each frame, turned
    /// a little off its angle, so the frame itself is kept while it twitches); -1 for none.</param>
    private Bitmap Chrome(Size size, bool tab, int leaveOut)
    {
        // Same size, tab state, screws and twitching screw as last time: reuse it.
        var key = (size, tab, _hatch.Version, leaveOut);
        if (_chrome != null && _chromeKey == key) return _chrome;
        _chrome?.Dispose();
        _chrome = OverlayPainter.Blank(size.Width, size.Height, out var g);
        using (g) OverlayPainter.DrawChrome(g, size, tab, DpiScale, leaveOutScrew: leaveOut);
        _chromeKey = key;
        return _chrome;
    }

    /// <summary>
    /// The window's size for the current panel: the panel's own size, but never taller than the
    /// screen's working area (less the margins). What doesn't fit scrolls with the mouse wheel.
    /// </summary>
    private Size WindowSize()
    {
        // A minimized tab is always its own size.
        if (_panel == null) return Size.Empty;
        if (_panel.Tab) return _panel.Size;
        var area = GameWorkArea();
        int room = area.Height - 2 * (int)(CornerMargin96 * DpiScale); // a scrolled panel stays whole on screen
        int minimum = (int)(OverlayPainter.HeaderHeight(DpiScale) * 3);
        var size = new Size(_panel.Size.Width, PanelScroll.VisibleHeight(_panel.Size.Height, room, minimum));
        if (!_hatch.BoardShown) return size; // screws in, or put back: its own size
        // Hanging or gone: the plate is at least as big as the board behind it, so the board never
        // sticks out from under a smaller panel.
        var board = HatchPainter.BoardNeeds(DpiScale);
        return new Size(Math.Max(size.Width, board.Width), Math.Max(size.Height, Math.Min(board.Height, room)));
    }

    /// <summary>How far the panel on screen can scroll: 0 when it fits.</summary>
    private int MaxScroll() => _panel == null ? 0 : PanelScroll.Max(_panel.Size.Height, WindowSize().Height);

    /// <summary>How far the panel on screen is scrolled: the scroll kept within <see cref="MaxScroll"/>.</summary>
    private int ShownScroll => Math.Clamp(_scroll, 0, MaxScroll());

    /// <summary>
    /// The wheel scrolls a panel that doesn't fit on the screen. Windows sends it to the window
    /// under the mouse, so the overlay still never needs the focus.
    /// </summary>
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        // Nothing to scroll.
        int max = MaxScroll();
        if (max <= 0) return;
        int scroll = PanelScroll.Wheel(_scroll, e.Delta, WheelStep96 * DpiScale, max);
        if (scroll == _scroll) return;
        _scroll = scroll;
        _hoverTip = TipAt(PointToClient(MousePosition)); // the spots moved under a still mouse
        Tick();
    }

    private static float Lerp(float a, float b, float p) => a + (b - a) * p;

    /// <summary>
    /// For previews several at once: the panel's cell in a grid of <c>count</c> cells over the
    /// screen, left to right then down, instead of its corner. Null: the corner.
    /// </summary>
    private (int Slot, int Count)? _grid;

    internal void PlaceInGrid(int slot, int count) => _grid = (slot, count);

    private (int Slot, int Count)? _statsGrid; // a preview's stats window: its cell of a two-column grid

    /// <summary>
    /// For previews: the stats window opens in the middle of cell <paramref name="slot"/> of
    /// <paramref name="count"/>, two to a row.
    /// </summary>
    internal void PlaceStatsInGrid(int slot, int count) => _statsGrid = (slot, count);

    /// <summary>For previews: opens the stats window, as its button on the panel does.</summary>
    internal void OpenStats() => OnUi(() => { OpenStatsWindow(); Render(Animate.Change); });

    /// <summary>Where the stats window centres itself: the game's screen, or its preview cell.</summary>
    private Rectangle StatsHomeArea()
    {
        var area = GameWorkArea();
        if (_statsGrid is not var (slot, count)) return area;
        int columns = Math.Min(2, count), rows = (count + columns - 1) / columns;
        int w = area.Width / columns, h = area.Height / rows;
        return new Rectangle(area.Left + slot % columns * w, area.Top + slot / columns * h, w, h);
    }

    private Rectangle _gameArea; // the game's screen when last seen (it can't be read while minimized)

    /// <summary>
    /// The working area of the screen the game is on, so the panel and pop-ups are where the player
    /// is looking. The main screen until the game is found. Sizes stay as the DPI scaling of that
    /// screen makes them (see <see cref="OnDpiChanged"/>), exactly as on a main screen with it.
    /// </summary>
    internal Rectangle GameWorkArea()
    {
        IntPtr game = _tracker?.GameWindow ?? IntPtr.Zero;
        if (game != IntPtr.Zero && !NativeMethods.IsIconic(game)) _gameArea = Screen.FromHandle(game).WorkingArea;
        return _gameArea.IsEmpty ? (Screen.PrimaryScreen ?? Screen.FromHandle(Handle)).WorkingArea : _gameArea;
    }

    private Point CornerPosition(Size size)
    {
        // The screen area the panel sits in, and its margin from the edges.
        var area = GameWorkArea();
        int m = (int)(CornerMargin96 * DpiScale);
        // Preview grid: place it in its cell.
        if (_grid is var (slot, count))
        {
            int columns = Math.Max(1, (area.Width - m) / (size.Width + m));
            int rows = (count + columns - 1) / columns;
            return new(area.Left + m + slot % columns * (size.Width + m), area.Top + m + slot / columns * (area.Height / rows));
        }
        // Otherwise the chosen corner.
        int left = area.Left + m, right = area.Right - m - size.Width;
        int top = area.Top + m, bottom = area.Bottom - m - size.Height;
        return _corner switch
        {
            Corner.TopRight => new(right, top),
            Corner.BottomRight => new(right, bottom),
            Corner.BottomLeft => new(left, bottom),
            _ => new(left, top),
        };
    }

    /// <summary>Puts a frame on screen, its colours scaled towards black below a <paramref name="light"/> of 1 (see <see cref="Darken"/>).</summary>
    private void Present(Bitmap bmp, Point position, float light = 1)
    {
        if (light < 1)
        {
            using var dark = Darken(bmp, light);
            Surface.Show(Handle, dark, position);
        }
        else Surface.Show(Handle, bmp, position);
    }

    /// <summary>A tab's "click to open": 0..1, swelling and fading at the charges' pace (in performance mode, lit).</summary>
    internal static float TabPulse()
    {
        if (Performance) return 1f;
        return (float)Pulse(Environment.TickCount64 / 1000.0);
    }

    /// <summary>The charges' breathing at <paramref name="seconds"/>: a sine wave from 0 to 1 and back over <see cref="PulseSeconds"/>.</summary>
    private static double Pulse(double seconds) => 0.5 + 0.5 * Math.Sin(2 * Math.PI * seconds / PulseSeconds);

    // Covers the first show too. Hidden, nothing stays held or under the mouse: it may be elsewhere when it shows again.
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible)
        {
            // Hidden: let go of anything held or hovered.
            _thumbGrab = null;
            _statsHover = false;
            _hoverTip = -1;
            _hoverTarget = null;
            _hoverGlow.Clear();
            _glowTarget = null;
        }
        _keepScroll = Visible; // back from hiding: everything as it was, the scroll too
        Render();
        _keepScroll = false;
    }

    /// <summary>The mouse was taken away mid-drag (another window grabbed it): the thumb is let go, as on a mouse up.</summary>
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        _thumbGrab = null;
    }

    // ---- showing only with the game in front ----

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // Start watching the game window, then check for a mod update.
        _tracker ??= new GameWindowTracker(show => { _followShow = show; ApplyVisibility(); }, _startedByGame);
        _tracker.Start();
        CheckForModUpdate(); // once, at the very start
        // The last session crashed: offer to report it, once the splash makes way for the menu (see
        // ShowNextNotice). Only when the game starts the advisor, not when an overlay that crashed
        // mid-session is reopened: that crash is asked about at the next launch.
        if (_startedByGame) ShowCrashNotice(CrashLog.Read());
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        // Stop everything that runs in the background, and close the pop-ups.
        _tracker?.Dispose();
        _tracker = null;
        _closing.Cancel();
        _notices.Clear();
        _notice?.Close();
        CloseStatsWindow();
        _sound.Dispose();
        base.OnFormClosed(e);
    }

    /// <summary>On screen when the game is in front (or there is no game yet) and the player hasn't hidden it.</summary>
    private void ApplyVisibility()
    {
        if (IsDisposed) return;
        // Shown only while the game wants it and the player hasn't hidden it.
        bool want = _followShow && !_userHidden;
        if (Visible != want)
        {
            // The cheat hatch is kept as it is: turned and missing screws, a panel hanging or falling.
            // Its loose parts hide and come back with the panel, moving on from where they stopped.
            if (!want && _stage is { IsDisposed: false } paused) paused.Pause();
            Visible = want;
            // Back above the game, in case it raised itself (e.g. going fullscreen) while we were hidden.
            if (want) KeepOnTop();
            if (want && _stage is { IsDisposed: false } resumed) resumed.Resume();
            _stage?.KeepAbove(); // the hanging panel stays over the board
        }
        FollowWithPopup();
    }

    /// <summary>The other windows, open or not: the stats window first, so a pop-up comes out on top of it.</summary>
    private NoticeWindow?[] Popups => [_statsWindow, _notice, _bugWindow, _bugConfirm, _closeConfirm];

    /// <summary>
    /// The pop-ups and the stats window copy the panel: on screen exactly when the panel is, until closed.
    /// They follow the panel's actual state on every call, not the wanted one: setting Visible lets Windows
    /// run other messages, so a quick minimize and restore can call <see cref="ApplyVisibility"/> again from
    /// inside it, and an outer call's wish is stale by the time it finishes.
    /// </summary>
    private void FollowWithPopup()
    {
        foreach (var window in Popups)
        {
            if (window is not { IsDisposed: false } || window.Visible == Visible) continue;
            window.Visible = Visible;
            if (Visible) window.KeepOnTop(); // above the panel too
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        e.Cancel = true; // don't let WinForms resize us; we repaint at the new scale instead
        base.OnDpiChanged(e);
        PutPanelBack();
        // The stage draws falling screws and the hanging panel at the scale it was made with.
        _stage?.Dispose();
        _stage = null;
        _chrome?.Dispose();
        _chrome = null;
        Render();
    }

    // ---- buttons ----

    /// <summary>The view as drawn: which buttons are off depends on what is up (advice, the recap).</summary>
    private PanelView ShownView => _view with { NoMoves = _advice == null, AtRecap = _stats != null, OutOfMatch = !_inMatch, Muted = _sound.Muted, ShellsSeen = _shellsSeen && !_cheat };

    private PanelButton? ButtonAt(Point p)
    {
        // The GOD view has no buttons.
        if (_view.Locked) return null;
        if (_view.Minimized) return PanelButton.Minimize; // the whole tab opens it again
        // Find the button under the mouse.
        foreach (var b in Enum.GetValues<PanelButton>())
        {
            var r = OverlayPainter.ButtonRect(b, _panel?.Size.Width ?? 0, OverlayPainter.Theme, DpiScale);
            r.Inflate(3 * DpiScale, 3 * DpiScale); // a little slack around small targets
            if (r.Contains(p)) return ShownView.IsOff(b) ? null : b;
        }
        return null;
    }

    /// <summary>The stats button under <paramref name="p"/> (0: show or hide), or -1 for none.</summary>
    private int StatsButtonAt(Point p)
    {
        if (_panel == null || _view.Minimized || _view.Info || _view.Locked) return -1;
        for (int i = 0; i < _panel.StatsButtons.Length; i++)
            if (OnRow(_panel.StatsButtons[i], p)) return i;
        return -1;
    }

    /// <summary>
    /// True when <paramref name="p"/> is on <paramref name="r"/>, a spot in the panel's rows, with a
    /// little slack like the buttons. The rows scroll under the title bar, which stays put over them.
    /// </summary>
    private bool OnRow(RectangleF r, Point p)
    {
        if (r.IsEmpty || p.Y < OverlayPainter.HeaderHeight(DpiScale)) return false;
        r.Inflate(3 * DpiScale, 3 * DpiScale);
        return r.Contains(new PointF(p.X, p.Y + ShownScroll));
    }

    /// <summary>True when <paramref name="p"/> is on the info view's mode switch.</summary>
    private bool OverModeSwitch(Point p)
    {
        return _panel != null && !_view.Minimized && _view.Info && !_view.Locked && OnRow(_panel.ModeSwitch, p);
    }

    /// <summary>
    /// The line of the info view's hotkey list under <paramref name="p"/> (its index), or -1: a click
    /// does what its hotkey does, or goes back on the "Press i again" line. The line glows with the
    /// mouse on the mode switch too; the switch's own click comes first (see OnMouseUp).
    /// </summary>
    private int HotkeyLineAt(Point p)
    {
        if (_panel == null || _view.Minimized || !_view.Info || _view.Locked || p.Y < OverlayPainter.HeaderHeight(DpiScale)) return -1;
        var at = new PointF(p.X, p.Y + ShownScroll);
        for (int i = 0; i < _panel.HotkeyLines.Count; i++)
            if (_panel.HotkeyLines[i].At.Contains(at)) return i; // the lines touch: no slack, so each point is one line
        return -1;
    }

    /// <summary>The scrolled panel's thumb as drawn now: the screen it runs in, where it starts, and the part in view.</summary>
    private (RectangleF Screen, float Top, float From, float To) ThumbPlace()
    {
        var size = WindowSize();
        float height = Math.Max(1, _panel?.Size.Height ?? 1), scroll = ShownScroll;
        return (OverlayPainter.ScreenRect(size, false, DpiScale), OverlayPainter.HeaderHeight(DpiScale), scroll / height, (scroll + size.Height) / height);
    }

    /// <summary>A press on the scroll thumb's strip catches the thumb (or makes it jump there) to drag the panel up and down.</summary>
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        // The put-back button goes in as it's pressed and stays in while held; letting go flips (see OnMouseUp).
        // Not while its cap is still on its way back out from the last press.
        if (e.Button == MouseButtons.Left && _hatch.BoardShown && OverPutBack(e.Location) && _clock.ElapsedMilliseconds >= _putBackOutAt)
        {
            _putBackHeld = true;
            _putBackInAt = _clock.ElapsedMilliseconds;
            _sound.Play(SoundCue.PutBackPress);
            TickBoard();
            return;
        }
        // Only a left press on a panel that scrolls, with the board not showing.
        if (e.Button != MouseButtons.Left || _panel == null || _hatch.BoardShown || _view.Minimized || MaxScroll() <= 0) return;
        var (screen, top, from, to) = ThumbPlace();
        // Not on the thumb's strip: nothing to drag.
        if (!ScrollThumb.InStrip(e.Location, screen, top, DpiScale)) return;
        _thumbGrab = ScrollThumb.Grab(e.Y, ScrollThumb.Rect(screen, top, from, to, DpiScale));
        DragThumb(e.Y);
    }

    private void DragThumb(int y)
    {
        // Turn the thumb's position into a scroll amount.
        if (_thumbGrab is not { } grab || _panel == null) return;
        var (screen, top, from, to) = ThumbPlace();
        int scroll = Math.Clamp((int)Math.Round(ScrollThumb.FromAt(y, grab, screen, top, to - from, DpiScale) * _panel.Size.Height), 0, MaxScroll());
        if (scroll == _scroll) return;
        _scroll = scroll;
        _hoverTip = TipAt(PointToClient(MousePosition)); // the spots moved under the held mouse
        Tick();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        if (_thumbGrab != null) { _thumbGrab = null; return; } // the end of a drag, not a click
        // The board is showing: only its switch and button do anything.
        if (_hatch.BoardShown)
        {
            if (_putBackHeld)
            {
                // The button comes back out, never sooner than PutBackMinHoldMs after it went in (a
                // quick click still sounds like two clicks); let go off it, that's all it does.
                _putBackHeld = false;
                long now = _clock.ElapsedMilliseconds;
                _putBackOutAt = Math.Max(now, _putBackInAt + PutBackMinHoldMs);
                int releaseIn = (int)(_putBackOutAt - now);
                if (OverPutBack(e.Location)) Flip(putBack: true, releaseIn);
                else { _sound.Play(SoundCue.PutBackRelease, inMs: releaseIn); TickBoard(); }
            }
            else if (OverSwitch(e.Location)) Flip(putBack: false);
            return; // nothing else on the board to click
        }
        if (_hatch.Phase == HatchPhase.FadingIn) return;
        // A screw on the panel's corner.
        if (ScrewAt(e.Location) is { } screw) { TurnScrew(screw); return; }
        switch (StatsButtonAt(e.Location))
        {
            case 0: // show, or hide while open: the button's label turns over
                _sound.Play(SoundCue.Button);
                if (StatsWindowInSight) CloseStatsWindow(); else OpenStatsWindow(); // a tucked-away window comes back out of its tab
                Render(Animate.Change);
                return;
        }
        // The info view's mode switch: the same as Ctrl+Alt+E.
        if (OverModeSwitch(e.Location))
        {
            _sound.Play(SoundCue.Button);
            TogglePerformance();
            return;
        }
        // A line of the info view's hotkey list: the same as pressing its hotkey.
        int line = HotkeyLineAt(e.Location);
        if (line >= 0 && HotkeyNamed(_panel!.HotkeyLines[line].Keys) is var hotkey and >= 0)
        {
            _sound.Play(SoundCue.Button);
            DoHotkey(hotkey);
            return;
        }
        // The title bar's buttons, and the info view's line that goes back: the same as its [i] button.
        var button = line >= 0 && _panel!.HotkeyLines[line].Keys == PanelImage.BackKey ? PanelButton.Info : ButtonAt(e.Location);
        if (button != null) _sound.Play(SoundCue.Button);
        if (button is { } clicked) _newButtons.OnClick(clicked); // found: it stops blooming for good
        if (button is not (null or PanelButton.Mute)) _scroll = 0; // a new view starts at its top; muting keeps the place
        switch (button)
        {
            case PanelButton.Info: _view = _view with { Info = !_view.Info }; Render(Animate.Change); break;
            case PanelButton.Blind: _view = _view.ToggleBlind(); Render(Animate.Change); TellAdvisor(OverlayMessage.ForBlind(_view.Blind)); break;
            case PanelButton.Expand:
                _view = new PanelView(Expanded: !_view.Expanded);
                Render(_view.Expanded ? Animate.Expand : Animate.Change);
                break;
            case PanelButton.Minimize: _view = _view with { Minimized = !_view.Minimized }; Render(Animate.Change); break;
            case PanelButton.Mute:
                _sound.Muted = !_sound.Muted;
                MuteMemory.Save(_sound.Muted);
                _sound.Play(SoundCue.Button); // with the click above, exactly one plays: before muting, or after unmuting
                RepaintInPlace(); // only the speaker changes: the panel stays where it is scrolled to
                break;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_thumbGrab != null) { DragThumb(e.Y); return; }
        // Hand cursor over anything clickable.
        bool clickable = _hatch.BoardShown ? OverSwitch(e.Location) || OverPutBack(e.Location) : ButtonAt(e.Location) != null || ScrewAt(e.Location) != null || StatsButtonAt(e.Location) >= 0 || OverModeSwitch(e.Location) || HotkeyLineAt(e.Location) >= 0;
        Cursor = clickable ? Cursors.Hand : Cursors.Default;
        // Light the stats button while the mouse is on it: in performance mode at once, otherwise with the hover glow.
        bool onStats = Performance && !_hatch.BoardShown && StatsButtonAt(e.Location) >= 0;
        if (onStats != _statsHover) LightStatsButton(onStats);
        GlowUnder(_hatch.BoardShown || Performance || _view.Minimized ? null
            : ButtonAt(e.Location) is { } glowButton ? glowButton
            : StatsButtonAt(e.Location) is var glowStats and >= 0 ? (StatsGlow, glowStats)
            : HotkeyLineAt(e.Location) is var glowLine and >= 0 ? (HotkeyGlow, glowLine) : null);
        // Coming onto a screw: it twitches, as if loose (not in performance mode, where nothing moves at rest).
        var screw = _hatch.BoardShown ? null : ScrewAt(e.Location);
        if (screw != _screwUnderMouse)
        {
            _screwUnderMouse = screw;
            if (screw is { } loose && !Performance) { _wiggle.Start(loose, _clock.ElapsedMilliseconds); Tick(); }
        }
        int tip = _hatch.BoardShown ? -1 : TipAt(e.Location);
        if (tip != _hoverTip) { _hoverTip = tip; Tick(); } // the box is drawn over the frame: no repaint
        // What the mouse is over now, for the hover tick.
        object? target = _hatch.BoardShown ? null
            : ButtonAt(e.Location) is { } b ? b
            : StatsButtonAt(e.Location) is var s and >= 0 ? (StatsGlow, s)
            : OverModeSwitch(e.Location) ? "mode"
            : HotkeyLineAt(e.Location) is var hotkeyLine and >= 0 ? (HotkeyGlow, hotkeyLine)
            : tip >= 0 ? ("tip", tip) : null;
        if (Equals(target, _hoverTarget)) return;
        _hoverTarget = target;
        if (target != null) HoverTick();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hoverTarget = null;
        _screwUnderMouse = null;
        if (_statsHover) LightStatsButton(false);
        GlowUnder(null);
        if (_hoverTip < 0) return;
        _hoverTip = -1;
        Tick();
    }

    /// <summary>
    /// The button that should glow under the mouse now (null: none), outside performance mode: a new one
    /// lights at once and the one left behind fades; the frames run while anything glows.
    /// </summary>
    private void GlowUnder(object? target)
    {
        if (Equals(target, _glowTarget)) return;
        _glowTarget = target;
        if (target != null) _hoverGlow.Hover(target, _clock.ElapsedMilliseconds);
        else _hoverGlow.Leave();
        Tick();
    }

    /// <summary>Lights the show/hide stats button under the mouse, or puts it out: the panel is repainted where it is scrolled to.</summary>
    private void LightStatsButton(bool on)
    {
        _statsHover = on;
        RepaintInPlace();
    }

    /// <summary>Repaints the panel for a change that doesn't move anything, keeping it where it is scrolled to.</summary>
    private void RepaintInPlace()
    {
        int scroll = _scroll;
        Repaint();
        _scroll = scroll;
        Tick();
    }

    /// <summary>
    /// The quiet tap of a hover, for a button or a hover spot coming under the mouse (here, in the stats
    /// window or a pop-up). Never closer together than <see cref="HoverTickMs"/>, so a quick sweep stays a patter.
    /// </summary>
    private void HoverTick()
    {
        long now = _clock.ElapsedMilliseconds;
        // Too soon after the last tick: skip it.
        if (now - _lastHoverTick < HoverTickMs) return;
        _lastHoverTick = now;
        _sound.Play(SoundCue.HoverTick);
    }

    /// <summary>The hover spot (shell, health, win meter, update mark) under <paramref name="p"/> (window pixels), or -1.</summary>
    private int TipAt(Point p)
    {
        if (_panel == null || _view.Minimized || _panel.Tab || _panel.Tips.Count == 0) return -1;
        // The title bar never scrolls; the rows below it do.
        bool header = p.Y < OverlayPainter.HeaderHeight(DpiScale);
        var onPanel = new PointF(p.X, p.Y + ShownScroll); // the rows under the title bar scroll
        for (int i = 0; i < _panel.Tips.Count; i++)
        {
            var spot = _panel.Tips[i];
            if (spot.Header ? spot.Box.Contains(p) : !header && !_view.Info && !_view.Locked && spot.Box.Contains(onPanel)) return i;
        }
        return -1;
    }

    // ---- the cheat hatch ----

    /// <summary>The screw under <paramref name="p"/> (window pixels), if one is still in and can be turned.</summary>
    private int? ScrewAt(Point p)
    {
        // Only screws on a closed, unlocked, open panel.
        if (_view.Locked || _view.Minimized || _panel == null || _hatch.Phase != HatchPhase.Closed) return null;
        var centres = OverlayPainter.ScrewCentres(WindowSize(), DpiScale);
        float r = ScrewHit96 * DpiScale;
        for (int i = 0; i < centres.Length; i++)
        {
            // Within the click slack of a screw still in.
            float dx = p.X - centres[i].X, dy = p.Y - centres[i].Y;
            if (!_hatch.IsOut(i) && dx * dx + dy * dy <= r * r) return i;
        }
        return null;
    }

    private HatchStage Stage
    {
        get
        {
            // Made once, the first time it's needed.
            if (_stage is { IsDisposed: false }) return _stage;
            _stage = new HatchStage(this, DpiScale);
            _stage.PivotClicked += TurnPivot;
            _stage.ScrewGone += () => _sound.Play(SoundCue.ScrewGone);
            _stage.PlateGone += () => _sound.Play(SoundCue.PlateGone);
            return _stage;
        }
    }

    /// <summary>
    /// A click on a screw: it turns, comes out on its last turn and drops off the screen. The third one
    /// out leaves the panel hanging on the last, and the board behind it shows.
    /// </summary>
    private void TurnScrew(int screw)
    {
        // Where the clicked screw is on screen.
        var size = WindowSize();
        var at = CornerPosition(size);
        var centre = OverlayPainter.ScrewCentres(size, DpiScale)[screw];
        var onScreen = new PointF(at.X + centre.X, at.Y + centre.Y);
        // Turn it (a twitch from the hover stops) and play the matching sound.
        _wiggle.Stop();
        var turn = _hatch.Turn(screw);
        _sound.Play(turn == ScrewTurn.Turned ? SoundCue.ScrewTurn : SoundCue.ScrewOut);
        // Out: it drops.
        if (turn is ScrewTurn.Out or ScrewTurn.PlateHangs) Stage.DropScrew(onScreen, _hatch.Angle(screw));
        if (turn == ScrewTurn.PlateHangs && _hatch.Pivot is { } pivot)
        {
            // Only now, with the board about to show, does the panel grow to the board's size (if it
            // is smaller): the plate that swings is the panel at that size.
            size = WindowSize();
            at = CornerPosition(size);
            // The panel as it looks now becomes the swinging plate; its last screw is drawn by the
            // stage on top, so the plate gets a bare hole there (it would fall with the plate otherwise).
            var pivotCentre = OverlayPainter.ScrewCentres(size, DpiScale)[pivot];
            var plate = ComposeFrame(size, long.MaxValue, 0, (float)(_clock.Elapsed.TotalSeconds / ScanBarSeconds % 1.0));
            using (var g = Graphics.FromImage(plate))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float s = (OverlayPainter.ScrewSize + 1) * DpiScale;
                using var frame = new SolidBrush(OverlayPainter.Theme.Frame);
                g.FillEllipse(frame, pivotCentre.X - s / 2, pivotCentre.Y - s / 2, s, s);
                OverlayPainter.DrawScrewHole(g, pivotCentre, OverlayPainter.Theme, DpiScale);
            }
            _pivotOnScreen = new PointF(at.X + pivotCentre.X, at.Y + pivotCentre.Y);
            _boardSize = size; // at least HatchPainter.BoardNeeds (see WindowSize): the board fills the hole exactly
            _shownSize = size;
            Stage.Hang(plate, at, pivotCentre, _hatch.Angle(pivot));
        }
        Tick();
    }

    /// <summary>A click on the screw the panel hangs from: it turns, and on its last turn the panel falls.</summary>
    private void TurnPivot()
    {
        if (_hatch.Pivot is not { } pivot) return;
        // Turn it; on its last turn the panel falls with it.
        switch (_hatch.Turn(pivot))
        {
            case ScrewTurn.Turned: Stage.TurnPivot(_hatch.Angle(pivot)); _sound.Play(SoundCue.ScrewTurn); break;
            case ScrewTurn.PlateFalls:
                _sound.Play(SoundCue.PlateDrop);
                Stage.DropScrew(_pivotOnScreen, _hatch.Angle(pivot));
                Stage.DropPlate();
                break;
        }
    }

    /// <summary>A line to the advisor on standard output: the cheat switch, blind mode. Nobody may be listening (demo mode).</summary>
    private static void TellAdvisor(OverlayMessage m)
    {
        try
        {
            // One JSON line on standard output.
            Console.Out.WriteLine(m.ToLine());
            Console.Out.Flush();
        }
        catch (IOException) { /* no advisor listening (demo mode): the look still changes */ }
    }

    private bool OverSwitch(Point p) => OverBoardPart(p, HatchPainter.SwitchRect(_boardSize, _hatch.SwitchOnRight, DpiScale));

    private bool OverPutBack(Point p) => OverBoardPart(p, HatchPainter.PutBackRect(_boardSize, _hatch.SwitchOnRight, DpiScale));

    // On a part of the showing board, with a little slack around it.
    private bool OverBoardPart(Point p, RectangleF part) =>
        _hatch.Phase is HatchPhase.Hanging or HatchPhase.Open && RectangleF.Inflate(part, 4 * DpiScale, 4 * DpiScale).Contains(p);

    /// <summary>
    /// The switch: cheat mode flips at once and the advisor is told on standard output (it answers
    /// with the same, which changes nothing). Then the lever moves, the board goes dark and the panel
    /// fades back in (see <see cref="TickBoard"/>); in performance mode the lever jumps over and the
    /// panel is back at once, with no dark and no fade.
    /// With <paramref name="putBack"/>, the put-back button instead, for a look behind the panel without
    /// changing anything: the same fade through the dark, and the panel comes back in the mode it was in.
    /// Its flip and its release click wait <paramref name="releaseInMs"/>, until the cap starts back out.
    /// </summary>
    private void Flip(bool putBack, int releaseInMs = 0)
    {
        // Only while the board shows (the put-back button still clicks back out).
        if (!_hatch.Flip())
        {
            if (putBack) _sound.Play(SoundCue.PutBackRelease, inMs: releaseInMs);
            return;
        }
        // The click, then its sound, each pair in one go so neither click repeats: the button's
        // release (when its cap comes back out), then the reverse clang; the lever's snap, then the crackle.
        if (putBack) _sound.Play(SoundCue.PutBackRelease, inMs: releaseInMs, then: SoundCue.PutBack, thenGapMs: ReverseGapMs);
        else _sound.Play(SoundCue.SwitchSnap, then: SoundCue.Switch, thenGapMs: CrackleGapMs);
        _puttingBack = putBack;
        // Remember where the lever starts, then flip the mode (unless putting back) and tell the advisor.
        _leverFrom = _cheat ? 1 : 0;
        if (!putBack)
        {
            _cheat = !_cheat;
            TellAdvisor(OverlayMessage.ForCheat(_cheat));
        }
        // The put-back button's flip waits for its cap to start back out.
        _flipStart = putBack ? Math.Max(_clock.ElapsedMilliseconds, _putBackOutAt) : _clock.ElapsedMilliseconds;
        Tick();
    }

    /// <summary>
    /// One frame of the board: still while the panel hangs or is gone; after a flip, the lever moves,
    /// then the board (and a hanging panel) go dark, and the panel is put back together to fade in. In
    /// performance mode the panel is put back as soon as the flip starts, and an unchanged board isn't drawn again.
    /// </summary>
    private void TickBoard()
    {
        // How far into the flip we are.
        bool flipping = _hatch.Phase == HatchPhase.Flipping;
        long now = _clock.ElapsedMilliseconds;
        long t = flipping ? Math.Max(0, now - _flipStart) : 0;
        // The lever slides over (unless putting back; in performance mode it jumps straight there), then the board darkens.
        float lever = flipping && !_puttingBack ? Lerp(_leverFrom, 1 - _leverFrom, Performance ? 1 : RefreshJitter.Ease(t / (float)LeverMs)) : _cheat ? 1 : 0;
        // In performance mode, no dark either: the panel is put back as soon as the flip starts.
        float dark = !flipping ? 0 : Performance ? (now >= _flipStart ? 1 : 0) : Math.Clamp((t - LeverMs - HoldMs) / (float)DarkMs, 0, 1);

        if (flipping && dark >= 1)
        {
            // Dark: put the panel back together and let it fade in, in its new colours (in performance
            // mode it's just there).
            _stage?.Clear();
            _hatch.Reassemble();
            _fadeInStart = _clock.ElapsedMilliseconds;
            ApplyTheme();
            Repaint();
            _animStart = -1_000_000;
            _shownSize = WindowSize();
            Tick();
            return;
        }

        if (_stage is { IsDisposed: false } stage) stage.KeepAbove(); // never under the board, whatever raised it
        bool wasOn = flipping ? _leverFrom > 0.5f : _cheat; // the words stay put until it's dark
        // The words on the switch and the button breathe like the charges, so they read as the parts to click.
        float pulse = Performance ? 1f : (float)Pulse(_clock.Elapsed.TotalSeconds);
        // The put-back button's cap, 0 out to 1 all the way in: it goes in as it's pressed, stays in
        // while held (and at least PutBackMinHoldMs), then springs back out. In performance mode it doesn't
        // move at all (its clicks still play).
        float cap = Performance ? 0
            : _putBackHeld ? Math.Clamp((now - _putBackInAt) / (float)CapInMs, 0, 1)
            : now < _putBackOutAt ? 1
            : 1 - Math.Clamp((now - _putBackOutAt) / (float)CapOutMs, 0, 1);
        bool capMoving = !Performance && (cap is > 0 and < 1 || now < _putBackOutAt + CapOutMs);
        // In performance mode nothing on the board moves at rest: it is only drawn again when it changes or has to move.
        var key = (wasOn, lever, OverlayPainter.Theme, _boardSize, CornerPosition(_boardSize), DpiScale);
        if (Performance && !flipping && _boardPresented == key)
        {
            _timer.Interval = LiteRestMs;
            _timer.Start();
            return;
        }
        _boardPresented = Performance ? key : null;
        using (var board = HatchPainter.Paint(_boardSize, _hatch.SwitchOnRight, wasOn, lever, DpiScale, OverlayPainter.Theme, press: cap, pulse: pulse, plain: Performance))
        {
            // Going dark: fade the board and the hanging panel together.
            if (dark > 0) _stage?.SetFade(1 - dark);
            Present(board, CornerPosition(board.Size), 1 - dark);
        }
        _timer.Interval = flipping || capMoving ? TransitionFrameMs : RestFrameMs; // the pulse keeps it going while the board shows
        _timer.Start();
    }

    /// <summary>Cheat mode as the advisor says it is (at start-up, after a restart of this window).</summary>
    private void SetCheat(bool on)
    {
        if (_cheat == on) return;
        _cheat = on;
        if (_hatch.Phase is HatchPhase.Flipping or HatchPhase.FadingIn) return; // the fade applies it
        ApplyTheme();
        Render();
    }

    /// <summary>
    /// Old-screen flicker for one frame, as a brightness: it wavers a little, with the odd dip. The
    /// plain theme stays steady. The pop-ups flicker the same way.
    /// </summary>
    internal static float NextFlicker() => OverlayPainter.Theme.ScanlineAlpha <= 0 || Performance ? 1f
        : Random.Shared.NextDouble() < 0.03 ? 0.78f : 0.94f + 0.06f * Random.Shared.NextSingle();

    /// <summary>
    /// Red while cheat mode is on, the chosen theme otherwise. When that changes the colours, the
    /// stats window and a pop-up on screen fade in again in the new ones, with the panel.
    /// </summary>
    private void ApplyTheme()
    {
        // Pick the red look for cheat mode, and redraw the frame.
        bool wasRigged = OverlayPainter.Theme.IsRigged;
        OverlayPainter.Theme = _cheat ? _baseTheme.Rigged() : _baseTheme;
        _chrome?.Dispose();
        _chrome = null;
        // Only re-fade the other windows if the colours actually changed.
        if (OverlayPainter.Theme.IsRigged == wasRigged) return;
        foreach (var window in Popups)
            if (window is { IsDisposed: false }) window.Retheme();
    }

    /// <summary>
    /// Ctrl+Alt+P: the panel moves to the next corner as it is. The view (info, expanded, blind,
    /// minimized) and the cheat hatch stay as they were: turned and missing screws, and a panel
    /// hanging on its last screw, which moves with the board and keeps swinging.
    /// </summary>
    private void NextCorner()
    {
        // Is a panel hanging that has to move along?
        bool hanging = _hatch.Phase != HatchPhase.Closed && _hatch.Pivot != null && _stage is { IsDisposed: false };
        var before = CornerPosition(_boardSize);
        // Next corner, and remember it for next time.
        _corner = (Corner)(((int)_corner + 1) % CornerMemory.Corners);
        CornerMemory.Save((int)_corner);
        if (hanging)
        {
            // Move the hanging panel by the same amount.
            var after = CornerPosition(_boardSize);
            int dx = after.X - before.X, dy = after.Y - before.Y;
            _pivotOnScreen = new PointF(_pivotOnScreen.X + dx, _pivotOnScreen.Y + dy);
            _stage!.MovePlate(dx, dy);
        }
        Render();
    }

    /// <summary>
    /// The screen's scale changed halfway: the screws go back in and the panel is whole again. The switch,
    /// if it was flipped, stays flipped.
    /// </summary>
    private void PutPanelBack()
    {
        // Nothing touched: nothing to put back.
        if (!_hatch.Touched) return;
        _stage?.Clear();
        _hatch.Reset();
        ApplyTheme();
        if (Visible) Render();
    }

    /// <summary>
    /// The picture with its colours scaled towards black by <paramref name="light"/> (1: unchanged,
    /// 0: black), its shape (alpha) kept: the fade through the dark after the switch.
    /// </summary>
    internal static Bitmap Darken(Bitmap source, float light)
    {
        var dark = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(dark);
        g.Clear(Color.Transparent);
        using var attrs = new ImageAttributes();
        light = Math.Clamp(light, 0, 1);
        // Scale red, green and blue by light; keep alpha.
        attrs.SetColorMatrix(new ColorMatrix { Matrix00 = light, Matrix11 = light, Matrix22 = light });
        g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attrs);
        return dark;
    }

    // ---- hotkeys and window messages ----

    /// <summary>
    /// Ctrl+Alt+E: performance mode on or off, for this run. The panel and any pop-up switch at once and
    /// carry on from where they are: everything that moves is worked out from the clock each frame, so
    /// nothing has to be put back. Back in the original mode the panel switches on again, so the switch
    /// shows; a refresh already playing finishes as it started.
    /// </summary>
    private void TogglePerformance()
    {
        Performance = !Performance;
        BloomRhythm.Steady = Performance;
        // Hover lights start over in the new mode's way at the next mouse move.
        _hoverGlow.Clear();
        _glowTarget = null;
        _statsHover = false;
        foreach (var window in new[] { _notice, _statsWindow, _bugWindow, _bugConfirm, _closeConfirm })
            if (window is { IsDisposed: false }) window.ModeChanged();
        _bugCaretMode?.Invoke();
        if (_hatch.BoardShown || !IsHandleCreated || !Visible) { Tick(); return; } // the board has its own frames; hidden, it shows in the new mode
        // The same picture, where it is scrolled to, painted for the new mode (and switching on again in the original one).
        _keepScroll = true;
        Render(Animate.Change);
        _keepScroll = false;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // If another app already owns a combination, that hotkey just doesn't work; nothing else breaks.
        const uint mods = MOD_CONTROL | MOD_ALT | MOD_NOREPEAT;
        foreach (var (id, key) in Hotkeys) RegisterHotKey(Handle, id, mods, (uint)key);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        // Stop drawing, free the frame, and give the hotkeys back.
        _timer.Stop();
        _chrome?.Dispose();
        _chrome = null;
        Surface.Dispose();
        foreach (var (id, _) in Hotkeys) UnregisterHotKey(Handle, id);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            // One of our global hotkeys was pressed.
            case WM_HOTKEY:
                int hotkey = (int)m.WParam;
                // Hidden because the game is minimized or behind another window: none of the hotkeys do anything.
                if (!_followShow) return;
                // Hidden with Ctrl+Alt+O, the overlay is paused: only Ctrl+Alt+O itself, to bring it back, does anything.
                if (_userHidden && hotkey != HotkeyToggle) return;
                DoHotkey(hotkey);
                return;
        }
        base.WndProc(ref m);
    }

    /// <summary>What a hotkey does: pressed, or its line clicked in the info view.</summary>
    private void DoHotkey(int hotkey)
    {
        switch (hotkey)
        {
            case HotkeyToggle: _userHidden = !_userHidden; ApplyVisibility(); break;
            case HotkeyCorner: NextCorner(); break;
            case HotkeyQuit: ToggleCloseConfirm(); break;
            case HotkeyPerformance: TogglePerformance(); break;
            case HotkeyBugReport: ToggleBugReport(); break;
        }
    }

    /// <summary>The hotkey a line of the info view's list names ("Ctrl+Alt+P"), or -1.</summary>
    private static int HotkeyNamed(string keys)
    {
        foreach (var (id, key) in Hotkeys)
            if (keys.EndsWith("+" + key, StringComparison.OrdinalIgnoreCase)) return id;
        return -1;
    }
}
