using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using BuckshotAdvisor.Core;
using BuckshotAdvisor.Core.Overlay;

namespace BuckshotAdvisor.Overlay;

/// <summary>
/// The detailed stats button under the end-of-match recap: shown when the match's moves came
/// (<see cref="Offered"/>), reading Hide while the window is <see cref="Open"/>, Maximize while it is tucked away
/// as its small tab (<see cref="Minimized"/>), lit while <see cref="Hovered"/>.
/// </summary>
internal readonly record struct StatsButtons(bool Offered = false, bool Open = false, bool Hovered = false, bool Minimized = false);

/// <summary>
/// How the detailed stats window is set: shorter or taller (the button at its bottom), and the first
/// table line in sight (the wheel). <see cref="OverlayPainter.PaintMatchStats"/> keeps the line within range.
/// </summary>
internal sealed class StatsView
{
    public bool Tall { get; set; }
    /// <summary>The double or nothing game on show (0: the first), and how far its strip of game buttons is scrolled, in pixels.</summary>
    public int Game { get; set; }
    public float GameScroll { get; set; }
    /// <summary>The game shown before the last click, and how far its button has handed the light over (1: done).</summary>
    public int LastGame { get; set; }
    public float GameLight { get; set; } = 1;
    /// <summary>
    /// Outside performance mode: the game on show gets a frame around its button, and each button
    /// glows by its <see cref="Glow"/> (0 to 1 of the full glow, by game): swelling while under the
    /// mouse, fading out once the mouse leaves.
    /// </summary>
    public bool Framed { get; set; }
    public float[] Glow { get; set; } = [];
    /// <summary>Tucked into a small tab by its [_] button, like the panel; a click on the tab opens it again.</summary>
    public bool Minimized { get; set; }
    /// <summary>Its [i] button is on: the page that explains the graph and the columns, in place of them.</summary>
    public bool Info { get; set; }
    public int FirstRow { get; set; }
}

/// <summary>
/// Where things are on a painted stats window: <see cref="Zones"/> to hover (the trace's slices, the
/// table's lines, empty while scrolled out of sight, the Taller/Shorter button, the minimize button,
/// which on the tab is the whole tab, then the table's scroll strip, empty when it all fits), and
/// which of them are those. <see cref="Move"/> says which move a zone stands for, -1 for none.
/// <see cref="ScrollArea"/>, from <see cref="ScrollTop"/>, is where the table's thumb runs (see
/// <see cref="ScrollThumb"/>). <see cref="MaxFirst"/> is the furthest first line the table scrolls to: 0 when
/// it all fits, or on the tab. <see cref="Rows"/> is how many lines the table has: the moves of the game on
/// show, not the whole run. <see cref="Info"/> is the [i] button's zone, and the one after it the info
/// page's "Press i again to go back" line's (empty while the page isn't up).
/// </summary>
internal readonly record struct StatsLayout(RectangleF[] Zones, int Button, int Minimize, int Scroll, RectangleF ScrollArea = default, float ScrollTop = 0, float From = 0, float To = 1,
    int MaxFirst = 0, GameStrip Games = default, int Rows = 0, int Info = -1)
{
    /// <summary>Whether a zone opens or closes the info page: the [i] button, or the page's line that goes back.</summary>
    public bool TogglesInfo(int zone) => Info >= 0 && (zone == Info || zone == Info + 1);

    /// <summary>The game a zone is the button of (a double or nothing run), -1 for the rest.</summary>
    public int Game(int zone) => Games.Count > 1 && zone >= Games.First && zone < Games.First + Games.Count ? zone - Games.First : -1;

    /// <summary>The move a zone stands for (a slice of the trace or a table line), -1 for the rest.</summary>
    public int Move(int zone) => zone >= 0 && zone < Button ? zone % Math.Max(1, Button / 2) : -1;
}

/// <summary>
/// The stats window's game buttons, in a double or nothing run of more than one game: their zones
/// start at <see cref="First"/>, one per game, then <see cref="Bar"/>'s (the scroll bar above them,
/// empty when they all fit). The strip scrolls sideways up to <see cref="MaxScroll"/> pixels;
/// <see cref="Thumb"/> is the bar's thumb as drawn. <see cref="Count"/> 0: one game, no strip.
/// </summary>
internal readonly record struct GameStrip(int First = -1, int Count = 0, RectangleF Bar = default, RectangleF Thumb = default, float MaxScroll = 0)
{
    /// <summary>The scroll bar's zone, after the buttons.</summary>
    public int BarZone => First + Count;

    /// <summary>The scroll with the thumb held <paramref name="grab"/> from its left at <paramref name="x"/>.</summary>
    public float ScrollAt(float x, float grab)
    {
        float travel = Bar.Width - Thumb.Width;
        return travel <= 0 ? 0 : Math.Clamp((x - grab - Bar.X) / travel, 0, 1) * MaxScroll;
    }
}

/// <summary>
/// Moving bits baked into the content: <see cref="Time"/> (seconds) drives the hopping dots of a "Waiting..." message.
/// With <see cref="Live"/>, those moving bits are not drawn but handed to it, so the window can draw just them
/// again each frame over the rest of the content, painted once (see <see cref="PanelImage.Animate"/>).
/// With <see cref="Still"/> (performance mode), nothing moves: the dots rest, and the waiver's next slot and
/// the thanks line are drawn lit once.
/// </summary>
internal readonly record struct Effects(double Time = 0, LiveParts? Live = null, bool Still = false);

/// <summary>
/// The moving bits of a painted panel (hopping dots, the waiver's next slot, the splash's thanks line),
/// each drawn at a time in seconds onto the content, in the order they were painted.
/// </summary>
internal sealed class LiveParts : IDisposable
{
    private readonly List<Action<Graphics, double>> _parts = [];
    private readonly List<IDisposable> _owned = [];

    public bool Any => _parts.Count > 0;

    /// <summary>A moving bit, drawn each frame.</summary>
    public void Add(Action<Graphics, double> draw) => _parts.Add(draw);

    /// <summary>A font (or anything) the parts draw with: freed with them.</summary>
    public T Keep<T>(T item) where T : IDisposable { _owned.Add(item); return item; }

    public void Draw(Graphics g, double time)
    {
        foreach (var part in _parts) part(g, time);
    }

    public void Dispose()
    {
        foreach (var item in _owned) item.Dispose();
        _owned.Clear();
        _parts.Clear();
    }
}

/// <summary>
/// Where a lit charge bolt sits. Lit bolts are not baked into the content: the window draws them
/// every frame so they can glow, pulse and (the last one) flicker without repainting the text.
/// </summary>
internal readonly record struct BoltSpot(RectangleF Box, bool LastCharge);

/// <summary>Where a tab's "click to open" goes, and its font size in pixels.</summary>
internal sealed record TabHint(string Text, PointF At, float FontPx);

/// <summary>
/// A spot on the panel with a hover box: where it is on the content bitmap, the box's text, and
/// the colour of the dot before it (none for no dot). The shells, the health, the win meter and the update mark.
/// A <paramref name="Header"/> spot is in the title bar (the version's update mark): it never
/// scrolls, and its box is a size smaller.
/// </summary>
internal readonly record struct HoverSpot(RectangleF Box, string Text, Color? Dot = null, bool Header = false);

/// <summary>
/// One painted panel: the size it wants and its content (title bar and rows) on a transparent
/// bitmap of that size. The frame and screen behind it are drawn separately by
/// <see cref="OverlayPainter.DrawChrome"/>, so the window can glide the box between sizes and fade
/// the content in on top.
/// </summary>
internal sealed class PanelImage(Bitmap content, bool tab, IReadOnlyList<BoltSpot>? bolts = null) : IDisposable
{
    public Bitmap Content { get; } = content;
    /// <summary>The lit charges, for <see cref="OverlayPainter.DrawBolts"/>.</summary>
    public IReadOnlyList<BoltSpot> Bolts { get; } = bolts ?? [];
    public Size Size => Content.Size;
    /// <summary>The minimized tab, which has a slimmer frame and no screws.</summary>
    public bool Tab { get; } = tab;
    /// <summary>
    /// The detailed stats button under the recap (show, hide while open, or maximize while tucked away),
    /// where it is on <see cref="Content"/>.
    /// </summary>
    public RectangleF[] StatsButtons { get; init; } = [];
    /// <summary>
    /// The info view's mode switch, where it is on <see cref="Content"/>: a click switches the mode, like
    /// Ctrl+Alt+E. Empty elsewhere.
    /// </summary>
    public RectangleF ModeSwitch { get; set; }
    /// <summary>
    /// The info view's hotkey lines, each with its keys ("Ctrl+Alt+P") and where it is on <see cref="Content"/>:
    /// a click does what the hotkey does. On the mode key's line the switch is its own button: the line's glow goes around it.
    /// The last is the "Press i again to go back" line (<see cref="BackKey"/>).
    /// </summary>
    public IReadOnlyList<(string Keys, RectangleF At)> HotkeyLines { get; set; } = [];
    /// <summary>The key named by the info view's last button line: a click on it does what the [i] button does.</summary>
    public const string BackKey = "i";
    /// <summary>
    /// A tab's "click to open", left off <see cref="Content"/>: drawn each frame by
    /// <see cref="OverlayPainter.DrawTabHint"/>, pulsing.
    /// </summary>
    public TabHint? Hint { get; init; }
    /// <summary>The spots with hover boxes (shells, health, win meter, update mark), where they are on <see cref="Content"/>.</summary>
    public IReadOnlyList<HoverSpot> Tips { get; init; } = [];

    // The content without its moving bits, and the bits, when it has any (see Effects.Live).
    private Bitmap? _still;
    private LiveParts? _live;
    private byte[]? _copy; // the still picture's pixels on their way back, kept between frames

    /// <summary>
    /// Keeps the content as painted (without its moving bits) and draws <paramref name="live"/> on it
    /// at <paramref name="time"/>. Takes over <paramref name="live"/>.
    /// </summary>
    public void SetLive(LiveParts live, double time)
    {
        if (!live.Any) { live.Dispose(); return; }
        _still = Content.Clone(new Rectangle(Point.Empty, Content.Size), PixelFormat.Format32bppPArgb);
        _live = live;
        Animate(time);
    }

    /// <summary>
    /// The content again at <paramref name="time"/> seconds: the still picture copied back, then only
    /// the moving bits drawn over it, instead of laying out and painting all the text again.
    /// </summary>
    public void Animate(double time)
    {
        if (_still == null || _live == null) return;
        var rect = new Rectangle(Point.Empty, Content.Size);
        var from = _still.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        var to = Content.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            int bytes = from.Stride * rect.Height;
            if (_copy?.Length != bytes) _copy = new byte[bytes];
            System.Runtime.InteropServices.Marshal.Copy(from.Scan0, _copy, 0, bytes);
            System.Runtime.InteropServices.Marshal.Copy(_copy, 0, to.Scan0, bytes);
        }
        finally
        {
            Content.UnlockBits(to);
            _still.UnlockBits(from);
        }
        using var g = OverlayPainter.CanvasGraphics(Content);
        _live.Draw(g, time);
    }

    public void Dispose()
    {
        Content.Dispose();
        _still?.Dispose();
        _live?.Dispose();
    }
}

/// <summary>
/// Draws the overlay panel. Pure layout and painting: knows nothing about windows, so the result
/// can be put on screen (or saved to a file) by whoever calls it. Reads only an
/// <see cref="AdviceCard"/> (the words and numbers) and an <see cref="OverlayTheme"/> (the look).
/// All sizes are in 96-DPI pixels and multiplied by <c>scale</c>.
///
/// Layout, top to bottom: a title bar with the info, mute, blind mode, expand and minimize buttons, the
/// charges (you / dealer), the move, the win chance with a meter, the shells with their counts and the
/// next-shell odds, then any achievement notes. Expanded, it adds the runner-up moves. The info view
/// explains the numbers.
/// </summary>
internal static partial class OverlayPainter
{
    // Panel sizes in 96-dpi pixels: widths, the frame's inset, padding, title bar and button sizes.
    private const float PanelWidth = 350, InfoWidth = 400, FrameInset = 10, TabInset = 5, Padding = 12, TitleHeight = 20, ButtonSize = 16;
    private const float RiggedExtra = 2; // cheat mode's extra width, for the RIGGED tag

    /// <summary>
    /// The panel's width outside the info view: a touch wider in cheat mode, for room between the
    /// version and the buttons beside the RIGGED tag. It grows away from its corner.
    /// </summary>
    private static float CompactWidth(OverlayTheme t) => PanelWidth + (t.IsRigged ? RiggedExtra : 0);

    /// <summary>The theme used when none is passed. Set once at start-up.</summary>
    public static OverlayTheme Theme { get; set; } = OverlayTheme.Roulette;

    // Text layouts: one line cut off with "...", wrapped text, and one line aligned right.
    private static readonly StringFormat OneLine = new(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
    private static readonly StringFormat Wrapped = new() { Trimming = StringTrimming.EllipsisWord };
    private static readonly StringFormat RightLine = new(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Far, Trimming = StringTrimming.EllipsisCharacter };
    // Centred both ways (buttons, an unknown shell's "?", GOD); one line centred across (the stats
    // table's headings); one line with its trailing spaces measured (the luck column); one line aligned
    // right and centred down (the trace's percentages); and typographic on one line (a tab's "click to open").
    private static readonly StringFormat Centered = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
    private static readonly StringFormat CenteredLine = new(OneLine) { Alignment = StringAlignment.Center };
    private static readonly StringFormat TightLine = new(OneLine) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces };
    private static readonly StringFormat RightMiddle = new(RightLine) { LineAlignment = StringAlignment.Center };
    private static readonly StringFormat TypographicLine = new(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap };

    /// <summary>The corner screws (turned, or out, by the cheat easter egg): see <see cref="CheatHatch"/>.</summary>
    public static CheatHatch Screws { get; set; } = new();

    /// <summary>
    /// The four screw centres in a frame of <paramref name="size"/>, in <see cref="CheatHatch"/>'s order
    /// (top left, top right, bottom left, bottom right). Empty for themes without a frame.
    /// </summary>
    public static PointF[] ScrewCentres(SizeF size, float scale)
    {
        // The plain theme has no frame, so no screws.
        if (!Theme.HasFrame) return [];
        // Each screw sits in the middle of the frame's border.
        float s = ScrewSize * scale, o = (FrameInset * scale - s) / 2 + s / 2;
        return [new(o, o), new(size.Width - o, o), new(o, size.Height - o), new(size.Width - o, size.Height - o)];
    }

    /// <summary>A screw's head, in 96-dpi pixels.</summary>
    public const float ScrewSize = 6;

    /// <summary>A horizontal strip of the screen: its height, and how to draw it into its rectangle.</summary>
    private readonly record struct Row(float Height, Action<Graphics, RectangleF> Draw);

    /// <summary>Paints whatever the window should show: the tab, the info view, the advice or a status line.</summary>
    /// <param name="advice">The solved position to show, or null to show <paramref name="status"/>.</param>
    /// <param name="status">The line shown between turns (phases, the dealer's turn, the recap).</param>
    /// <param name="why">The reasons for each shown move, for the info view.</param>
    /// <param name="view">Which view is open (info, expanded, minimized) and whether it is locked.</param>
    /// <param name="scale">DPI scale: 1 at 96 dpi.</param>
    /// <param name="fx">Animation clock for the CRT effects and the hopping dots.</param>
    /// <param name="waiverName">With a status: the name typed on the waiver so far, drawn in its slots under it.</param>
    /// <param name="stats">With a status: the detailed stats buttons under it, if any.</param>
    public static PanelImage Paint(Advice? advice, string status, IReadOnlyList<MoveExplanation> why, PanelView view, float scale, Effects fx = default, string? waiverName = null, StatsButtons stats = default)
    {
        // Pick what to paint for the current view.
        var t = Theme;
        if (view.Minimized) return PaintTab(t, scale);
        if (view.Info) return PaintInfo(view, t, scale, !view.Blind ? why : null, optimized: fx.Still); // blind: no reasons, they name the moves
        // The moving bits are kept apart, so the window can move just them each frame (see PanelImage.Animate).
        var live = new LiveParts();
        fx = fx with { Live = live };
        var image = advice != null ? PaintCard(AdviceCard.From(advice), view, t, scale, fx) : PaintStatus(status, view with { NoMoves = true }, t, scale, fx, waiverName, stats);
        image.SetLive(live, fx.Time);
        return image;
    }

    public static PanelImage PaintCard(AdviceCard c, PanelView view, OverlayTheme t, float scale, Effects fx = default)
    {
        // Fonts at this scale, and the panel's inner width.
        using var fonts = new Fonts(t, scale);
        float inner = InnerWidth(CompactWidth(t), t, scale);
        // The rows to stack, plus the bolts and hover spots they report.
        var rows = new List<Row>();
        var bolts = new List<BoltSpot>();
        var tips = new List<HoverSpot>();

        // Health charges first, then a divider.
        if (c.MaxHp > 0) { rows.Add(ChargeRow(c, t, fonts, scale, bolts, tips)); rows.Add(Divider(t, scale)); }

        // The move is the one bold thing on the panel. On the dealer's turn the colour marks it as theirs.
        // Blind: whose turn it is instead of the move (yours or the dealer's likely one).
        if (view.Blind && !c.DealerPlaying)
            rows.Add(TextRow(Caps(t, (c.DealersTurn ? "Dealer's turn" : "Your turn") + " · blind mode"), fonts.Small, c.DealersTurn ? t.DealerAccent : t.Dim));
        else
        {
            // The dealer playing has no label: "Dealer's turn..." says it, and the win row under it is yours.
            if (c.HeadlineLabel.Length > 0) rows.Add(TextRow(Caps(t, c.HeadlineLabel), fonts.Small, c.DealersTurn ? t.DealerAccent : t.Dim));
            rows.Add(c.DealerPlaying
                // "Dealer's turn..." with the hopping dots, as on the other waiting lines.
                ? HoppingDotsRow(Caps(t, c.Headline[..^3]), fonts.Head, t.DealerAccent, scale, fx, glow: t)
                : HeadlineRow(Caps(t, c.Headline), fonts.Head, c.DealersTurn ? t.DealerAccent : t.Text, t, inner, scale));
        }

        // The win chance, and its meter.
        if (c.WinChance is { } win)
        {
            rows.Add(WinRow(c, t, fonts, scale));
            rows.Add(MeterRow(win, ColorOf(c.Outlook, t), t, scale, tips));
        }

        // The shells, the counts, and the live chance.
        // The count rides right after the last shell: "- 2 live, 1 blank".
        // Blind: just the shells themselves, no count and no live chance (the win chance is enough).
        // Blind without cheat mode: no colours either, every shell a "?". Cheat mode keeps them.
        if (c.Shells.Count > 0) rows.Add(ShellRow(c.Shells, view.Blind && !t.IsRigged, view.Blind || c.CountLine.Length == 0 ? null : $"- {c.CountLine}", t, fonts, scale, tips));
        if (!view.Blind) rows.Add(TextRow(c.ShellLine, fonts.Body, t.Text));
        if (view.ShellsSeen) rows.AddRange(ShellsSeenRows(fonts, t, scale));
        // The notes: last in the compact view; expanded, above the moves that aren't advice.
        rows.AddRange(NoteRows(c.Notes, fonts, t, scale, inner));
        // Expanded: the alternative moves and what each would give.
        if (view.Expanded && c.Alternatives.Count > 0)
        {
            if (c.Notes.Count > 0) rows.Add(Spacer(6 * scale)); // as much room under the notes as over them
            rows.Add(Spacer(4 * scale)); // twice the room over the divider: what's above is apart from what isn't advice
            rows.Add(Divider(t, scale));
            rows.Add(UnderlinedRow(Caps(t, c.AlternativesHeading) + ":", fonts.Small, t.Text, t, scale)); // bright, so it plainly heads what isn't advice
            for (int i = 0; i < c.Alternatives.Count; i++)
            {
                if (i > 0) rows.Add(FaintRule(fonts.Body, t, scale)); // a quiet line between them
                rows.Add(WrappedSplitRow(c.Alternatives[i].Move, c.Alternatives[i].WinPercent + " win", fonts.Body, t.Dim, t.Text, inner));
            }
        }
        return WithTips(Compose(rows, view, CompactWidth(t), t, scale, bolts), tips);
    }

    /// <summary>The small red line under the advice or status, above any achievement notes and in their size (see <see cref="PanelView.ShellsSeen"/>).</summary>
    private static Row[] ShellsSeenRows(Fonts fonts, OverlayTheme t, float scale) =>
        [Spacer(2 * scale), TextRow(Caps(t, AdviceText.ShellsSeenMark), fonts.Tiny, OverlayTheme.CheatRed)];

    private static PanelImage WithTips(PanelImage image, List<HoverSpot> tips) =>
        tips.Count == 0 ? image : new PanelImage(image.Content, image.Tab, image.Bolts) { Tips = [.. image.Tips, .. tips] };

    /// <summary>
    /// A message, wrapped onto as many lines as it needs. A line ending in "..." (a status of its
    /// own, like "Walking to the table...", or a heading with details under it, like "Dealer's
    /// turn...") gets three dots that hop in turn instead.
    /// </summary>
    public static PanelImage PaintStatus(string status, PanelView view, OverlayTheme t, float scale, Effects fx = default, string? waiverName = null, StatsButtons stats = default)
    {
        var image = PaintStatusRows(status, view, t, scale, fx, waiverName, stats, out var hits);
        return hits.Length == 0 ? image : new PanelImage(image.Content, image.Tab, image.Bolts) { StatsButtons = hits, Tips = image.Tips };
    }

    private static PanelImage PaintStatusRows(string status, PanelView view, OverlayTheme t, float scale, Effects fx, string? waiverName, StatsButtons stats, out RectangleF[] statsHits)
    {
        // Under the recap, unless the panel is locked: one button that shows the stats window, hides it while
        // it is open, or maximizes it while it is tucked into its tab; lit under the mouse, like the
        // window's Taller/Shorter.
        bool offer = stats.Offered && !view.Locked;
        var hits = new RectangleF[offer ? 1 : 0];
        statsHits = hits;

        // Fonts at this scale, and the panel's inner width.
        using var fonts = new Fonts(t, scale);
        float inner = InnerWidth(CompactWidth(t), t, scale);
        // Achievement notes: in the version label's size at the bottom (under the waiver's name too),
        // without the prompt, wrapping from the edge.
        var (main, notes) = AdviceText.SplitNotes(status);
        // The thanks line under the splash: small and dim, without the prompt.
        (main, string? thanks) = AdviceText.SplitThanks(main);
        status = AdviceText.ForDisplay(NormalizeEllipsis(main));
        if (status == PanelViewLock.GodStatus) return Compose([GodRow(t, scale)], view, CompactWidth(t), t, scale, titleBar: false); // only GOD: no name, version or buttons

        var rows = new List<Row>();
        // No hopping dots: plain paragraphs, with any small tables after blank lines.
        if (!HasWaitingDots(status))
        {
            // Blocks after a blank line are small tables: a heading with a rule under it, then
            // "label value" lines, the values at the right.
            var blocks = status.Split("\n\n");
            // The recap's cheat mode line, if any, comes out of the first block: it goes under it.
            var firstLines = blocks[0].Split('\n');
            string? cheatLine = firstLines.FirstOrDefault(l => l.StartsWith(AdviceText.CheatCountMark));
            if (cheatLine != null) blocks[0] = string.Join("\n", firstLines.Where(l => l != cheatLine));
            // A luck flash in the stats table's luck colours: your Lucky green and glowing, the
            // dealer's Unlucky green, your Unlucky and the dealer's Lucky red.
            if (AdviceText.LuckFlash(status) is { } luck)
                rows.Add(LuckFlashRow(Shout(t, status), fonts.Body, luck.YourWay ? t.Good : t.Bad, luck.Glow, scale));
            else if (status == AdviceText.DropFullStop(StatusText.SuicideStatus))
                rows.Add(RedBracketRow(Shout(t, status), fonts.Body, t.Text));
            else
            {
                // The recap line wraps without the hang's nudge, so it and its cheat mode line below
                // read as one column; the lines before it keep the nudge.
                var lines = blocks[0].Split('\n');
                int recap = Array.FindIndex(lines, l => l.StartsWith(AdviceText.RecapLead, StringComparison.Ordinal));
                if (recap != 0) rows.Add(PromptParagraph(Shout(t, string.Join("\n", recap < 0 ? lines : lines[..recap])), fonts.Body, t.Text, inner));
                if (recap >= 0) rows.Add(PromptParagraph(Shout(t, string.Join("\n", lines[recap..])), fonts.Body, t.Text, inner, nudge: false));
            }
            // Part of the recap line above, not a sentence of its own: no prompt, smaller (10.5px to the
            // body's 14), in red, lined up with the text after the prompt.
            if (cheatLine != null)
            {
                float indent = t.Capitals ? MeasureWidth("> X", fonts.Body) - MeasureWidth("X", fonts.Body) : 0; // where the text after "> " starts
                rows.Add(new(fonts.Count.GetHeight(96f), (g, r) =>
                {
                    using var red = new SolidBrush(OverlayTheme.CheatRed);
                    Text(g, Caps(t, cheatLine[1..]), fonts.Count, red, new RectangleF(r.X + indent, r.Y, r.Width - indent, r.Height), OneLine);
                }));
            }
            foreach (var block in blocks.Skip(1))
            {
                var table = block.Split('\n');
                rows.Add(Spacer(8 * scale));
                rows.Add(PromptParagraph(Shout(t, table[0]), fonts.Body, t.Text, inner)); // like every prompt line: wraps under its text
                if (table.Length > 1) rows.Add(HeadingRule(t, scale));
                foreach (var line in table.Skip(1))
                {
                    // "Label value": the value goes on the right.
                    int cut = line.LastIndexOf(' ');
                    rows.Add(cut > 0 ? SplitRow(line[..cut], line[(cut + 1)..], fonts.Small, t.Dim, RecapCount(table[0], line[..cut], t)) : Paragraph(line, fonts.Small, t.Dim, inner));
                }
            }
        }
        else
        {
            // Wrapped by hand, line by line, so the dots can hop at the end of each line that ends in "...".
            var font = fonts.Body;
            foreach (string line in status.Split('\n'))
            {
                bool dots = EndsInDots(line);
                var wrapped = WrapLines(Shout(t, dots ? line[..^3] : line), font, inner - 4 * MeasureWidth(".", font));
                rows.AddRange(wrapped.SkipLast(dots ? 1 : 0).Select(l => StatusLineRow(l, font, t.Text, scale)));
                if (dots) rows.Add(HoppingDotsRow(wrapped[^1], font, t.Text, scale, fx));
            }
        }
        if (waiverName != null) { rows.Add(Spacer(8 * scale)); rows.Add(WaiverRow(waiverName, t, scale, fx)); }
        // The thanks line and the notes, then the stats button.
        if (thanks != null) { rows.Add(Spacer(12 * scale)); rows.Add(ThanksRow(thanks, fonts.Tiny, t, fx)); }
        if (view.ShellsSeen) rows.AddRange(ShellsSeenRows(fonts, t, scale));
        rows.AddRange(NoteRows(notes, fonts, t, scale, inner));
        if (offer)
        {
            rows.Add(Spacer(12 * scale));
            rows.Add(PanelButtonRow(stats.Open ? AdviceText.HideStatsLabel : stats.Minimized ? AdviceText.MaximizeStatsLabel : AdviceText.ShowStatsLabel, stats.Hovered, hits, 0, t, scale));
        }
        return Compose(rows, view, CompactWidth(t), t, scale);
    }

