using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using BuckshotAdvisor.Core;
using BuckshotAdvisor.Core.Overlay;

namespace BuckshotAdvisor.Overlay;

/// <summary>
/// The detailed stats button under the end-of-match recap: shown when the match's moves came
/// (<see cref="Offered"/>), reading Hide while the window is <see cref="Open"/>, lit while <see cref="Hovered"/>.
/// </summary>
internal readonly record struct StatsButtons(bool Offered = false, bool Open = false, bool Hovered = false);

/// <summary>
/// How the detailed stats window is set: shorter or taller (the button at its bottom), and the first
/// table line in sight (the wheel). <see cref="OverlayPainter.PaintMatchStats"/> keeps the line within range.
/// </summary>
internal sealed class StatsView
{
    public bool Tall { get; set; }
    /// <summary>Tucked into a small tab by its [_] button, like the panel; a click on the tab opens it again.</summary>
    public bool Minimized { get; set; }
    public int FirstRow { get; set; }
}

/// <summary>
/// Where things are on a painted stats window: <see cref="Zones"/> to hover (the trace's slices, the
/// table's lines, empty while scrolled out of sight, the Taller/Shorter button, the minimize button,
/// which on the tab is the whole tab, then the table's scroll strip, empty when it all fits), and
/// which of them are those. <see cref="Move"/> says which move a zone stands for, -1 for none. <see cref="ScrollArea"/>, from
/// <see cref="ScrollTop"/>, is where the table's thumb runs (see <see cref="ScrollThumb"/>). <see cref="MaxFirst"/>
/// is the furthest first line the table scrolls to: 0 when it all fits, or on the tab.
/// </summary>
internal readonly record struct StatsLayout(RectangleF[] Zones, int Button, int Minimize, int Scroll, RectangleF ScrollArea = default, float ScrollTop = 0, float From = 0, float To = 1,
    int MaxFirst = 0)
{
    /// <summary>The move a zone stands for (a slice of the trace or a table line), -1 for the rest.</summary>
    public int Move(int zone) => zone >= 0 && zone < Button ? zone % Math.Max(1, Button / 2) : -1;
}

/// <summary>Moving bits baked into the content: <see cref="Time"/> (seconds) drives the hopping dots of a "Waiting..." message.</summary>
internal readonly record struct Effects(double Time = 0);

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
    /// <summary>The detailed stats button under the recap (show, or hide while open), where it is on <see cref="Content"/>.</summary>
    public RectangleF[] StatsButtons { get; init; } = [];
    /// <summary>A tab's "click to open", left off <see cref="Content"/>: drawn each frame by <see cref="OverlayPainter.DrawTabHint"/>, pulsing.</summary>
    public TabHint? Hint { get; init; }
    /// <summary>The spots with hover boxes (shells, health, win meter, update mark), where they are on <see cref="Content"/>.</summary>
    public IReadOnlyList<HoverSpot> Tips { get; init; } = [];
    public void Dispose() => Content.Dispose();
}

/// <summary>
/// Draws the overlay panel. Pure layout and painting: knows nothing about windows, so the result
/// can be put on screen (or saved to a file) by whoever calls it. Reads only an
/// <see cref="AdviceCard"/> (the words and numbers) and an <see cref="OverlayTheme"/> (the look).
/// All sizes are in 96-DPI pixels and multiplied by <c>scale</c>.
///
/// Layout, top to bottom: a title bar with the info, expand and minimize buttons, then the move,
/// the win chance with a meter, the shells and the next-shell odds. Expanded, it adds the charges
/// (you / dealer), the shell counts and the runner-up moves. The info view explains the numbers.
/// </summary>
internal static class OverlayPainter
{
    // Panel sizes in 96-dpi pixels: widths, the frame's inset, padding, title bar and button sizes.
    private const float PanelWidth = 350, InfoWidth = 400, FrameInset = 10, TabInset = 5, Padding = 12, TitleHeight = 20, ButtonSize = 16;

    /// <summary>The theme used when none is passed. Set once at start-up.</summary>
    public static OverlayTheme Theme { get; set; } = OverlayTheme.Roulette;

    // Text layouts: one line cut off with "...", wrapped text, and one line aligned right.
    private static readonly StringFormat OneLine = new(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
    private static readonly StringFormat Wrapped = new() { Trimming = StringTrimming.EllipsisWord };
    private static readonly StringFormat RightLine = new(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Far, Trimming = StringTrimming.EllipsisCharacter };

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
    /// <param name="why">The reasons for each shown move, for the expanded view.</param>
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
        if (view.Info) return PaintInfo(view, t, scale, advice != null && !view.Blind ? why : null); // blind: no reasons, they name the moves
        return advice != null ? PaintCard(AdviceCard.From(advice), view, t, scale, fx) : PaintStatus(status, view with { NoMoves = true }, t, scale, fx, waiverName, stats);
    }

    public static PanelImage PaintCard(AdviceCard c, PanelView view, OverlayTheme t, float scale, Effects fx = default)
    {
        // Fonts at this scale, and the panel's inner width.
        using var fonts = new Fonts(t, scale);
        float inner = InnerWidth(PanelWidth, t, scale);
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
        if (c.Shells.Count > 0) rows.Add(ShellRow(c.Shells, view.Blind || c.CountLine.Length == 0 ? null : $"- {c.CountLine}", t, fonts, scale, tips));
        if (!view.Blind) rows.Add(TextRow(c.ShellLine, fonts.Body, t.Text));
        // Compact view: the notes, then stop here.
        if (!view.Expanded)
        {
            rows.AddRange(NoteRows(c.Notes, fonts, t, scale, inner));
            return WithTips(Compose(rows, view, PanelWidth, t, scale, bolts), tips);
        }

        rows.AddRange(NoteRows(c.Notes, fonts, t, scale, inner)); // above the moves that aren't advice
        if (c.Notes.Count > 0 && c.Alternatives.Count > 0) rows.Add(Spacer(6 * scale)); // as much room under them as over them
        // Expanded: the alternative moves and what each would give.
        if (c.Alternatives.Count > 0)
        {
            rows.Add(Spacer(4 * scale)); // twice the room over the divider: what's above is apart from what isn't advice
            rows.Add(Divider(t, scale));
            rows.Add(UnderlinedRow(Caps(t, c.AlternativesHeading) + ":", fonts.Small, t.Text, t, scale)); // bright, so it plainly heads what isn't advice
            for (int i = 0; i < c.Alternatives.Count; i++)
            {
                if (i > 0) rows.Add(FaintRule(fonts.Body, t, scale)); // a quiet line between them
                rows.Add(WrappedSplitRow(c.Alternatives[i].Move, c.Alternatives[i].WinPercent + " win", fonts.Body, t.Dim, t.Text, inner));
            }
        }
        return WithTips(Compose(rows, view, PanelWidth, t, scale, bolts), tips);
    }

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
        // Under the recap: one button that shows the stats window, or hides it while it is open;
        // lit under the mouse, like the window's Taller/Shorter.
        // Under the recap: offer the stats button, unless the panel is locked.
        bool offer = stats.Offered && !view.Locked;
        var hits = new RectangleF[offer ? 1 : 0];
        statsHits = hits;
        void AddStatsButtons(List<Row> rows)
        {
            if (!offer) return;
            rows.Add(Spacer(12 * scale));
            rows.Add(PanelButtonRow(stats.Open ? AdviceText.HideStatsLabel : AdviceText.ShowStatsLabel, stats.Hovered, hits, 0, t, scale));
        }

        // Fonts at this scale, and the panel's inner width.
        using var fonts = new Fonts(t, scale);
        float inner = InnerWidth(PanelWidth, t, scale);
        // Achievement notes: in the version label's size at the bottom (under the waiver's name too),
        // without the prompt, wrapping from the edge.
        var (main, notes) = AdviceText.SplitNotes(status);
        status = AdviceText.ForDisplay(NormalizeEllipsis(main));
        void AddNotes(List<Row> rows) => rows.AddRange(NoteRows(notes, fonts, t, scale, inner));
        if (status == PanelViewLock.GodStatus) return Compose([GodRow(t, scale)], view, PanelWidth, t, scale, titleBar: false); // only GOD: no name, version or buttons

