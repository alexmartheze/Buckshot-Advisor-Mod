using System.Drawing.Drawing2D;
using System.Drawing.Text;
using BuckshotAdvisor.Core.Overlay;

namespace BuckshotAdvisor.Overlay;

/// <summary>What the bug report pop-up shows, kept by the overlay while it is open (see OverlayForm.OpenBugReport).</summary>
internal sealed class BugReportView
{
    /// <summary>What the player typed, as typed (at most <see cref="BugReport.MaxNoteLength"/>).</summary>
    public string Text { get; set; } = "";
    /// <summary>The caret: a gap between characters, 0 to the text's length (more: at the end).</summary>
    public int At { get; set; } = int.MaxValue;
    /// <summary>The session log and the mods list go into the report (both start unticked).</summary>
    public bool Log { get; set; }
    public bool Mods { get; set; }
    /// <summary>
    /// The box was clicked last, not anywhere else on the pop-up (the scroll bar included): with the
    /// keyboard, what is typed goes into it. A click anywhere else stops that until the box is clicked again.
    /// </summary>
    public bool Focused { get; set; }
    /// <summary>The pop-up has the keyboard and the box is <see cref="Focused"/>: what is typed goes into the box, and its caret shows.</summary>
    public bool Typing { get; set; }
    /// <summary>The caret's blink: on or off at this moment (always on in performance mode).</summary>
    public bool Caret { get; set; } = true;
    /// <summary>Tucked away into its tab, which opens it again.</summary>
    public bool Minimized { get; set; }
    /// <summary>Whether the advice on the panel has a table to send, and what was found to tick.</summary>
    public bool HasTable { get; init; }
    public bool LogFound { get; init; }
    /// <summary>Without <see cref="LogFound"/>: true when there is no log file at all, false when it is there but can't be read.</summary>
    public bool LogMissing { get; init; }
    public int ModsFound { get; init; }

    /// <summary>
    /// Reports made this match (outside a match, since the last one), and how many it allows. The
    /// overlay sets them again on an open pop-up when a new match starts.
    /// </summary>
    public int ReportsUsed { get; set; }
    public int ReportsAllowed { get; init; } = BugReport.MaxPerMatch;
    public bool InMatch { get; set; }

    /// <summary>Something typed in the box: closing the pop-up would lose it, so it asks first.</summary>
    public bool HasNote => BugReport.Clean(Text).Length > 0;

    /// <summary>
    /// Something to send (some text typed, or a box ticked) and a report left this match. Without,
    /// Report is greyed out.
    /// </summary>
    public bool CanReport => ReportsUsed < ReportsAllowed && (HasNote || (Log && LogFound) || (Mods && ModsFound > 0));

    // ---- the box's layout, from the last paint (the keys and the mouse move the caret by it) ----

    /// <summary>The box's lines as last painted.</summary>
    public List<BoxLine> Lines { get; set; } = [new BoxLine(0, 0)];
    /// <summary>The first line in sight, and the most it can be (0: everything fits).</summary>
    public int Top { get; set; }
    public int MaxTop { get; set; }
    /// <summary>Scroll the caret's line into sight at the next paint (it moved, or text was typed).</summary>
    public bool FollowCaret { get; set; } = true;
    /// <summary>A press in the box, in window pixels: the next paint puts the caret there.</summary>
    public PointF? ClickAt { get; set; }
    /// <summary>The box's text, less its scroll bar's strip, in window pixels: a press there starts the typing.</summary>
    public RectangleF TextArea { get; set; }
    /// <summary>The box's scroll bar, for dragging its thumb: where it runs, and the part in sight (0 to 1).</summary>
    public RectangleF ScrollArea { get; set; }
    public float From { get; set; }
    public float To { get; set; } = 1;
}

internal static partial class OverlayPainter
{
    /// <summary>The bug report pop-up's zones, in the order its painter gives them.</summary>
    public const int BugTextZone = 0, BugLogZone = 1, BugModsZone = 2, BugReportZone = 3, BugCancelZone = 4, BugScrollZone = 5, BugMinimizeZone = 6;

    /// <summary>The box's height in lines of its font: longer text scrolls.</summary>
    public const int BugBoxLines = 5;

    // Wider than the other pop-ups, for "Report to GitHub repo" beside Cancel.
    private const float BugPopupWidth = 340;