    /// <summary>
    /// A button on its own line, centred and drawn like the pop-ups' buttons: filled while
    /// <paramref name="lit"/>. Its place on the bitmap goes into <paramref name="hits"/> at <paramref name="index"/>.
    /// </summary>
    private static Row PanelButtonRow(string label, bool lit, RectangleF[] hits, int index, OverlayTheme t, float scale) =>
        new(ButtonRow(scale), (g, r) =>
        {
            // The button's text, padded on both sides and centred in the row.
            using var font = t.FontAt(14, scale);
            string shown = Caps(t, label);
            float w = g.MeasureString(shown, font).Width + 24 * scale;
            hits[index] = OnPixels(new RectangleF(r.X + (r.Width - w) / 2, r.Y, w, r.Height));
            DrawButton(g, hits[index], shown, font, lit, t, scale, down: 1 * scale); // 1px down: VT323 sits high in its line
        });

    /// <summary>
    /// A rounded button like the title bar's: filled with the text colour while <paramref name="lit"/>,
    /// dark otherwise, its label centred in it, <paramref name="down"/> pixels lower.
    /// </summary>
    private static void DrawButton(Graphics g, RectangleF r, string label, Font font, bool lit, OverlayTheme t, float scale, float down = 0)
    {
        using var path = Rounded(r, 3 * scale);
        using var fill = new SolidBrush(lit ? t.Text : t.ChargeOff);
        using var ink = new SolidBrush(lit ? t.Screen : t.Text);
        using var edge = new Pen(t.Dim, 1 * scale);
        g.FillPath(fill, path);
        g.DrawPath(edge, path);
        Text(g, label, font, ink, r with { Y = r.Y + down }, Centered);
    }

    /// <summary>
    /// One line of text with three dots after it that hop one after the other, then all rest. With
    /// <paramref name="glow"/> the text gets the headline's phosphor glow.
    /// </summary>
    private static Row HoppingDotsRow(string text, Font font, Color color, float scale, Effects fx, OverlayTheme? glow = null) =>
        new(font.GetHeight(96f) + (glow != null ? 2 * scale : 0), (g, r) =>
        {
            r.X += HangNudge(text, font); // a line wrapped from a prompt sits a little further in
            // The text, with or without the headline glow.
            using var brush = new SolidBrush(color);
            if (glow != null) GlowText(g, text, font, color, r, OneLine, glow, scale, bold: true);
            else
            {
                BloomSignature(g, text, font, color, r, OneLine, scale); // the splash's "by Møth", if it is on this line
                Text(g, text, font, brush, r, OneLine);
            }
            // Where the dots start, just after the text.
            float x = r.X + g.MeasureString(text, font, (int)r.Width, OneLine).Width - 3 * scale;
            float step = g.MeasureString(".", font).Width * 0.55f;
            float y = r.Y;
            if (fx.Live is { } live && !fx.Still)
            {
                var kept = live.Keep((Font)font.Clone());
                live.Add((lg, time) =>
                {
                    using var ink = new SolidBrush(color);
                    DrawHoppingDots(lg, kept, ink, x, step, y, scale, time);
                });
            }
            else DrawHoppingDots(g, font, brush, x, step, y, scale, fx.Time, fx.Still);
        });

    /// <summary>
    /// The three dots after a waiting line, at <paramref name="time"/> seconds: each hops in turn, a little
    /// after the one before it.
    /// </summary>
    private static void DrawHoppingDots(Graphics g, Font font, Brush brush, float x, float step, float y, float scale, double time, bool still = false)
    {
        for (int i = 0; i < 3; i++)
        {
            double phase = (time * 1.4 - i * 0.15) % 1.0;
            float hop = !still && phase is > 0 and < 0.3 ? (float)Math.Sin(phase / 0.3 * Math.PI) * 4 * scale : 0;
            Text(g, ".", font, brush, x + i * step, y - hop);
        }
    }

    // The thanks line under the splash: how long one brighten-and-dim takes, and how far toward the
    // text colour it brightens from the dim colour it rests at. No bloom: only Møth blooms.
    private const double ThanksPulseSeconds = 1.2;
    private const float ThanksPeak = 0.75f;

    /// <summary>
    /// The thanks line under the splash, in the version label's size and without the prompt. It
    /// brightens and dims over and over, never dimmer than <see cref="OverlayTheme.Dim"/>.
    /// </summary>
    private static Row ThanksRow(string text, Font font, OverlayTheme t, Effects fx) =>
        new(font.GetHeight(96f), (g, r) =>
        {
            if (fx.Live is { } live && !fx.Still)
            {
                var kept = live.Keep((Font)font.Clone());
                live.Add((lg, time) => DrawThanks(lg, text, kept, t, r, time));
            }
            else DrawThanks(g, text, font, t, r, fx.Time, fx.Still);
        });