        // No hopping dots: plain paragraphs, with any small tables after blank lines.
        if (!HasWaitingDots(status))
        {
            // Blocks after a blank line are small tables: a heading with a rule under it, then
            // "label value" lines, the values at the right.
            var blocks = status.Split("\n\n");
            // A luck flash in the stats table's luck colours: your Lucky green and glowing, the
            // dealer's Unlucky green, your Unlucky and the dealer's Lucky red.
            var first = AdviceText.LuckFlash(status) is { } luck
                ? LuckFlashRow(Shout(t, status), fonts.Body, luck.YourWay ? t.Good : t.Bad, luck.Glow, scale)
                : PromptParagraph(Shout(t, blocks[0]), fonts.Body, t.Text, inner);
            var plain = new List<Row> { first };
            foreach (var block in blocks.Skip(1))
            {
                var table = block.Split('\n');
                plain.Add(Spacer(8 * scale));
                plain.Add(PromptParagraph(Shout(t, table[0]), fonts.Body, t.Text, inner)); // like every prompt line: wraps under its text
                if (table.Length > 1) plain.Add(HeadingRule(t, scale));
                foreach (var line in table.Skip(1))
                {
                    // "Label value": the value goes on the right.
                    int cut = line.LastIndexOf(' ');
                    plain.Add(cut > 0 ? SplitRow(line[..cut], line[(cut + 1)..], fonts.Small, t.Dim, RecapCount(table[0], line[..cut], t)) : Paragraph(line, fonts.Small, t.Dim, inner));
                }
            }
            if (waiverName != null) { plain.Add(Spacer(8 * scale)); plain.Add(WaiverRow(waiverName, t, scale, fx)); }
            AddNotes(plain);
            AddStatsButtons(plain);
            return Compose(plain, view, PanelWidth, t, scale);
        }