    /// <summary>
    /// The bug report pop-up (Ctrl+Alt+I), in the pop-ups' look: an amber "REPORT A BUG", a note on
    /// what belongs here, what Report does, a box to type in, a tick box each for the session log and
    /// the mods list (the stats table's tick boxes), and Report to GitHub repo / Cancel; a minimize
    /// button in the title bar, like the stats window's, tucks it into a tab. Its zones are
    /// <see cref="BugTextZone"/> to <see cref="BugMinimizeZone"/>; a tick box's zone is its whole line
    /// and the hint under it; one that can't be used (nothing to tick, nothing to report) is empty.
    /// <paramref name="hover"/> lights the button under the mouse (-1: none).
    /// </summary>
    public static PanelImage PaintBugReport(BugReportView view, int hover, float scale, out RectangleF[] zones, float zoom = 1)
    {
        var t = Theme;
        var hits = new RectangleF[7];
        // Minimized: just the tab, which opens it again.
        if (view.Minimized)
        {
            var tab = PaintTab(t, scale, AdviceText.BugReportTitle, hintUp: 1);
            hits[BugMinimizeZone] = new RectangleF(PointF.Empty, tab.Size);
            zones = hits;
            return tab;
        }
        using var fonts = new Fonts(t, scale);
        float inner = InnerWidth(BugPopupWidth, t, scale);
        float smallLine = fonts.Small.GetHeight(96f);
        var rows = new List<Row>
        {
            TextRow(Caps(t, AdviceText.BugReportTitle), fonts.Head, t.Even),
            Spacer(4 * scale),
            NoteRow(Caps(t, AdviceText.BugReportNote), fonts.Small, t, inner, scale),
            Spacer(8 * scale),
            PromptParagraph(Shout(t, view.HasTable ? AdviceText.BugReportWithTable : AdviceText.BugReportNoTable), fonts.Body, t.Text, inner),
            Spacer(8 * scale),
            TextRow(Caps(t, AdviceText.BugReportBoxLabel), fonts.Small, t.Dim),
            Spacer(2 * scale),
            TypingBoxRow(view, fonts.Small, t, scale, hits),
            new(smallLine, (g, r) =>
            {
                using var dim = new SolidBrush(t.Dim);
                Text(g, $"{view.Text.Length} / {BugReport.MaxNoteLength}", fonts.Small, dim, r, RightLine);
            }),
            Spacer(4 * scale),
        };
        // The two tick boxes, each with the line under it. One with nothing to tick is faded, words and all.
        // A log that can't be added says why in red under its faded box: not found, or found but unreadable.
        rows.Add(view.LogFound
            ? TickRow(view.Log ? AdviceText.LogIncluded : AdviceText.LogNotIncluded, view.Log ? AdviceText.RemoveLog : AdviceText.AddLog,
                null, view.Log, true, fonts, t, inner, scale, hits, BugLogZone)
            : TickRow(view.LogMissing ? AdviceText.NoLog : AdviceText.LogUnreadable,
                view.LogMissing ? AdviceText.LogMissingWarning : AdviceText.LogUnreadableWarning,
                view.LogMissing ? AdviceText.NoLogWhy : null, false, false, fonts, t, inner, scale, hits, BugLogZone, warning: true));
        rows.Add(Spacer(6 * scale));
        rows.Add(TickRow(view.ModsFound > 0 ? (view.Mods ? AdviceText.ModsIncluded : AdviceText.ModsNotIncluded) : AdviceText.NoMods,
            view.ModsFound > 0 ? AdviceText.ModsHint(view.Mods, view.ModsFound) : null,
            view.ModsFound > 0 ? AdviceText.ModsMaySkip : null, view.Mods && view.ModsFound > 0, view.ModsFound > 0, fonts, t, inner, scale, hits, BugModsZone));
        rows.Add(Spacer(12 * scale));
        // Report and Cancel, like every pop-up's buttons: lit under the mouse. With nothing to send,
        // Report is greyed out and takes no hover or click.
        string[] labels = [Caps(t, AdviceText.ReportLabel), Caps(t, AdviceText.CancelLabel)];
        bool canReport = view.CanReport;
        float reportMiddle = 0; // across, for the line under it
        rows.Add(new(ButtonRow(scale), (g, r) =>
        {
            var widths = labels.Select(l => g.MeasureString(l, fonts.Body).Width + 24 * scale).ToArray();
            float x = r.X + (r.Width - widths.Sum() - PopupButtonGap * scale) / 2;
            for (int i = 0; i < labels.Length; i++)
            {
                var at = OnPixels(new RectangleF(x, r.Y, widths[i], r.Height));
                x += widths[i] + PopupButtonGap * scale;
                if (i == 0) reportMiddle = at.X + at.Width / 2;
                if (i == 0 && !canReport) { DrawOffButton(g, at, labels[i], fonts.Body, t, scale, down: 1 * scale); continue; }
                hits[BugReportZone + i] = at;
                DrawButton(g, at, labels[i], fonts.Body, hover == BugReportZone + i, t, scale, down: 1 * scale);
            }
        }));
        // Under Report, centred on it, small and dim: how many of the match's reports are used.
        rows.Add(Spacer(4 * scale));
        rows.Add(new(fonts.Tiny.GetHeight(96f), (g, r) =>
        {
            // All used: red, so it's clear why Report is greyed out (a new match starts the count over).
            using var ink = new SolidBrush(view.ReportsUsed >= view.ReportsAllowed ? t.Bad : t.Dim);
            Text(g, Caps(t, AdviceText.ReportsUsed(view.ReportsUsed, view.ReportsAllowed, view.InMatch)), fonts.Tiny, ink, r with { X = reportMiddle - r.Width / 2 }, CenteredLine);
        }));
        var image = Compose(rows, new PanelView(Locked: true), BugPopupWidth, t, scale, titleScale: scale / zoom);
        // The title bar's minimize button, like the stats window's: at the panel's size, in the same corner of the zoomed frame.
        using (var g = Graphics.FromImage(image.Content))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality; // like the highlight, or they sit half a pixel apart
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            float ts = scale / zoom, edge = (t.HasFrame ? FrameInset : 0) + Padding, size = MathF.Round(ButtonSize * ts);
            hits[BugMinimizeZone] = new RectangleF(MathF.Round(image.Size.Width - edge * scale - size), MathF.Round(edge * scale), size, size);
            using var font = t.FontAt(12, ts);
            DrawButton(g, hits[BugMinimizeZone], "_", font, hover == BugMinimizeZone, t, ts);
        }
        zones = hits;
        return image;
    }

    /// <summary>
    /// The pop-up that asks before the bug report closes with something typed in its box: closing
    /// loses it. Its buttons are Close anyway (0) and Keep editing (1).
    /// </summary>
    public static PanelImage PaintBugDiscard(int hover, float scale, out RectangleF[] buttons, float zoom = 1) =>
        PaintNotice(AdviceText.BugDiscardTitle, Theme.Even, AdviceText.BugDiscardText,
            [AdviceText.CloseAnywayLabel, AdviceText.KeepEditingLabel], hover, scale, out buttons, zoom);

    /// <summary>
    /// The pop-up at the launch after a crash (see Core.Overlay.CrashLog): a red "IT CRASHED LAST
    /// TIME", the question, and Yes, report it (0) and No thanks (1).
    /// </summary>
    public static PanelImage PaintCrashNotice(int hover, float scale, out RectangleF[] buttons, float zoom = 1) =>
        PaintNotice(AdviceText.CrashTitle, Theme.Bad, AdviceText.CrashText,
            [AdviceText.ReportCrashLabel, AdviceText.NoThanksLabel], hover, scale, out buttons, zoom);

    /// <summary>A button that can't be used: its frame and words faded like a tick box with nothing to tick.</summary>
    private static void DrawOffButton(Graphics g, RectangleF r, string label, Font font, OverlayTheme t, float scale, float down = 0)
    {
        using var path = Rounded(r, 3 * scale);
        using var fill = new SolidBrush(Color.FromArgb(110, t.ChargeOff));
        using var edge = new Pen(OffInk(t), 1 * scale);
        using var ink = new SolidBrush(OffInk(t));
        g.FillPath(fill, path);
        g.DrawPath(edge, path);
        Text(g, label, font, ink, r with { Y = r.Y + down }, Centered);
    }

    /// <summary>The faded ink of what can't be used: as faint as an unticked box with nothing to tick.</summary>
    private static Color OffInk(OverlayTheme t) => Color.FromArgb((int)(110 * UnusedBoxFade), t.Dim);

    /// <summary>The note under the title: its lines in a softer amber, a thin amber bar down their left.</summary>
    private static Row NoteRow(string text, Font font, OverlayTheme t, float width, float scale)
    {
        float gap = 8 * scale;
        var lines = WrapLines(text, font, width - gap);
        float line = font.GetHeight(96f);
        return new(line * lines.Count, (g, r) =>
        {
            using var bar = new SolidBrush(Color.FromArgb(170, t.Even));
            g.FillRectangle(bar, r.X, r.Y + 1 * scale, MathF.Max(1, MathF.Round(2 * scale)), r.Height - 2 * scale);
            using var ink = new SolidBrush(Color.FromArgb(205, t.Even));
            for (int i = 0; i < lines.Count; i++)
                Text(g, lines[i], font, ink, new RectangleF(r.X + gap, r.Y + MathF.Round(i * line), r.Width - gap, line), OneLine);
        });
    }

    /// <summary>
    /// The box to type in: a dark well with a faint edge (brighter while it has the keyboard), the
    /// text wrapped in it by words and, in a word too long for a line, by letters, and the caret
    /// (an underscore after the last letter, a thin upright line between letters), blinking outside
    /// performance mode. Longer than the box, it scrolls, with a slim scroll bar at its right
    /// like the stats table's. Empty and without the keyboard, a dim hint says to click it.
    /// Puts the caret where the box was pressed (<see cref="BugReportView.ClickAt"/>), and keeps the
    /// caret's line in sight when it moved.
    /// </summary>
    private static Row TypingBoxRow(BugReportView view, Font font, OverlayTheme t, float scale, RectangleF[] hits)
    {
        float pad = 5 * scale, line = font.GetHeight(96f);
        float height = BugBoxLines * line + 2 * pad;
        return new(height, (g, r) =>
        {
            var box = new RectangleF(r.X, r.Y, r.Width - 1, height);
            using (var path = Rounded(box, 3 * scale))
            {
                using var well = new SolidBrush(Color.FromArgb(200, 0, 0, 0));
                using var edge = new Pen(view.Typing ? t.Text : t.Dim, 1 * scale);
                g.FillPath(well, path);
                g.DrawPath(edge, path);
            }
            // The text's room, clear of the scroll bar's strip. VT323 is monospaced: every letter is one column.
            float room = StatsScrollRoom * scale;
            var area = new RectangleF(box.X + pad, box.Y + pad, box.Width - 2 * pad - room, BugBoxLines * line);
            float advance = g.MeasureString(new string('X', 20), font, PointF.Empty, TypographicLine).Width / 20;
            int columns = Math.Max(1, (int)(area.Width / advance));
            view.At = Math.Clamp(view.At, 0, view.Text.Length);
            string shown = Caps(t, view.Text);
            var lines = view.Lines = TypingBox.Wrap(shown, columns);
            // A press in the box: the caret to the nearest gap there.
            if (view.ClickAt is { } click)
            {
                int at = view.Top + (int)Math.Floor((click.Y - area.Y) / line);
                int column = (int)Math.Round((click.X - area.X) / advance);
                view.At = TypingBox.IndexAt(lines, Math.Clamp(at, 0, lines.Count - 1), column);
                view.ClickAt = null;
                view.FollowCaret = true;
            }
            var (caretLine, caretColumn) = TypingBox.Locate(lines, view.At);
            view.MaxTop = Math.Max(0, lines.Count - BugBoxLines);
            view.Top = view.FollowCaret ? TypingBox.Follow(view.Top, caretLine, BugBoxLines, lines.Count) : Math.Clamp(view.Top, 0, view.MaxTop);
            view.FollowCaret = false;
            // The box takes presses, except on the scroll bar's strip while there is one.
            var strip = RectangleF.FromLTRB(box.Right - ScrollThumb.Grab96 * scale, box.Top, box.Right, box.Bottom);
            hits[BugTextZone] = view.TextArea = view.MaxTop > 0 ? RectangleF.FromLTRB(box.Left, box.Top, strip.Left, box.Bottom) : box;
            // Empty, waiting for a click: the hint.
            if (view.Text.Length == 0 && !view.Typing)
            {
                using var hint = new SolidBrush(Color.FromArgb(150, t.Dim));
                Text(g, Caps(t, AdviceText.BugReportBoxHint), font, hint, new RectangleF(area.X, area.Y, box.Width - 2 * pad, line), OneLine);
                return;
            }
            // The lines in sight.
            using var ink = new SolidBrush(t.Text);
            for (int i = view.Top; i < Math.Min(lines.Count, view.Top + BugBoxLines); i++)
            {
                string text = shown.Substring(lines[i].Start, lines[i].Length).TrimEnd(' ');
                if (text.Length > 0) Text(g, text, font, ink, area.X, area.Y + MathF.Round((i - view.Top) * line), TypographicLine);
            }
            // The caret, while the box has the keyboard: a thin underscore after the last letter, and
            // between letters a thin upright line, so it is clear the next letter goes in there.
            if (view.Typing && view.Caret && caretLine >= view.Top && caretLine < view.Top + BugBoxLines)
            {
                float x = MathF.Round(area.X + caretColumn * advance);
                float top = area.Y + (caretLine - view.Top) * line;
                float stroke = MathF.Max(1, MathF.Round(1.5f * scale));
                if (view.At >= view.Text.Length)
                    g.FillRectangle(ink, x, MathF.Round(top + line * 0.82f), MathF.Max(2, advance - 1 * scale), stroke);
                else
                    g.FillRectangle(ink, MathF.Round(x - stroke / 2), MathF.Round(top + line * 0.1f), stroke, MathF.Round(line * 0.8f));
            }
            // The scroll bar: which part of the text is in sight; the wheel scrolls it, and its thumb can be dragged.
            view.ScrollArea = RectangleF.Empty;
            if (view.MaxTop > 0)
            {
                view.From = (float)view.Top / lines.Count;
                view.To = (float)(view.Top + BugBoxLines) / lines.Count;
                var bar = RectangleF.FromLTRB(box.Left, box.Top + 1 * scale, box.Right, box.Bottom - 1 * scale); // the thumb about a pixel in from the box's edge
                view.ScrollArea = bar;
                DrawScrollThumb(g, bar, bar.Y, view.From, view.To, scale, TableTrackAlpha);
                hits[BugScrollZone] = strip;
            }
        });
    }

    /// <summary>
    /// A tick box with its label beside it (bright when ticked, dim when not), then a dim line under
    /// the label (what a click does) and a dim bracketed line under that, if any. A box with nothing to
    /// tick (<paramref name="enabled"/> false) is drawn faded, and its words just as faded, except a
    /// <paramref name="warning"/> hint, which is red: why it can't be ticked. Its zone is the whole of it.
    /// </summary>
    private static Row TickRow(string label, string? hint, string? aside, bool on, bool enabled, Fonts fonts, OverlayTheme t, float width, float scale, RectangleF[] hits, int zone, bool warning = false)
    {
        float line = fonts.Body.GetHeight(96f), small = fonts.Small.GetHeight(96f);
        float box = MathF.Round(line - 6 * scale), gap = 8 * scale, indent = box + gap;
        var hintLines = hint != null ? WrapLines(Caps(t, hint), fonts.Small, width - indent) : [];
        var asideLines = aside != null ? WrapLines(Caps(t, aside), fonts.Small, width - indent) : [];
        float height = line + small * (hintLines.Count + asideLines.Count);
        return new(height, (g, r) =>
        {
            hits[zone] = enabled ? new RectangleF(r.X, r.Y, r.Width, height) : RectangleF.Empty;
            DrawTickSquare(g, r.X + 1 * scale, r.Y + MathF.Round((line - box) / 2), box, on, t.Text, t.Text, enabled ? 1 : UnusedBoxFade);
            using var ink = new SolidBrush(!enabled ? OffInk(t) : on ? t.Text : t.Dim);
            Text(g, Caps(t, label), fonts.Body, ink, new RectangleF(r.X + indent, r.Y, r.Width - indent, line), OneLine);
            using var dim = new SolidBrush(enabled ? t.Dim : OffInk(t));
            using var red = new SolidBrush(t.Bad);
            float y = r.Y + line;
            foreach (string l in hintLines)
            {
                Text(g, l, fonts.Small, warning ? red : dim, new RectangleF(r.X + indent, y, r.Width - indent, small), OneLine);
                y += small;
            }
            foreach (string l in asideLines)
            {
                Text(g, l, fonts.Small, dim, new RectangleF(r.X + indent, y, r.Width - indent, small), OneLine);
                y += small;
            }
        });
    }
}