    /// <summary>The thanks line at <paramref name="time"/> seconds into its pulse.</summary>
    private static void DrawThanks(Graphics g, string text, Font font, OverlayTheme t, RectangleF r, double time, bool still = false)
    {
        // 0 at the dim colour, 1 at the peak, back again each pulse.
        float k = (still ? 1f : (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * time / ThanksPulseSeconds))) * ThanksPeak; // still: lit
        using var brush = new SolidBrush(Blend(t.Dim, t.Text, k)); // both opaque: so is the blend
        Text(g, text, font, brush, r, OneLine);
    }

    /// <summary>One wrapped line of a status with waiting dots, like <see cref="TextRow"/>, with <see cref="BloomSignature"/> under it.</summary>
    private static Row StatusLineRow(string text, Font font, Color color, float scale) =>
        new(font.GetHeight(96f), (g, r) =>
        {
            r.X += HangNudge(text, font); // a line wrapped from a prompt sits a little further in
            BloomSignature(g, text, font, color, r, OneLine, scale);
            using var brush = new SolidBrush(color);
            Text(g, text, font, brush, r, OneLine);
        });

    // The maker's name in the splash ("Buckshot Advisor by Møth.", over "Loading..."), and how strong
    // its bloom is: the version check's soft rings, a little fainter, so the name catches the eye
    // without competing with the headline's glow. Same size as the rest of the line.
    private const string Signature = "Møth";
    private const float SignatureBloom = 0.72f;

    /// <summary>
    /// If <paramref name="line"/> has <see cref="Signature"/> in it (in any case), the soft bloom of
    /// <see cref="DrawBloomed"/> under just that word, before the line itself is drawn on top. The
    /// halo copies are the whole line, each clipped to the word's cell moved by the same offset, so
    /// the bloom matches where the line puts the word and nothing around it glows.
    /// </summary>
    private static void BloomSignature(Graphics g, string line, Font font, Color color, RectangleF r, StringFormat format, float scale)
    {
        int at = line.IndexOf(Signature, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return;
        var word = WordCell(g, line, at, Signature.Length, font, r, format); // where the line puts the word
        if (word.IsEmpty) return; // cut off with "...": nothing to bloom
        BloomWord(g, line, font, color, r, format, word, scale, SignatureBloom);
    }

    /// <summary>
    /// The soft bloom of <see cref="DrawBloomed"/> (rings <paramref name="spread"/> times their radius,
    /// at <paramref name="strength"/>) under just <paramref name="word"/> of <paramref name="line"/>, drawn
    /// in <paramref name="r"/>: eight copies of the whole line around it for each ring, each clipped to
    /// the word's cell moved by the same offset. The clip is put back after.
    /// </summary>
    private static void BloomWord(Graphics g, string line, Font font, Color color, RectangleF r, StringFormat format, RectangleF word, float spread, float strength)
    {
        var saved = g.Save();
        foreach (var (radius, alpha) in BloomRings)
        {
            using var halo = new SolidBrush(Color.FromArgb((int)Math.Round(alpha * strength), color));
            for (int k = 0; k < 8; k++)
            {
                double a = k * Math.PI / 4;
                float dx = (float)(Math.Cos(a) * radius * spread), dy = (float)(Math.Sin(a) * radius * spread);
                // Back to the panel's own clip, then narrowed to the moved word.
                g.Restore(saved);
                saved = g.Save();
                g.IntersectClip(new RectangleF(word.X + dx, word.Y + dy, word.Width, word.Height));
                g.DrawString(line, font, halo, new RectangleF(r.X + dx, r.Y + dy, r.Width, r.Height), format);
            }
        }
        g.Restore(saved);
    }

    /// <summary>A typed ellipsis character counts as three dots.</summary>
    private static string NormalizeEllipsis(string status) => status.Replace("…", "...");

    /// <summary>A line that ends in "..." after some words: it gets the hopping dots.</summary>
    private static bool EndsInDots(string line) => line.EndsWith("...", StringComparison.Ordinal) && line.Length > 3;

    /// <summary>Seconds for the next waiver slot's line to go from bright to dull and back.</summary>
    public const double WaiverPulseSeconds = 1.2;

    /// <summary><paramref name="from"/> at 0, <paramref name="to"/> at 1.</summary>
    internal static Color Blend(Color from, Color to, float amount) => Color.FromArgb(
        (int)(from.A + (to.A - from.A) * amount), (int)(from.R + (to.R - from.R) * amount),
        (int)(from.G + (to.G - from.G) * amount), (int)(from.B + (to.B - from.B) * amount));

    /// <summary>
    /// The waiver's name slots (<see cref="AdviceText.WaiverNameSlots"/>), filled with the letters
    /// typed in the game so far in a typewriter face, like the waiver's own print. The next slot to
    /// fill has a bright underline, like the machine's marker.
    /// </summary>
    private static Row WaiverRow(string name, OverlayTheme t, float scale, Effects fx)
    {
        // Slot width, gap between slots, and underline thickness.
        float cell = 24 * scale, gap = 6 * scale, line = 2 * scale;
        float letterH = 26 * scale, h = letterH + line + 4 * scale;
        // The typed letters padded with spaces, and the next empty slot.
        string slots = AdviceText.WaiverSlots(name);
        int next = slots.TrimEnd().Length;
        return new(h, (g, r) =>
        {
            using var font = TypewriterFont(22 * scale);
            using var ink = new SolidBrush(t.Text);
            using var empty = new SolidBrush(t.ChargeOff);
            using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Far };
            // Each slot: its letter (if typed) and an underline.
            for (int i = 0; i < slots.Length; i++)
            {
                float x = r.X + i * (cell + gap);
                if (slots[i] != ' ')
                    Text(g, slots[i].ToString(), font, ink, new RectangleF(x - gap / 2, r.Y, cell + gap, letterH), center);
                var underline = new RectangleF(x, r.Y + letterH + 1 * scale, cell, line);
                // The next slot's line pulses between bright and dull; the window moves it each frame while the waiver is up.
                if (i != next) g.FillRectangle(slots[i] != ' ' ? ink : empty, underline);
                else if (fx.Live is { } live && !fx.Still) live.Add((lg, time) => DrawWaiverMarker(lg, underline, t, time));
                else DrawWaiverMarker(g, underline, t, fx.Time, fx.Still);
            }
        });
    }

    /// <summary>The next waiver slot's underline at <paramref name="time"/> seconds into its pulse.</summary>
    private static void DrawWaiverMarker(Graphics g, RectangleF underline, OverlayTheme t, double time, bool still = false)
    {
        float pulse = still ? 1f : (float)(0.5 + 0.5 * Math.Cos(2 * Math.PI * time / WaiverPulseSeconds)); // still: bright
        using var marker = new SolidBrush(Blend(t.ChargeOff, t.Text, pulse));
        g.FillRectangle(marker, underline);
    }

    /// <summary>Courier New, or Consolas, for the waiver's letters only; the rest keeps the theme's font.</summary>
    private static Font TypewriterFont(float px)
    {
        // Use the first typewriter font installed.
        foreach (string family in TypewriterFamilies)
        {
            var font = new Font(family, px, FontStyle.Bold, GraphicsUnit.Pixel);
            if (font.Name == family) return font;
            font.Dispose();
        }
        // Neither is installed: any monospace font.
        return new Font(FontFamily.GenericMonospace, px, FontStyle.Bold, GraphicsUnit.Pixel);
    }

    private static readonly string[] TypewriterFamilies = ["Courier New", "Consolas"];

    private static float MeasureWidth(string text, Font font)
    {
        // Measure on a scratch drawing surface.
        using var measure = Measurer();
        return measure.MeasureString(text, font).Width;
    }

    /// <summary>
    /// Greedy word wrap: as many words per line as fit in <paramref name="width"/>. A line that
    /// starts with the "> " prompt hangs: what wraps from it starts under its first letter (VT323 is
    /// monospaced, so two spaces stand in for the prompt), and is drawn <see cref="HangNudge"/> further in.
    /// </summary>
    private static List<string> WrapLines(string text, Font font, float width)
    {
        var lines = new List<string>();
        foreach (string paragraph in text.Split('\n')) // a status may set its own line breaks
        {
            string hang = paragraph.StartsWith("> ", StringComparison.Ordinal) ? "  " : "";
            string line = "";
            // Add words while they fit; start a new line when the next doesn't, or at a WrapHere.
            foreach (string word in paragraph.Replace(AdviceText.WrapHere.ToString(), " " + AdviceText.WrapHere + " ").Split(' '))
            {
                if (word.Length == 1 && word[0] == AdviceText.WrapHere) { lines.Add(line); line = hang; continue; }
                string tryLine = line.Length == 0 || line == hang ? line + word : line + " " + word;
                if (line.Length > 0 && line != ">" && MeasureWidth(tryLine, font) > width) { lines.Add(line); line = hang + word; }
                else line = tryLine;
            }
            lines.Add(line);
        }
        return lines;
    }

    /// <summary>
    /// How much further in than the text above it a line wrapped from a prompt is drawn (see
    /// <see cref="WrapLines"/>): about a quarter of a letter, on a whole pixel, so it reads as the same line carried
    /// on. Nothing for any other line.
    /// </summary>
    private static float HangNudge(string line, Font font) =>
        line.StartsWith("  ", StringComparison.Ordinal) ? MathF.Round(MeasureWidth("X", font) / 4) : 0;

    private static string Shout(OverlayTheme t, string text) =>
        t.Capitals ? string.Join("\n", text.Split('\n').Select(line => "> " + line.ToUpperInvariant())) : text; // each line gets its prompt

    /// <summary>True when any line of a status ends in "..." and so gets the animated dots.</summary>
    public static bool HasWaitingDots(string status) =>
        NormalizeEllipsis(status).Split('\n').Any(EndsInDots);

    /// <summary>
    /// The info view: why each move gets its win chance (when the explanations had arrived as it
    /// opened, see <see cref="InfoReasons"/>), then what the numbers mean in general (<see cref="AdviceText.HowItWorks"/>).
    /// </summary>
    public static PanelImage PaintInfo(PanelView view, OverlayTheme t, float scale, IReadOnlyList<MoveExplanation>? why = null, bool optimized = false)
    {
        // Fonts at this scale, and the info view's inner width.
        using var fonts = new Fonts(t, scale);
        float inner = InnerWidth(InfoWidth, t, scale);
        var rows = new List<Row>();
        using var headingFont = t.FontAt(InfoHeadingSize, scale);
        void Heading(string text) => AddInfoHeading(rows, text, headingFont, t, scale);
        // The reasons, when they had arrived.
        if (why is { Count: > 0 })
        {
            Heading("Why these numbers");
            foreach (var e in why)
            {
                rows.Add(WrappedSplitRow(Caps(t, e.Move), e.WinPercent + " win", fonts.Small, t.Text, t.Text, inner, gap: 0)); // wraps: the exact % takes more room; its reasons right under it, like the labels below
                foreach (var line in e.Lines) rows.Add(Paragraph(line, fonts.Small, t.Dim, inner));
                rows.Add(Spacer(5 * scale));
            }
            rows.Add(Divider(t, scale));
        }
        // Then the general help, blind mode, and the hotkeys.
        Heading("How the numbers work");
        // Each point: what it explains as a label, the same size as the text but brighter, then the
        // explanation dim beneath it, so the list scans.
        using var labelFont = t.FontAt(InfoLabelSize, scale);
        var labelColor = InfoLabelColor(t);
        foreach (var (term, text) in AdviceText.HowItWorks) AddInfoPoint(rows, term, text, labelFont, fonts.Small, t, inner, scale);
        rows.Add(Divider(t, scale));
        Heading(view.Blind ? "Blind mode (on)" : "Blind mode (the eye)");
        foreach (var (term, text) in AdviceText.BlindMode(view.Blind))
        {
            if (term != null) rows.Add(TextRow(Caps(t, term), labelFont, labelColor)); // labelled like the points above
            rows.Add(Paragraph(text, fonts.Small, t.Dim, inner));
            rows.Add(Spacer((term != null ? 7 : 5) * scale));
        }
        rows.Add(Divider(t, scale));
        Heading("Hotkeys");
        RectangleF modeSwitch = default;
        var hotkeyLines = new List<(string Keys, RectangleF At)>();
        Row Clickable(string keys, Row row) => ClickableRow(row, scale, at => hotkeyLines.Add((keys, at)));
        foreach (var (keys, what) in AdviceText.Hotkeys)
        {
            string label = "- " + keys;
            var row = keys == AdviceText.ModeHotkey // the mode key shows which mode is on instead of its text
                ? ModeSwitchRow(label, optimized, fonts.Body, t, scale, at => modeSwitch = at)
                : HotkeyRow(label, what, fonts.Body, t);
            rows.Add(Clickable(keys, row)); // the mode key's switch stays its own button, see OverlayForm
        }
        rows.Add(Spacer(5 * scale));
        // The line is a button too, lit under the mouse like the hotkeys.
        rows.Add(BackBlock(fonts.Body, t, scale, lineUnder: t.HasFrame, at => hotkeyLines.Add((PanelImage.BackKey, at))));
        if (t.HasFrame)
        {
            // The easter egg's only clue, set apart at the very bottom.
            rows.Add(ItalicParagraph(AdviceText.ScrewsHint, fonts.Small, t.Dim, inner, centered: true));
        }
        var image = Compose(rows, view, InfoWidth, t, scale);
        image.ModeSwitch = modeSwitch; // known once the rows are drawn
        // Each hotkey reaches down to the next: rows can sit a pixel apart once on whole pixels. Not to the
        // line that goes back, which is on its own further down.
        for (int i = 0; i + 1 < AdviceText.Hotkeys.Count; i++)
            hotkeyLines[i] = hotkeyLines[i] with { At = RectangleF.FromLTRB(hotkeyLines[i].At.Left, hotkeyLines[i].At.Top, hotkeyLines[i].At.Right, hotkeyLines[i + 1].At.Top) };
        image.HotkeyLines = hotkeyLines;
        return image;
    }

    // The info views' sizes: a section's heading, and the label over each point.
    private const float InfoHeadingSize = 16, InfoLabelSize = 12;

    /// <summary>The labels in an info view: dimmer than the hotkeys, brighter than the text.</summary>
    private static Color InfoLabelColor(OverlayTheme t) => Blend(t.Dim, t.Text, 0.6f);

    /// <summary>A section's heading in an info view, a size up from the lines under it, over a dashed line as long as it is (very faint, or as
    /// bright as a <see cref="Divider"/> with <paramref name="bright"/>, which also gives the heading a faint bloom), then a little room.</summary>
    private static void AddInfoHeading(List<Row> rows, string text, Font font, OverlayTheme t, float scale, bool bright = false)
    {
        string caps = Caps(t, text);
        float h = font.GetHeight(96f), width = MeasureWidth(caps, font);
        rows.Add(new(h + 3 * scale, (g, r) =>
        {
            var at = new RectangleF(r.X, r.Y, r.Width, h);
            if (bright)
            {
                DrawBloomed(g, caps, font, t.Text, at, OneLine, scale, TitleBloom);
                DrawDashes(g, r.X, r.X + width, MathF.Round(r.Y + h), t.Dim, scale);
                return;
            }
            using (var brush = new SolidBrush(t.Text)) Text(g, caps, font, brush, at, OneLine);
            DrawDashedLine(g, r.X, r.X + width, MathF.Round(r.Y + h) + 0.5f, 55, scale); // the scroll fade's line
        }));
        rows.Add(Spacer(4 * scale));
    }

    /// <summary>A point in an info view: what it explains as a label, the explanation dim beneath it.</summary>
    private static void AddInfoPoint(List<Row> rows, string term, string text, Font labelFont, Font font, OverlayTheme t, float width, float scale)
    {
        rows.Add(TextRow(Caps(t, term), labelFont, InfoLabelColor(t)));
        rows.Add(Paragraph(text, font, t.Dim, width));
        rows.Add(Spacer(7 * scale));
    }

    /// <summary>
    /// A line that can be clicked, a little wider than its words; where it went goes to <paramref name="placed"/>.
    /// On whole pixels, top and bottom: next to each other, two lit lines meet with no gap and no overlap.
    /// </summary>
    private static Row ClickableRow(Row row, float scale, Action<RectangleF> placed) => row with
    {
        Draw = (g, r) =>
        {
            row.Draw(g, r);
            placed(RectangleF.FromLTRB(r.Left - 3 * scale, MathF.Round(r.Top), r.Right + 3 * scale, MathF.Round(r.Bottom)));
        },
    };

    /// <summary>
    /// An info view's "Press i again to go back" line, a button, with a dashed line over it and, with
    /// <paramref name="lineUnder"/>, one under it. The same as a <see cref="Divider"/> on either side of it, but
    /// laid out in whole pixels as one: the line under is the exact mirror of
    /// the one over, so the gaps look the same. The i stays lower case, the same letter as on the [i] button.
    /// Where the button went goes to <paramref name="placed"/>; it is drawn <paramref name="lit"/> or not.
    /// </summary>
    private static Row BackBlock(Font font, OverlayTheme t, float scale, bool lineUnder, Action<RectangleF> placed, bool lit = false)
    {
        var line = BackRow(Caps(t, "Press "), PanelImage.BackKey, Caps(t, " again to go back"), font, t.Text, MathF.Round(Ink("H", font).Top), scale);
        float thick = DashThick(scale), room = MathF.Round(8 * scale), into = MathF.Round((room - thick) / 2), height = MathF.Ceiling(line.Height);
        return new(room + height + (lineUnder ? room : 0), (g, r) =>
        {
            float top = MathF.Round(r.Y), bottom = top + 2 * room + height;
            var button = new RectangleF(r.X, top + room, r.Width, height);
            DrawDashes(g, r.X, r.Right, top + into, t.Dim, scale);
            if (lineUnder) DrawDashes(g, r.X, r.Right, bottom - into - thick, t.Dim, scale);
            line.Draw(g, button);
            var at = OnPixels(RectangleF.Inflate(button, 3 * scale, 0));
            if (lit) DrawHoverLift(g, at, 1, scale);
            placed(at);
        });
    }

    /// <summary>
    /// The minimized panel: a small tab that opens it again when clicked (all of it is the button).
    /// <paramref name="name"/> names what it opens: the advisor, or the stats window. In cheat mode
    /// the name has the title bar's red RIGGED stamp after it. <paramref name="hintUp"/> lifts
    /// "click to open" by that many pixels.
    /// </summary>
    public static PanelImage PaintTab(OverlayTheme t, float scale, string name = "Advisor", float hintUp = 0)
    {
        // Small padding inside the frame.
        float inset = t.HasFrame ? TabInset * scale : 0, pad = 6 * scale;
        using var font = t.FontAt(12, scale);
        string label = Caps(t, name), colon = ": ", hint = Caps(t, "click to open");
        using var measure = Measurer();
        // GenericTypographic for every part, so each lands right after the one before with no padding in between.
        float lead = measure.MeasureString("x", font).Width - measure.MeasureString("x", font, PointF.Empty, Typographic).Width;
        float labelW = measure.MeasureString(label, font, PointF.Empty, Typographic).Width;
        // Cheat mode: the stamp a small gap after the name, the colon right after the stamp.
        float tagAt = labelW + lead / 2 + 4 * scale; // the same gap as on the title bar
        float colonAt = t.IsRigged ? tagAt + RiggedTagWidth(measure, t, scale) + 2 * scale : labelW;
        float hintAt = colonAt + measure.MeasureString(colon, font, PointF.Empty, Typographic).Width;
        var hintSize = measure.MeasureString(hint, font);
        // Size the tab to fit its text.
        int width = (int)Math.Ceiling(lead / 2 + hintAt + hintSize.Width + 2 * (inset + pad));
        int height = (int)Math.Ceiling(hintSize.Height + 2 * (inset + pad));

        // Draw the name (and stamp) here; "click to open" pulses on top each frame.
        float x = inset + pad + lead / 2, y = inset + pad;
        var bmp = NewCanvas(width, height, out var g);
        using (g)
        using (var brush = new SolidBrush(t.Text))
        {
            Text(g, label, font, brush, x, y, Typographic);
            if (t.IsRigged) DrawRiggedTag(g, t, x + tagAt, y, scale);
            Text(g, colon, font, brush, x + colonAt, y, Typographic);
        }
        return new PanelImage(bmp, tab: true) { Hint = new TabHint(hint, new PointF(x + hintAt, y - hintUp * scale), font.Size) };
    }

    /// <summary>
    /// Where a button sits on a bitmap of <paramref name="bitmapWidth"/> pixels, so the window can
    /// tell what was clicked. Same numbers <see cref="Compose"/> draws with.
    /// </summary>
    public static RectangleF ButtonRect(PanelButton button, int bitmapWidth, OverlayTheme t, float scale)
    {
        // Buttons sit in a row in the top right, inside the frame.
        float inset = t.HasFrame ? FrameInset * scale : 0, pad = Padding * scale, size = MathF.Round(ButtonSize * scale); // whole pixels: every edge alike
        float right = bitmapWidth - inset - pad, top = inset + pad;
        // Position from the right: minimize, expand, blind, mute, then info.
        int fromRight = button switch { PanelButton.Minimize => 0, PanelButton.Expand => 1, PanelButton.Blind => 2, PanelButton.Mute => 3, _ => 4 };
        float gap = ButtonGap * scale;
        // [i] stands apart on the left: a gap, the divider line, a gap, then the others.
        float apart = button == PanelButton.Info ? (2 * DividerGap + DividerWidth) * scale - gap : 0;
        return new RectangleF(MathF.Round(right - size - fromRight * (size + gap) - apart), MathF.Round(top), size, size);
    }

    private const float ButtonGap = 5, DividerWidth = 1, DividerGap = 4;

    /// <summary>The thin line between [i] and the other buttons, a gap from each.</summary>
    private static void DrawButtonDivider(Graphics g, int width, OverlayTheme t, float scale)
    {
        var info = ButtonRect(PanelButton.Info, width, t, scale);
        float x = info.Right + DividerGap * scale + DividerWidth * scale / 2;
        using var pen = new Pen(Color.FromArgb(150, t.Dim), DividerWidth * scale);
        g.DrawLine(pen, x, info.Top + 1 * scale, x, info.Bottom - 1 * scale);
    }

    // ---- rows ----

    private static Row Spacer(float height) => new(height, (_, _) => { });

    /// <summary>
    /// The line that says which key goes back, in the middle of its row, both ways, by its ink:
    /// <paramref name="gap"/> clear above and below the letters. The words are a little dimmer than
    /// <paramref name="key"/> and have a soft bloom; the key has none, so it stays sharp.
    /// </summary>
    private static Row BackRow(string before, string key, string after, Font font, Color color, float gap, float scale)
    {
        string text = before + key + after;
        var ink = Ink(text, font);
        return new(ink.Height + 2 * gap, (g, r) =>
        {
            float x = r.X + (r.Width - ink.Width) / 2 - ink.Left;
            float y = MathF.Round(r.Y + gap - ink.Top); // whole pixels, so the letters land where Ink measured them
            var box = new RectangleF(x, y, ink.Right + 4 * gap, ink.Bottom + 2 * gap);
            var cell = WordCell(g, text, before.Length, key.Length, font, box, Typographic);
            BloomWord(g, text, font, color, box, Typographic, RectangleF.FromLTRB(box.Left, box.Top, cell.Left, box.Bottom), scale, BackLineBloom);
            BloomWord(g, text, font, color, box, Typographic, RectangleF.FromLTRB(cell.Right, box.Top, box.Right, box.Bottom), scale, BackLineBloom);
            DrawParts(g, text, font, color, box, Typographic, (0, BackLineAlpha), (before.Length, 255), (before.Length + key.Length, BackLineAlpha));
        });
    }

    // The go-back line's words: their brightness against the key's 255, and their bloom against the version's check mark.
    private const int BackLineAlpha = 230;
    private const float BackLineBloom = 0.4f;
    private const float TitleBloom = BackLineBloom / 2; // an info page's title: half of that

    /// <summary>A hotkey's line: its keys on the left, what it does dim on the right.</summary>
    private static Row HotkeyRow(string keys, string what, Font font, OverlayTheme t) =>
        new(font.GetHeight(96f), (g, r) =>
        {
            using var dim = new SolidBrush(t.Dim);
            Text(g, what, font, dim, r, RightLine);
            DrawKeys(g, keys, font, t, r);
        });

    // A hotkey's brightness against the headings' 255: its text, the part from the l of Ctrl on, and its letter.
    // VT323's thin "Ctr" looks duller than the "l+Alt+" after it, so that is a bit dimmer to even them out.
    private const int KeysAlpha = 179, KeysMiddleAlpha = 166, KeyLetterAlpha = 242;

    /// <summary>A hotkey ("- Ctrl+Alt+P") with its letter brighter than the rest.</summary>
    private static void DrawKeys(Graphics g, string keys, Font font, OverlayTheme t, RectangleF r) =>
        DrawParts(g, keys, font, t.Text, r, OneLine, (0, KeysAlpha), (keys.IndexOf('+') - 1, KeysMiddleAlpha), (keys.Length - 1, KeyLetterAlpha));

    /// <summary>
    /// A line in parts of their own brightness, each given by where it starts: the whole line drawn once for
    /// each part, clipped to it, so the letters stay where they are in one piece.
    /// </summary>
    private static void DrawParts(Graphics g, string line, Font font, Color color, RectangleF r, StringFormat format, params (int At, int Alpha)[] parts)
    {
        // Measured in a taller box: a row is lower than VT323's whole line, and GDI+ can leave out a line that doesn't fit.
        var room = new RectangleF(r.X, r.Y, r.Width, 3 * r.Height);
        for (int i = 0; i < parts.Length; i++)
        {
            // From this part's first letter to the next one's; the first and last also take what is outside the letters.
            float left = i == 0 ? r.Left - r.Height : WordCell(g, line, parts[i].At, 1, font, room, format).Left;
            float right = i + 1 == parts.Length ? r.Right + r.Height : WordCell(g, line, parts[i + 1].At, 1, font, room, format).Left;
            using var brush = new SolidBrush(Color.FromArgb(parts[i].Alpha, color));
            var saved = g.Save();
            g.IntersectClip(RectangleF.FromLTRB(left, r.Top - r.Height, right, r.Bottom + r.Height));
            Text(g, line, font, brush, r, format);
            g.Restore(saved);
        }
    }

    /// <summary>Where <paramref name="line"/>, drawn in <paramref name="r"/>, puts the characters from <paramref name="at"/>.</summary>
    private static RectangleF WordCell(Graphics g, string line, int at, int length, Font font, RectangleF r, StringFormat format)
    {
        using var measure = (StringFormat)format.Clone();
        measure.SetMeasurableCharacterRanges([new CharacterRange(at, length)]);
        var regions = g.MeasureCharacterRanges(line, font, r, measure);
        var cell = regions[0].GetBounds(g);
        foreach (var region in regions) region.Dispose();
        return cell;
    }

    /// <summary>
    /// The mode hotkey's line: the keys on the left, and on the right one small switch with the two
    /// modes side by side, the one that's on lit like a lit button. Painted with the rest of the info
    /// view, which paints again when the mode changes, so it never moves on its own. Where the switch
    /// went goes to <paramref name="placed"/>: it can be clicked.
    /// </summary>
    private static Row ModeSwitchRow(string keys, bool optimized, Font font, OverlayTheme t, float scale, Action<RectangleF> placed) =>
        new(font.GetHeight(96f), (g, r) =>
        {
            DrawKeys(g, keys, font, t, r);
            using var small = t.FontAt(13, scale);
            string[] names = [Caps(t, AdviceText.OriginalMode), Caps(t, AdviceText.OptimizedMode)];
            var inks = names.Select(n => Ink(n, small)).ToArray();
            // Each half fits its word with a little room either side; the switch sits at the right edge, centred on
            // the line and 1px lower, so it lines up with the keys' letters (VT323 sits high in its line).
            float pad = 5 * scale, height = MathF.Min(r.Height - 2 * scale, Ink("H", small).Height + 7 * scale);
            float[] widths = [inks[0].Width + 2 * pad, inks[1].Width + 2 * pad];
            var whole = new RectangleF(r.Right - widths[0] - widths[1], r.Y + (r.Height - height) / 2 + 1 * scale, widths[0] + widths[1], height);
            placed(whole);
            int on = optimized ? 1 : 0;
            var lit = new RectangleF(whole.X + (on == 1 ? widths[0] : 0), whole.Y, widths[on], height);
            using var off = new SolidBrush(t.ChargeOff);
            using var bright = new SolidBrush(t.Text);
            using var edge = new Pen(Color.FromArgb(150, t.Dim), 1 * scale);
            using var wholePath = Rounded(whole, 3 * scale);
            g.FillPath(off, wholePath);
            using (var path = Rounded(lit, 3 * scale)) g.FillPath(bright, path);
            g.DrawPath(edge, wholePath);
            // The words: dark on the lit half, dim on the other, centred on the switch's middle by their ink.
            using var dark = new SolidBrush(t.Screen);
            using var dim = new SolidBrush(t.Dim);
            float middle = whole.Y + height / 2, x = whole.X;
            for (int i = 0; i < 2; i++)
            {
                Text(g, names[i], small, i == on ? dark : dim, x + pad - inks[i].Left, MathF.Round(middle - (inks[i].Top + inks[i].Height / 2)), Typographic);
                x += widths[i];
            }
        });

    /// <summary>Text on the left and on the right of one line, e.g. a move and its win chance.</summary>
    private static Row SplitRow(string left, string right, Font font, Color leftColor, Color rightColor) =>
        new(font.GetHeight(96f), (g, r) =>
        {
            // Draw the right part first, then the left part in the room that's left.
            using var lb = new SolidBrush(leftColor);
            using var rb = new SolidBrush(rightColor);
            float rw = g.MeasureString(right, font).Width;
            Text(g, right, font, rb, r, RightLine);
            Text(g, left, font, lb, new RectangleF(r.X, r.Y, r.Width - rw - 4, r.Height), OneLine);
        });

    /// <summary>
    /// A recap count's colour, zeros too: your Lucky and the dealer's Unlucky green, your Unlucky
    /// and the dealer's Lucky red; any other count in the text colour.
    /// </summary>
    private static Color RecapCount(string heading, string label, OverlayTheme t) => (heading, label) switch
    {
        ("You", "Lucky") or ("Dealer", "Unlucky") => t.Good,
        ("You", "Unlucky") or ("Dealer", "Lucky") => t.Bad,
        _ => t.Text,
    };

    // A luck flash line, glowing when it's your lucky shot.
    private static Row LuckFlashRow(string text, Font font, Color color, bool glow, float scale) =>
        new(font.GetHeight(96f), (g, r) =>
        {
            if (glow) DrawBloomed(g, text, font, color, r, OneLine, scale);
            else { using var ink = new SolidBrush(color); Text(g, text, font, ink, r, OneLine); }
        });

    /// <summary>One line whose words in brackets, at its end, are red in every theme.</summary>
    private static Row RedBracketRow(string text, Font font, Color color) =>
        new(font.GetHeight(96f), (g, r) =>
        {
            int cut = text.IndexOf('(');
            using var ink = new SolidBrush(color);
            using var red = new SolidBrush(OverlayTheme.CheatRed);
            float before = MeasureWidth(text[..cut] + "X", font) - MeasureWidth("X", font); // where the bracket starts
            Text(g, text[..(cut - 1)], font, ink, r, OneLine);
            Text(g, text[cut..], font, red, new RectangleF(r.X + before, r.Y, r.Width - before, r.Height), OneLine);
        });

    /// <summary>A thin rule under a small table's heading (the recap's You and Dealer), so its lines read as one group.</summary>
    private static Row HeadingRule(OverlayTheme t, float scale) => new(5 * scale, (g, r) =>
    {
        using var pen = new Pen(Color.FromArgb(120, t.Dim), 1 * scale);
        float y = r.Y + 2 * scale;
        g.DrawLine(pen, r.X, y, r.Right, y);
    });

    /// <summary>Like <see cref="SplitRow"/>, but the left text wraps onto more lines instead of being cut off.</summary>
    private static Row WrappedSplitRow(string left, string right, Font font, Color leftColor, Color rightColor, float width, float gap = 0.45f)
    {
        using var measure = Measurer();
        // Room left for the left text once the right text is measured.
        float rw = measure.MeasureString(right, font).Width;
        float leftWidth = Math.Max(1, width - rw - 4);
        // As tall as the lines the move wraps onto: the measured height can run a little past them,
        // which pushed the % below their middle.
        measure.MeasureString(Blanked(left), font, new SizeF((int)leftWidth, 10_000), Wrapped, out _, out int lines);
        float textH = Math.Max(1, lines) * font.GetHeight(96f);
        // Space after each entry (a share of a line), so every % plainly belongs to its move.
        return new(textH + font.GetHeight(96f) * gap, (g, r) =>
        {
            using var lb = new SolidBrush(leftColor);
            using var rb = new SolidBrush(rightColor);
            // The right text centred on the left text's lines, on a whole pixel; the left text wrapped.
            float line = font.GetHeight(96f);
            Text(g, right, font, rb, new RectangleF(r.X, r.Y + MathF.Round((textH - line) / 2), r.Width, line), RightLine);
            DrawWrappedOnPixels(g, left, font, lb, new RectangleF(r.X, r.Y, leftWidth, r.Height)); // the gap under it too, so nothing is clipped
        });
    }

    /// <summary>A wrapped paragraph, as tall as it needs.</summary>
    private static Row Paragraph(string text, Font font, Color color, float width) =>
        new(WrappedHeight(text, font, width), (g, r) =>
        {
            using var brush = new SolidBrush(color);
            DrawWrappedOnPixels(g, text, font, brush, r);
        });

    /// <summary>
    /// A wrapped paragraph exactly as tall as the lines <see cref="DrawWrappedOnPixels"/> puts it on, so the
    /// gap under it is always the same.
    /// </summary>
    private static Row DrawnParagraph(string text, Font font, Color color, float width)
    {
        using var measure = Measurer();
        int lines = DrawWrappedOnPixels(measure, text, font, null, new RectangleF(0, 0, width, float.MaxValue));
        return new(lines * font.GetHeight(96f), (g, r) =>
        {
            using var brush = new SolidBrush(color);
            DrawWrappedOnPixels(g, text, font, brush, r with { Width = width });
        });
    }

    /// <summary>How tall <paramref name="text"/> is wrapped as <see cref="Wrapped"/> in <paramref name="width"/>.</summary>
    private static float WrappedHeight(string text, Font font, float width)
    {
        using var measure = Measurer();
        return measure.MeasureString(Blanked(text), font, (int)width, Wrapped).Height; // as drawn: an arrow borrowed from another font would make the line taller
    }

    // ---- crisp text ----
    //
    // VT323 is a pixel font: a line of it is sharp only when its strokes land on whole pixels, which
    // depends on where its top is, to the fraction. The panel draws with PixelOffsetMode.HighQuality
    // (shapes on whole pixels come out crisp), and there text is crisp with its top half a pixel past
    // a whole one; on a whole pixel, or anywhere else, each stroke smears over two rows. Rows stack
    // in fractions, so some lines landed well and some didn't. Every line of text is drawn through
    // these: moved up or down by at most half a pixel to where it comes out sharp. Across, it doesn't
    // matter (each letter's advance is a fraction anyway).

    /// <summary>The nearest top for a line of text, on <paramref name="g"/> as it is set up, where it comes out sharp.</summary>
    private static float CrispY(Graphics g, float y)
    {
        // Where it lands on the bitmap: the drawing may be moved (not scaled or sheared: then leave it).
        float offset = 0;
        using (var m = g.Transform)
        {
            var e = m.Elements;
            if (e[0] != 1 || e[1] != 0 || e[2] != 0 || e[3] != 1) return y;
            offset = e[5];
        }
        bool half = g.PixelOffsetMode is PixelOffsetMode.HighQuality or PixelOffsetMode.Half;
        float at = y + offset;
        return (half ? MathF.Floor(at) + 0.5f : MathF.Round(at)) - offset;
    }

    // Draws a line of text on the pixel grid (see CrispY), with VT323's tilde and the arrow drawn by hand where they're needed.
    private static void Text(Graphics g, string s, Font font, Brush brush, float x, float y, StringFormat? format = null)
    {
        y = CrispY(g, y);
        if (HasHandDrawn(s, format)) { g.DrawString(Blanked(s), font, brush, x, y, format); DrawHandDrawn(g, s, font, brush, x, y, format); }
        else g.DrawString(s, font, brush, x, y, format);
    }

    // VT323's "~" is a small squiggle up high that doesn't read as a tilde, and it has no "→" at all
    // (GDI+ borrows another font's, blurred and off the line). In left-aligned text both are drawn by
    // hand instead, in their own slot: the font is monospaced, so a space in its place keeps every
    // other letter where it was.
    private static bool HasHandDrawn(string s, StringFormat? format) =>
        s.AsSpan().IndexOfAny('~', '→') >= 0 && (format?.Alignment ?? StringAlignment.Near) == StringAlignment.Near;

    // The line with each hand-drawn character's slot left empty (a no-break space, so a wrap never lands there).
    private static string Blanked(string s) => s.Replace('~', ' ').Replace('→', '\u00A0');

    /// <summary>
    /// A plain tilde (the wave most fonts draw) in each "~"'s slot of <paramref name="s"/>, and an arrow in
    /// each "→"'s, drawn at (<paramref name="x"/>, <paramref name="y"/>) with <paramref name="format"/>. In the
    /// font's own style: whole-pixel blocks, each row as thick as the letters' strokes, centred in the
    /// letter's slot and on the middle of the small letters.
    /// </summary>
    private static void DrawHandDrawn(Graphics g, string s, Font font, Brush brush, float x, float y, StringFormat? format)
    {
        var small = Ink("x", font);
        int row = Math.Max(1, (int)(font.Size / 14)); // a stroke's thickness: 1px at the panel's sizes, more for big text
        // Each slot where GDI+ lays it out in the blanked line: adding up advances drifts a pixel or more
        // over a long line, enough to land a slot early.
        string blanked = Blanked(s);
        using var measure = (StringFormat)(format ?? StringFormat.GenericDefault).Clone();
        var layout = new RectangleF(x, y, 100_000, 100_000);
        for (int i = s.AsSpan().IndexOfAny('~', '→'); i >= 0; i = s.IndexOfAny(['~', '→'], i + 1))
        {
            measure.SetMeasurableCharacterRanges([new CharacterRange(i, 1)]);
            var regions = g.MeasureCharacterRanges(blanked, font, layout, measure);
            var slot = regions[0].GetBounds(g);
            foreach (var region in regions) region.Dispose();
            int advance = Math.Max(5, (int)MathF.Round(slot.Width));
            string[] shape = s[i] == '~' ? Tilde(advance) : Arrow(advance);
            int width = shape[0].Length;
            int left = (int)MathF.Round(slot.X + (slot.Width - width) / 2);
            int y0 = (int)MathF.Round(y + small.Top + small.Height / 2f - shape.Length * row / 2f);
            for (int r = 0; r < shape.Length; r++)
                for (int c = 0; c < width; c++)
                    if (shape[r][c] == 'X') g.FillRectangle(brush, left + c, y0 + r * row, 1, row);
        }
    }

    // The wave, top row then bottom row, turned half round it reads the same: up from the left, down, up to the right.
    private static string[] Tilde(int advance) => advance >= 8 ? [".XXX...X", "X...XXX."] : [".XX..X", "X..XX."];

    // The arrow, as wide as a letter (its slot less a pixel between letters): the shaft on the middle row,
    // the head's two strokes meeting at its tip.
    private static string[] Arrow(int advance)
    {
        int w = advance - 1, half = w >= 6 ? 2 : 1;
        var rows = new string[2 * half + 1];
        for (int r = 0; r < rows.Length; r++)
        {
            int k = Math.Abs(r - half);
            rows[r] = k == 0 ? new string('X', w) : new string('.', w - 1 - k) + "X" + new string('.', k);
        }
        return rows;
    }

    /// <summary>The padding <paramref name="format"/> puts before a line's first letter: none when typographic.</summary>
    private static float SidePad(Graphics g, Font font, StringFormat format) =>
        (g.MeasureString("I", font, PointF.Empty, format).Width - g.MeasureString("I", font, PointF.Empty, Typographic).Width) / 2;

    /// <summary>
    /// In a box: the box moved so the line(s) GDI+ places in it (top, middle or bottom, per
    /// <paramref name="format"/>) land sharp.
    /// </summary>
    private static void Text(Graphics g, string s, Font font, Brush brush, RectangleF box, StringFormat? format = null)
    {
        var align = format?.LineAlignment ?? StringAlignment.Near;
        float top = box.Y;
        if (align != StringAlignment.Near)
        {
            float h = g.MeasureString(s, font, box.Size, format).Height;
            top = align == StringAlignment.Center ? box.Y + (box.Height - h) / 2 : box.Bottom - h;
        }
        box.Offset(0, CrispY(g, top) - top);
        if (HasHandDrawn(s, format) && align == StringAlignment.Near)
        {
            g.DrawString(Blanked(s), font, brush, box, format);
            DrawHandDrawn(g, s, font, brush, box.X, box.Y, format);
        }
        else g.DrawString(s, font, brush, box, format);
    }

    // For finding where GDI+ breaks a wrapped line: Wrapped's breaks, no ellipsis, whole lines only.
    private static readonly StringFormat FirstLine = new(StringFormatFlags.LineLimit) { Trimming = StringTrimming.None };

    /// <summary>
    /// Text wrapped as <see cref="Wrapped"/> wraps it, the same breaks, but each line on a whole pixel.
    /// A font's line height is a fraction of a pixel, so in one wrapped DrawString each line starts a
    /// little further off the grid than the last: some land on a pixel and are crisp, the ones that
    /// land on a half are smeared over two. Here every line starts where it would, rounded.
    /// Returns how many lines it took; without a <paramref name="brush"/> it only counts them.
    /// </summary>
    private static int DrawWrappedOnPixels(Graphics g, string text, Font font, Brush? brush, RectangleF r)
    {
        float line = font.GetHeight(96f);
        string rest = text;
        int i = 0;
        for (; rest.Length > 0; i++)
        {
            // How much of the rest GDI+ puts on its first line, in this width.
            g.MeasureString(Blanked(rest), font, new SizeF(r.Width, line * 1.5f), FirstLine, out int fitted, out _); // as drawn (see Blanked)
            if (fitted <= 0) fitted = rest.Length; // nothing fits: draw it anyway, as DrawString would
            string taken = rest[..fitted], shown = taken.TrimEnd(' ', '\r', '\n');
            float y = r.Y + MathF.Round(i * line);
            if (y > r.Bottom) break; // past the row, where DrawString would have stopped too
            if (brush != null) Text(g, shown, font, brush, new RectangleF(r.X, y, r.Width, line), OneLine);
            rest = rest[fitted..].TrimStart(' ');
            // A line ended by a line break: the break belongs to it, unless GDI+ left it for the next.
            if (!taken.EndsWith('\n')) { if (rest.StartsWith("\r\n")) rest = rest[2..]; else if (rest.StartsWith('\n')) rest = rest[1..]; }
        }
        return i;
    }

    /// <summary>
    /// Achievement notes in the version label's size, without the prompt, wrapping from the edge,
    /// the Steam tag after its arrow. Nothing when there are none.
    /// </summary>
    private static IEnumerable<Row> NoteRows(IReadOnlyList<string> notes, Fonts fonts, OverlayTheme t, float scale, float inner)
    {
        // No notes: nothing at all, not even the gap.
        if (notes.Count == 0) yield break;
        // A little room above them, then each sentence, the tag last.
        yield return Spacer(6 * scale);
        for (int i = 0; i < notes.Count; i++)
        {
            // The arrow's line starts at the first sentence's dash and runs through the others' to the tag.
            bool first = i == 0 || AdviceText.IsSteamTag(notes[i - 1]);
            yield return AdviceText.IsSteamTag(notes[i])
                ? TaggedRow(notes[i], fonts.Tiny, t.Dim, scale)
                : HintRow(AdviceText.ForDisplay(notes[i]), fonts.Tiny, t.Dim, scale, inner, first);
        }
    }

    /// <summary>
    /// Where a note's marks go: one space in from the edge (the width of "x x" beyond "xx"), and
    /// where its text starts, past the dash or the arrow.
    /// </summary>
    private static (float Indent, float Text) NoteColumns(Font font, float scale)
    {
        float indent = MeasureWidth("x x", font) - MeasureWidth("xx", font);
        return (indent, indent + 8 * scale + 1 * scale);
    }

    /// <summary>
    /// The marks of a note, on whole pixels (a line between two pixels smears over both and looks a
    /// pixel wider): the line width, the dash's left end and length, and the arrow's line, down
    /// the middle of the dashes.
    /// </summary>
    private static (int W, int Dash, int DashLength, int Line) NoteMarks(RectangleF r, float indent, float scale)
    {
        int w = Math.Max(1, (int)MathF.Round(scale));
        int dash = (int)MathF.Round(r.X + indent), length = (int)MathF.Round(5 * scale);
        return (w, dash, length, dash + (length - w) / 2);
    }

    /// <summary>
    /// One achievement sentence: a dash, then the text, wrapped in its own column so the dash stands
    /// alone at the left. The arrow's line runs down the middle of the dash, from the first
    /// sentence's on, past every wrapped line to the tag.
    /// </summary>
    private static Row HintRow(string text, Font font, Color color, float scale, float inner, bool first)
    {
        var (indent, left) = NoteColumns(font, scale);
        // Wrap the sentence in the column right of the dash.
        var lines = WrapLines(text, font, inner - left - 12 * scale); // room to spare: small text can draw wider than it measures
        float line = font.GetHeight(96f);
        return new(line * lines.Count, (g, r) =>
        {
            using var brush = new SolidBrush(color);
            var (w, dash, length, down) = NoteMarks(r, indent, scale);
            int mid = (int)MathF.Round(r.Y + (line - w) / 2), top = first ? mid : (int)MathF.Round(r.Y);
            // The dash, then the arrow's line past it.
            g.FillRectangle(brush, dash, mid, length, w);
            g.FillRectangle(brush, down, top, w, (int)MathF.Round(r.Y + r.Height) - top); // on down to the arrow
            // Each wrapped line under the last.
            for (int i = 0; i < lines.Count; i++)
                Text(g, lines[i], font, brush, new RectangleF(r.X + left, r.Y + MathF.Round(i * line), r.Width - left, line), OneLine); // each on a whole pixel
        });
    }

    /// <summary>
    /// "(Steam achievement)" under an achievement note, after an arrow drawn by hand (the panel's
    /// font has no arrows) that comes down from the note and turns right, pointing at it.
    /// </summary>
    private static Row TaggedRow(string text, Font font, Color color, float scale)
    {
        float h = font.GetHeight(96f);
        var (indent, left) = NoteColumns(font, scale);
        return new(h, (g, r) =>
        {
            using var brush = new SolidBrush(color);
            var (w, dash, _, x) = NoteMarks(r, indent, scale); // down the middle of the dashes above
            int head = Math.Max(1, (int)MathF.Round(2 * scale) - 1); // how far each side of the head reaches back
            int top = (int)MathF.Round(r.Y);
            int mid = (int)MathF.Round(r.Y + (h - w) / 2), tip = dash + (int)MathF.Round(8 * scale);
            g.FillRectangle(brush, x, top, w, mid - top); // down
            g.FillRectangle(brush, x, mid, tip - x + w, w); // then right
            for (int i = 1; i <= head; i++) // the head, step by step from the tip, even above and below the line
            {
                g.FillRectangle(brush, tip - i, mid - i, w, w);
                g.FillRectangle(brush, tip - i, mid + i, w, w);
            }
            Text(g, text, font, brush, new RectangleF(r.X + left, r.Y, r.Width - left, h), OneLine); // the font's own padding adds a little more
        });
    }

    /// <summary>
    /// A wrapped paragraph of status lines, wrapped by <see cref="WrapLines"/> so a line after the
    /// "> " prompt hangs under the text, not the prompt; without <paramref name="nudge"/>, exactly
    /// under it (no <see cref="HangNudge"/>).
    /// </summary>
    private static Row PromptParagraph(string text, Font font, Color color, float width, bool nudge = true)
    {
        var lines = WrapLines(text, font, width);
        float line = font.GetHeight(96f);
        // Draw each wrapped line one under the other.
        return new(line * lines.Count, (g, r) =>
        {
            using var brush = new SolidBrush(color);
            for (int i = 0; i < lines.Count; i++)
            {
                float dx = nudge ? HangNudge(lines[i], font) : 0; // a line wrapped from the prompt sits a little further in
                Text(g, lines[i], font, brush, new RectangleF(r.X + dx, r.Y + MathF.Round(i * line), r.Width - dx, line), OneLine); // each on a whole pixel
            }
        });
    }

    /// <summary>
    /// A paragraph in italics. VT323 has no italic face (asking GDI+ for one throws), so the letters
    /// are slanted with a shear instead.
    /// </summary>
    private static Row ItalicParagraph(string text, Font font, Color color, float width, bool centered = false)
    {
        const float Slant = 0.2f;
        float w = width * 0.95f; // room for the slant
        float h = WrappedHeight(text, font, w);
        return new(h, (g, r) =>
        {
            // Shear the drawing so the letters lean right. Centred, each line sits in the middle of the
            // row, the lean shared out evenly on both sides.
            var saved = g.Transform;
            g.TranslateTransform(centered ? r.X + (width - w) / 2 + Slant * h / 2 : r.X + Slant * h, r.Y);
            g.MultiplyTransform(new Matrix(1, 0, -Slant, 1, 0, 0));
            using var brush = new SolidBrush(color);
            if (centered)
            {
                using var middle = (StringFormat)Wrapped.Clone();
                middle.Alignment = StringAlignment.Center;
                Text(g, text, font, brush, new RectangleF(0, 0, w, h), middle);
            }
            else Text(g, text, font, brush, new RectangleF(0, 0, w, h), Wrapped);
            g.Transform = saved;
        });
    }

    // One line of text, cut off with "..." if too long.
    private static Row TextRow(string text, Font font, Color color) =>
        new(font.GetHeight(96f), (g, r) =>
        {
            using var brush = new SolidBrush(color);
            Text(g, text, font, brush, r, OneLine);
        });

    /// <summary>
    /// The move: big, on as many lines as it takes (an adrenaline steal with its follow-up can need
    /// four or five), with a phosphor glow if the theme has one. Never cut short: its last words say
    /// who to shoot.
    /// </summary>
    private static Row HeadlineRow(string text, Font font, Color color, OverlayTheme t, float width, float scale)
    {
        float line = font.GetHeight(96f);
        // As tall as the wrapped text needs, at least one line.
        float h = WrappedHeight(text, font, width);
        return new(Math.Max(line, h) + 2 * scale, (g, r) => GlowText(g, text, font, color, r, Wrapped, t, scale, bold: true));
    }

    /// <summary>"YOU ϟϟϟ" on the left, "DEALER ϟϟ" on the right: charges as lightning bolts, lit up to HP.</summary>
    private static Row ChargeRow(AdviceCard c, OverlayTheme t, Fonts f, float scale, List<BoltSpot> lit, List<HoverSpot> tips)
    {
        float boltW = 9 * scale, boltH = 15 * scale, gap = 3 * scale;
        float h = Math.Max(boltH, f.Small.GetHeight(96f)) + 4 * scale;
        return new(h, (g, r) =>
        {
            // Width of one side's bolts.
            float boltsW = c.MaxHp * (boltW + gap);
            using var label = new SolidBrush(t.Dim);
            float y = r.Y + (h - boltH) / 2;

            // "You" and its bolts on the left, with a hover box for the health.
            string you = Caps(t, "You"), dealer = Caps(t, "Dealer");
            float youW = g.MeasureString(you, f.Small).Width;
            Text(g, you, f.Small, label, r.X, r.Y + 2 * scale);
            Bolts(g, r.X + youW + 5 * scale, y, c.PlayerHp, c.MaxHp, boltW, boltH, gap, t, lit);
            tips.Add(new HoverSpot(new RectangleF(r.X, r.Y, youW + 5 * scale + boltsW, h), AdviceText.HealthTip(c.PlayerHp, c.MaxHp, c.PlayerWireCut)));

            // The dealer's bolts on the right, "Dealer" just before them.
            float right = r.Right - boltsW;
            Bolts(g, right, y, c.DealerHp, c.MaxHp, boltW, boltH, gap, t, lit);
            float dealerW = g.MeasureString(dealer, f.Small).Width;
            Text(g, dealer, f.Small, label, new RectangleF(r.X, r.Y + 2 * scale, right - r.X - 5 * scale, h), RightLine);
            tips.Add(new HoverSpot(RectangleF.FromLTRB(right - 5 * scale - dealerW, r.Y, r.Right, r.Y + h), AdviceText.HealthTip(c.DealerHp, c.MaxHp, c.DealerWireCut)));
        });
    }

    /// <summary>Draws the spent charges and notes where the lit ones go (see <see cref="DrawBolts"/>).</summary>
    private static void Bolts(Graphics g, float x, float y, int lit, int max, float w, float h, float gap, OverlayTheme t, List<BoltSpot> litSpots)
    {
        using var off = new SolidBrush(t.ChargeOff);
        // Unlit bolts are drawn now; lit ones are noted and drawn each frame.
        for (int i = 0; i < max; i++)
        {
            var box = new RectangleF(x + i * (w + gap), y, w, h);
            if (i < lit) { litSpots.Add(new BoltSpot(box, LastCharge: lit == 1)); continue; }
            using var bolt = Bolt(box);
            g.FillPath(off, bolt);
        }
    }

    /// <summary>
    /// The lit charges, drawn fresh each frame. <paramref name="bloom"/> (0 to 1) is how hard they
    /// glow; a side's last charge is left out when <paramref name="lastChargeOn"/> is false (flicker).
    /// </summary>
    public static void DrawBolts(Graphics g, IReadOnlyList<BoltSpot> bolts, float bloom, bool lastChargeOn, float scale)
    {
        if (bolts.Count == 0) return;
        var t = Theme;
        // Brighter fill and a stronger glow as the bloom rises.
        using var on = new SolidBrush(Lighter(t.Charge, 0.5f * bloom));
        int glowAlpha = Math.Clamp(t.GlowAlpha + (int)(120 * bloom), 0, 255);
        using var glow = new Pen(Color.FromArgb(glowAlpha / 2, t.Charge), (3 + 6 * bloom) * scale) { LineJoin = LineJoin.Round };
        using var core = new Pen(Color.FromArgb(glowAlpha, t.Charge), (1.5f + 2 * bloom) * scale) { LineJoin = LineJoin.Round };
        using var off = new SolidBrush(t.ChargeOff);
        foreach (var b in bolts)
        {
            using var bolt = Bolt(b.Box);
            // The flickering last charge, dark this frame.
            if (b.LastCharge && !lastChargeOn) { g.FillPath(off, bolt); continue; }
            if (glowAlpha > 0) { g.DrawPath(glow, bolt); g.DrawPath(core, bolt); }
            g.FillPath(on, bolt);
        }
    }

    /// <summary>
    /// A soft glow around a title-bar button, drawn each frame over the content like the charges'
    /// bloom. <paramref name="amount"/> (0 to a little over 1) is how strong; kept faint so it hints, not nags.
    /// </summary>
    public static void DrawButtonBloom(Graphics g, PanelButton button, int bitmapWidth, float amount, float scale)
    {
        if (amount <= 0) return;
        var t = Theme;
        var r = ButtonRect(button, bitmapWidth, t, scale);
        using var path = Rounded(r, 3 * scale);
        // Three halos, from wide and faint to narrow and bright.
        foreach (var (width, alpha) in ButtonBloomHalos)
        {
            using var halo = new Pen(Color.FromArgb(Math.Min(255, (int)(alpha * amount)), t.Text), width * scale) { LineJoin = LineJoin.Round };
            g.DrawPath(halo, path);
        }
        using var lift = new SolidBrush(Color.FromArgb(Math.Min(255, (int)(45 * amount)), t.Text));
        g.FillPath(lift, path);
    }

    /// <summary>
    /// A title-bar button's glow under the mouse, outside performance mode, drawn each frame over the
    /// content: <paramref name="amount"/> 0 to 1 (see <see cref="HoverGlow{T}"/>).
    /// </summary>
    public static void DrawButtonHover(Graphics g, PanelButton button, int bitmapWidth, float amount, float scale) =>
        DrawHoverLift(g, ButtonRect(button, bitmapWidth, Theme, scale), amount, scale);

    /// <summary>
    /// The glow of a button under the mouse, outside performance mode, drawn over it each frame: the
    /// text colour washed over the button, up to the game buttons' full glow, <paramref name="amount"/> 0 to 1.
    /// The label is in the text colour too, so it stays as it is.
    /// </summary>
    public static void DrawHoverLift(Graphics g, RectangleF r, float amount, float scale)
    {
        if (amount <= 0 || r.IsEmpty) return;
        using var path = Rounded(r, 3 * scale);
        using var lit = new SolidBrush(Color.FromArgb(Math.Clamp((int)(GlowLift * amount), 0, 255), Theme.Text));
        // Drawn the way the button itself is (CanvasGraphics), whatever the caller's graphics is set to:
        // unsmoothed, the bottom corners come out squarer than the top ones, as if a line were missing.
        var (smoothing, offset) = (g.SmoothingMode, g.PixelOffsetMode);
        (g.SmoothingMode, g.PixelOffsetMode) = (SmoothingMode.AntiAlias, PixelOffsetMode.HighQuality);
        g.FillPath(lit, path);
        (g.SmoothingMode, g.PixelOffsetMode) = (smoothing, offset);
    }

    private static readonly (float Width, int Alpha)[] ButtonBloomHalos = [(7f, 40), (4f, 70), (1.6f, 150)];

    /// <summary>A lightning bolt filling the box.</summary>
    private static GraphicsPath Bolt(RectangleF b)
    {
        // Points as fractions of the box.
        PointF P(float x, float y) => new(b.X + x * b.Width, b.Y + y * b.Height);
        var path = new GraphicsPath();
        path.AddPolygon([P(0.62f, 0), P(0.02f, 0.58f), P(0.44f, 0.58f), P(0.28f, 1), P(0.98f, 0.40f), P(0.56f, 0.40f), P(0.80f, 0)]);
        return path;
    }

    /// <summary>A line of text with a faint dotted line under it, as long as the text.</summary>
    private static Row UnderlinedRow(string text, Font font, Color color, OverlayTheme t, float scale)
    {
        float h = font.GetHeight(96f), gap = 3 * scale;
        // The dotted line runs as far as the text does.
        float width = MeasureWidth(text, font);
        return new(h + gap, (g, r) =>
        {
            using var brush = new SolidBrush(color);
            Text(g, text, font, brush, new RectangleF(r.X, r.Y, r.Width, h), OneLine);
            using var pen = new Pen(Color.FromArgb(110, t.Dim), 1 * scale) { DashPattern = [1, 2] };
            float y = MathF.Round(r.Y + h) + 0.5f; // on a whole pixel row, just under the letters
            g.DrawLine(pen, r.X, y, r.X + width, y);
        });
    }

    /// <summary>
    /// A very faint dotted line between two "If you do this instead" moves, in the middle of the gap
    /// the one above leaves under it (see <see cref="WrappedSplitRow"/>), so it takes no room.
    /// </summary>
    private static Row FaintRule(Font font, OverlayTheme t, float scale) => new(0, (g, r) =>
    {
        using var pen = new Pen(Color.FromArgb(60, t.Dim), 1 * scale) { DashPattern = [1, 2] };
        float y = MathF.Round(r.Y - font.GetHeight(96f) * 0.45f / 2) + 0.5f; // on a whole pixel row
        g.DrawLine(pen, r.X, y, r.Right, y);
    });

    private static Row Divider(OverlayTheme t, float scale) => new(8 * scale, (g, r) =>
    {
        // A dashed line across the middle of the row.
        DrawDashes(g, r.X, r.Right, MathF.Round(r.Y + (r.Height - DashThick(scale)) / 2), t.Dim, scale);
    });

    /// <summary>How thick a dashed line is: whole pixels, so it isn't smeared over a row more than it needs.</summary>
    private static float DashThick(float scale) => Math.Max(1, MathF.Round(scale));

    /// <summary>A dashed line across, its top edge at <paramref name="top"/> (a whole pixel): three long, two apart.</summary>
    private static void DrawDashes(Graphics g, float left, float right, float top, Color color, float scale)
    {
        float thick = DashThick(scale);
        using var brush = new SolidBrush(color);
        for (float x = MathF.Round(left); x < right; x += 5 * thick)
            g.FillRectangle(brush, x, top, Math.Min(3 * thick, right - x), thick);
    }

    /// <summary>"73%" big in the outlook colour, with "WIN" and how sure the number is beside it.</summary>
    private static Row WinRow(AdviceCard c, OverlayTheme t, Fonts f, float scale)
    {
        float h = f.Big.GetHeight(96f);
        return new(h, (g, r) =>
        {
            // The big percentage in the outlook colour, glowing.
            var color = ColorOf(c.Outlook, t);
            float numW = g.MeasureString(c.WinPercent, f.Big).Width;
            GlowText(g, c.WinPercent, f.Big, color, new RectangleF(r.X - 2 * scale, r.Y, numW + 4 * scale, h), OneLine, t, scale);

            // "Chance to win" and how sure it is, stacked beside the number.
            float x = r.X + numW + 4 * scale;
            float small = f.Small.GetHeight(96f);
            float top = r.Y + (h - 2 * small) / 2;
            using var label = new SolidBrush(color);
            using var dim = new SolidBrush(t.Dim);
            Text(g, Caps(t, "Chance to win"), f.Small, label, new RectangleF(x, top, r.Right - x, small), OneLine);
            Text(g, c.Certainty, f.Small, dim, new RectangleF(x, top + small, r.Right - x, small), OneLine);
        });
    }

    /// <summary>An LCD-style meter: 20 segments, lit up to the win chance.</summary>
    private static Row MeterRow(double chance, Color color, OverlayTheme t, float scale, List<HoverSpot> tips)
    {
        const int segments = 20;
        return new(12 * scale, (g, r) =>
        {
            tips.Add(new HoverSpot(r, AdviceText.ExactChanceTip(chance)));
            // Segment size, and how many are lit.
            float gap = 2 * scale, segW = (r.Width - (segments - 1) * gap) / segments, segH = 6 * scale;
            int lit = (int)Math.Round(chance * segments);
            using var on = new SolidBrush(color);
            using var off = new SolidBrush(t.ChargeOff);
            for (int i = 0; i < segments; i++)
                g.FillRectangle(i < lit ? on : off, r.X + i * (segW + gap), r.Y + 2 * scale, segW, segH);
        });
    }

    /// <summary>
    /// One shotgun shell per round left, chambered first: red = live, blue = blank, dark with "?" =
    /// unknown. The chambered shell has a marker under it. <paramref name="count"/> (null: none) sits a
    /// fixed gap after the last shell, so it follows the row as shells are fired; left out if it won't fit.
    /// <paramref name="hidden"/> (blind mode without cheat mode): every shell is drawn unknown, and a known one's tip says "hidden".
    /// </summary>
    private static Row ShellRow(IReadOnlyList<ShellKnowledge> shells, bool hidden, string? count, OverlayTheme t, Fonts f, float scale, List<HoverSpot> spots)
    {
        // Shell size, gap between shells, and the marker under the chambered one.
        float w = 13 * scale, h = 30 * scale, gap = 7 * scale, marker = 7 * scale;
        return new(h + marker + 6 * scale, (g, r) =>
        {
            using var brass = new SolidBrush(t.Brass);
            using var brassDark = new SolidBrush(Darker(t.Brass, 0.6f));
            using var shine = new SolidBrush(Color.FromArgb(70, 255, 255, 255));
            using var outline = new Pen(t.Dim, 1 * scale);
            using var question = new SolidBrush(t.Dim);
            float baseH = 8 * scale;

            for (int i = 0; i < shells.Count; i++)
            {
                // Where this shell goes: the coloured hull above, the brass base below.
                float x = r.X + 1 * scale + i * (w + gap), y = r.Y + 2 * scale;
                var hull = new RectangleF(x, y, w, h - baseH);
                var head = new RectangleF(x - 1 * scale, y + h - baseH, w + 2 * scale, baseH);
                var kind = hidden ? ShellKnowledge.Unknown : shells[i];
                // The dot colour in its hover box, then the hover spot itself.
                var dot = kind switch { ShellKnowledge.Live => t.LiveShell, ShellKnowledge.Blank => t.BlankShell, _ => t.Dim };
                spots.Add(new HoverSpot(RectangleF.FromLTRB(head.Left, hull.Top, head.Right, head.Bottom), AdviceText.ShellTip(shells[i], i + 1, hidden), dot));

                using (var hullPath = Rounded(hull, 3 * scale, topOnly: true))
                {
                    // Fill the hull in the shell's colour; unknown ones get an outline and a "?".
                    var body = kind switch { ShellKnowledge.Live => t.LiveShell, ShellKnowledge.Blank => t.BlankShell, _ => t.UnknownShell };
                    using var fill = new SolidBrush(body);
                    g.FillPath(fill, hullPath);
                    if (kind == ShellKnowledge.Unknown) g.DrawPath(outline, hullPath);
                    else g.FillRectangle(shine, x + 2.5f * scale, y + 2 * scale, 2 * scale, hull.Height - 4 * scale);
                }
                // The brass base, with a darker strip along its bottom.
                g.FillRectangle(brass, head);
                g.FillRectangle(brassDark, head.X, head.Bottom - 2 * scale, head.Width, 2 * scale);
                if (kind == ShellKnowledge.Unknown) Text(g, "?", f.Small, question, hull, Centered);

                // A small triangle under the chambered shell.
                if (i == 0)
                {
                    float mx = x + w / 2, my = y + h + 3 * scale;
                    using var mark = new SolidBrush(t.Text);
                    g.FillPolygon(mark, [new PointF(mx, my), new PointF(mx - 4 * scale, my + marker - 2 * scale), new PointF(mx + 4 * scale, my + marker - 2 * scale)]);
                }
            }

            // The count, level with the middle of the shells, a fixed gap after the last one's base.
            if (count is null) return;
            float cx = r.X + 1 * scale + shells.Count * (w + gap) - gap + 1 * scale + 6 * scale;
            var size = g.MeasureString(count, f.Small, PointF.Empty, OneLine);
            if (cx + size.Width > r.Right) return;
            using var dim = new SolidBrush(t.Dim);
            Text(g, count, f.Small, dim, new RectangleF(cx, r.Y + 2 * scale + (h - size.Height) / 2, size.Width, size.Height), OneLine);
        });
    }

    /// <summary>
    /// The small hover box for a spot under the mouse ("Round is live", "Health 3/4", "90.07% win
    /// chance", "Mod is up to date"), just under it, kept inside <paramref name="bounds"/> (the screen) from its first
    /// frame. <paramref name="at"/> is where the spot is now, in window pixels.
    /// </summary>
    public static void DrawHoverTip(Graphics g, RectangleF at, HoverSpot spot, RectangleF bounds, float scale)
    {
        var t = Theme;
        // The frame it is drawn on has no text hint of its own: the panel's, so VT323 looks the same as the rows.
        var hint = g.TextRenderingHint;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        // Only the one font it needs (drawn every frame while the box shows): the title bar's a size smaller, else the small rows'.
        using var font = t.FontAt(spot.Header ? 10 : 12, scale);
        string text = Caps(t, spot.Text);
        // Size the box to the text (plus a colour dot at each end when there is one, TipDotGap from the text).
        var size = g.MeasureString(text, font);
        float dot = spot.Dot == null ? 0 : 5 * scale, dotGap = spot.Dot == null ? 0 : TipDotGap * scale;
        float pad = (spot.Header ? 5 : 6) * scale, w = size.Width + 2 * (dot + dotGap) + 2 * pad - 2 * scale, h = size.Height + pad; // 2px off the right: MeasureString leaves room after the text
        // Centred under the spot, kept on the screen; above it if there's no room below.
        float x = Math.Clamp(at.X + at.Width / 2 - w / 2, bounds.Left, Math.Max(bounds.Left, bounds.Right - w));
        float below = at.Bottom + 4 * scale;
        float y = below + h <= bounds.Bottom ? below : at.Top - 4 * scale - h;
        var box = new RectangleF(x, y, w, h);
        DrawTipBox(g, box with { Height = h - 2 * scale }, t, scale); // 2px off the bottom, to match the gap above the text
        using var ink = new SolidBrush(t.Text);
        // The colour dot, e.g. red for a live shell.
        if (spot.Dot is { } color)
        {
            using var mark = new SolidBrush(color);
            float dy = box.Y + h / 2 - dot / 2 - 1 * scale, left = box.X + pad - 1 * scale;
            g.FillEllipse(mark, left, dy, dot, dot);
            // The same at the other end, moved by whole pixels only, so it lands on the pixels the same way and looks level.
            g.FillEllipse(mark, left + MathF.Round(box.Right - pad - dot + 1 * scale - left), dy, dot, dot);
        }
        float tx = box.X + pad + (dot > 0 ? dot + dotGap : -1 * scale), ty = box.Y + pad / 2 + (spot.Header ? 1.5f : 2) * scale; // VT323 sits high in its line: down to the box's middle
        // A shell's kind (live, blank, unknown) a little brighter than the rest: the text drawn twice,
        // once around that word and once in it, brighter.
        if (spot.Dot != null && ShellWord(text) is var (from, length))
        {
            using var format = new StringFormat(StringFormat.GenericDefault);
            format.SetMeasurableCharacterRanges([new CharacterRange(from, length)]);
            var word = g.MeasureCharacterRanges(text, font, new RectangleF(tx, ty, 10_000, 1_000), format)[0].GetBounds(g);
            word = RectangleF.FromLTRB(word.Left, box.Top, word.Right, box.Bottom); // the whole height, so no letter is cut
            var saved = g.Save();
            g.SetClip(word, CombineMode.Exclude);
            Text(g, text, font, ink, tx, ty);
            g.Restore(saved);
            saved = g.Save();
            g.SetClip(word, CombineMode.Intersect);
            using (var bright = new SolidBrush(Lighter(t.Text, ShellWordLift))) Text(g, text, font, bright, tx, ty);
            g.Restore(saved);
        }
        else Text(g, text, font, ink, tx, ty);
        g.TextRenderingHint = hint;
    }

    /// <summary>How much brighter a shell's kind reads in its hover box: this far toward white.</summary>
    private const float ShellWordLift = 0.4f;

    /// <summary>Where the shell's kind (the last word: live, blank or unknown) is in its hover box's text, or null.</summary>
    private static (int From, int Length)? ShellWord(string text)
    {
        int from = text.LastIndexOf(' ') + 1;
        string last = text[from..];
        return last.Equals("live", StringComparison.OrdinalIgnoreCase) || last.Equals("blank", StringComparison.OrdinalIgnoreCase)
            || last.Equals("unknown", StringComparison.OrdinalIgnoreCase) ? (from, last.Length) : null;
    }

    /// <summary>Room between a hover box's colour dots and its text, in 96-dpi pixels.</summary>
    private const float TipDotGap = 3;

    /// <summary>A hover box's rounded, nearly opaque background and its edge.</summary>
    private static void DrawTipBox(Graphics g, RectangleF box, OverlayTheme t, float scale)
    {
        using var path = Rounded(box, 4 * scale);
        using var fill = new SolidBrush(Color.FromArgb(240, t.Screen));
        using var edge = new Pen(t.Dim, 1 * scale);
        g.FillPath(fill, path);
        g.DrawPath(edge, path);
    }

    // ---- the pop-ups (see NoticeWindow): game updated, mod update available, after a crash ----

    private const float PopupWidth = 300, PopupButtonHeight = 22, PopupButtonGap = 10;

    /// <summary>A button's height in whole pixels: on half a pixel, its bottom edge would look unlike its top one.</summary>
    private static float ButtonRow(float scale) => MathF.Round(PopupButtonHeight * scale);

    /// <summary><paramref name="r"/> with every edge on a whole pixel, so opposite edges look alike.</summary>
    private static RectangleF OnPixels(RectangleF r) =>
        RectangleF.FromLTRB(MathF.Round(r.Left), MathF.Round(r.Top), MathF.Round(r.Right), MathF.Round(r.Bottom));

    /// <summary>
    /// A pop-up in the panel's look: the panel's title bar (with the version, no buttons), a
    /// <paramref name="title"/> in <paramref name="titleColor"/>, the <paramref name="text"/>, and the
    /// buttons side by side, centred, the one under the mouse (<paramref name="hover"/>, -1 for none)
    /// lit. <paramref name="buttons"/> is where each button is on the bitmap, for the window's clicks.
    /// </summary>
    public static PanelImage PaintNotice(string title, Color titleColor, string text, IReadOnlyList<string> labels, int hover, float scale, out RectangleF[] buttons, float zoom = 1)
    {
        var t = Theme;
        // Fonts at this scale, the button labels, and where each button lands.
        using var fonts = new Fonts(t, scale);
        float inner = InnerWidth(PopupWidth, t, scale);
        var shown = labels.Select(l => Caps(t, l)).ToArray();
        var hits = new RectangleF[labels.Count];
        var rows = new List<Row>
        {
            TextRow(Caps(t, title), fonts.Head, titleColor),
            Spacer(4 * scale),
            PromptParagraph(Shout(t, text), fonts.Body, t.Text, inner),
            Spacer(12 * scale),
            // The buttons, drawn like the title bar's buttons: lit (filled) under the mouse.
            new(ButtonRow(scale), (g, r) =>
            {
                var widths = shown.Select(l => g.MeasureString(l, fonts.Body).Width + 24 * scale).ToArray();
                // Centre the buttons as a group.
                float x = r.X + (r.Width - widths.Sum() - PopupButtonGap * scale * (widths.Length - 1)) / 2;
                for (int i = 0; i < shown.Length; i++)
                {
                    hits[i] = OnPixels(new RectangleF(x, r.Y, widths[i], r.Height));
                    x += widths[i] + PopupButtonGap * scale;
                    // The hovered button is filled; 1px down: VT323 sits high in its line.
                    DrawButton(g, hits[i], shown[i], fonts.Body, hover == i, t, scale, down: 1 * scale);
                }
            }),
        };
        var image = Compose(rows, new PanelView(Locked: true), PopupWidth, t, scale, titleScale: scale / zoom); // draws the rows, so hits are set; the title bar at the panel's size
        buttons = hits;
        return image;
    }

    /// <summary>The pop-up after a game update: a red "GAME UPDATED", what that means for the advice, and Acknowledge.</summary>
    public static PanelImage PaintGameUpdated(int hover, float scale, out RectangleF[] buttons, float zoom = 1) =>
        PaintNotice(AdviceText.GameUpdatedTitle, Theme.Bad, AdviceText.GameUpdatedText, [AdviceText.AcknowledgeLabel], hover, scale, out buttons, zoom);

    /// <summary>The pop-up when a newer release of the mod is out: an amber "UPDATE AVAILABLE", the versions, Get it and Later.</summary>
    public static PanelImage PaintModOutdated(Version latest, int hover, float scale, out RectangleF[] buttons, float zoom = 1) =>
        PaintNotice(AdviceText.ModOutdatedTitle, Theme.Even, AdviceText.ModOutdatedText(latest, BuildVersion),
            [AdviceText.GetUpdateLabel, AdviceText.LaterLabel], hover, scale, out buttons, zoom);

    /// <summary>
    /// The pop-up that asks before the whole advisor closes (Ctrl+Alt+Q): an amber "CLOSE BUCKSHOT ADVISOR?",
    /// what closing means in the bug report's note style, and Close (0) and Never mind (1).
    /// </summary>
    public static PanelImage PaintCloseAdvisor(int hover, float scale, out RectangleF[] buttons, float zoom = 1)
    {
        var t = Theme;
        using var fonts = new Fonts(t, scale);
        string[] labels = [Caps(t, AdviceText.CloseAdvisorLabel), Caps(t, AdviceText.NeverMindLabel)];
        var hits = new RectangleF[labels.Length];
        var rows = new List<Row>
        {
            TextRow(Caps(t, AdviceText.CloseAdvisorTitle), fonts.Head, t.Even),
            Spacer(4 * scale),
            NoteRow(Caps(t, AdviceText.CloseAdvisorNote), fonts.Small, t, InnerWidth(PopupWidth, t, scale), scale),
            Spacer(12 * scale),
            new(ButtonRow(scale), (g, r) =>
            {
                var widths = labels.Select(l => g.MeasureString(l, fonts.Body).Width + 24 * scale).ToArray();
                float x = r.X + (r.Width - widths.Sum() - PopupButtonGap * scale) / 2;
                for (int i = 0; i < labels.Length; i++)
                {
                    hits[i] = OnPixels(new RectangleF(x, r.Y, widths[i], r.Height));
                    x += widths[i] + PopupButtonGap * scale;
                    DrawButton(g, hits[i], labels[i], fonts.Body, hover == i, t, scale, down: 1 * scale);
                }
            }),
        };
        var image = Compose(rows, new PanelView(Locked: true), PopupWidth, t, scale, titleScale: scale / zoom);
        buttons = hits;
        return image;
    }

    // ---- the detailed stats window (see OverlayForm.OpenStatsWindow) ----

    private const int StatsShortRows = 8;
    private const float StatsColumnGap = 10;
    /// <summary>The advice the stats table always has room for, a three-part move: longer advice widens the window.</summary>
    private const string StatsAdviceBaseline = "Use Handcuffs, then use Handsaw, then shoot the dealer";
    private const float TraceHeight = 130, StatsRowHeight = 17, StatsScrollRoom = 10, GameBarRoom = 7, GameStripGap = 6;
    private const int HoverLift = 45; // a game button under the mouse in performance mode: this much of the text colour over it
    private const int GlowLift = 85;  // and outside it, at the top of its glow (StatsView.Glow)
    private const float FrameOut = 2; // how far the frame around the game on show sits outside its button

    /// <summary>
    /// The match's moves, for the window the recap's button opens: on top, an ECG-style trace of the
    /// win chance at each move, the highest and lowest points marked with their percentage; under it,
    /// a table with a line per move (the advice, followed or ignored, any luck, and how far the chance
    /// moved by the next move). Nothing in it moves: it is painted again only when the mouse goes onto
    /// another move, the table scrolls, or the window changes height.
    ///
    /// The window is as tall as its table needs, up to <see cref="StatsShortRows"/> table lines (the
    /// trace is the main thing), or the whole height of <paramref name="room"/> (the screen less
    /// margins) once the player clicks Taller (<see cref="StatsView.Tall"/>).
    /// That button, at the bottom, shows only when the table doesn't fit in the shorter window; it then
    /// reads Shorter. Whatever still doesn't fit scrolls with the wheel from
    /// <see cref="StatsView.FirstRow"/>, with a thumb beside the table.
    ///
    /// <see cref="StatsLayout.Zones"/> is where each move can be hovered: first a slice of the trace per
    /// move (the move's point and halfway to its neighbours, top to bottom), then each move's table
    /// line (empty while scrolled out of sight), then the Taller/Shorter button (empty when not shown).
    /// With a move hovered (<paramref name="hover"/>, -1 for none) the trace gets a cursor on that
    /// move, its table line is lit, and a box beside it gives the whole advice (the table cuts long
    /// ones), the win chance at that move and the next, followed or not, and any luck.
    ///
    /// With its [i] button on (<see cref="StatsView.Info"/>) the window shows <see cref="StatsInfoRows"/>
    /// instead, at the same size (taller only if that page needs it).
    /// </summary>
    public static PanelImage PaintMatchStats(MatchStats stats, StatsView view, float scale, Size room, int hover, out StatsLayout layout, float zoom = 1)
    {
        var t = Theme;
        // A double or nothing run: one game at a time, picked by the buttons above the title.
        int games = stats.Games;
        view.Game = Math.Clamp(view.Game, 0, games - 1);
        var runMoves = stats.Moves; // every game's, for the columns' widths
        stats = stats.Game(view.Game);
        var moves = stats.Moves;
        int n = moves.Count;
        // One hover zone per move on the trace, one per table line, then the Taller, minimize and
        // scroll zones, the [i] button and the info page's line that goes back, then (more than one
        // game) a button per game and the games' scroll bar.
        int button = 2 * n, minimize = 2 * n + 1, scroll = 2 * n + 2, info = 2 * n + 3, firstGame = 2 * n + 5;
        var hits = new RectangleF[firstGame + (games > 1 ? games + 1 : 0)];
        var strip = new GameStrip();
        RectangleF scrollArea = default;
        // Minimized: just the tab, which opens it again.
        if (view.Minimized)
        {
            var tab = PaintTab(t, scale, AdviceText.StatsTitle, hintUp: 1);
            hits[minimize] = new RectangleF(PointF.Empty, tab.Size); // all of it opens the window again
            layout = new StatsLayout(hits, button, minimize, scroll);
            return tab;
        }

        using var fonts = new Fonts(t, scale);
        float inset = t.HasFrame ? FrameInset * scale : 0, pad = Padding * scale;
        float rowH = StatsRowHeight * scale;
        int hovered = hover >= 0 && hover < 2 * n ? hover % n : -1; // on the trace or its table line: the same move
        RectangleF? tipNear = null; // the hovered move's point on the trace, where its box goes either way

        // The columns: the luck as wide as the run's longest (just its heading when there is none),
        // the advice as wide as its longest, across every game so the window keeps its width when
        // another game is picked, and never narrower than a three-part move
        // (StatsAdviceBaseline). The window is as wide as they make it, up to the screen's width;
        // only past that does Advice give up room, and its longest are cut short.
        string adviceHead = Caps(t, "Advice"), luckHead = Caps(t, "Luck");
        float adviceW, luckW, youW, blindW, cheatW, changeW;
        bool blindUsed = moves.Any(m => m.Blind), cheatUsed = moves.Any(m => m.Cheat); // a mode never used: its column is dulled
        bool luckUsed = moves.Any(m => !string.IsNullOrEmpty(m.Luck)); // no luck either way all match: its heading is dulled
        using (var measure = Measurer())
        {
            // You: just its longest word (Followed, Ignored); Blind and Cheat: just their headings, the box centred under each.
            youW = new[] { Caps(t, "You"), Caps(t, AdviceText.FollowedLabel(true)), Caps(t, AdviceText.FollowedLabel(false)) }.Max(w => measure.MeasureString(w, fonts.Small).Width);
            blindW = measure.MeasureString(Caps(t, "Blind"), fonts.Small).Width;
            cheatW = measure.MeasureString(Caps(t, "Cheat"), fonts.Small).Width;
            adviceW = runMoves.Select(m => m.Advice).Append(adviceHead).Append(StatsAdviceBaseline).Max(a => measure.MeasureString(a, fonts.Small).Width);
            luckW = runMoves.Select(m => LuckWidth(measure, m.Luck ?? "", fonts.Small)).Append(measure.MeasureString(luckHead, fonts.Small).Width).Max();
            changeW = measure.MeasureString(AdviceText.Change(-1), fonts.Small).Width; // the widest a change can read
        }
        // Each column after the number has StatsColumnGap of room around its divider: half before it, half after.
        float gap = StatsColumnGap * scale;
        var columns = new StatsColumns(Number: 22 * scale, You: youW + 2 * scale + gap, Blind: blindW + 6 * scale + gap, Cheat: cheatW + 6 * scale + gap, Luck: luckW + gap, Change: changeW + gap / 2, Gap: gap);
        // The window as wide as the columns, Advice with its divider's room, within the screen.
        float frame = 2 * (inset + pad);
        float innerW = Math.Min(columns.Fixed + adviceW + gap + 4 * scale + StatsScrollRoom * scale, Math.Max(0, room.Width - frame)); // 4px: a hair to spare past the longest advice

        // The games' buttons, if more than one: as wide as their words, side by side, scrolling sideways
        // under a bar of their own when they don't all fit across the window.
        using var gameFont = t.FontAt(13, scale);
        Row? gameRow = games > 1 ? GameStripRow(games, view, innerW, gameFont, hits, firstGame, hover, t, scale, s => strip = s) : null;

        // Everything but the table's lines, then as many lines as the window has room for.
        float above = frame + TitleHeight * scale / zoom + (gameRow is { } g0 ? g0.Height + GameStripGap * scale : 0) + fonts.Head.GetHeight(96f) + fonts.Small.GetHeight(96f)
            + 6 * scale + TraceHeight * scale + 14 * scale + rowH + 4 * scale;
        float footer = 10 * scale + ButtonRow(scale);
        int Fit(float height) => Math.Max(3, (int)((height - above - footer) / rowH));
        // How many table lines fit, shorter or taller.
        int shortFit = Math.Min(StatsShortRows, Fit(room.Height)); // shorter: the trace and a glimpse of the table
        bool offerTall = n > shortFit;
        int fit = offerTall && view.Tall ? Fit(room.Height) : shortFit;
        int shown = Math.Min(n, fit);
        int maxFirst = n - shown;
        // Keep the scroll position within the table.
        int first = Math.Clamp(view.FirstRow, 0, maxFirst);
        view.FirstRow = first;

        // Title, the trace, the table's heading, its lines, and a closing rule.
        var rows = new List<Row>
        {
            TextRow(Caps(t, AdviceText.StatsTitle), fonts.Head, t.Text),
            TraceLabelRow(moves, t, fonts, scale),
            Spacer(6 * scale),
            new(TraceHeight * scale, (g, r) =>
            {
                var point = DrawTrace(g, r, stats, t, fonts, scale, hovered, hits);
                if (hovered >= 0) tipNear = point;
            }),
            Spacer(14 * scale),
            new(rowH + 4 * scale, (g, r) =>
            {
                DrawStatsLine(g, new RectangleF(r.X, r.Y, r.Width - StatsScrollRoom * scale, rowH), columns, "#", adviceHead, Caps(t, "You"), null, null, luckHead, "+/-",
                    fonts.Small, t.Dim, t.Dim, luckUsed ? t.Dim : Color.FromArgb(UnusedHeadAlpha, t.Dim), t.Dim, blindUsed, cheatUsed);
                using var line = new Pen(t.ChargeOff, 1 * scale);
                g.DrawLine(line, r.X, r.Bottom - 2 * scale, r.Right, r.Bottom - 2 * scale);
            }),
            new(shown * rowH, (g, r) =>
            {
                // Only the lines in sight.
                for (int i = first; i < first + shown; i++)
                {
                    var m = moves[i];
                    var at = new RectangleF(r.X, r.Y + (i - first) * rowH, r.Width - StatsScrollRoom * scale, rowH);
                    hits[n + i] = maxFirst > 0 ? at with { Width = r.Width - ScrollThumb.Grab96 * scale } : at; // clear of the thumb's strip
                    if (i == hovered) // the move under the mouse, here or on the trace
                    {
                        using var lit = new SolidBrush(Color.FromArgb(40, t.Text));
                        using var path = Rounded(at, 3 * scale); // the buttons' and hover glows' corners
                        g.FillPath(lit, path);
                    }
                    // Green when the chance went up, red when it went down.
                    double change = m.Change;
                    DrawStatsLine(g, at, columns, (i + 1).ToString(), m.Advice, AdviceText.FollowedLabel(m.Followed), m.Blind, m.Cheat, m.Luck ?? "", AdviceText.Change(change),
                        fonts.Small, t.Text, m.Followed ? t.Good : t.Even, t.Even, ChangeColor(change, t), blindUsed, cheatUsed);
                }
                // Lines out of sight above or below: the same fade as a scrolled panel, at that end of the table,
                // its line fainter (the stats window is drawn bigger, so the same line stands out more).
                float fadeRight = r.Right - StatsScrollRoom * scale;
                if (first > 0) DrawScrollFade(g, r.X, fadeRight, r.Y, below: true, rowH * 0.7f, 0, scale, lineAlpha: 55, fadeAlpha: 248);
                if (first + shown < n) DrawScrollFade(g, r.X, fadeRight, r.Y + shown * rowH, below: false, rowH * 0.7f, 0, scale, lineAlpha: 55, fadeAlpha: 248);
                if (maxFirst > 0) // the thumb: which part of the table is in sight; it can be dragged
                {
                    scrollArea = new RectangleF(r.X, r.Y - 2 * scale, r.Width, r.Height + 4 * scale);
                    DrawScrollThumb(g, scrollArea, scrollArea.Y, (float)first / n, (float)(first + shown) / n, scale, TableTrackAlpha);
                    hits[scroll] = RectangleF.FromLTRB(scrollArea.Right - ScrollThumb.Grab96 * scale, scrollArea.Top, scrollArea.Right, scrollArea.Bottom);
                }
            }),
            new(4 * scale, (g, r) =>
            {
                // The bottom of the table in sight, as the line under its headings marks the top.
                using var line = new Pen(t.ChargeOff, 1 * scale);
                g.DrawLine(line, r.X, r.Y + 2 * scale, r.Right, r.Y + 2 * scale);
            }),
        };
        if (gameRow is { } strip1) rows.InsertRange(1, [Spacer(GameStripGap * scale), strip1]); // under the title, a little way down
        // The Taller/Shorter button, only when the table doesn't fit short.
        if (offerTall)
        {
            rows.Add(Spacer(10 * scale));
            rows.Add(PanelButtonRow(view.Tall ? AdviceText.StatsShorterLabel : AdviceText.StatsTallerLabel, hover == button, hits, button, t, scale));
        }
        float width = (innerW + frame) / scale;
        // The info page in place of all that: none of it is drawn, so its zones stay empty.
        if (view.Info)
            rows = StatsInfoRows(innerW, rows.Sum(r => r.Height), room.Height - frame - TitleHeight * scale / zoom, hover == info + 1, at => hits[info + 1] = at, t, scale);
        var image = Compose(rows, new PanelView(Locked: true), width, t, scale, titleScale: scale / zoom); // draws the rows, so hits are set; the title bar at the panel's size

        // Draw the minimize and [i] buttons and the hover box over the finished image.
        using (var g = Graphics.FromImage(image.Content))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            // The title bar's minimize button, like the panel's: down to a tab, which opens it again.
            // At the panel's size, like the rest of the title bar, in the same corner of the zoomed frame.
            float ts = scale / zoom, edge = (t.HasFrame ? FrameInset : 0) + Padding, size = MathF.Round(ButtonSize * ts);
            var offset = g.PixelOffsetMode;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality; // like the panel's own buttons and the highlight, or they sit half a pixel apart
            hits[minimize] = new RectangleF(MathF.Round(image.Size.Width - edge * scale - size), MathF.Round(edge * scale), size, size); // whole pixels: every edge alike
            using (var font = t.FontAt(12, ts)) DrawButton(g, hits[minimize], "_", font, false, t, ts); // unlit under the mouse, like the panel's [_]
            // The [i] button left of it, lit while its page is up; the i's dot sits high in VT323: down a touch, like the panel's.
            hits[info] = hits[minimize] with { X = MathF.Round(hits[minimize].X - size - ButtonGap * ts) };
            using (var font = t.FontAt(12, ts)) DrawButton(g, hits[info], PanelImage.BackKey, font, view.Info, t, ts, down: 2 * ts);
            g.PixelOffsetMode = offset;
            if (hovered >= 0 && tipNear is { } near)
            {
                var bounds = RectangleF.Inflate(new RectangleF(PointF.Empty, image.Size), -(inset + pad), -(inset + pad));
                DrawMoveTip(g, hovered, moves[hovered], MoveTipWidthFor(g, moves, t, fonts, scale), near, bounds, t, fonts, scale);
            }
        }
        layout = new StatsLayout(hits, button, minimize, scroll, scrollArea, scrollArea.Y, n == 0 ? 0 : (float)first / n, n == 0 ? 1 : (float)(first + shown) / n, maxFirst, strip, n, info);
        return image;
    }

    /// <summary>
    /// The stats window's info page: what the graph and each column show (<see cref="AdviceText.StatsGraphText"/>, <see cref="AdviceText.StatsColumnsHelp"/>),
    /// and the panel's line that goes back at the bottom, between its two dashed lines, lit with <paramref name="backLit"/>, its place given to
    /// <paramref name="backAt"/>. The rows fill <paramref name="height"/>, so the window keeps its size; a page that
    /// needs more makes it taller, up to <paramref name="most"/>, and past that is drawn smaller to fit.
    /// </summary>
    private static List<Row> StatsInfoRows(float width, float height, float most, bool backLit, Action<RectangleF> backAt, OverlayTheme t, float scale)
    {
        for (float size = scale; ; size *= 0.95f)
        {
            // Not disposed: the rows draw with them later (the finalizer frees them, like any Font).
            Font section = t.FontAt(InfoHeadingSize, size);
            var fonts = new Fonts(t, size);
            // Three sizes of heading, all bigger than the text: the page's title, its two sections (set
            // out like the panel's info view, a line between them), and what each section explains.
            Font title = fonts.Head, label = fonts.Body;
            var rows = new List<Row>();
            AddInfoHeading(rows, AdviceText.StatsInfoTitle, title, t, size, bright: true);
            rows.Add(Spacer(2 * size)); // slightly more under the title's line than under a section's
            void Point(string term, params Row[] what)
            {
                rows.Add(TextRow(Caps(t, term), label, InfoLabelColor(t)));
                rows.AddRange(what);
                rows.Add(Spacer(7 * size));
            }
            AddInfoHeading(rows, AdviceText.StatsGraphTitle, section, t, size);
            rows.Add(DrawnParagraph(AdviceText.StatsGraphText, fonts.Small, t.Dim, width));
            rows.Add(Spacer(7 * size));
            Point(AdviceText.StatsGraphMarksTitle, [.. GraphMarkRows(fonts.Small, t, width, size)]);
            rows.Add(Divider(t, size));
            AddInfoHeading(rows, AdviceText.StatsTableTitle, section, t, size);
            foreach (var (term, text) in AdviceText.StatsColumnsHelp) Point(term, DrawnParagraph(text, fonts.Small, t.Dim, width));
            var end = BackBlock(fonts.Body, t, size, lineUnder: true, backAt, backLit);
            float spare = height - rows.Sum(r => r.Height) - end.Height;
            if (spare < height - most && size > scale / 2) continue; // too tall for the screen
            if (spare > 0) rows.Add(Spacer(spare));
            rows.Add(end);
            return rows;
        }
    }

    /// <summary>
    /// The stats window's game buttons for a double or nothing run, under its title: GAME 1, GAME 2... side
    /// by side, the one on show lit like the mode switch's lit half (handed over with a quick fade, see
    /// <see cref="StatsView.GameLight"/>) and framed, the one under the mouse a little brighter, swelling (see
    /// <see cref="StatsView.Glow"/>). When they are wider than the window they scroll sideways (<see cref="StatsView.GameScroll"/>),
    /// with a slim bar above them showing which part is in sight. Their zones go into
    /// <paramref name="hits"/> from <paramref name="first"/>, then the bar's; <paramref name="placed"/>
    /// gets where it all ended up.
    /// </summary>
    private static Row GameStripRow(int games, StatsView view, float width, Font font, RectangleF[] hits, int first, int hover, OverlayTheme t, float scale, Action<GameStrip> placed)
    {
        string[] names = Enumerable.Range(1, games).Select(i => Caps(t, $"Game {i}")).ToArray();
        var inks = names.Select(name => Ink(name, font)).ToArray();
        // Only one game is framed at a time, so the gap only needs room for one frame (and two pixels more); the strip is
        // inset by as much at each end, so the frame isn't cut off there, scrolled all the way or not.
        float pad = 6 * scale, inset = (FrameOut + 1) * scale, gap = MathF.Round(inset + 2 * scale), height = MathF.Round(Ink("H", font).Height + 8 * scale);
        // Where the buttons show stops this far in from each side, leaving room for the dashed line
        // beside a side with buttons out of sight; it reaches as far above and below as the frame does.
        float side = 3 * scale, reach = (FrameOut + 1) * scale;
        float[] widths = inks.Select(ink => MathF.Round(ink.Width + 2 * pad)).ToArray();
        float whole = widths.Sum() + gap * (games - 1) + 2 * inset;
        float maxScroll = Math.Max(0, whole - (width - 2 * side));
        view.GameScroll = Math.Clamp(view.GameScroll, 0, maxScroll);
        bool bar = maxScroll > 0;
        // With the bar, the buttons sit a little further down, so the frame stays clear of it.
        float barRoom = bar ? GameBarRoom * scale : 0, drop = bar ? 2 * scale : 0;
        return new(barRoom + drop + height + 8 * scale, (g, r) =>
        {
            float scrolled = view.GameScroll;
            RectangleF barArea = default, thumb = default;
            if (bar)
            {
                // The bar: a thumb as long as the share in sight on its faint track, like the table's.
                barArea = new RectangleF(r.X, r.Y, r.Width, barRoom - 2 * scale);
                float thick = ScrollThumb.Width96 * scale, len = Math.Max(ScrollThumb.MinLength96 * scale, r.Width * r.Width / whole);
                float y = barArea.Y + (barArea.Height - thick) / 2;
                thumb = new RectangleF(r.X + scrolled / maxScroll * (r.Width - len), y, len, thick);
                DrawScrollBar(g, new RectangleF(r.X, y, r.Width, thick), thumb, t);
                hits[first + games] = barArea;
            }
            // The buttons, cut off at the sides while scrolled.
            float top = r.Y + barRoom + drop;
            var sight = RectangleF.FromLTRB(r.X + side, top - reach, r.Right - side, top + height + reach); // room for the frame
            var clip = g.Clip;
            g.SetClip(sight);
            using var edge = new Pen(Color.FromArgb(150, t.Dim), 1 * scale);
            float x = sight.X + inset - scrolled;
            for (int i = 0; i < games; i++)
            {
                var box = new RectangleF(MathF.Round(x), top, widths[i], height); // whole pixels: every edge alike
                // How lit: the one on show, eased in as the one before eases out (GameLight).
                float on = i == view.Game ? view.GameLight : i == view.LastGame && view.GameLight < 1 ? 1 - view.GameLight : 0;
                using (var path = Rounded(box, 3 * scale))
                {
                    using (var fill = new SolidBrush(Blend(t.ChargeOff, t.Text, on))) g.FillPath(fill, path);
                    // Lit under the mouse; outside performance mode by its glow, which swells and fades.
                    int lift = view.Framed ? (int)(GlowLift * (i < view.Glow.Length ? view.Glow[i] : 0)) : hover == first + i ? HoverLift : 0;
                    if (on < 1 && lift > 0)
                    {
                        using var lit = new SolidBrush(Color.FromArgb(lift, t.Text));
                        g.FillPath(lit, path);
                    }
                    g.DrawPath(edge, path);
                }
                if (view.Framed && on > 0) // the game on show, framed a little way out, fading with its light
                {
                    using var frame = new Pen(Color.FromArgb((int)(200 * on), t.Text), 1 * scale);
                    using var around = Rounded(RectangleF.Inflate(box, FrameOut * scale, FrameOut * scale), 4 * scale);
                    g.DrawPath(frame, around);
                }
                using var word = new SolidBrush(Blend(t.Dim, t.Screen, on));
                Text(g, names[i], font, word, x + pad - inks[i].Left, MathF.Round(top + height / 2 - (inks[i].Top + inks[i].Height / 2)), Typographic);
                var seen = RectangleF.Intersect(box, sight);
                hits[first + i] = seen.Width > 0 ? seen : RectangleF.Empty;
                x += widths[i] + gap;
            }
            g.Clip = clip;
            // Buttons out of sight at either side: the table's fade and dashed line, along that side, as
            // tall as the frame reaches, the line two pixels outside where the buttons show, so they
            // don't shine through it.
            float fadeDepth = 12 * scale;
            if (scrolled > 0) DrawScrollFade(g, sight.Top, sight.Bottom, sight.Left - 2 * scale, below: true, fadeDepth, 0, scale, 55, 248, sideways: true);
            if (scrolled < maxScroll) DrawScrollFade(g, sight.Top, sight.Bottom, sight.Right + 2 * scale, below: false, fadeDepth, 0, scale, 55, 248, sideways: true);
            placed(new GameStrip(first, games, barArea, thumb, maxScroll));
        });
    }

    /// <summary>The stats table's fixed columns, in pixels; the advice takes what is left of the line.</summary>
    private readonly record struct StatsColumns(float Number, float You, float Blind, float Cheat, float Luck, float Change, float Gap)
    {
        // All the fixed columns together.
        public float Fixed => Number + You + Blind + Cheat + Luck + Change;
    }

    /// <summary>
    /// Under the stats window's title: what the trace shows and, when any move was played with cheat
    /// mode on, how many, in red, one size smaller, after a dot with the same gap on each side. The
    /// count is centred on the label's capitals, as is the dot.
    /// </summary>
    private static Row TraceLabelRow(IReadOnlyList<MoveStat> moves, OverlayTheme t, Fonts fonts, float scale) =>
        new(fonts.Small.GetHeight(96f), (g, r) =>
        {
            float y = MathF.Round(r.Y); // whole pixels, so text lands where Ink measured it
            string label = Caps(t, AdviceText.StatsTraceLabel);
            // Everything here is drawn without GDI+'s side padding and placed by its ink (see Ink), the
            // label starting where a padded line would, so it stays in line with the title above.
            float lx = r.X + SidePad(g, fonts.Small, OneLine);
            using (var dim = new SolidBrush(t.Dim)) Text(g, label, fonts.Small, dim, lx, y, Typographic);
            int cheated = moves.Count(m => m.Cheat);
            if (cheated == 0) return;
            var count = fonts.Count;
            using var red = new SolidBrush(OverlayTheme.CheatRed);
            float gap = 9 * scale; // either side of the dot: room enough that it reads as a separator
            var labelInk = Ink(label, fonts.Small);
            float middle = y + CapMiddle(fonts.Small); // the middle of the label's capitals (its comma dips below them)
            // The dot: the same gap from the label's last letter as from the count's first, on that middle.
            var dotInk = Ink("·", fonts.Small);
            float dotLeft = lx + labelInk.Right + gap;
            Text(g, "·", fonts.Small, red, dotLeft - dotInk.Left, middle - dotInk.Top - dotInk.Height / 2, Typographic);
            // The count, one size smaller, its capitals on the same middle, then 1px down: centred
            // exactly, they read a pixel high beside the label.
            string text = Caps(t, AdviceText.CheatMoves(cheated, moves.Count));
            var countInk = Ink(text, count);
            float countLeft = dotLeft + dotInk.Width + gap;
            Text(g, text, count, red, countLeft - countInk.Left, middle - CapMiddle(count) + MathF.Round(1 * scale), Typographic);
        });

    /// <summary>
    /// The info page's lines for the graph's marks (<see cref="AdviceText.StatsGraphMarks"/>): each mark's
    /// swatch and name as its key above the graph has them, then what it means, lined up in a column.
    /// </summary>
    private static IEnumerable<Row> GraphMarkRows(Font font, OverlayTheme t, float width, float scale)
    {
        float indent = 8 * scale, nameAt = indent + (SwatchSize + 4) * scale;
        float textAt = nameAt + AdviceText.StatsGraphMarks.Max(m => MeasureWidth(Caps(t, m.Label), font)) + 8 * scale;
        yield return Spacer(2 * scale);
        foreach (var (label, text) in AdviceText.StatsGraphMarks)
        {
            string name = Caps(t, label);
            bool blind = label == AdviceText.BlindLabel;
            var words = DrawnParagraph(text, font, t.Dim, width - textAt);
            yield return new(words.Height + 2 * scale, (g, r) =>
            {
                float y = MathF.Round(r.Y);
                DrawSwatch(g, r.X + indent, y, blind, tinted: label != AdviceText.SeenLabel, font, t, scale);
                using (var ink = new SolidBrush(blind ? InfoLabelColor(t) : OverlayTheme.CheatRed)) Text(g, name, font, ink, r.X + nameAt, y);
                words.Draw(g, new RectangleF(r.X + textAt, y, r.Width - textAt, words.Height));
            });
        }
    }

    /// <summary>A key's swatch, in 96-dpi pixels.</summary>
    private const float SwatchSize = 10;

    /// <summary>
    /// A key's swatch beside text drawn at <paramref name="y"/>: its tint with its bar 1px off it, blind's
    /// green and above, cheat's red and below. Not <paramref name="tinted"/>: the bar alone.
    /// </summary>
    private static void DrawSwatch(Graphics g, float x, float y, bool blind, bool tinted, Font font, OverlayTheme t, float scale)
    {
        float sw = SwatchSize * scale, gap = MathF.Round(scale), barH = MathF.Round(2 * scale);
        float sy = MathF.Round(y + CapMiddle(font) - sw / 2); // whole pixels: crisp edges, clean 1px gaps
        float bx = MathF.Round(x), by = blind ? sy + MathF.Round(scale) : sy - MathF.Round(2 * scale);
        using var band = new SolidBrush(blind ? Color.FromArgb(26, t.Text) : Color.FromArgb(60, OverlayTheme.CheatRed));
        using var bar = new SolidBrush(blind ? Color.FromArgb(200, t.Text) : Color.FromArgb(230, OverlayTheme.CheatRed));
        if (tinted) g.FillRectangle(band, bx, by, sw, sw);
        g.FillRectangle(bar, bx, blind ? by - gap - barH : by + sw + gap, sw, barH);
    }

    /// <summary>
    /// The trace's keys, right to left ending at <paramref name="right"/>, their text drawn at
    /// <paramref name="y"/>: each a swatch of its tint with its bar, 1px off it (blind's above, cheat's
    /// below), as on the trace. The boxes start centred on their key's capitals (see CapMiddle), then
    /// blind's sits 1px lower and cheat's 2px higher, which reads level once each has its bar.
    /// </summary>
    /// <returns>The space the keys take, for the trace's high mark to keep clear of (empty when there are none).</returns>
    private static RectangleF DrawTraceKeys(Graphics g, float right, float y, IReadOnlyList<MoveStat> moves, OverlayTheme t, Fonts fonts, float scale)
    {
        bool anyBlind = moves.Any(m => m.Blind), anyCheat = moves.Any(m => m.Cheat), anySeen = moves.Any(m => m.Seen);
        if (!anyBlind && !anyCheat && !anySeen) return RectangleF.Empty;
        float sw = SwatchSize * scale, kx = right;
        // The shells cheat mode showed, just the bar, then left of it cheat mode itself: it always comes first.
        if (anySeen) RedKey(AdviceText.SeenLabel, tinted: false);
        if (anyCheat) RedKey(AdviceText.CheatLabel, tinted: true);
        void RedKey(string label, bool tinted)
        {
            string key = Caps(t, label);
            kx -= g.MeasureString(key, fonts.Small).Width;
            using (var keyInk = new SolidBrush(OverlayTheme.CheatRed)) Text(g, key, fonts.Small, keyInk, kx, y);
            DrawSwatch(g, kx - sw - 4 * scale, y, blind: false, tinted, fonts.Small, t, scale);
            kx -= sw + 4 * scale + 14 * scale;
        }
        if (anyBlind)
        {
            string key = Caps(t, AdviceText.BlindLabel);
            kx -= g.MeasureString(key, fonts.Small).Width;
            using (var keyInk = new SolidBrush(t.Dim)) Text(g, key, fonts.Small, keyInk, kx, y);
            kx = MathF.Round(kx - sw - 4 * scale);
            DrawSwatch(g, kx, y, blind: true, tinted: true, fonts.Small, t, scale);
        }
        else kx += 14 * scale; // the red keys alone: back to its box's left edge
        return RectangleF.FromLTRB(kx, y - 4 * scale, right, y + fonts.Small.GetHeight(96f) + 2 * scale);
    }

    private const float MoveTipWidth = 240;

    /// <summary>
    /// The move box's width for this match: at least <see cref="MoveTipWidth"/>, and wide enough for
    /// the longest of every move's lines (its advice on one line, "Followed · Blind mode · Cheat mode",
    /// its luck, its chance), so every move's box is the same width and nothing in it runs off the edge.
    /// </summary>
    private static float MoveTipWidthFor(Graphics g, IReadOnlyList<MoveStat> moves, OverlayTheme t, Fonts fonts, float scale)
    {
        float widest = 0;
        foreach (var m in moves)
        {
            string you = FollowedLine(m, t) + (CheatWord(m, t) is { } word ? " · " + word : "");
            widest = Math.Max(widest, g.MeasureString(Caps(t, m.Advice), fonts.Body, PointF.Empty, OneLine).Width);
            widest = Math.Max(widest, g.MeasureString(you, fonts.Small, PointF.Empty, OneLine).Width);
            widest = Math.Max(widest, g.MeasureString(Caps(t, AdviceText.ChanceStep(m.Before, m.After)), fonts.Small, PointF.Empty, OneLine).Width);
            if (m.Luck is { Length: > 0 } luck) widest = Math.Max(widest, g.MeasureString(Caps(t, luck), fonts.Small, PointF.Empty, OneLine).Width);
        }
        return Math.Max(MoveTipWidth * scale, MathF.Ceiling(widest) + 2 * 8 * scale + 2 * scale); // its padding each side, and a hair to spare
    }

    /// <summary>"Cheat mode", or "Shells seen" with it off but its shells known, for the move box; null for neither.</summary>
    private static string? CheatWord(MoveStat m, OverlayTheme t) =>
        m.Cheat ? Caps(t, AdviceText.CheatLabel) : m.Seen ? Caps(t, AdviceText.SeenLabel) : null;

    /// <summary>"Followed" or "Ignored · Blind mode", for the move box; cheat mode comes after it, in its own colour.</summary>
    private static string FollowedLine(MoveStat m, OverlayTheme t) =>
        Caps(t, AdviceText.FollowedLabel(m.Followed)) + (m.Blind ? " · " + Caps(t, AdviceText.BlindLabel) : "");

    /// <summary>
    /// The box for the move under the mouse: "Move 5" and the change, the whole advice (wrapped), the
    /// win chance at that move and the next, followed or ignored, and any luck. Beside the trace's
    /// cursor, right of <paramref name="near"/> (or left where there is no room), kept within
    /// <paramref name="bounds"/>.
    /// </summary>
    private static void DrawMoveTip(Graphics g, int index, MoveStat m, float width, RectangleF near, RectangleF bounds, OverlayTheme t, Fonts fonts, float scale)
    {
        // Box size and the text it holds; never wider than the window it is in (then the advice wraps).
        float pad = 8 * scale, w = Math.Min(width, bounds.Width), inner = w - 2 * pad;
        float small = fonts.Small.GetHeight(96f);
        string head = Caps(t, AdviceText.MoveLabel(index + 1)), change = AdviceText.Change(m.Change);
        string advice = Caps(t, m.Advice);
        string chance = Caps(t, AdviceText.ChanceStep(m.Before, m.After));
        string you = FollowedLine(m, t);
        string? cheat = CheatWord(m, t); // after it and a dot, in cheat mode's red
        bool lucky = m.Luck is { Length: > 0 }; // on a line of its own: beside the rest it ran out of room
        float adviceH = (float)Math.Ceiling(g.MeasureString(advice, fonts.Body, (int)inner).Height);
        // Height: heading, advice, chance, followed, and luck if any.
        float h = 2 * pad + small + 2 * scale + adviceH + 4 * scale + (lucky ? 3 : 2) * small;

        // Beside the trace's cursor: to its right, or left where there's no room.
        float cx = near.X + near.Width / 2, gap = 12 * scale;
        float x = cx + gap + w <= bounds.Right ? cx + gap : cx - gap - w;
        float y = near.Y + near.Height / 2 - h / 2;
        var box = new RectangleF(Math.Clamp(x, bounds.Left, Math.Max(bounds.Left, bounds.Right - w)), Math.Clamp(y, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - h)), w, h);

        DrawTipBox(g, box, t, scale);
        // Colours for the change and the "followed" word.
        using var dim = new SolidBrush(t.Dim);
        using var ink = new SolidBrush(t.Text);
        using var changeInk = new SolidBrush(ChangeColor(m.Change, t));
        using var youInk = new SolidBrush(m.Followed ? t.Good : t.Even);
        float tx = box.X + pad, ty = box.Y + pad;
        // Heading and change on the first line, then the advice, the chance, and followed or not.
        Text(g, head, fonts.Small, dim, new RectangleF(tx, ty, inner, small), OneLine);
        Text(g, change, fonts.Small, changeInk, new RectangleF(tx, ty, inner, small), RightLine);
        ty += small + 2 * scale;
        Text(g, advice, fonts.Body, ink, new RectangleF(tx, ty, inner, adviceH + 1), Wrapped);
        ty += adviceH + 4 * scale;
        Text(g, chance, fonts.Small, ink, new RectangleF(tx, ty, inner, small), OneLine);
        Text(g, you, fonts.Small, youInk, new RectangleF(tx, ty + small, inner, small), OneLine);
        if (cheat != null)
        {
            // The whole line is laid out as one string, so the dot before Cheat mode gets the same
            // gaps as the one before Blind mode. The part from that dot on is drawn again in red over
            // the rest, clipped to where the layout puts it, and Cheat mode itself gets Lucky's soft
            // bloom (the halo copies clipped to the word, moved with each copy, as BloomSignature does).
            string line = you + " · " + cheat;
            var at = new RectangleF(tx, ty + small, box.Right - tx, small);
            using var measure = (StringFormat)OneLine.Clone();
            measure.SetMeasurableCharacterRanges([new CharacterRange(you.Length, line.Length - you.Length), new CharacterRange(line.Length - cheat.Length, cheat.Length)]);
            var regions = g.MeasureCharacterRanges(line, fonts.Small, at, measure);
            RectangleF tail = regions[0].GetBounds(g), word = regions[1].GetBounds(g);
            foreach (var region in regions) region.Dispose();
            BloomWord(g, line, fonts.Small, OverlayTheme.CheatRed, at, OneLine, word, fonts.Small.Size / (12 * t.FontScale), 1); // Lucky's
            // The red over the dot and the word: everything right of where the tail starts.
            var saved = g.Save();
            g.IntersectClip(new RectangleF(tail.X, at.Y - small, box.Right - tail.X, 3 * small));
            using var red = new SolidBrush(OverlayTheme.CheatRed);
            Text(g, line, fonts.Small, red, at, OneLine);
            g.Restore(saved);
        }
        if (lucky) DrawLuck(g, Caps(t, m.Luck!), fonts.Small, tx, ty + 2 * small, tx + inner, small); // under it, in its colours
    }

    /// <summary>
    /// One line of the stats table, in <paramref name="c"/>'s columns: the move's number, advice,
    /// followed or not, blind mode and cheat mode (a box each, ticked when on; null for the heading,
    /// which names the columns, with a short bar where each column ends), luck and change. A mode no
    /// move in the match was played in has its heading and boxes dulled.
    /// </summary>
    private static void DrawStatsLine(Graphics g, RectangleF r, StatsColumns c, string number, string advice, string you, bool? blind, bool? cheat, string luck, string change,
        Font font, Color text, Color youColor, Color luckColor, Color changeColor, bool blindUsed = true, bool cheatUsed = true)
    {
        // Each column's left edge, worked out from the right.
        float changeX = r.Right - c.Change, luckX = changeX - c.Luck, cheatX = luckX - c.Cheat, blindX = cheatX - c.Blind, youX = blindX - c.You, adviceX = r.X + c.Number;
        using var dim = new SolidBrush(Theme.Dim);
        using var ink = new SolidBrush(text);
        using var youInk = new SolidBrush(youColor);
        using var luckInk = new SolidBrush(luckColor);
        using var changeInk = new SolidBrush(changeColor);
        float half = c.Gap / 2; // each column's content keeps this far from the dividers either side of it
        Text(g, number, font, dim, new RectangleF(r.X, r.Y, adviceX - r.X - 2, r.Height), OneLine);
        Text(g, advice, font, ink, new RectangleF(adviceX + half, r.Y, youX - adviceX - c.Gap, r.Height), OneLine);
        // The heading centred between its bars, Followed and Ignored from the left.
        Text(g, you, font, youInk, new RectangleF(youX + half, r.Y, c.You - c.Gap, r.Height), blind == null ? CenteredLine : OneLine);
        // The heading row names the Blind and Cheat columns; a move row shows a tick box in each.
        if (blind is not { } blindOn)
        {
            using var blindInk = new SolidBrush(blindUsed ? Theme.Dim : Color.FromArgb(UnusedHeadAlpha, Theme.Dim));
            using var red = new SolidBrush(cheatUsed ? OverlayTheme.CheatRed : Color.FromArgb(UnusedHeadAlpha, OverlayTheme.CheatRed));
            Text(g, Caps(Theme, "Blind"), font, blindInk, new RectangleF(blindX + half, r.Y, c.Blind - c.Gap, r.Height), CenteredLine);
            Text(g, Caps(Theme, "Cheat"), font, red, new RectangleF(cheatX + half, r.Y, c.Cheat - c.Gap, r.Height), CenteredLine);
            // A short faint bar where each heading's column ends, like a | between them, none after the last.
            float barW = Math.Max(1, MathF.Round(r.Height / StatsRowHeight)); // 1px at the window's usual size, wider as it scales
            using var bar = new Pen(Color.FromArgb(110, Theme.Dim), barW);
            float top = r.Y + r.Height * 0.2f, bottom = r.Bottom - r.Height * 0.2f;
            foreach (float x in new[] { adviceX, youX, blindX, cheatX, luckX, changeX })
            {
                float bx = MathF.Round(x) + barW % 2 / 2; // on whole pixels: crisp
                g.DrawLine(bar, bx, top, bx, bottom);
            }
        }
        else
        {
            DrawTickBox(g, r, blindX + half, c.Blind - c.Gap, blindOn, text, text, blindUsed ? 1 : UnusedBoxFade);
            DrawTickBox(g, r, cheatX + half, c.Cheat - c.Gap, cheat == true, OverlayTheme.CheatRed, Color.FromArgb(255, 90, 80), cheatUsed ? 1 : UnusedBoxFade);
        }
        if (blind == null) Text(g, luck, font, luckInk, new RectangleF(luckX + half, r.Y, c.Luck - c.Gap, r.Height), OneLine); // the heading
        else DrawLuck(g, luck, font, luckX + half, r.Y, luckX + c.Luck, r.Height); // its box runs on to the bar: cut to the pixel, GDI+ would trim the last letter
        Text(g, change, font, changeInk, new RectangleF(changeX, r.Y, c.Change, r.Height), RightLine);
    }

    /// <summary>How much of the Blind or Cheat heading, and of its boxes, shows when the match never used that mode.</summary>
    private const int UnusedHeadAlpha = 90;
    private const float UnusedBoxFade = 0.5f;

    /// <summary>
    /// A small square centred in a column of the stats table. Ticked: its edge in
    /// <paramref name="edge"/> with a soft glow around it, and a check mark in <paramref name="tick"/>;
    /// unticked: a faint edge only, fainter still by <paramref name="fade"/>.
    /// </summary>
    private static void DrawTickBox(Graphics g, RectangleF line, float x, float width, bool on, Color edge, Color tick, float fade = 1)
    {
        float box = Math.Min(line.Height - 6, width * 0.3f);
        DrawTickSquare(g, x + (width - box) / 2, line.Y + (line.Height - box) / 2, box, on, edge, tick, fade);
    }

    /// <summary>
    /// The tick box itself, its top left at (<paramref name="bx"/>, <paramref name="by"/>), <paramref name="box"/>
    /// wide: the stats table's (<see cref="DrawTickBox"/>) and the bug report's.
    /// </summary>
    private static void DrawTickSquare(Graphics g, float bx, float by, float box, bool on, Color edge, Color tick, float fade = 1)
    {
        using (var pen = new Pen(on ? edge : Color.FromArgb((int)(110 * fade), Theme.Dim), Math.Max(1, box / 9)))
            g.DrawRectangle(pen, bx, by, box, box);
        if (!on) return;
        PointF[] check = [new PointF(bx + box * 0.2f, by + box * 0.55f), new PointF(bx + box * 0.42f, by + box * 0.78f), new PointF(bx + box * 0.82f, by + box * 0.22f)];
        float stroke = Math.Max(1.2f, box / 6);
        // A soft glow behind the check mark only, in the box's colour: wider, fainter strokes of the
        // same path under it, widest first. The box itself has none.
        foreach (var (spread, alpha) in TickGlow)
        {
            using var glow = new Pen(Color.FromArgb(alpha, edge), stroke * spread) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(glow, check);
        }
        using var mark = new Pen(tick, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(mark, check);
    }

    private static readonly (float Spread, int Alpha)[] TickGlow = [(3.2f, 22), (2.2f, 40)];

    /// <summary>
    /// A move's luck, each part in its colour: what went against you (Unlucky, Dealer lucky) in red,
    /// what went your way (Lucky, Dealer unlucky) in the theme's green (Good, which stays green in cheat
    /// mode, as Followed does), Lucky with a soft bloom. Left to right from <paramref name="x"/>, cut off at
    /// <paramref name="right"/>.
    /// </summary>
    private static void DrawLuck(Graphics g, string luck, Font font, float x, float y, float right, float height)
    {
        // Keep the stepping in line with LuckWidth, which sizes the column for it.
        var t = Theme;
        var parts = luck.Split(", ");
        using var bad = new SolidBrush(t.Bad);
        using var good = new SolidBrush(t.Good);
        using var dim = new SolidBrush(t.Dim);
        // Draw each part, with a dim comma between them, until the column runs out.
        for (int i = 0; i < parts.Length && x < right; i++)
        {
            string part = parts[i];
            // Bad luck for you reads red.
            bool against = part.StartsWith("Unlucky", StringComparison.OrdinalIgnoreCase) || part.StartsWith("Dealer lucky", StringComparison.OrdinalIgnoreCase);
            var at = new RectangleF(x, y, right - x, height);
            if (against) Text(g, part, font, bad, at, TightLine);
            else if (part.StartsWith("Lucky", StringComparison.OrdinalIgnoreCase)) // yours: green, glowing like the version's check
                DrawBloomed(g, part, font, t.Good, at, TightLine, font.Size / (12 * t.FontScale));
            else Text(g, part, font, good, at, TightLine);
            // Step past the part (MeasureString adds a little slack, hence the -3).
            x += g.MeasureString(part, font, PointF.Empty, TightLine).Width - 3;
            if (i == parts.Length - 1 || x >= right) break;
            Text(g, ",", font, dim, new RectangleF(x, y, right - x, height), TightLine);
            x += g.MeasureString(", ", font, PointF.Empty, TightLine).Width - 3;
        }
    }

    /// <summary>How wide <see cref="DrawLuck"/> draws <paramref name="luck"/>: part by part, with its commas, stepped as it steps.</summary>
    private static float LuckWidth(Graphics g, string luck, Font font)
    {
        if (luck.Length == 0) return 0;
        var parts = luck.Split(", ");
        float x = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0) x += g.MeasureString(", ", font, PointF.Empty, TightLine).Width - 3;
            // The last part is drawn whole, its own slack included; the ones before step on past theirs less 3.
            x += g.MeasureString(parts[i], font, PointF.Empty, TightLine).Width - (i < parts.Length - 1 ? 3 : 0);
        }
        return x;
    }

    /// <summary>
    /// The win chance as a heart-monitor trace: a faint grid like ECG paper, the line in phosphor
    /// green with a soft glow, sharp corners at each move and straight drops where a round ended, and
    /// the highest and lowest points marked with their percentage each time the trace gets back to them. Sets each move's slice of the trace
    /// in <paramref name="zones"/>, and with a move <paramref name="hovered"/> puts a cursor on it and
    /// returns the spot of its point (for the box beside it).
    /// </summary>
    private static RectangleF DrawTrace(Graphics g, RectangleF r, MatchStats stats, OverlayTheme t, Fonts fonts, float scale, int hovered, RectangleF[] zones)
    {
        // The win chance after each move, and the room for the side labels and high/low marks.
        var points = stats.Trace();
        float labelW = g.MeasureString("100%", fonts.Small).Width + 4 * scale;
        float markRoom = fonts.Small.GetHeight(96f) + 8 * scale; // the high's label above, the low's below
        var plot = RectangleF.FromLTRB(r.X + labelW, r.Y + markRoom, r.Right - 4 * scale, r.Bottom - markRoom);
        int steps = Math.Max(1, stats.Moves.Count);

        // ECG paper: a fine grid, every 25% a stronger line, labelled on the left.
        using var fine = new Pen(Color.FromArgb(40, t.Dim), 1);
        using var strong = new Pen(Color.FromArgb(80, t.Dim), 1);
        using var dim = new SolidBrush(t.Dim);
        int every = steps > 40 ? 5 : 1; // a line per move, or per five on a long match
        for (int i = 0; i <= steps; i += every)
        {
            float x = plot.X + plot.Width * i / steps;
            g.DrawLine(fine, x, plot.Top, x, plot.Bottom);
        }
        for (int q = 0; q <= 4; q++)
        {
            float y = plot.Bottom - plot.Height * q / 4;
            g.DrawLine(q % 2 == 0 ? strong : fine, plot.Left, y, plot.Right, y);
            if (q % 2 == 0) Text(g, $"{q * 25}%", fonts.Small, dim, new RectangleF(r.X, y - 8 * scale, labelW - 4 * scale, 16 * scale), RightMiddle);
        }
        // Moves played in blind mode: their stretch of the trace is tinted, with a bar along the top.
        // Moves played with cheat mode on: tinted red, with a red bar along the bottom. A move with
        // Cheat mode off but its shells seen: just the red bar. A move with
        // both has blind's tint on the top half and cheat's on the bottom, split at the 50% line.
        // The tints go over the grid: inside blind's, the grid is drawn again in its brighter green,
        // so it shows as much there as under cheat's red. Their keys go in the top right corner.
        bool anyBlind = stats.Moves.Any(m => m.Blind), anyRed = stats.Moves.Any(m => m.Cheat || m.Seen);
        if (anyBlind || anyRed)
        {
            using var band = new SolidBrush(Color.FromArgb(26, t.Text));
            using var bar = new SolidBrush(Color.FromArgb(200, t.Text)); // the bright text colour, about as strong as cheat's red bar
            using var redBand = new SolidBrush(Color.FromArgb(46, OverlayTheme.CheatRed));
            using var redBar = new SolidBrush(Color.FromArgb(230, OverlayTheme.CheatRed));
            using var blindGrid = new Pen(Color.FromArgb(34, t.Text), 1);
            float mid = plot.Top + plot.Height / 2;
            for (int i = 0; i < stats.Moves.Count; i++)
            {
                var m = stats.Moves[i];
                float x0 = plot.X + plot.Width * i / steps, x1 = plot.X + plot.Width * (i + 1) / steps;
                if (m.Blind)
                {
                    float bottom = m.Cheat ? mid : plot.Bottom;
                    g.FillRectangle(band, x0, plot.Top, x1 - x0, bottom - plot.Top);
                    g.FillRectangle(bar, x0, MathF.Round(plot.Top - 3 * scale), x1 - x0, MathF.Round(2 * scale)); // whole pixels, like cheat's: no half-lit row
                    for (int q = 0; q <= 4; q++)
                    {
                        float y = plot.Bottom - plot.Height * q / 4;
                        if (y >= plot.Top - 0.5f && y <= bottom + 0.5f) g.DrawLine(blindGrid, x0, y, x1, y);
                    }
                    foreach (float x in new[] { x0, x1 })
                        if (every == 1 || (x == x0 ? i : i + 1) % every == 0) g.DrawLine(blindGrid, x, plot.Top, x, bottom);
                }
                if (m.Cheat)
                {
                    float top = m.Blind ? mid : plot.Top;
                    g.FillRectangle(redBand, x0, top, x1 - x0, plot.Bottom - top);
                }
                if (m.Cheat || m.Seen)
                {
                    g.FillRectangle(redBar, x0, MathF.Round(plot.Bottom + 1 * scale), x1 - x0, MathF.Round(2 * scale));
                }
            }
        }
        // Their keys, at the trace's top right, so they read as part of it; the high mark keeps clear of them.
        var keys = DrawTraceKeys(g, r.Right, MathF.Round(r.Y), stats.Moves, t, fonts, scale);

        // Each move's slice: from halfway back to the move before to halfway on to the next (the
        // first from the left edge, the last on to the end of the trace).
        int count = stats.Moves.Count;
        for (int i = 0; i < count; i++)
        {
            float half = plot.Width / steps / 2, x = plot.X + plot.Width * i / steps;
            float left = i == 0 ? r.X : x - half, right = i == count - 1 ? r.Right : x + half;
            zones[i] = RectangleF.FromLTRB(left, r.Top, right, r.Bottom);
        }
        if (points.Count == 0) return RectangleF.Empty;

        // Where a (move, chance) pair lands on the plot.
        PointF At((int Move, double Chance) p) => new(plot.X + plot.Width * p.Move / steps, plot.Bottom - (float)(plot.Height * p.Chance));
        var line = points.Select(At).ToArray();
        var color = t.Good;
        if (line.Length > 1)
        {
            // A wider faint line under the trace for the glow, in themes that glow.
            if (t.GlowAlpha > 0)
                foreach (float w in TraceGlowWidths)
                {
                    using var halo = new Pen(Color.FromArgb(t.GlowAlpha / 2, color), w * scale) { LineJoin = LineJoin.Miter };
                    g.DrawLines(halo, line);
                }
            using var pen = new Pen(color, 1.6f * scale) { LineJoin = LineJoin.Miter };
            g.DrawLines(pen, line);
        }
        // The blip at the end of the trace, like the monitor's moving dot.
        using (var dot = new SolidBrush(color)) g.FillEllipse(dot, line[^1].X - 2.5f * scale, line[^1].Y - 2.5f * scale, 5 * scale, 5 * scale);

        // The hovered move: a dashed cursor down the trace, a dot on its win chance and a ring on the next one.
        var spot = RectangleF.Empty;
        if (hovered >= 0 && hovered < count)
        {
            var m = stats.Moves[hovered];
            var from = At((hovered, m.Before));
            var to = At((hovered + 1, m.After));
            using var cursor = new Pen(Color.FromArgb(150, t.Text), 1 * scale) { DashStyle = DashStyle.Dash };
            g.DrawLine(cursor, from.X, plot.Top, from.X, plot.Bottom);
            using var ink = new SolidBrush(t.Text);
            using var ring = new Pen(t.Text, 1.4f * scale);
            g.FillEllipse(ink, from.X - 3.5f * scale, from.Y - 3.5f * scale, 7 * scale, 7 * scale);
            g.DrawEllipse(ring, to.X - 3.5f * scale, to.Y - 3.5f * scale, 7 * scale, 7 * scale);
            spot = new RectangleF(from.X, from.Y, 0, 0);
        }

        // The highest high and the lowest low, with their percentage: each time the trace gets back to
        // either, but once per stretch it stays there (only where it first reaches it). A level is its
        // percentage as shown, so points that read the same count as the same high or low.
        // Every point counts, round ends in the middle of the match included, except the very last:
        // the match's finish at the trace's right edge (won or lost) isn't a move anyone played.
        bool IsMove(int i) => points.Count == 1 || i < points.Count - 1;
        int high = -1, low = -1;
        // Find the highest and lowest points.
        for (int i = 0; i < points.Count; i++)
        {
            if (!IsMove(i)) continue;
            if (high < 0 || points[i].Chance > points[high].Chance) high = i;
            if (low < 0 || points[i].Chance < points[low].Chance) low = i;
        }
        if (high < 0) return spot;
        string highest = AdviceText.Percent(points[high].Chance), lowest = AdviceText.Percent(points[low].Chance);
        bool AtTop(int i) => IsMove(i) && AdviceText.Percent(points[i].Chance) == highest;
        // A flat trace reads the same high and low: marked once, as the high.
        bool AtBottom(int i) => lowest != highest && IsMove(i) && AdviceText.Percent(points[i].Chance) == lowest;
        var labels = new List<RectangleF>(); // the percentages drawn so far: a mark that would cover one gets its arrow alone
        // The match's start, at the trace's left edge, is never marked, nor the rest of a stretch that
        // starts there: only a later return to that high or low gets its arrow.
        for (int i = 1; i < points.Count; i++)
        {
            if (AtTop(i) && !AtTop(i - 1)) Mark(i, above: true);
            else if (AtBottom(i) && !AtBottom(i - 1)) Mark(i, above: false);
        }
        return spot;

        void Mark(int i, bool above)
        {
            // A small arrow at the point and its percentage over or under it.
            var p = line[i];
            string label = AdviceText.Percent(points[i].Chance);
            var size = g.MeasureString(label, fonts.Small);
            // m: the arrow's size; off: the gap between the line and the arrow's tip, enough that the
            // line, coming in or going out steeply, doesn't run through the arrow or its percentage.
            float m = 4 * scale, off = 5 * scale, x = Math.Clamp(p.X - size.Width / 2, r.X + labelW, r.Right - size.Width);
            using var ink = new SolidBrush(t.Text);
            // Over the point, unless that would run into the trace's keys in the top right corner: then
            // under it, like the low mark, so it stays with its point.
            if (above && new RectangleF(x, p.Y - off - 1 * scale - m - size.Height, size.Width, size.Height + off + 1 * scale + m).IntersectsWith(keys))
                above = false;
            // The arrow's tip and its back, off the point upward or downward.
            float side = above ? -1 : 1, tip = p.Y + side * off, back = tip + side * m;
            g.FillPolygon(ink, [new PointF(p.X, tip), new PointF(p.X - m, back), new PointF(p.X + m, back)]);
            var at = new RectangleF(x, above ? tip - 1 * scale - m - size.Height : tip + 1 * scale + m, size.Width, size.Height);
            // Its percentage, unless a mark just before is so close that the two would overlap: the
            // arrow alone then, under the same reading.
            if (labels.Any(l => l.IntersectsWith(at))) return;
            labels.Add(at);
            DrawBloomed(g, label, fonts.Small, t.Text, at, null, scale);
        }
    }

    private static readonly float[] TraceGlowWidths = [7f, 4f];

    // ---- panel ----

    /// <summary>Lays out the title bar and rows on a transparent bitmap the size of the whole panel.</summary>
    private static PanelImage Compose(IReadOnlyList<Row> rows, PanelView view, float panelWidth, OverlayTheme t, float scale, List<BoltSpot>? bolts = null, bool titleBar = true, float titleScale = 0)
    {
        // The frame and padding around the content, and the title bar's height. The title bar can be
        // drawn at a scale of its own (titleScale): a zoomed window's stays the size of the panel's.
        float ts = titleScale > 0 ? titleScale : scale;
        float inset = t.HasFrame ? FrameInset * scale : 0, pad = Padding * scale, title = titleBar ? TitleHeight * ts : 0;
        int width = (int)Math.Ceiling(panelWidth * scale);
        int height = (int)Math.Ceiling(2 * (inset + pad) + title + rows.Sum(r => r.Height));

        // One transparent bitmap for the whole panel.
        var bmp = NewCanvas(width, height, out var g);
        HoverSpot? mark = null;
        using (g)
        {
            if (titleBar) mark = DrawTitleBar(g, view, width, MathF.Round(inset + pad), MathF.Round(inset + pad), t, ts); // whole pixels: a zoomed frame can put it on a half, which blurs the version and check mark
            float y = inset + pad + title;
            // Stack the rows down the panel under the title bar.
            foreach (var row in rows)
            {
                // Each row starts on a whole pixel (the heights add up in fractions), so text in it is crisp.
                row.Draw(g, new RectangleF(inset + pad, MathF.Round(y), width - 2 * (inset + pad), row.Height));
                y += row.Height;
            }
        }
        return new PanelImage(bmp, tab: false, bolts) { Tips = mark is { } m ? [m] : [] };
    }

    /// <summary>
    /// A transparent bitmap and its Graphics, smoothing shapes: for a frame, a screen or a board.
    /// Unlike <see cref="NewCanvas"/>, the Graphics isn't set up for the panel's text.
    /// </summary>
    internal static Bitmap Blank(int width, int height, out Graphics g)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        return bmp;
    }

    // A blank, transparent bitmap (at least 1x1) and its Graphics, set up for the panel's content and
    // text as CanvasGraphics does.
    private static Bitmap NewCanvas(int width, int height, out Graphics g)
    {
        var bmp = new Bitmap(Math.Max(1, width), Math.Max(1, height), PixelFormat.Format32bppPArgb);
        g = CanvasGraphics(bmp);
        g.Clear(Color.Transparent);
        return bmp;
    }

    /// <summary>Drawing on a panel's content, set up as it was painted.</summary>
    internal static Graphics CanvasGraphics(Bitmap bmp)
    {
        var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; // ClearType needs an opaque background
        return g;
    }

    /// <summary>
    /// The box behind the content: frame (if the theme has one; a <paramref name="tab"/>'s has no screws) and
    /// screen, at any size.
    /// </summary>
    /// <param name="screwAngles">For a pop-up: its screws at these angles, for show (the panel's turn and come out).</param>
    /// <param name="leaveOutScrew">The panel's screw twitching under the mouse (see <see cref="ScrewWiggle"/>), left
    /// off so the frame can be kept while <see cref="DrawPanelScrew"/> draws that one screw each frame; -1 for none.</param>
    public static void DrawChrome(Graphics g, Size size, bool tab, float scale, float[]? screwAngles = null, int leaveOutScrew = -1)
    {
        var t = Theme;
        if (t.HasFrame) DrawFrame(g, new RectangleF(0, 0, size.Width, size.Height), t, scale, screws: !tab, screwAngles, leaveOutScrew);
        DrawScreen(g, ScreenRect(size, tab, scale), t, scale);
    }

    /// <summary>
    /// One of the panel's screws, turned <paramref name="degreesOff"/> off its angle: the twitching one
    /// (see <see cref="ScrewWiggle"/>), drawn over a frame made without it. Nothing if it is out.
    /// </summary>
    public static void DrawPanelScrew(Graphics g, Size size, int screw, float degreesOff, float scale)
    {
        var t = Theme;
        if (!t.HasFrame || Screws.IsOut(screw)) return;
        DrawScrew(g, ScrewCentres(size, scale)[screw], Screws.Angle(screw) + degreesOff, t, scale);
    }

    /// <summary>
    /// How far down the content the title bar reaches: when a panel is taller than the screen, the
    /// rows below scroll under it and the title bar with its buttons stays put.
    /// </summary>
    public static float HeaderHeight(float scale)
    {
        var t = Theme;
        return (t.HasFrame ? FrameInset * scale : 0) + Padding * scale + TitleHeight * scale;
    }

    /// <summary>
    /// A slim bar at the right of the screen showing which part of a scrolled panel is in view:
    /// <paramref name="from"/> and <paramref name="to"/> run 0 to 1 over the whole content.
    /// </summary>
    public static void DrawScrollThumb(Graphics g, RectangleF screen, float top, float from, float to, float scale, int trackAlpha = ScrollTrackAlpha)
    {
        // Where the thumb goes; empty when everything fits.
        var thumb = ScrollThumb.Rect(screen, top, from, to, scale);
        if (thumb.IsEmpty) return;
        DrawScrollBar(g, ScrollThumb.TrackRect(screen, top, scale), thumb, Theme, trackAlpha);
    }

    // How strongly a scroll bar's track shows over the screen; over the stats table's darker ground, about half that looks the same.
    private const int ScrollTrackAlpha = 60, TableTrackAlpha = 30;

    /// <summary>
    /// Every scroll bar's look, across or down: a faint track the whole way it runs, so the part not
    /// in sight shows too, and the thumb on it. The track is a pixel slimmer than the thumb and sits on
    /// whole pixels, so it looks the same faint line wherever the bar lands.
    /// </summary>
    private static void DrawScrollBar(Graphics g, RectangleF track, RectangleF thumb, OverlayTheme t, int trackAlpha = ScrollTrackAlpha)
    {
        float round = Math.Min(thumb.Width, thumb.Height) / 2;
        bool across = track.Width > track.Height;
        float thick = Math.Max(1, MathF.Round(across ? track.Height : track.Width) - 1);
        var slim = across
            ? new RectangleF(MathF.Round(track.X), MathF.Round(track.Y + (track.Height - thick) / 2), MathF.Round(track.Width), thick)
            : new RectangleF(MathF.Round(track.X + (track.Width - thick) / 2), MathF.Round(track.Y), thick, MathF.Round(track.Height));
        using (var brush = new SolidBrush(Color.FromArgb(trackAlpha, t.ChargeOff)))
        using (var path = Rounded(slim, thick / 2)) g.FillPath(brush, path);
        using (var brush = new SolidBrush(Color.FromArgb(150, t.Dim)))
        using (var path = Rounded(thumb, round)) g.FillPath(brush, path);
    }

    /// <summary>
    /// Scrolled down: a soft fade and a faint line under the title bar at <paramref name="top"/>, so
    /// the rows read as going on above it rather than starting there.
    /// </summary>
    public static void DrawScrollFade(Graphics g, RectangleF screen, float top, float scale) =>
        DrawScrollFade(g, screen.Left, screen.Right, top, below: true, 12 * scale, Padding * scale, scale);

    /// <summary>
    /// A soft fade from the screen's colour at <paramref name="edge"/> into the rows beside it (below or
    /// above it), with a faint dashed line along the edge <paramref name="inset"/> in from each side:
    /// more rows go on past that edge. <paramref name="sideways"/>: then <paramref name="left"/> and
    /// <paramref name="right"/> are the top and bottom it runs between, <paramref name="edge"/> is an x, and
    /// "below" means to its right (more off to the left).
    /// </summary>
    private static void DrawScrollFade(Graphics g, float left, float right, float edge, bool below, float depth, float inset, float scale, int lineAlpha = 110, int fadeAlpha = 235, bool sideways = false)
    {
        var t = Theme;
        float from = below ? edge : edge - depth;
        var fade = sideways ? new RectangleF(from, left, depth, right - left) : new RectangleF(left, from, right - left, depth);
        var brushArea = sideways ? RectangleF.Inflate(fade, 1, 0) : RectangleF.Inflate(fade, 0, 1);
        Color solid = Color.FromArgb(fadeAlpha, t.Screen), clear = Color.FromArgb(0, t.Screen);
        using (var brush = new LinearGradientBrush(brushArea, below ? solid : clear, below ? clear : solid, sideways ? LinearGradientMode.Horizontal : LinearGradientMode.Vertical))
            g.FillRectangle(brush, fade);
        DrawDashedLine(g, left + inset, right - inset, edge + (below ? 0.5f : -0.5f) * scale, lineAlpha, scale, sideways);
    }

    /// <summary>
    /// The scroll fade's faint dashed line, from <paramref name="from"/> to <paramref name="to"/> at
    /// <paramref name="at"/> (down the page when <paramref name="sideways"/>), <paramref name="alpha"/> strong.
    /// </summary>
    private static void DrawDashedLine(Graphics g, float from, float to, float at, int alpha, float scale, bool sideways = false)
    {
        using var pen = new Pen(Color.FromArgb(alpha, Theme.Dim), 1 * scale) { DashPattern = [3, 2] };
        if (sideways) g.DrawLine(pen, at, from, at, to);
        else g.DrawLine(pen, from, at, to, at);
    }

    /// <summary>Where the screen sits inside a panel of <paramref name="size"/>; content outside it is hidden.</summary>
    public static RectangleF ScreenRect(Size size, bool tab, float scale)
    {
        // Tabs have a thinner frame than full panels.
        float inset = Theme.HasFrame ? (tab ? TabInset : FrameInset) * scale : 0;
        return new RectangleF(inset, inset, Math.Max(0, size.Width - 2 * inset), Math.Max(0, size.Height - 2 * inset));
    }

    /// <summary>
    /// The version beside the panel's name (see <see cref="AdviceText.VersionLabel"/>): the overlay's
    /// own build version, which is the advisor's (both get it from BuckshotAdvisor/Directory.Build.props).
    /// </summary>
    internal static readonly Version? BuildVersion = typeof(OverlayPainter).Assembly.GetName().Version;
    internal static readonly string? VersionLabel = AdviceText.VersionLabel(BuildVersion);

    /// <summary>
    /// What the start-up check found (<see cref="ModUpdate"/>), shown as a small mark after the
    /// version: a check when this is the newest release, an up arrow when a newer one is out, nothing
    /// while unknown. Set on the UI thread, then repaint.
    /// </summary>
    public static ModUpdateState UpdateState { get; set; }

    /// <summary>
    /// "BUCKSHOT ADVISOR v1.7.0" on the left ("BUCKSHOT ADVISOR [RIGGED] v1.7.0" in cheat mode), the
    /// [i], speaker (mute), eye (blind mode), [v]/[^] (expand) and [_] (minimize) buttons on the right.
    /// Blind, the eye has a stripe through it and the expand button is dulled: outline and arrow faint,
    /// no fill, so it reads as one that can't be clicked. At the recap and outside a match the eye is
    /// dulled the same way, in the state it was left in. The version is small, slanted and in lower
    /// case, whatever the theme.
    /// </summary>
    /// <returns>The hover spot of the version's update mark, when one is shown.</returns>
    private static HoverSpot? DrawTitleBar(Graphics g, PanelView view, int width, float x, float y, OverlayTheme t, float scale)
    {
        // The panel's name, top left.
        HoverSpot? markTip = null;
        using var font = t.FontAt(12, scale);
        using var dim = new SolidBrush(t.Dim);
        float after = g.MeasureString(Caps(t, "Buckshot advisor"), font).Width + 4 * scale;
        // The name on a faint band, like blind mode's stretch of the stats graph, only quieter: the
        // same small margin over and under the letters' ink at any scale, in whole pixels, so it stays
        // centred on them however big the window is drawn. A little stronger on cheat mode's darker red.
        var nameInk = Ink(Caps(t, "Buckshot advisor"), font);
        float margin = Math.Max(2, MathF.Round(2 * scale));
        float ny = MathF.Round(y); // whole pixels, so the letters land where Ink measured them
        float bandTop = ny + nameInk.Top - margin, bandBottom = ny + nameInk.Bottom + margin; // text lands where Ink measured it (see CrispY)
        using (var band = new SolidBrush(Color.FromArgb(t.IsRigged ? 26 : 16, t.Text)))
            g.FillRectangle(band, x - 2 * scale, bandTop, after - 2 * scale, bandBottom - bandTop);
        // Halfway from the dim labels to the main text: it stands out as the name, in the theme's own hue.
        using (var name = new SolidBrush(Blend(t.Dim, t.Text, 0.5f)))
            Text(g, Caps(t, "Buckshot advisor"), font, name, x + SidePad(g, font, OneLine), ny, Typographic); // drawn as Ink measures it, where a padded line would start
        if (t.IsRigged)
        {
            // Cheat mode: a red tag right after the name, boxed like a stamp, before the version.
            after += DrawRiggedTag(g, t, x + after, y, scale) + 4 * scale;
        }
        if (VersionLabel != null)
        {
            // Then the version, with the update mark after it.
            float vx = x + after - 4 * scale; // back over part of the gap after the name (or the cheat tag)
            float vy = y - 1 * scale; // the version and its mark sit 1px above the name's line
            vx += DrawVersion(g, VersionLabel, font, dim, vx, vy, t, scale);
            // The check's bloom makes it look closer to the version than it is: a little more room for it.
            float mx = vx + (UpdateState == ModUpdateState.UpToDate ? 3.5f : 1) * scale, baseline = vy + Ascent(font) - 1 * scale; // the mark 1px above the version's line
            DrawUpdateMark(g, UpdateState, mx, baseline, t, scale);
            if (AdviceText.UpdateTip(UpdateState) is { } tip)
                markTip = new HoverSpot(RectangleF.FromLTRB(mx - 3 * scale, baseline - 9 * scale, mx + 8 * scale, baseline + 2 * scale), tip, Header: true);
        }
        // A locked panel (GOD, the hatch) has no buttons.
        if (view.Locked) return markTip;

        // Each button: filled when on, faint when it can't be clicked, then its icon or letter.
        DrawButtonDivider(g, width, t, scale);
        foreach (var (button, label, on) in new[] { (PanelButton.Mute, "", false), (PanelButton.Info, "i", view.Info), (PanelButton.Blind, "", false), (PanelButton.Expand, view.Expanded ? "^" : "v", view.Expanded), (PanelButton.Minimize, "_", false) })
        {
            var r = ButtonRect(button, width, t, scale);
            bool off = view.IsOff(button);
            using var path = Rounded(r, 3 * scale);
            using var fill = new SolidBrush(on ? t.Text : t.ChargeOff);
            using var edge = new Pen(off ? Color.FromArgb(70, t.Dim) : t.Dim, 1 * scale);
            var ink = off ? Color.FromArgb(70, t.Text) : on ? t.Screen : t.Text; // off wins: an off button has no fill, so the on ink would vanish into the screen
            using var text = new SolidBrush(ink);
            if (!off) g.FillPath(fill, path);
            g.DrawPath(edge, path);
            if (button == PanelButton.Mute) DrawSpeaker(g, r, ink, view.Muted, scale);
            else if (button == PanelButton.Blind) DrawEye(g, r, ink, on ? t.Text : off ? t.Screen : t.ChargeOff, shut: view.Blind, scale);
            else if (button == PanelButton.Info) Text(g, label, font, text, r with { Y = r.Y + 2 * scale }, Centered); // the i's dot sits high in VT323: down a touch, clear of the top edge
            else if (button == PanelButton.Expand) Text(g, label, font, text, new RectangleF(r.X, r.Y + (on ? 2 : 1) * scale, r.Width, r.Height), Centered); // 1px down, to the button's middle; the ^ sits high: 1px more
            else Text(g, label, font, text, r, Centered);
        }
        return markTip;
    }

    /// <summary>
    /// Cheat mode's red RIGGED stamp, its box's left edge at <paramref name="x"/>, beside text drawn at
    /// <paramref name="y"/> in the 12px name font (the title bar and the minimized tab).
    /// </summary>
    /// <returns>The box's width.</returns>
    private static float DrawRiggedTag(Graphics g, OverlayTheme t, float x, float y, float scale)
    {
        using var tagFont = RiggedTagFont(t, scale);
        var size = g.MeasureString("RIGGED", tagFont);
        var box = new RectangleF(x, y - 1 * scale, size.Width + 2 * scale, size.Height - 1 * scale); // 1px off the bottom: the gap under the text matched the one above
        using var red = new SolidBrush(t.Bad);
        using var edge = new Pen(t.Bad, 1 * scale);
        g.DrawRectangle(edge, box.X, box.Y, box.Width, box.Height);
        // Heavier than the name, like a stamp: drawn twice, half a pixel apart (VT323 has no bold).
        Text(g, "RIGGED", tagFont, red, box.X + 2 * scale, box.Y + 1 * scale);
        Text(g, "RIGGED", tagFont, red, box.X + 2.5f * scale, box.Y + 1 * scale);
        return box.Width;
    }

    /// <summary>How wide <see cref="DrawRiggedTag"/>'s box is.</summary>
    private static float RiggedTagWidth(Graphics g, OverlayTheme t, float scale)
    {
        using var tagFont = RiggedTagFont(t, scale);
        return g.MeasureString("RIGGED", tagFont).Width + 2 * scale;
    }

    // The RIGGED tag's font, a size under the title bar's.
    private static Font RiggedTagFont(OverlayTheme t, float scale) => t.FontAt(11, scale);

    /// <summary>
    /// The mute button's speaker: a small box and cone, with two sound waves beside it, or a cross
    /// in their place while <paramref name="muted"/>.
    /// </summary>
    private static void DrawSpeaker(Graphics g, RectangleF r, Color color, bool muted, float scale)
    {
        // The speaker body: a small box and a cone opening to the right.
        float s = r.Width, x = r.X + s * 0.18f, cy = r.Y + s / 2;
        using var ink = new SolidBrush(color);
        float mouth = x + s * 0.32f; // where the cone opens
        PointF[] body =
        [
            new(x, cy - s * 0.1f), new(x + s * 0.13f, cy - s * 0.1f), new(mouth, cy - s * 0.25f),
            new(mouth, cy + s * 0.25f), new(x + s * 0.13f, cy + s * 0.1f), new(x, cy + s * 0.1f),
        ];
        g.FillPolygon(ink, body);
        using var pen = new Pen(color, 1.1f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        // Muted: an X where the waves would be.
        if (muted)
        {
            float d = s * 0.11f, mx = mouth + s * 0.2f;
            g.DrawLine(pen, mx - d, cy - d, mx + d, cy + d);
            g.DrawLine(pen, mx - d, cy + d, mx + d, cy - d);
            return;
        }
        // Two sound waves: arcs round the cone's mouth, a small one and a wider one.
        foreach (float radius in new[] { s * 0.15f, s * 0.29f })
            g.DrawArc(pen, mouth - radius, cy - radius, 2 * radius, 2 * radius, -45, 90);
    }

    /// <summary>
    /// The blind-mode button's eye: a pointed almond with a ring for the iris and a dot for the pupil,
    /// kept well inside the button's border. While blind mode is on a stripe goes through it, with a
    /// gap of <paramref name="background"/> (the button's fill) either side so the eye stays readable.
    /// </summary>
    private static void DrawEye(Graphics g, RectangleF r, Color color, Color background, bool shut, float scale)
    {
        float s = r.Width, cx = r.X + s / 2, cy = r.Y + s / 2, w = s * 0.34f, c = s * 0.253f;
        using var pen = new Pen(color, 1.2f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        // The almond outline: two curves, top lid and bottom lid.
        using var lid = new GraphicsPath();
        lid.AddBezier(cx - w, cy, cx - w / 2, cy - c, cx + w / 2, cy - c, cx + w, cy);
        lid.AddBezier(cx + w, cy, cx + w / 2, cy + c, cx - w / 2, cy + c, cx - w, cy);
        g.DrawPath(pen, lid);
        float iris = s * 0.13f, pupil = s * 0.045f;
        using var ring = new Pen(color, 0.96f * scale);
        g.DrawEllipse(ring, cx - iris, cy - iris, 2 * iris, 2 * iris);
        using var ink = new SolidBrush(color);
        g.FillEllipse(ink, cx - pupil, cy - pupil, 2 * pupil, 2 * pupil);
        // Blind mode: a stripe through the eye, with a gap of background under it.
        if (!shut) return;
        var from = new PointF(cx - s * 0.28f, cy + s * 0.24f);
        var to = new PointF(cx + s * 0.28f, cy - s * 0.24f);
        using var gap = new Pen(background, 3.6f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(gap, from, to);
        g.DrawLine(pen, from, to);
    }

    /// <summary>
    /// The version label at <paramref name="x"/>, on the title's baseline: smaller than the name and
    /// slanted with a shear, like <see cref="ItalicParagraph"/> (VT323 has no italic face). Returns its width.
    /// </summary>
    private static float DrawVersion(Graphics g, string label, Font nameFont, Brush brush, float x, float y, OverlayTheme t, float scale)
    {
        const float Slant = 0.2f;
        using var font = t.FontAt(9, scale);
        var size = g.MeasureString(label, font);
        // Share the name's baseline: the smaller font sits lower by the difference in ascent.
        float drop = Ascent(nameFont) - Ascent(font);
        // Draw through a shear so the text leans right.
        var saved = g.Transform;
        g.TranslateTransform(x + Slant * size.Height, y + drop);
        g.MultiplyTransform(new Matrix(1, 0, -Slant, 1, 0, 0));
        Text(g, label, font, brush, 0, 0);
        g.Transform = saved;
        return size.Width;
    }

    /// <summary>
    /// The update mark, a few pixels tall, standing on the title's <paramref name="baseline"/> from
    /// <paramref name="x"/>: a dim green check when up to date, an amber up arrow when a newer release
    /// is out, nothing when unknown. Drawn with lines (VT323 has neither glyph).
    /// </summary>
    private static void DrawUpdateMark(Graphics g, ModUpdateState state, float x, float baseline, OverlayTheme t, float scale)
    {
        // Nothing to show until the check has an answer.
        if (state == ModUpdateState.Unknown) return;
        float s = 5 * scale, bottom = baseline - 1 * scale;
        using var pen = new Pen(state == ModUpdateState.UpToDate ? Color.FromArgb(170, t.Good) : t.Even, 1.3f * scale)
        {
            StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round,
        };
        if (state == ModUpdateState.UpToDate)
        {
            // A steady soft bloom under the check, so "up to date" stands out (on the red of cheat mode too).
            PointF[] check = [new PointF(x, bottom - s * 0.45f), new PointF(x + s * 0.35f, bottom), new PointF(x + s, bottom - s)];
            foreach (var (width, alpha) in CheckHalos)
            {
                using var halo = new Pen(Color.FromArgb(alpha, t.Good), width * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                g.DrawLines(halo, check);
            }
            pen.Color = t.Good;
            g.DrawLines(pen, check);
        }
        else
        {
            // Newer release: an up arrow.
            float mid = x + s * 0.5f;
            g.DrawLine(pen, mid, bottom, mid, bottom - s);
            g.DrawLines(pen, [new PointF(x + s * 0.1f, bottom - s * 0.55f), new PointF(mid, bottom - s), new PointF(x + s * 0.9f, bottom - s * 0.55f)]);
        }
    }

    private static readonly (float Width, int Alpha)[] CheckHalos = [(6.5f, 28), (4.2f, 55), (2.6f, 90)];

    /// <summary>
    /// Text with a steady soft bloom around it, like the version's check mark: faint copies of it
    /// in a ring under the text, wider and fainter outside, then the text itself on top.
    /// </summary>
    private static void DrawBloomed(Graphics g, string text, Font font, Color color, RectangleF r, StringFormat? format, float scale, float strength = 1)
    {
        // Eight copies around the text for each ring.
        foreach (var (radius, alpha) in BloomRings)
        {
            using var halo = new SolidBrush(Color.FromArgb((int)Math.Round(alpha * strength), color));
            for (int k = 0; k < 8; k++)
            {
                double a = k * Math.PI / 4;
                float dx = (float)(Math.Cos(a) * radius * scale), dy = (float)(Math.Sin(a) * radius * scale);
                g.DrawString(text, font, halo, new RectangleF(r.X + dx, r.Y + dy, r.Width, r.Height), format); // a null format is GDI+'s default
            }
        }
        using var ink = new SolidBrush(color);
        Text(g, text, font, ink, r, format);
    }

    private static readonly (float Radius, int Alpha)[] BloomRings = [(2f, 14), (1.2f, 26)];

    /// <summary>
    /// A tab's "click to open", glowing and pulsing like the charges: <paramref name="pulse"/> 0..1
    /// swells the bloom (from a soft glow to twice the version check's) and the text with it.
    /// </summary>
    public static void DrawTabHint(Graphics g, TabHint hint, float pulse, float scale)
    {
        var t = Theme;
        using var font = new Font(t.Font, hint.FontPx, FontStyle.Regular, GraphicsUnit.Pixel);
        // Brighter text as it pulses.
        var color = Color.FromArgb((int)(190 + 65 * pulse), t.Text);
        var r = new RectangleF(hint.At.X, hint.At.Y, 1000 * scale, font.GetHeight(96f) + 4 * scale);
        var was = g.TextRenderingHint;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; // as on the panel, so VT323 looks the same
        DrawBloomed(g, hint.Text, font, color, r, TypographicLine, scale, 0.6f + 1.4f * pulse);
        g.TextRenderingHint = was;
    }

    /// <summary>How far below the top of a line of <paramref name="font"/> its baseline is, in pixels.</summary>
    private static float Ascent(Font font) =>
        font.Size * font.FontFamily.GetCellAscent(font.Style) / font.FontFamily.GetEmHeight(font.Style);

    // Each measured text's ink box, by text, font and size, so each is measured once.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, string, float), RectangleF> InkCache = new();
    // Exact measuring: no padding around the text, no wrapping, and trailing spaces count.
    private static readonly StringFormat Typographic = new(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces };

    /// <summary>
    /// Where <paramref name="text"/>'s ink lands, drawn with <see cref="Typographic"/> at (0, 0): font
    /// metrics only give the cell, and a pixel font's capitals (or a dot) sit well inside it, so lining
    /// things up by eye needs the ink itself. Drawn once per text, font and size, then remembered.
    /// </summary>
    private static RectangleF Ink(string text, Font font) => InkCache.GetOrAdd((text, font.FontFamily.Name, font.Size), _ =>
    {
        using var measure = new Bitmap(1, 1);
        SizeF size;
        using (var mg = Graphics.FromImage(measure)) size = mg.MeasureString(text, font, PointF.Empty, Typographic);
        int w = (int)Math.Ceiling(size.Width) + 8, h = (int)Math.Ceiling(size.Height) + 8;
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var bg = Graphics.FromImage(bmp))
        {
            bg.Clear(Color.Transparent);
            bg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var ink = new SolidBrush(Color.White);
            bg.DrawString(text, font, ink, 4, 4, Typographic);
        }
        int left = w, right = -1, top = h, bottom = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (bmp.GetPixel(x, y).A > 96)
                {
                    left = Math.Min(left, x); right = Math.Max(right, x);
                    top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                }
        return right < 0 ? RectangleF.Empty : RectangleF.FromLTRB(left - 4, top - 4, right + 1 - 4, bottom + 1 - 4);
    });

    /// <summary>
    /// How far below the drawing point the middle of a capital's ink is (see <see cref="Ink"/>), the same
    /// with or without padding.
    /// </summary>
    private static float CapMiddle(Font font) { var h = Ink("H", font); return h.Top + h.Height / 2; }

    /// <summary>
    /// A scuffed gun-metal box with a flathead screw in each corner, slots turned every which way. The
    /// panel's screws, the ones that come out, have screwdriver scratches around them; a pop-up's don't.
    /// Screw <paramref name="leaveOut"/> (the twitching one) is left off; its scratches stay.
    /// </summary>
    private static void DrawFrame(Graphics g, RectangleF r, OverlayTheme t, float scale, bool screws, float[]? screwAngles, int leaveOut)
    {
        // The rounded metal box with a light-to-dark gradient and a thin edge.
        using var path = Rounded(r, 9 * scale);
        using var fill = new LinearGradientBrush(r, Lighter(t.Frame, 0.25f), t.Frame, LinearGradientMode.Vertical);
        g.FillPath(fill, path);
        using var edge = new Pen(t.FrameEdge, 1.2f * scale);
        using var edgePath = Rounded(RectangleF.Inflate(r, -0.6f * scale, -0.6f * scale), 9 * scale);
        g.DrawPath(edge, edgePath);
        if (!screws) return;

        // A screw in each corner: turned for show on a pop-up, missing once taken out, else at its angle.
        var centres = ScrewCentres(r.Size, scale);
        for (int i = 0; i < centres.Length; i++)
        {
            var c = new PointF(r.X + centres[i].X, r.Y + centres[i].Y);
            if (screwAngles != null) { DrawScrew(g, c, screwAngles[i % screwAngles.Length], t, scale); continue; }
            // The scratches stay on the frame once the screw is out; they never run off its edge.
            var clip = g.Clip;
            g.SetClip(edgePath, CombineMode.Intersect);
            DrawScratches(g, i, c, t, scale);
            g.Clip = clip;
            if (Screws.IsOut(i)) DrawScrewHole(g, c, t, scale);
            else if (i != leaveOut) DrawScrew(g, c, Screws.Angle(i), t, scale);
        }
    }

    /// <summary>The wear on the frame around panel screw <paramref name="corner"/>: faint, thin bare-metal scratches.</summary>
    private static void DrawScratches(Graphics g, int corner, PointF c, OverlayTheme t, float scale)
    {
        using var pen = new Pen(Color.FromArgb(150, Lighter(t.Frame, 0.45f)), 0.5f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        foreach (var (from, to) in ScrewScratches.Lines(corner, c, scale)) g.DrawLine(pen, from, to);
    }

    /// <summary>A flathead screw centred on <paramref name="c"/>, its slot at <paramref name="angle"/> degrees.</summary>
    public static void DrawScrew(Graphics g, PointF c, float angle, OverlayTheme t, float scale)
    {
        float s = ScrewSize * scale;
        using var head = new SolidBrush(Lighter(t.Frame, 0.6f));
        using var rim = new Pen(Darker(t.Frame, 0.7f), 0.8f * scale);
        using var slot = new Pen(Darker(t.Frame, 0.4f), 1.1f * scale);
        // Screw head, rim, then the slot across it.
        g.FillEllipse(head, c.X - s / 2, c.Y - s / 2, s, s);
        g.DrawEllipse(rim, c.X - s / 2, c.Y - s / 2, s, s);
        double a = angle * Math.PI / 180;
        float half = s / 2 - 0.9f * scale;
        float dx = (float)Math.Cos(a) * half, dy = (float)Math.Sin(a) * half;
        g.DrawLine(slot, c.X - dx, c.Y - dy, c.X + dx, c.Y + dy);
    }

    /// <summary>The empty, threaded hole a screw came out of.</summary>
    public static void DrawScrewHole(Graphics g, PointF c, OverlayTheme t, float scale)
    {
        float s = ScrewSize * scale * 0.8f;
        using var hole = new SolidBrush(Darker(t.Frame, 0.25f));
        using var rim = new Pen(Lighter(t.Frame, 0.15f), 0.8f * scale);
        g.FillEllipse(hole, c.X - s / 2, c.Y - s / 2, s, s);
        g.DrawEllipse(rim, c.X - s / 2, c.Y - s / 2, s, s);
    }

    /// <summary>How round the screen's corners are.</summary>
    public static float ScreenRadius(RectangleF r, float scale) =>
        Math.Min((Theme.HasFrame ? 5 : 10) * scale, Math.Min(r.Width, r.Height) / 2);

    /// <summary>The screen's rounded outline, to clip to it.</summary>
    public static GraphicsPath ScreenPath(RectangleF screen, float scale) => Rounded(screen, ScreenRadius(screen, scale));

    /// <summary>The dark screen, a little brighter at the top, with scanlines.</summary>
    private static void DrawScreen(Graphics g, RectangleF r, OverlayTheme t, float scale)
    {
        if (r.Width < 1 || r.Height < 1) return;
        // The screen's rounded shape, then a vertical gradient.
        using var path = Rounded(r, ScreenRadius(r, scale));
        using (var fill = new LinearGradientBrush(r, t.ScreenTop, t.Screen, LinearGradientMode.Vertical))
            g.FillPath(fill, path);
        if (t.ScanlineAlpha <= 0) return;

        // Scanlines every 3 pixels, kept inside the screen.
        var clip = g.Clip;
        g.SetClip(path);
        using var line = new Pen(Color.FromArgb(t.ScanlineAlpha, 0, 0, 0), 1 * scale);
        for (float y = r.Top + 1; y < r.Bottom; y += 3 * scale) g.DrawLine(line, r.Left, y, r.Right, y);
        g.Clip = clip;
    }

    /// <summary>
    /// A faint bright band rolling down the screen, like the refresh bar on an old CRT.
    /// <paramref name="position"/> runs 0 to 1 from top to bottom.
    /// </summary>
    public static void DrawScanBar(Graphics g, RectangleF screen, float position, float scale)
    {
        var t = Theme;
        if (t.ScanlineAlpha <= 0 || screen.Height < 4) return;
        // The band starts just above the screen and ends just below it.
        float h = 26 * scale, y = screen.Top - h + position * (screen.Height + h);
        var band = new RectangleF(screen.Left, y, screen.Width, h);
        using var brush = new LinearGradientBrush(new RectangleF(band.X, band.Y - 1, band.Width, band.Height + 2),
            Color.FromArgb(0, t.Text), Color.FromArgb(0, t.Text), LinearGradientMode.Vertical);
        // Clear at its edges, faintly bright just below the middle.
        brush.InterpolationColors = new ColorBlend
        {
            Colors = [Color.FromArgb(0, t.Text), Color.FromArgb(14, t.Text), Color.FromArgb(0, t.Text)],
            Positions = [0f, 0.6f, 1f],
        };
        var clip = g.Clip;
        g.SetClip(screen, CombineMode.Intersect);
        g.FillRectangle(brush, band);
        g.Clip = clip;
    }

    // ---- helpers ----

    /// <summary>
    /// Text with a soft halo around it, like phosphor bleeding on an old screen. <paramref name="bold"/>
    /// thickens the letters with an outline in the same colour (VT323 has no bold face).
    /// </summary>
    private static void GlowText(Graphics g, string text, Font font, Color color, RectangleF r, StringFormat format, OverlayTheme t, float scale, bool bold = false)
    {
        // The text as a shape so it can be stroked for the glow.
        using var path = new GraphicsPath();
        path.AddString(text, font.FontFamily, (int)font.Style, font.Size, r, format);
        int alpha = t.GlowAlpha / 2;
        FillGlowing(g, path, color, t.GlowAlpha > 0 ? [(6f, alpha), (3f, alpha)] : [], bold ? 1.2f : 0, scale);
    }

    /// <summary>
    /// <paramref name="path"/> filled in <paramref name="color"/> over halos of it (each a width at 96 dpi
    /// and an alpha, widest first), then thickened by an outline <paramref name="thick"/> wide (0: none).
    /// </summary>
    private static void FillGlowing(Graphics g, GraphicsPath path, Color color, ReadOnlySpan<(float Width, int Alpha)> halos, float thick, float scale)
    {
        foreach (var (width, alpha) in halos)
        {
            using var halo = new Pen(Color.FromArgb(alpha, color), width * scale) { LineJoin = LineJoin.Round };
            g.DrawPath(halo, path);
        }
        using var fill = new SolidBrush(color);
        g.FillPath(fill, path);
        if (thick <= 0) return;
        using var outline = new Pen(color, thick * scale) { LineJoin = LineJoin.Round };
        g.DrawPath(outline, path);
    }

    /// <summary>
    /// GOD: big, centred, red, in full bloom: wide soft halos stacked under heavy letters, far
    /// past the headline's glow. Whatever the theme.
    /// </summary>
    private static Row GodRow(OverlayTheme t, float scale)
    {
        float size = 46 * t.FontScale * scale, h;
        using (var font = new Font(t.Font, size, FontStyle.Regular, GraphicsUnit.Pixel)) h = font.GetHeight(96f) * 0.8f; // VT323's line has room to spare above and below
        var family = t.Font;
        return new(h, (g, r) =>
        {
            // The word as a shape, then five halos from wide and faint to narrow and strong.
            using var path = new GraphicsPath();
            path.AddString(Caps(t, PanelViewLock.GodStatus), family, (int)FontStyle.Regular, size, r, Centered);
            FillGlowing(g, path, t.Bad, GodHalos, 1.6f, scale);
        });
    }

    private static readonly (float Width, int Alpha)[] GodHalos = [(26f, 18), (18f, 30), (12f, 48), (7f, 80), (4f, 120)];

    // A change in the win chance: green when it went up, red when it went down.
    private static Color ChangeColor(double change, OverlayTheme t) => change > 0.005 ? t.Good : change < -0.005 ? t.Bad : t.Dim;

    // Good is green, bad is red, anything else amber.
    private static Color ColorOf(Outlook o, OverlayTheme t) => o switch { Outlook.Good => t.Good, Outlook.Bad => t.Bad, _ => t.Even };

    // Upper case in themes that want it.
    private static string Caps(OverlayTheme t, string s) => t.Capitals ? s.ToUpperInvariant() : s;

    // The width left for content inside the frame and padding.
    private static float InnerWidth(float panelWidth, OverlayTheme t, float scale) =>
        (panelWidth - 2 * (t.HasFrame ? FrameInset : 0) - 2 * Padding) * scale;

    // A Graphics for measuring text when there's no bitmap yet (the screen's).
    private static Graphics Measurer()
    {
        var g = Graphics.FromHwnd(IntPtr.Zero);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        return g;
    }

    // Moves a colour toward white by a fraction.
    private static Color Lighter(Color c, float by) =>
        Color.FromArgb(c.A, c.R + (int)((255 - c.R) * by), c.G + (int)((255 - c.G) * by), c.B + (int)((255 - c.B) * by));

    // Keeps a fraction of a colour's brightness.
    private static Color Darker(Color c, float keep) =>
        Color.FromArgb(c.A, (int)(c.R * keep), (int)(c.G * keep), (int)(c.B * keep));

    // A rounded rectangle path; topOnly leaves the bottom corners square.
    internal static GraphicsPath Rounded(RectangleF r, float radius, bool topOnly = false)
    {
        var path = new GraphicsPath();
        float d = 2 * radius;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        if (topOnly)
        {
            path.AddLine(r.Right, r.Bottom, r.X, r.Bottom);
        }
        else
        {
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        }
        path.CloseFigure();
        return path;
    }

    /// <summary>The text sizes for one paint, in the theme's font.</summary>
    private sealed class Fonts : IDisposable
    {
        public Font Head { get; }
        public Font Big { get; }
        public Font Body { get; }
        public Font Small { get; }
        /// <summary>The cheat mode counts: the recap's line and the one beside the stats trace's label.</summary>
        public Font Count { get; }
        /// <summary>The size of the version label: the achievement notes and the shells seen line.</summary>
        public Font Tiny { get; }

        public Fonts(OverlayTheme t, float scale)
        {
            // Sizes are in pixels at 100%, scaled by the theme and the screen.
            Head = t.FontAt(20, scale);
            Big = t.FontAt(30, scale);
            Body = t.FontAt(14, scale);
            Small = t.FontAt(12, scale);
            Count = t.FontAt(10.5f, scale);
            Tiny = t.FontAt(9, scale);
        }

        public void Dispose() { Head.Dispose(); Big.Dispose(); Body.Dispose(); Small.Dispose(); Count.Dispose(); Tiny.Dispose(); }
    }
}