        // Wrapped by hand, line by line, so the dots can hop at the end of each line that has them.
        var font = fonts.Body;
        var rows = new List<Row>();
        // Line by line, so the dots can hop at the end of each line that ends in "...".
        foreach (string line in status.Split('\n'))
        {
            bool dots = EndsInDots(line);
            var wrapped = WrapLines(Shout(t, dots ? line[..^3] : line), font, inner - 4 * MeasureWidth(".", font));
            rows.AddRange(wrapped.SkipLast(dots ? 1 : 0).Select(l => TextRow(l, font, t.Text)));
            if (dots) rows.Add(HoppingDotsRow(wrapped[^1], font, t.Text, scale, fx));
        }
        if (waiverName != null) { rows.Add(Spacer(8 * scale)); rows.Add(WaiverRow(waiverName, t, scale, fx)); }
        AddNotes(rows);
        AddStatsButtons(rows);
        return Compose(rows, view, PanelWidth, t, scale);
    }

    /// <summary>
    /// A button on its own line, centred and drawn like the pop-ups' buttons: filled while
    /// <paramref name="lit"/>. Its place on the bitmap goes into <paramref name="hits"/> at <paramref name="index"/>.
    /// </summary>
    private static Row PanelButtonRow(string label, bool lit, RectangleF[] hits, int index, OverlayTheme t, float scale) =>
        new(PopupButtonHeight * scale, (g, r) =>
        {
            // The button's text, padded on both sides and centred in the row.
            using var font = new Font(t.Font, 14 * t.FontScale * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            string shown = Caps(t, label);
            float w = g.MeasureString(shown, font).Width + 24 * scale;
            hits[index] = new RectangleF(r.X + (r.Width - w) / 2, r.Y, w, r.Height);
            using var path = Rounded(hits[index], 3 * scale);
            // Lit: filled with the text colour; otherwise dark.
            using var fill = new SolidBrush(lit ? t.Text : t.ChargeOff);
            using var ink = new SolidBrush(lit ? t.Screen : t.Text);
            using var edge = new Pen(t.Dim, 1 * scale);
            using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.FillPath(fill, path);
            g.DrawPath(edge, path);
            g.DrawString(shown, font, ink, hits[index], center);
        });

    /// <summary>
    /// One line of text with three dots after it that hop one after the other, then all rest. With
    /// <paramref name="glow"/> the text gets the headline's phosphor glow.
    /// </summary>
    private static Row HoppingDotsRow(string text, Font font, Color color, float scale, Effects fx, OverlayTheme? glow = null) =>
        new(font.GetHeight(96f) + (glow != null ? 2 * scale : 0), (g, r) =>
        {
            // The text, with or without the headline glow.
            using var brush = new SolidBrush(color);
            if (glow != null) GlowText(g, text, font, color, r, OneLine, glow, scale, bold: true);
            else g.DrawString(text, font, brush, r, OneLine);
            // Where the dots start, just after the text.
            float x = r.X + g.MeasureString(text, font, (int)r.Width, OneLine).Width - 3 * scale;
            float step = g.MeasureString(".", font).Width * 0.55f;
            // Each dot hops in turn, a little after the one before it.
            for (int i = 0; i < 3; i++)
            {
                double phase = (fx.Time * 1.4 - i * 0.15) % 1.0;
                float hop = phase is > 0 and < 0.3 ? (float)Math.Sin(phase / 0.3 * Math.PI) * 4 * scale : 0;
                g.DrawString(".", font, brush, x + i * step, r.Y - hop);
            }
        });

    /// <summary>A typed ellipsis character counts as three dots.</summary>
    private static string NormalizeEllipsis(string status) => status.Replace("…", "...");

    /// <summary>A line that ends in "..." after some words: it gets the hopping dots.</summary>
    private static bool EndsInDots(string line) => line.EndsWith("...", StringComparison.Ordinal) && line.Length > 3;

    /// <summary>
    /// The waiver's name slots (<see cref="AdviceText.WaiverNameSlots"/>), filled with the letters
    /// typed in the game so far in a typewriter face, like the waiver's own print. The next slot to
    /// fill has a bright underline, like the machine's marker.
    /// </summary>
    /// <summary>Seconds for the next waiver slot's line to go from bright to dull and back.</summary>
    public const double WaiverPulseSeconds = 1.2;

    /// <summary><paramref name="from"/> at 0, <paramref name="to"/> at 1.</summary>
    private static Color Blend(Color from, Color to, float amount) => Color.FromArgb(
        (int)(from.A + (to.A - from.A) * amount), (int)(from.R + (to.R - from.R) * amount),
        (int)(from.G + (to.G - from.G) * amount), (int)(from.B + (to.B - from.B) * amount));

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
            // The next slot's line pulses between bright and dull; the window repaints while the waiver is up.
            float pulse = (float)(0.5 + 0.5 * Math.Cos(2 * Math.PI * fx.Time / WaiverPulseSeconds));
            using var marker = new SolidBrush(Blend(t.ChargeOff, t.Text, pulse));
            using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Far };
            // Each slot: its letter (if typed) and an underline.
            for (int i = 0; i < slots.Length; i++)
            {
                float x = r.X + i * (cell + gap);
                if (slots[i] != ' ')
                    g.DrawString(slots[i].ToString(), font, ink, new RectangleF(x - gap / 2, r.Y, cell + gap, letterH), center);
                g.FillRectangle(i == next ? marker : slots[i] != ' ' ? ink : empty, x, r.Y + letterH + 1 * scale, cell, line);
            }
        });
    }

    /// <summary>Courier New, or Consolas, for the waiver's letters only; the rest keeps the theme's font.</summary>
    private static Font TypewriterFont(float px)
    {
        // Use the first typewriter font installed.
        foreach (string family in new[] { "Courier New", "Consolas" })
        {
            var font = new Font(family, px, FontStyle.Bold, GraphicsUnit.Pixel);
            if (font.Name == family) return font;
            font.Dispose();
        }
        // Neither is installed: any monospace font.
        return new Font(FontFamily.GenericMonospace, px, FontStyle.Bold, GraphicsUnit.Pixel);
    }

    private static float MeasureWidth(string text, Font font)
    {
        // Measure on a scratch drawing surface.
        using var measure = Measurer();
        return measure.MeasureString(text, font).Width;
    }

    /// <summary>
    /// Greedy word wrap: as many words per line as fit in <paramref name="width"/>. A line that
    /// starts with the "> " prompt hangs: what wraps from it starts under its first letter, not the
    /// prompt (VT323 is monospaced, so two spaces stand in for it).
    /// </summary>
    private static List<string> WrapLines(string text, Font font, float width)
    {
        var lines = new List<string>();
        foreach (string paragraph in text.Split('\n')) // a status may set its own line breaks
        {
            string hang = paragraph.StartsWith("> ", StringComparison.Ordinal) ? "  " : "";
            string line = "";
            // Add words while they fit; start a new line when the next doesn't.
            foreach (string word in paragraph.Split(' '))
            {
                string tryLine = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && line != ">" && MeasureWidth(tryLine, font) > width) { lines.Add(line); line = hang + word; }
                else line = tryLine;
            }
            lines.Add(line);
        }
        return lines;
    }

    private static string Shout(OverlayTheme t, string text) =>
        t.Capitals ? string.Join("\n", text.Split('\n').Select(line => "> " + line.ToUpperInvariant())) : text; // each line gets its prompt

    /// <summary>True when any line of a status ends in "..." and so gets the animated dots.</summary>
    public static bool HasWaitingDots(string status) =>
        NormalizeEllipsis(status).Split('\n').Any(EndsInDots);

    /// <summary>
    /// The info view: why each move of the current advice gets its win chance (when the explanations
    /// have arrived), then what the numbers mean in general (<see cref="AdviceText.HowItWorks"/>).
    /// </summary>
    public static PanelImage PaintInfo(PanelView view, OverlayTheme t, float scale, IReadOnlyList<MoveExplanation>? why = null)
    {
        // Fonts at this scale, and the info view's inner width.
        using var fonts = new Fonts(t, scale);
        float inner = InnerWidth(InfoWidth, t, scale);
        var rows = new List<Row>();
        // The reasons for the current advice, when they've arrived.
        if (why is { Count: > 0 })
        {
            rows.Add(TextRow(Caps(t, "Why these numbers"), fonts.Body, t.Text));
            rows.Add(Spacer(2 * scale));
            foreach (var e in why)
            {
                rows.Add(SplitRow(Caps(t, e.Move), e.WinPercent + " win", fonts.Small, t.Text, t.Text));
                foreach (var line in e.Lines) rows.Add(Paragraph(line, fonts.Small, t.Dim, inner));
                rows.Add(Spacer(5 * scale));
            }
            rows.Add(Divider(t, scale));
        }
        // Then the general help, blind mode, and the hotkeys.
        rows.Add(TextRow(Caps(t, "How the numbers work"), fonts.Body, t.Text));
        rows.Add(Spacer(2 * scale));
        foreach (var paragraph in AdviceText.HowItWorks)
        {
            rows.Add(Paragraph(paragraph, fonts.Small, t.Dim, inner));
            rows.Add(Spacer(5 * scale));
        }
        rows.Add(Divider(t, scale));
        rows.Add(TextRow(Caps(t, view.Blind ? "Blind mode (on)" : "Blind mode (the eye)"), fonts.Body, t.Text));
        rows.Add(Spacer(2 * scale));
        foreach (var paragraph in AdviceText.BlindMode(view.Blind))
        {
            rows.Add(Paragraph(paragraph, fonts.Small, t.Dim, inner));
            rows.Add(Spacer(5 * scale));
        }
        rows.Add(Divider(t, scale));
        rows.Add(TextRow(Caps(t, "Hotkeys"), fonts.Body, t.Text));
        rows.Add(Spacer(2 * scale));
        foreach (var (keys, what) in AdviceText.Hotkeys)
            rows.Add(SplitRow(keys, what, fonts.Small, t.Text, t.Dim));
        rows.Add(Spacer(5 * scale));
        rows.Add(TextRow(Caps(t, "Press i again to go back"), fonts.Small, t.Text));
        if (t.HasFrame)
        {
            // The easter egg's only clue, set apart at the very bottom.
            rows.Add(Spacer(10 * scale));
            rows.Add(Divider(t, scale));
            rows.Add(ItalicParagraph(AdviceText.ScrewsHint, fonts.Small, t.Dim, inner));
        }
        return Compose(rows, view, InfoWidth, t, scale);
    }

    /// <summary>
    /// The minimized panel: a small tab that opens it again when clicked (all of it is the button).
    /// <paramref name="name"/> names what it opens: the advisor, or the stats window.
    /// </summary>
    public static PanelImage PaintTab(OverlayTheme t, float scale, string name = "Advisor")
    {
        // Small padding inside the frame.
        float inset = t.HasFrame ? TabInset * scale : 0, pad = 6 * scale;
        using var font = new Font(t.Font, 12 * t.FontScale * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        string prefix = Caps(t, t.IsRigged ? $"{name} (rigged): " : $"{name}: "), hint = Caps(t, "click to open");
        string text = prefix + hint;
        using var measure = Measurer();
        var size = measure.MeasureString(text, font);
        using var typographic = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces };
        // GenericTypographic for both parts, so "click to open" lands right after the name with no padding in between.
        float lead = measure.MeasureString("x", font).Width - measure.MeasureString("x", font, PointF.Empty, typographic).Width;
        float prefixW = measure.MeasureString(prefix, font, PointF.Empty, typographic).Width;
        // Size the tab to fit its text.
        int width = (int)Math.Ceiling(size.Width + 2 * (inset + pad));
        int height = (int)Math.Ceiling(size.Height + 2 * (inset + pad));

        // Draw only the prefix here; "click to open" pulses on top each frame.
        var bmp = NewCanvas(width, height, out var g);
        using (g)
        using (var brush = new SolidBrush(t.Text))
            g.DrawString(prefix, font, brush, inset + pad + lead / 2, inset + pad, typographic);
        return new PanelImage(bmp, tab: true) { Hint = new TabHint(hint, new PointF(inset + pad + lead / 2 + prefixW, inset + pad), font.Size) };
    }

    /// <summary>
    /// Where a button sits on a bitmap of <paramref name="bitmapWidth"/> pixels, so the window can
    /// tell what was clicked. Same numbers <see cref="Compose"/> draws with.
    /// </summary>
    public static RectangleF ButtonRect(PanelButton button, int bitmapWidth, OverlayTheme t, float scale)
    {
        // Buttons sit in a row in the top right, inside the frame.
        float inset = t.HasFrame ? FrameInset * scale : 0, pad = Padding * scale, size = ButtonSize * scale;
        float right = bitmapWidth - inset - pad, top = inset + pad;
        // Position from the right: minimize, expand, blind, mute, then info.
        int fromRight = button switch { PanelButton.Minimize => 0, PanelButton.Expand => 1, PanelButton.Blind => 2, PanelButton.Mute => 3, _ => 4 };
        float gap = ButtonGap * scale;
        // [i] stands apart on the left: a gap, the divider line, a gap, then the others.
        float apart = button == PanelButton.Info ? (2 * DividerGap + DividerWidth) * scale - gap : 0;
        return new RectangleF(right - size - fromRight * (size + gap) - apart, top, size, size);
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

    /// <summary>Text on the left and on the right of one line, e.g. a move and its win chance.</summary>
    private static Row SplitRow(string left, string right, Font font, Color leftColor, Color rightColor) =>
        new(font.GetHeight(96f), (g, r) =>
        {
            // Draw the right part first, then the left part in the room that's left.
            using var lb = new SolidBrush(leftColor);
            using var rb = new SolidBrush(rightColor);
            float rw = g.MeasureString(right, font).Width;
            g.DrawString(right, font, rb, r, RightLine);
            g.DrawString(left, font, lb, new RectangleF(r.X, r.Y, r.Width - rw - 4, r.Height), OneLine);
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
            else { using var ink = new SolidBrush(color); g.DrawString(text, font, ink, r, OneLine); }
        });

    /// <summary>A thin rule under a small table's heading (the recap's You and Dealer), so its lines read as one group.</summary>
    private static Row HeadingRule(OverlayTheme t, float scale) => new(5 * scale, (g, r) =>
    {
        using var pen = new Pen(Color.FromArgb(120, t.Dim), 1 * scale);
        float y = r.Y + 2 * scale;
        g.DrawLine(pen, r.X, y, r.Right, y);
    });

    /// <summary>Like <see cref="SplitRow"/>, but the left text wraps onto more lines instead of being cut off.</summary>
    private static Row WrappedSplitRow(string left, string right, Font font, Color leftColor, Color rightColor, float width)
    {
        using var measure = Measurer();
        // Room left for the left text once the right text is measured.
        float rw = measure.MeasureString(right, font).Width;
        float leftWidth = Math.Max(1, width - rw - 4);
        // As tall as the lines the move wraps onto: the measured height can run a little past them,
        // which pushed the % below their middle.
        measure.MeasureString(left, font, new SizeF((int)leftWidth, 10_000), Wrapped, out _, out int lines);
        float textH = Math.Max(1, lines) * font.GetHeight(96f);
        float gap = font.GetHeight(96f) * 0.45f; // space after each entry, so every % plainly belongs to its move
        return new(textH + gap, (g, r) =>
        {
            using var lb = new SolidBrush(leftColor);
            using var rb = new SolidBrush(rightColor);
            using var centred = new StringFormat(RightLine) { LineAlignment = StringAlignment.Center };
            // The right text centred on the first line, the left text wrapped.
            g.DrawString(right, font, rb, new RectangleF(r.X, r.Y, r.Width, textH), centred);
            g.DrawString(left, font, lb, new RectangleF(r.X, r.Y, leftWidth, r.Height), Wrapped); // the gap under it too, so nothing is clipped
        });
    }

    /// <summary>A wrapped paragraph, as tall as it needs.</summary>
    private static Row Paragraph(string text, Font font, Color color, float width)
    {
        using var measure = Measurer();
        // Measure how tall the wrapped text will be.
        float h = measure.MeasureString(text, font, (int)width, Wrapped).Height;
        return new(h, (g, r) =>
        {
            using var brush = new SolidBrush(color);
            g.DrawString(text, font, brush, r, Wrapped);
        });
    }

    /// <summary>
    /// "(Steam achievement)" under an achievement note, after an arrow drawn by hand (the panel's
    /// font has no arrows) that comes down from the note and turns right, pointing at it.
    /// </summary>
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
                g.DrawString(lines[i], font, brush, new RectangleF(r.X + left, r.Y + i * line, r.Width - left, line), OneLine);
        });
    }

    private static Row TaggedRow(string text, Font font, Color color, float scale)
    {
        float h = font.GetHeight(96f);
        var (indent, _) = NoteColumns(font, scale);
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
            float left = r.X + indent + 8 * scale + 1 * scale; // where it has always been
            g.DrawString(text, font, brush, new RectangleF(left, r.Y, r.Width - (left - r.X), h), OneLine); // the font's own padding adds a little more
        });
    }

    /// <summary>
    /// A wrapped paragraph of status lines, wrapped by <see cref="WrapLines"/> so a line after the
    /// "> " prompt hangs under the text, not the prompt.
    /// </summary>
    private static Row PromptParagraph(string text, Font font, Color color, float width)
    {
        var lines = WrapLines(text, font, width);
        float line = font.GetHeight(96f);
        // Draw each wrapped line one under the other.
        return new(line * lines.Count, (g, r) =>
        {
            using var brush = new SolidBrush(color);
            for (int i = 0; i < lines.Count; i++)
                g.DrawString(lines[i], font, brush, new RectangleF(r.X, r.Y + i * line, r.Width, line), OneLine);
        });
    }

    /// <summary>
    /// A paragraph in italics. VT323 has no italic face (asking GDI+ for one throws), so the letters
    /// are slanted with a shear instead.
    /// </summary>
    private static Row ItalicParagraph(string text, Font font, Color color, float width)
    {
        const float Slant = 0.2f;
        using var measure = Measurer();
        float w = width * 0.95f; // room for the slant
        float h = measure.MeasureString(text, font, (int)w, Wrapped).Height;
        return new(h, (g, r) =>
        {
            // Shear the drawing so the letters lean right.
            var saved = g.Transform;
            g.TranslateTransform(r.X + Slant * h, r.Y);
            g.MultiplyTransform(new System.Drawing.Drawing2D.Matrix(1, 0, -Slant, 1, 0, 0));
            using var brush = new SolidBrush(color);
            g.DrawString(text, font, brush, new RectangleF(0, 0, w, h), Wrapped);
            g.Transform = saved;
        });
    }

    // One line of text, cut off with "..." if too long.
    private static Row TextRow(string text, Font font, Color color) =>
        new(font.GetHeight(96f), (g, r) =>
        {
            using var brush = new SolidBrush(color);
            g.DrawString(text, font, brush, r, OneLine);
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
        using var measure = Measurer();
        float h = measure.MeasureString(text, font, (int)width, Wrapped).Height;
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
            g.DrawString(you, f.Small, label, r.X, r.Y + 2 * scale);
            Bolts(g, r.X + youW + 5 * scale, y, c.PlayerHp, c.MaxHp, boltW, boltH, gap, t, lit);
            tips.Add(new HoverSpot(new RectangleF(r.X, r.Y, youW + 5 * scale + boltsW, h), AdviceText.HealthTip(c.PlayerHp, c.MaxHp, c.PlayerWireCut)));

            // The dealer's bolts on the right, "Dealer" just before them.
            float right = r.Right - boltsW;
            Bolts(g, right, y, c.DealerHp, c.MaxHp, boltW, boltH, gap, t, lit);
            float dealerW = g.MeasureString(dealer, f.Small).Width;
            g.DrawString(dealer, f.Small, label, new RectangleF(r.X, r.Y + 2 * scale, right - r.X - 5 * scale, h), RightLine);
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
        foreach (var (width, alpha) in new[] { (7f, 40), (4f, 70), (1.6f, 150) })
        {
            using var halo = new Pen(Color.FromArgb(Math.Min(255, (int)(alpha * amount)), t.Text), width * scale) { LineJoin = LineJoin.Round };
            g.DrawPath(halo, path);
        }
        using var lift = new SolidBrush(Color.FromArgb(Math.Min(255, (int)(45 * amount)), t.Text));
        g.FillPath(lift, path);
    }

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
            g.DrawString(text, font, brush, new RectangleF(r.X, r.Y, r.Width, h), OneLine);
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
        using var pen = new Pen(t.Dim, 1 * scale) { DashPattern = [3, 2] };
        float y = r.Y + r.Height / 2;
        g.DrawLine(pen, r.X, y, r.Right, y);
    });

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
            g.DrawString(Caps(t, "Chance to win"), f.Small, label, new RectangleF(x, top, r.Right - x, small), OneLine);
            g.DrawString(c.Certainty, f.Small, dim, new RectangleF(x, top + small, r.Right - x, small), OneLine);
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
    /// </summary>
    private static Row ShellRow(IReadOnlyList<ShellKnowledge> shells, string? count, OverlayTheme t, Fonts f, float scale, List<HoverSpot> spots)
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
            using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            float baseH = 8 * scale;

            for (int i = 0; i < shells.Count; i++)
            {
                // Where this shell goes: the coloured hull above, the brass base below.
                float x = r.X + 1 * scale + i * (w + gap), y = r.Y + 2 * scale;
                var hull = new RectangleF(x, y, w, h - baseH);
                var head = new RectangleF(x - 1 * scale, y + h - baseH, w + 2 * scale, baseH);
                var kind = shells[i];
                // The dot colour in its hover box, then the hover spot itself.
                var dot = kind switch { ShellKnowledge.Live => t.LiveShell, ShellKnowledge.Blank => t.BlankShell, _ => t.Dim };
                spots.Add(new HoverSpot(RectangleF.FromLTRB(head.Left, hull.Top, head.Right, head.Bottom), AdviceText.ShellTip(kind, i + 1), dot));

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
                if (kind == ShellKnowledge.Unknown) g.DrawString("?", f.Small, question, hull, center);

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
            g.DrawString(count, f.Small, dim, new RectangleF(cx, r.Y + 2 * scale + (h - size.Height) / 2, size.Width, size.Height), OneLine);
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
        using var font = new Font(t.Font, (spot.Header ? 10 : 12) * t.FontScale * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        string text = Caps(t, spot.Text);
        // Size the box to the text (plus a colour dot when there is one).
        var size = g.MeasureString(text, font);
        float dot = spot.Dot == null ? 0 : 5 * scale;
        float pad = (spot.Header ? 5 : 6) * scale, w = size.Width + dot + 2 * pad - 2 * scale, h = size.Height + pad; // 2px off the right: MeasureString leaves room after the text
        // Centred under the spot, kept on the screen; above it if there's no room below.
        float x = Math.Clamp(at.X + at.Width / 2 - w / 2, bounds.Left, Math.Max(bounds.Left, bounds.Right - w));
        float below = at.Bottom + 4 * scale;
        float y = below + h <= bounds.Bottom ? below : at.Top - 4 * scale - h;
        var box = new RectangleF(x, y, w, h);
        using (var path = Rounded(box with { Height = h - 2 * scale }, 4 * scale)) // 2px off the bottom, to match the gap above the text
        {
            using var fill = new SolidBrush(Color.FromArgb(240, t.Screen));
            using var edge = new Pen(t.Dim, 1 * scale);
            g.FillPath(fill, path);
            g.DrawPath(edge, path);
        }
        using var ink = new SolidBrush(t.Text);
        // The colour dot, e.g. red for a live shell.
        if (spot.Dot is { } color)
        {
            using var mark = new SolidBrush(color);
            g.FillEllipse(mark, box.X + pad - 1 * scale, box.Y + h / 2 - dot / 2 - 1 * scale, dot, dot);
        }
        float tx = box.X + pad + (dot > 0 ? dot : -1 * scale);
        g.DrawString(text, font, ink, tx, box.Y + pad / 2 + (spot.Header ? 1.5f : 2) * scale); // VT323 sits high in its line: down to the box's middle
        g.TextRenderingHint = hint;
    }

    // ---- the pop-ups (see NoticeWindow): game updated, mod update available ----

    private const float PopupWidth = 300, PopupButtonHeight = 22, PopupButtonGap = 10;

    /// <summary>
    /// A pop-up in the panel's look: the panel's title bar (with the version, no buttons), a
    /// <paramref name="title"/> in <paramref name="titleColor"/>, the <paramref name="text"/>, and the
    /// buttons side by side, centred, the one under the mouse (<paramref name="hover"/>, -1 for none)
    /// lit. <paramref name="buttons"/> is where each button is on the bitmap, for the window's clicks.
    /// </summary>
    public static PanelImage PaintNotice(string title, Color titleColor, string text, IReadOnlyList<string> labels, int hover, float scale, out RectangleF[] buttons)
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
            new(PopupButtonHeight * scale, (g, r) =>
            {
                var widths = shown.Select(l => g.MeasureString(l, fonts.Body).Width + 24 * scale).ToArray();
                // Centre the buttons as a group.
                float x = r.X + (r.Width - widths.Sum() - PopupButtonGap * scale * (widths.Length - 1)) / 2;
                using var edge = new Pen(t.Dim, 1 * scale);
                using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                for (int i = 0; i < shown.Length; i++)
                {
                    hits[i] = new RectangleF(x, r.Y, widths[i], r.Height);
                    x += widths[i] + PopupButtonGap * scale;
                    using var path = Rounded(hits[i], 3 * scale);
                    // The hovered button is filled.
                    using var fill = new SolidBrush(hover == i ? t.Text : t.ChargeOff);
                    using var ink = new SolidBrush(hover == i ? t.Screen : t.Text);
                    g.FillPath(fill, path);
                    g.DrawPath(edge, path);
                    g.DrawString(shown[i], fonts.Body, ink, hits[i], center);
                }
            }),
        };
        var image = Compose(rows, new PanelView(Locked: true), PopupWidth, t, scale); // draws the rows, so hits are set
        buttons = hits;
        return image;
    }

    /// <summary>The pop-up after a game update: a red "GAME UPDATED", what that means for the advice, and Acknowledge.</summary>
    public static PanelImage PaintGameUpdated(int hover, float scale, out RectangleF[] buttons) =>
        PaintNotice(AdviceText.GameUpdatedTitle, Theme.Bad, AdviceText.GameUpdatedText, [AdviceText.AcknowledgeLabel], hover, scale, out buttons);

    /// <summary>The pop-up when a newer release of the mod is out: an amber "UPDATE AVAILABLE", the versions, Get it and Later.</summary>
    public static PanelImage PaintModOutdated(Version latest, int hover, float scale, out RectangleF[] buttons) =>
        PaintNotice(AdviceText.ModOutdatedTitle, Theme.Even, AdviceText.ModOutdatedText(latest, BuildVersion),
            [AdviceText.GetUpdateLabel, AdviceText.LaterLabel], hover, scale, out buttons);

    // ---- the detailed stats window (see OverlayForm.OpenStatsWindow) ----

    private const int StatsShortRows = 8;
    private const float StatsWidth = 820, TraceHeight = 130, StatsRowHeight = 17, StatsScrollRoom = 10;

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
    /// </summary>
    public static PanelImage PaintMatchStats(MatchStats stats, StatsView view, float scale, Size room, int hover, out StatsLayout layout)
    {
        var t = Theme;
        var moves = stats.Moves;
        int n = moves.Count;
        // One hover zone per move on the trace, one per table line, then the Taller, minimize and scroll zones.
        var hits = new RectangleF[2 * n + 3];
        int button = 2 * n, minimize = 2 * n + 1, scroll = 2 * n + 2;
        RectangleF scrollArea = default;
        // Minimized: just the tab, which opens it again.
        if (view.Minimized)
        {
            var tab = PaintTab(t, scale, AdviceText.StatsTitle);
            hits[minimize] = new RectangleF(PointF.Empty, tab.Size); // all of it opens the window again
            layout = new StatsLayout(hits, button, minimize, scroll);
            return tab;
        }

        using var fonts = new Fonts(t, scale);
        float inset = t.HasFrame ? FrameInset * scale : 0, pad = Padding * scale;
        float rowH = StatsRowHeight * scale;
        int hovered = hover >= 0 && hover < 2 * n ? hover % n : -1; // on the trace or its table line: the same move
        RectangleF? tipNear = null; // the hovered move's point on the trace, where its box goes either way

        // The columns: the luck as wide as this match's longest, the advice gets the rest, at least
        // its longest. The window widens past StatsWidth for them, up to the screen's width.
        string adviceHead = Caps(t, "Advice"), luckHead = Caps(t, "Luck");
        float adviceW, luckW, youW, blindW;
        using (var measure = Measurer())
        {
            // You: just its longest word (Followed, Ignored); Blind: just its heading, the box centred under it.
            youW = new[] { Caps(t, "You"), Caps(t, AdviceText.FollowedLabel(true)), Caps(t, AdviceText.FollowedLabel(false)) }.Max(w => measure.MeasureString(w, fonts.Small).Width);
            blindW = measure.MeasureString(Caps(t, "Blind"), fonts.Small).Width;
            adviceW = moves.Select(m => m.Advice).Append(adviceHead).Max(a => measure.MeasureString(a, fonts.Small).Width);
            luckW = moves.Select(m => m.Luck ?? "").Append(luckHead).Max(l => measure.MeasureString(l, fonts.Small).Width);
        }
        var columns = new StatsColumns(Number: 22 * scale, You: youW + 2 * scale, Blind: blindW + 6 * scale, Luck: luckW + 14 * scale, Change: 50 * scale);
        // Make the window wide enough for the columns, within the screen.
        float frame = 2 * (inset + pad);
        float needed = columns.Fixed + adviceW + 10 * scale + StatsScrollRoom * scale;
        float innerW = Math.Clamp(needed, StatsWidth * scale, Math.Max(StatsWidth * scale, room.Width - frame));

        // Everything but the table's lines, then as many lines as the window has room for.
        float above = frame + TitleHeight * scale + fonts.Head.GetHeight(96f) + fonts.Small.GetHeight(96f)
            + 6 * scale + TraceHeight * scale + 14 * scale + rowH + 4 * scale;
        float footer = 10 * scale + PopupButtonHeight * scale;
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
            TextRow(Caps(t, AdviceText.StatsTraceLabel), fonts.Small, t.Dim),
            Spacer(6 * scale),
            new(TraceHeight * scale, (g, r) =>
            {
                var point = DrawTrace(g, r, stats, t, fonts, scale, hovered, hits);
                if (hovered >= 0) tipNear = point;
            }),
            Spacer(14 * scale),
            new(rowH + 4 * scale, (g, r) =>
            {
                DrawStatsLine(g, new RectangleF(r.X, r.Y, r.Width - StatsScrollRoom * scale, rowH), columns, "#", adviceHead, Caps(t, "You"), null, luckHead, "+/-",
                    fonts.Small, t.Dim, t.Dim, t.Dim, t.Dim);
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
                        g.FillRectangle(lit, at);
                    }
                    // Green when the chance went up, red when it went down.
                    double change = m.Change;
                    var changeColor = change > 0.005 ? t.Good : change < -0.005 ? t.Bad : t.Dim;
                    DrawStatsLine(g, at, columns, (i + 1).ToString(), m.Advice, AdviceText.FollowedLabel(m.Followed), m.Blind, m.Luck ?? "", AdviceText.Change(change),
                        fonts.Small, t.Text, m.Followed ? t.Good : t.Even, t.Even, changeColor);
                }
                if (maxFirst > 0) // the thumb: which part of the table is in sight; it can be dragged
                {
                    scrollArea = new RectangleF(r.X, r.Y - 2 * scale, r.Width, r.Height + 4 * scale);
                    DrawScrollThumb(g, scrollArea, scrollArea.Y, (float)first / n, (float)(first + shown) / n, scale);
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
        // The Taller/Shorter button, only when the table doesn't fit short.
        if (offerTall)
        {
            rows.Add(Spacer(10 * scale));
            rows.Add(PanelButtonRow(view.Tall ? AdviceText.StatsShorterLabel : AdviceText.StatsTallerLabel, hover == button, hits, button, t, scale));
        }
        float width = (innerW + frame) / scale;
        var image = Compose(rows, new PanelView(Locked: true), width, t, scale); // draws the rows, so hits are set

        // Draw the minimize button and the hover box over the finished image.
        using (var g = Graphics.FromImage(image.Content))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            // The title bar's minimize button, like the panel's: down to a tab, which opens it again.
            hits[minimize] = ButtonRect(PanelButton.Minimize, image.Size.Width, t, scale);
            DrawTitleButton(g, hits[minimize], "_", false, t, scale); // unlit under the mouse, like the panel's [_]
            if (hovered >= 0 && tipNear is { } near)
            {
                var bounds = RectangleF.Inflate(new RectangleF(PointF.Empty, image.Size), -(inset + pad), -(inset + pad));
                DrawMoveTip(g, hovered, moves[hovered], near, besideLine: true, bounds, t, fonts, scale);
            }
        }
        layout = new StatsLayout(hits, button, minimize, scroll, scrollArea, scrollArea.Y, n == 0 ? 0 : (float)first / n, n == 0 ? 1 : (float)(first + shown) / n, maxFirst);
        return image;
    }

    /// <summary>The stats table's fixed columns, in pixels; the advice takes what is left of the line.</summary>
    private readonly record struct StatsColumns(float Number, float You, float Blind, float Luck, float Change)
    {
        public float Fixed => Number + You + Blind + Luck + Change;
    }

    /// <summary>A title-bar button drawn like the panel's (see DrawTitleBar): filled with the text colour while <paramref name="lit"/>.</summary>
    private static void DrawTitleButton(Graphics g, RectangleF r, string label, bool lit, OverlayTheme t, float scale)
    {
        using var font = new Font(t.Font, 12 * t.FontScale * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var path = Rounded(r, 3 * scale);
        using var fill = new SolidBrush(lit ? t.Text : t.ChargeOff);
        using var edge = new Pen(t.Dim, 1 * scale);
        using var ink = new SolidBrush(lit ? t.Screen : t.Text);
        g.FillPath(fill, path);
        g.DrawPath(edge, path);
        g.DrawString(label, font, ink, r, center);
    }

    private const float MoveTipWidth = 240;

    /// <summary>
    /// The box for the move under the mouse: "Move 5" and the change, the whole advice (wrapped), the
    /// win chance at that move and the next, followed or ignored, and any luck. Beside the trace's
    /// cursor (<paramref name="besideLine"/>: right of <paramref name="near"/>, or left where there is
    /// no room), or under the table line <paramref name="near"/> (over it near the bottom), kept within
    /// <paramref name="bounds"/>.
    /// </summary>
    private static void DrawMoveTip(Graphics g, int index, MoveStat m, RectangleF near, bool besideLine, RectangleF bounds, OverlayTheme t, Fonts fonts, float scale)
    {
        // Box size and the text it holds.
        float pad = 8 * scale, w = MoveTipWidth * scale, inner = w - 2 * pad;
        float small = fonts.Small.GetHeight(96f);
        string head = Caps(t, AdviceText.MoveLabel(index + 1)), change = AdviceText.Change(m.Change);
        string advice = Caps(t, m.Advice);
        string chance = Caps(t, AdviceText.ChanceStep(m.Before, m.After));
        string you = Caps(t, AdviceText.FollowedLabel(m.Followed)) + (m.Blind ? " · " + Caps(t, AdviceText.BlindLabel) : "");
        bool lucky = m.Luck is { Length: > 0 }; // on a line of its own: beside the rest it ran out of room
        float adviceH = (float)Math.Ceiling(g.MeasureString(advice, fonts.Body, (int)inner).Height);
        // Height: heading, advice, chance, followed, and luck if any.
        float h = 2 * pad + small + 2 * scale + adviceH + 4 * scale + (lucky ? 3 : 2) * small;

        float x, y;
        // Beside the trace's cursor: to its right, or left where there's no room.
        if (besideLine)
        {
            float cx = near.X + near.Width / 2, gap = 12 * scale;
            x = cx + gap + w <= bounds.Right ? cx + gap : cx - gap - w;
            y = near.Y + near.Height / 2 - h / 2;
        }
        else
        {
            // Under the table line, or over it near the bottom.
            x = near.X + 24 * scale; // under the advice column
            y = near.Bottom + 4 * scale + h <= bounds.Bottom ? near.Bottom + 4 * scale : near.Y - 4 * scale - h;
        }
        var box = new RectangleF(Math.Clamp(x, bounds.Left, Math.Max(bounds.Left, bounds.Right - w)), Math.Clamp(y, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - h)), w, h);

        // The box.
        using (var path = Rounded(box, 4 * scale))
        {
            using var fill = new SolidBrush(Color.FromArgb(240, t.Screen));
            using var edge = new Pen(t.Dim, 1 * scale);
            g.FillPath(fill, path);
            g.DrawPath(edge, path);
        }
        // Colours for the change and the "followed" word.
        var changeColor = m.Change > 0.005 ? t.Good : m.Change < -0.005 ? t.Bad : t.Dim;
        using var dim = new SolidBrush(t.Dim);
        using var ink = new SolidBrush(t.Text);
        using var changeInk = new SolidBrush(changeColor);
        using var youInk = new SolidBrush(m.Followed ? t.Good : t.Even);
        float tx = box.X + pad, ty = box.Y + pad;
        // Heading and change on the first line, then the advice, the chance, and followed or not.
        g.DrawString(head, fonts.Small, dim, new RectangleF(tx, ty, inner, small), OneLine);
        g.DrawString(change, fonts.Small, changeInk, new RectangleF(tx, ty, inner, small), RightLine);
        ty += small + 2 * scale;
        g.DrawString(advice, fonts.Body, ink, new RectangleF(tx, ty, inner, adviceH + 1), Wrapped);
        ty += adviceH + 4 * scale;
        g.DrawString(chance, fonts.Small, ink, new RectangleF(tx, ty, inner, small), OneLine);
        g.DrawString(you, fonts.Small, youInk, new RectangleF(tx, ty + small, inner, small), OneLine);
        if (lucky) DrawLuck(g, Caps(t, m.Luck!), fonts.Small, tx, ty + 2 * small, tx + inner, small); // under it, in its colours
    }

    /// <summary>
    /// One line of the stats table, in <paramref name="c"/>'s columns: the move's number, advice,
    /// followed or not, blind mode (a box, ticked when on; null for the heading, which names the
    /// column), luck and change.
    /// </summary>
    private static void DrawStatsLine(Graphics g, RectangleF r, StatsColumns c, string number, string advice, string you, bool? blind, string luck, string change,
        Font font, Color text, Color youColor, Color luckColor, Color changeColor)
    {
        // Each column's left edge, worked out from the right.
        float changeX = r.Right - c.Change, luckX = changeX - c.Luck, blindX = luckX - c.Blind, youX = blindX - c.You, adviceX = r.X + c.Number;
        using var dim = new SolidBrush(Theme.Dim);
        using var ink = new SolidBrush(text);
        using var youInk = new SolidBrush(youColor);
        using var luckInk = new SolidBrush(luckColor);
        using var changeInk = new SolidBrush(changeColor);
        g.DrawString(number, font, dim, new RectangleF(r.X, r.Y, adviceX - r.X - 2, r.Height), OneLine);
        g.DrawString(advice, font, ink, new RectangleF(adviceX, r.Y, youX - adviceX, r.Height), OneLine);
        g.DrawString(you, font, youInk, new RectangleF(youX, r.Y, c.You, r.Height), OneLine);
        // The heading row shows the word "Blind"; a move row shows a tick box, ticked if it was played blind.
        if (blind is not { } on)
        {
            using var centred = new StringFormat(OneLine) { Alignment = StringAlignment.Center };
            g.DrawString(Caps(Theme, "Blind"), font, dim, new RectangleF(blindX, r.Y, c.Blind, r.Height), centred);
        }
        else
        {
            // A small square, centred in the column.
            float box = Math.Min(r.Height - 6, c.Blind * 0.3f), bx = blindX + (c.Blind - box) / 2, by = r.Y + (r.Height - box) / 2;
            using var edge = new Pen(on ? text : Color.FromArgb(110, Theme.Dim), Math.Max(1, box / 9));
            g.DrawRectangle(edge, bx, by, box, box);
            if (on)
            {
                using var tick = new Pen(text, Math.Max(1.2f, box / 6)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                g.DrawLines(tick, [new PointF(bx + box * 0.2f, by + box * 0.55f), new PointF(bx + box * 0.42f, by + box * 0.78f), new PointF(bx + box * 0.82f, by + box * 0.22f)]);
            }
        }
        if (blind == null) g.DrawString(luck, font, luckInk, new RectangleF(luckX, r.Y, c.Luck, r.Height), OneLine); // the heading
        else DrawLuck(g, luck, font, luckX, r.Y, luckX + c.Luck, r.Height);
        g.DrawString(change, font, changeInk, new RectangleF(changeX, r.Y, c.Change, r.Height), RightLine);
    }

    /// <summary>
    /// A move's luck, each part in its colour: what went against you (Unlucky, Dealer lucky) in red,
    /// what went your way (Lucky, Dealer unlucky) in the theme's green (Good, which stays green in cheat mode, as Followed does), Lucky with a soft bloom. Left to right from <paramref name="x"/>,
    /// cut off at <paramref name="right"/>.
    /// </summary>
    private static void DrawLuck(Graphics g, string luck, Font font, float x, float y, float right, float height)
    {
        var t = Theme;
        var parts = luck.Split(", ");
        using var bad = new SolidBrush(t.Bad);
        using var good = new SolidBrush(t.Good);
        using var dim = new SolidBrush(t.Dim);
        using var tight = new StringFormat(OneLine) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces };
        // Draw each part, with a dim comma between them, until the column runs out.
        for (int i = 0; i < parts.Length && x < right; i++)
        {
            string part = parts[i];
            // Bad luck for you reads red.
            bool against = part.StartsWith("Unlucky", StringComparison.OrdinalIgnoreCase) || part.StartsWith("Dealer lucky", StringComparison.OrdinalIgnoreCase);
            var at = new RectangleF(x, y, right - x, height);
            if (against) g.DrawString(part, font, bad, at, tight);
            else if (part.StartsWith("Lucky", StringComparison.OrdinalIgnoreCase)) // yours: green, glowing like the version's check
                DrawBloomed(g, part, font, t.Good, at, tight, font.Size / (12 * t.FontScale));
            else g.DrawString(part, font, good, at, tight);
            // Step past the part (MeasureString adds a little slack, hence the -3).
            x += g.MeasureString(part, font, PointF.Empty, tight).Width - 3;
            if (i == parts.Length - 1 || x >= right) break;
            g.DrawString(",", font, dim, new RectangleF(x, y, right - x, height), tight);
            x += g.MeasureString(", ", font, PointF.Empty, tight).Width - 3;
        }
    }

    /// <summary>
    /// The win chance as a heart-monitor trace: a faint grid like ECG paper, the line in phosphor
    /// green with a soft glow, sharp corners at each move and straight drops where a round ended, and
    /// the highest and lowest points marked with their percentage. Sets each move's slice of the trace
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

        // Moves played in blind mode: their stretch of the trace is tinted, with a bar along the top,
        // and a key in the corner.
        if (stats.Moves.Any(m => m.Blind))
        {
            using var band = new SolidBrush(Color.FromArgb(26, t.Text));
            using var bar = new SolidBrush(Color.FromArgb(110, t.Dim));
            for (int i = 0; i < stats.Moves.Count; i++)
            {
                if (!stats.Moves[i].Blind) continue;
                float x0 = plot.X + plot.Width * i / steps, x1 = plot.X + plot.Width * (i + 1) / steps;
                g.FillRectangle(band, x0, plot.Top, x1 - x0, plot.Height);
                g.FillRectangle(bar, x0, plot.Top - 3 * scale, x1 - x0, 2 * scale);
            }
            string key = Caps(t, AdviceText.BlindLabel);
            var keySize = g.MeasureString(key, fonts.Small);
            float kx = r.Right - keySize.Width, ky = r.Y;
            using (var keyInk = new SolidBrush(t.Dim)) g.DrawString(key, fonts.Small, keyInk, kx, ky);
            float sw = 10 * scale;
            g.FillRectangle(band, kx - sw - 4 * scale, ky + keySize.Height / 2 - sw / 2, sw, sw);
            g.FillRectangle(bar, kx - sw - 4 * scale, ky + keySize.Height / 2 - sw / 2 - 3 * scale, sw, 2 * scale);
        }

        // ECG paper: a fine grid, every 25% a stronger line, labelled on the left.
        using var fine = new Pen(Color.FromArgb(40, t.Dim), 1);
        using var strong = new Pen(Color.FromArgb(80, t.Dim), 1);
        using var dim = new SolidBrush(t.Dim);
        using var rightish = new StringFormat(RightLine) { LineAlignment = StringAlignment.Center };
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
            if (q % 2 == 0) g.DrawString($"{q * 25}%", fonts.Small, dim, new RectangleF(r.X, y - 8 * scale, labelW - 4 * scale, 16 * scale), rightish);
        }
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
                foreach (float w in new[] { 7f, 4f })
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

        // The highest high and the lowest low (the first time each was reached), with their percentage.
        int high = 0, low = 0;
        // Find the first highest and lowest points.
        for (int i = 1; i < points.Count; i++)
        {
            if (points[i].Chance > points[high].Chance) high = i;
            if (points[i].Chance < points[low].Chance) low = i;
        }
        Mark(high, above: true);
        if (points[low].Chance < points[high].Chance) Mark(low, above: false);
        return spot;

        void Mark(int i, bool above)
        {
            // A small arrow at the point and its percentage over or under it.
            var p = line[i];
            string label = AdviceText.Percent(points[i].Chance);
            var size = g.MeasureString(label, fonts.Small);
            float m = 4 * scale, x = Math.Clamp(p.X - size.Width / 2, r.X + labelW, r.Right - size.Width);
            using var ink = new SolidBrush(t.Text);
            if (above)
            {
                g.FillPolygon(ink, [new PointF(p.X, p.Y - 2 * scale), new PointF(p.X - m, p.Y - 2 * scale - m), new PointF(p.X + m, p.Y - 2 * scale - m)]);
                DrawBloomed(g, label, fonts.Small, t.Text, new RectangleF(x, p.Y - 3 * scale - m - size.Height, size.Width, size.Height), null, scale);
            }
            else
            {
                g.FillPolygon(ink, [new PointF(p.X, p.Y + 2 * scale), new PointF(p.X - m, p.Y + 2 * scale + m), new PointF(p.X + m, p.Y + 2 * scale + m)]);
                DrawBloomed(g, label, fonts.Small, t.Text, new RectangleF(x, p.Y + 3 * scale + m, size.Width, size.Height), null, scale);
            }
        }
    }

    // ---- panel ----

    /// <summary>Lays out the title bar and rows on a transparent bitmap the size of the whole panel.</summary>
    private static PanelImage Compose(IReadOnlyList<Row> rows, PanelView view, float panelWidth, OverlayTheme t, float scale, List<BoltSpot>? bolts = null, bool titleBar = true)
    {
        // The frame and padding around the content, and the title bar's height.
        float inset = t.HasFrame ? FrameInset * scale : 0, pad = Padding * scale, title = titleBar ? TitleHeight * scale : 0;
        int width = (int)Math.Ceiling(panelWidth * scale);
        int height = (int)Math.Ceiling(2 * (inset + pad) + title + rows.Sum(r => r.Height));

        // One transparent bitmap for the whole panel.
        var bmp = NewCanvas(width, height, out var g);
        HoverSpot? mark = null;
        using (g)
        {
            if (titleBar) mark = DrawTitleBar(g, view, width, inset + pad, inset + pad, t, scale);
            float y = inset + pad + title;
            // Stack the rows down the panel under the title bar.
            foreach (var row in rows)
            {
                row.Draw(g, new RectangleF(inset + pad, y, width - 2 * (inset + pad), row.Height));
                y += row.Height;
            }
        }
        return new PanelImage(bmp, tab: false, bolts) { Tips = mark is { } m ? [m] : [] };
    }

    // A blank, transparent, smoothly drawn bitmap and its Graphics.
    private static Bitmap NewCanvas(int width, int height, out Graphics g)
    {
        var bmp = new Bitmap(Math.Max(1, width), Math.Max(1, height), PixelFormat.Format32bppPArgb);
        g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; // ClearType needs an opaque background
        return bmp;
    }

    /// <summary>
    /// The box behind the content: frame (if the theme has one) and screen, at any size. Without
    /// <paramref name="screws"/> the frame has none: the game-updated pop-up, whose corners hide nothing.
    /// </summary>
    /// <param name="screwAngles">For a pop-up: its screws at these angles, for show (the panel's turn and come out).</param>
    public static void DrawChrome(Graphics g, Size size, bool tab, float scale, bool screws = true, float[]? screwAngles = null)
    {
        var t = Theme;
        if (t.HasFrame) DrawFrame(g, new RectangleF(0, 0, size.Width, size.Height), t, scale, screws: screws && !tab, screwAngles);
        DrawScreen(g, ScreenRect(size, tab, scale), t, scale);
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
    public static void DrawScrollThumb(Graphics g, RectangleF screen, float top, float from, float to, float scale)
    {
        var t = Theme;
        // Where the thumb goes; empty when everything fits.
        var thumb = ScrollThumb.Rect(screen, top, from, to, scale);
        if (thumb.IsEmpty) return;
        using var path = Rounded(thumb, thumb.Width / 2);
        using var brush = new SolidBrush(Color.FromArgb(150, t.Dim));
        g.FillPath(brush, path);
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
    private static readonly Version? BuildVersion = typeof(OverlayPainter).Assembly.GetName().Version;
    private static readonly string? VersionLabel = AdviceText.VersionLabel(BuildVersion);

    /// <summary>
    /// What the start-up check found (<see cref="ModUpdate"/>), shown as a small mark after the
    /// version: a check when this is the newest release, an up arrow when a newer one is out, nothing
    /// while unknown. Set on the UI thread, then repaint.
    /// </summary>
    public static ModUpdateState UpdateState { get; set; }

    /// <summary>
    /// "BUCKSHOT ADVISOR v1.5.0" on the left ("BUCKSHOT ADVISOR [RIGGED] v1.5.0" in cheat mode), the
    /// [i], eye (blind mode), [v]/[^] (expand) and [_] (minimize) buttons on the right. Blind, the eye
    /// has a stripe through it and the expand button is dulled: outline and arrow faint, no fill, so it
    /// reads as one that can't be clicked. At the recap the eye is dulled the same way, in the state it was left in. The version is small, slanted and in lower case, whatever the theme.
    /// </summary>
    /// <returns>The hover spot of the version's update mark, when one is shown.</returns>
    private static HoverSpot? DrawTitleBar(Graphics g, PanelView view, int width, float x, float y, OverlayTheme t, float scale)
    {
        // The panel's name, dim, top left.
        HoverSpot? markTip = null;
        using var font = new Font(t.Font, 12 * t.FontScale * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        using var dim = new SolidBrush(t.Dim);
        float after = g.MeasureString(Caps(t, "Buckshot advisor"), font).Width + 4 * scale;
        // The name on a faint band, like blind mode's stretch of the stats graph, only quieter.
        using (var band = new SolidBrush(Color.FromArgb(16, t.Text)))
            g.FillRectangle(band, x - 2 * scale, y - 1 * scale, after - 2 * scale, font.GetHeight(96f) - 1 * scale); // 1px up: as much room over the letters as under them
        // Halfway from the dim labels to the main text: it stands out as the name, in the theme's own hue.
        using (var name = new SolidBrush(Blend(t.Dim, t.Text, 0.5f)))
            g.DrawString(Caps(t, "Buckshot advisor"), font, name, x, y);
        if (t.IsRigged)
        {
            // Cheat mode: a red tag right after the name, boxed like a stamp, before the version.
            using var tagFont = new Font(t.Font, 11 * t.FontScale * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            var size = g.MeasureString("RIGGED", tagFont);
            var box = new RectangleF(x + after, y - 1 * scale, size.Width + 2 * scale, size.Height - 1 * scale); // 1px off the bottom: the gap under the text matched the one above
            using var red = new SolidBrush(t.Bad);
            using var edge = new Pen(t.Bad, 1 * scale);
            g.DrawRectangle(edge, box.X, box.Y, box.Width, box.Height);
            // Heavier than the title, like a stamp: drawn twice, half a pixel apart (VT323 has no bold).
            g.DrawString("RIGGED", tagFont, red, box.X + 2 * scale, box.Y + 1 * scale);
            g.DrawString("RIGGED", tagFont, red, box.X + 2.5f * scale, box.Y + 1 * scale);
            after += box.Width + 4 * scale;
        }
        if (VersionLabel != null)
        {
            // Then the version, with the update mark after it.
            float vx = x + after - 3 * scale;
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

        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        // Each button: filled when on, faint when it can't be clicked, then its icon or letter.
        DrawButtonDivider(g, width, t, scale);
        foreach (var (button, label, on) in new[] { (PanelButton.Mute, "", false), (PanelButton.Info, "i", view.Info), (PanelButton.Blind, "", false), (PanelButton.Expand, view.Expanded ? "^" : "v", view.Expanded), (PanelButton.Minimize, "_", false) })
        {
            var r = ButtonRect(button, width, t, scale);
            bool off = view.IsOff(button);
            using var path = Rounded(r, 3 * scale);
            using var fill = new SolidBrush(on ? t.Text : t.ChargeOff);
            using var edge = new Pen(off ? Color.FromArgb(70, t.Dim) : t.Dim, 1 * scale);
            var ink = on ? t.Screen : off ? Color.FromArgb(70, t.Text) : t.Text;
            using var text = new SolidBrush(ink);
            if (!off) g.FillPath(fill, path);
            g.DrawPath(edge, path);
            if (button == PanelButton.Mute) DrawSpeaker(g, r, ink, view.Muted, scale);
            else if (button == PanelButton.Blind) DrawEye(g, r, ink, on ? t.Text : off ? t.Screen : t.ChargeOff, shut: view.Blind, scale);
            else if (button == PanelButton.Info) g.DrawString(label, font, text, r with { Y = r.Y + 2 * scale }, center); // the i's dot sits high in VT323: down a touch, clear of the top edge
            else if (button == PanelButton.Expand) g.DrawString(label, font, text, new RectangleF(r.X, r.Y + (on ? 2 : 1) * scale, r.Width, r.Height), center); // 1px down, to the button's middle; the ^ sits high: 1px more
            else g.DrawString(label, font, text, r, center);
        }
        return markTip;
    }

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
        using var font = new Font(t.Font, 9 * t.FontScale * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        var size = g.MeasureString(label, font);
        // Share the name's baseline: the smaller font sits lower by the difference in ascent.
        float drop = Ascent(nameFont) - Ascent(font);
        // Draw through a shear so the text leans right.
        var saved = g.Transform;
        g.TranslateTransform(x + Slant * size.Height, y + drop);
        g.MultiplyTransform(new Matrix(1, 0, -Slant, 1, 0, 0));
        g.DrawString(label, font, brush, 0, 0);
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
            foreach (var (width, alpha) in new[] { (6.5f, 28), (4.2f, 55), (2.6f, 90) })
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
                var at = new RectangleF(r.X + dx, r.Y + dy, r.Width, r.Height);
                if (format != null) g.DrawString(text, font, halo, at, format);
                else g.DrawString(text, font, halo, at);
            }
        }
        using var ink = new SolidBrush(color);
        if (format != null) g.DrawString(text, font, ink, r, format);
        else g.DrawString(text, font, ink, r);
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
        using var typographic = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap };
        // Brighter text as it pulses.
        var color = Color.FromArgb((int)(190 + 65 * pulse), t.Text);
        var r = new RectangleF(hint.At.X, hint.At.Y, 1000 * scale, font.GetHeight(96f) + 4 * scale);
        var was = g.TextRenderingHint;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; // as on the panel, so VT323 looks the same
        DrawBloomed(g, hint.Text, font, color, r, typographic, scale, 0.6f + 1.4f * pulse);
        g.TextRenderingHint = was;
    }

    /// <summary>How far below the top of a line of <paramref name="font"/> its baseline is, in pixels.</summary>
    private static float Ascent(Font font) =>
        font.Size * font.FontFamily.GetCellAscent(font.Style) / font.FontFamily.GetEmHeight(font.Style);

    /// <summary>A scuffed gun-metal box with a flathead screw in each corner, slots turned every which way.</summary>
    private static void DrawFrame(Graphics g, RectangleF r, OverlayTheme t, float scale, bool screws = true, float[]? screwAngles = null)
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
            if (screwAngles != null) DrawScrew(g, c, screwAngles[i % screwAngles.Length], t, scale);
            else if (Screws.IsOut(i)) DrawScrewHole(g, c, t, scale);
            else DrawScrew(g, c, Screws.Angle(i), t, scale);
        }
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

    /// <summary>The dark screen, a little brighter at the top, with scanlines.</summary>
    private static void DrawScreen(Graphics g, RectangleF r, OverlayTheme t, float scale)
    {
        if (r.Width < 1 || r.Height < 1) return;
        // The screen's rounded shape, then a vertical gradient.
        using var path = Rounded(r, Math.Min((t.HasFrame ? 5 : 10) * scale, Math.Min(r.Width, r.Height) / 2));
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
        if (t.GlowAlpha > 0)
        {
            foreach (float width in new[] { 6f, 3f })
            {
                using var halo = new Pen(Color.FromArgb(t.GlowAlpha / 2, color), width * scale) { LineJoin = LineJoin.Round };
                g.DrawPath(halo, path);
            }
        }
        using var fill = new SolidBrush(color);
        g.FillPath(fill, path);
        if (bold)
        {
            using var thick = new Pen(color, 1.2f * scale) { LineJoin = LineJoin.Round };
            g.DrawPath(thick, path);
        }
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
            using var centred = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using var path = new GraphicsPath();
            path.AddString(Caps(t, PanelViewLock.GodStatus), family, (int)FontStyle.Regular, size, r, centred);
            foreach (var (width, alpha) in new[] { (26f, 18), (18f, 30), (12f, 48), (7f, 80), (4f, 120) })
            {
                using var halo = new Pen(Color.FromArgb(alpha, t.Bad), width * scale) { LineJoin = LineJoin.Round };
                g.DrawPath(halo, path);
            }
            using var fill = new SolidBrush(t.Bad);
            g.FillPath(fill, path);
            using var thick = new Pen(t.Bad, 1.6f * scale) { LineJoin = LineJoin.Round };
            g.DrawPath(thick, path);
        });
    }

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
    private static GraphicsPath Rounded(RectangleF r, float radius, bool topOnly = false)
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

    /// <summary>The four text sizes for one paint, in the theme's font.</summary>
    private sealed class Fonts : IDisposable
    {
        public Font Head { get; }
        public Font Big { get; }
        public Font Body { get; }
        public Font Small { get; }
        /// <summary>The size of the version label: the achievement notes.</summary>
        public Font Tiny { get; }

        public Fonts(OverlayTheme t, float scale)
        {
            // Sizes are in pixels at 100%, scaled by the theme and the screen.
            Font Make(float px) => new(t.Font, px * t.FontScale * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            Head = Make(20);
            Big = Make(30);
            Body = Make(14);
            Small = Make(12);
            Tiny = Make(9);
        }

        public void Dispose() { Head.Dispose(); Big.Dispose(); Body.Dispose(); Small.Dispose(); Tiny.Dispose(); }
    }
}
