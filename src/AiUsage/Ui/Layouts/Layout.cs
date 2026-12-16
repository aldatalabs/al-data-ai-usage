using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using AlData.AiUsage.Core;

namespace AlData.AiUsage.Ui.Layouts;

/// <summary>What a skin needs from the config, read once per rebuild.</summary>
public sealed record LayoutOptions(Theme Theme, double Scale, bool ShowReset, I18n I18n, bool ShowPace,
                                   string ColorMode, int Icons, JsonNode? Lines, double PixelsPerDip,
                                   bool Transparent = false, string Arrange = "stack",
                                   IReadOnlyDictionary<string, string>? Badges = null);

/// <summary>A font the skins draw with: em size in DIPs, regular or bold Segoe UI.</summary>
public readonly record struct Font(double Size, bool Bold);

/// <summary>A skin describes one cell, what a single gauge looks like. Laying the cells out on a
/// grid is the base class's job: Lines sets how many lines to use, the rest is computed.
/// Units are DIPs, which are the Tk prototype's pixels at 100% scaling.</summary>
public abstract class Layout
{
    /// <summary>Gap between the % and the dot.</summary>
    protected const int DotPad = 5;
    /// <summary>The warning sign, and the gap before it.</summary>
    const int SignSize = 10, SignPad = 4;
    static readonly Color SignColor = Color.FromRgb(0xff, 0xc1, 0x07), SignInk = Color.FromRgb(0x20, 0x20, 0x20);
    /// <summary>The width of one icon in the icon skins; Rows sizes its bar by it.</summary>
    public const int ItemCell = 16;
    /// <summary>How the sources stand, by config name: one under another, side by side, a table with
    /// the names on the left, all in one row. An unknown name is the first, Stacked.</summary>
    public static readonly string[] Arrangements = ["stack", "side", "table", "line"];

    readonly Dictionary<Color, SolidColorBrush> brushes = [];
    readonly Dictionary<(Color, double), Pen> pens = [];
    protected readonly Theme theme;
    protected readonly I18n i18n;
    protected readonly bool showPace;
    protected readonly string colorMode;
    protected readonly int icons;
    protected readonly int lines;
    protected readonly bool showReset;
    /// <summary>The window has no background of its own: nothing may be blended into theme.Bg.</summary>
    protected readonly bool transparent;
    /// <summary>A source to the letters of its badge; a source that is not here goes by its name.</summary>
    readonly IReadOnlyDictionary<string, string> badges;
    readonly double scale;
    readonly double pixelsPerDip;
    protected readonly Font small, norm, bold, tiny;
    /// <summary>The arrange mode's frame of what can be dragged: dashes and gaps of S(2), in the dim color.</summary>
    readonly Pen dashes;

    public virtual bool SupportsReset => true;
    /// <summary>The skin's natural layout when lines is "auto".</summary>
    public virtual int DefaultLines => 3;
    /// <summary>The arrangement in use, one of Arrangements.</summary>
    public string Arrange { get; }

    protected Layout(LayoutOptions o)
    {
        theme = o.Theme;
        i18n = o.I18n;
        scale = o.Scale;
        showPace = o.ShowPace;
        colorMode = o.ColorMode;
        pixelsPerDip = o.PixelsPerDip;
        transparent = o.Transparent;
        badges = o.Badges ?? new Dictionary<string, string>();
        icons = Math.Clamp(o.Icons, 3, 20);
        Arrange = Arrangements.Contains(o.Arrange) ? o.Arrange : Arrangements[0];
        // Table and One line are rows of sources: there "auto" is one line each.
        lines = Json.AsDouble(o.Lines) is { } n && !double.IsNaN(n) ? Math.Clamp((int)n, 1, 3)
            : Arrange is "table" or "line" ? 1 : DefaultLines;
        showReset = o.ShowReset && SupportsReset;
        small = new Font(S(9), false);
        norm = new Font(S(10), false);
        bold = new Font(S(10), true);
        tiny = new Font(S(8), false);
        dashes = new Pen(Brush(theme.Dim), Device) { DashStyle = new DashStyle([S(2) / Device, S(2) / Device], 0), DashCap = PenLineCap.Flat };
        dashes.Freeze();
    }

    public int S(double value) => Math.Max(1, (int)Math.Round(value * scale, MidpointRounding.ToEven));

    // --- grid ------------------------------------------------------------
    /// <summary>How many lines and columns the current gauges take.</summary>
    (int Lines, int Cols) Grid(IReadOnlyList<Gauge> gauges)
    {
        var count = Math.Max(1, gauges.Count);
        var used = Math.Max(1, Math.Min(lines, count));
        return (used, (count + used - 1) / used);
    }

    protected abstract (double W, double H) CellSize(IReadOnlyList<Gauge> gauges);

    protected abstract void DrawCell(DrawingContext dc, double x, double y, double w, double h, Gauge gauge);

    /// <summary>Gauges grouped by source, order preserved.</summary>
    static List<(string Source, List<Gauge> Block)> Groups(IReadOnlyList<Gauge> gauges)
    {
        var groups = new List<(string, List<Gauge>)>();
        foreach (var gauge in gauges)
        {
            if (groups.Count > 0 && groups[^1].Item1 == gauge.Source)
                groups[^1].Item2.Add(gauge);
            else
                groups.Add((gauge.Source, [gauge]));
        }
        return groups;
    }

    int CaptionHeight => S(12);

    /// <summary>The source has failed since these numbers came.</summary>
    static bool Failed(List<Gauge> block) => block.Any(g => g.AsOf is not null);

    /// <summary>The room of the warning sign: after the caption, or after the first line when there is none.</summary>
    double SignWidth(List<Gauge> block) => Failed(block) ? S(SignPad) + S(SignSize) : 0;

    /// <summary>Groups get a caption only when there really are several sources.</summary>
    static bool Captioned(IReadOnlyList<Gauge> gauges) =>
        gauges.Where(g => g.Source != "").Select(g => g.Source).Distinct().Count() > 1;

    List<(string Source, List<Gauge> Block)> Blocks(IReadOnlyList<Gauge> gauges, bool captioned) =>
        captioned ? Groups(gauges) : [("", gauges.ToList())];

    /// <summary>What a source's caption takes: its name, or its badge. A badge on the left is as high as the
    /// first two lines of the block allow, a small one where they are too low; above the block it is small.
    /// Whole device pixels, so its edges are crisp.</summary>
    Size CaptionSize(string source, double room)
    {
        if (!badges.TryGetValue(source, out var letters))
            return new Size(Measure(source, small), CaptionHeight);
        var side = Px(room >= S(20) ? Math.Min(S(22), room - S(2)) : CaptionHeight);
        return new Size(Math.Max(side, Px(Measure(letters, BadgeFont(side)) + S(2))), side);
    }

    Font BadgeFont(double side) => side > S(16) ? bold : tiny;

    /// <summary>A source's block in place. The caption, empty when there is none, is of size Name, starts at At
    /// and is centered on it: Left, on the first line in Table and One line, a badge on the first two; above
    /// the block otherwise. Then a rectangle per cell, and the block's own.</summary>
    sealed record Placed(string Caption, Point At, Size Name, bool Left, List<(Gauge Gauge, Rect Cell)> Cells, Rect Block);

    /// <summary>Where every caption and cell goes, and the size of the whole: Size and Draw both read it.
    /// Stacked and Table go down, Side by side and One line go right. A block is never narrower than
    /// its caption.</summary>
    (List<Placed> Blocks, Size Size) Place(IReadOnlyList<Gauge> gauges)
    {
        var (cellW, cellH) = CellSize(gauges);
        var captioned = Captioned(gauges);
        var groups = Blocks(gauges, captioned);
        var left = captioned && Arrange is "table" or "line";
        var down = Arrange is "stack" or "table";
        // the height a caption is centered in: a name has the first line, a badge two, where there are two
        double Room(string source, List<Gauge> block) =>
            !left ? CaptionHeight : badges.ContainsKey(source) ? cellH * Math.Min(2, Grid(block).Lines) : cellH;
        double CaptionWidth(string source, List<Gauge> block) =>
            CaptionSize(source, Room(source, block)).Width + SignWidth(block);
        // Table lines its captions up in one column; One line gives each block its own.
        var column = left ? groups.Max(g => CaptionWidth(g.Source, g.Block)) + S(10) : 0;
        double x = S(6), y = S(5), width = 0, height = 0;
        var placed = new List<Placed>();
        foreach (var (source, block) in groups)
        {
            var (used, cols) = Grid(block);
            var captionW = captioned ? CaptionWidth(source, block) : 0;
            var indent = !left ? 0 : down ? column : captionW + S(10);
            var top = captioned && !left ? CaptionHeight : 0;
            var w = Math.Max(indent + cellW * cols + S(12) * (cols - 1), captionW);
            var h = top + cellH * used;
            var cells = new List<(Gauge, Rect)>();
            for (var index = 0; index < block.Count; index++)
            {
                var (row, col) = Math.DivRem(index, cols);
                cells.Add((block[index], new Rect(x + indent + col * (cellW + S(12)), y + top + row * cellH, cellW, cellH)));
            }
            var room = Room(source, block);
            placed.Add(new Placed(captioned ? source : "", new Point(x, y + room / 2), CaptionSize(source, room), left, cells,
                                  new Rect(x, y, w, h)));
            if (down)
            {
                width = Math.Max(width, w);
                height += h;
                y += h;
            }
            else
            {
                width = x + w - S(6);
                height = Math.Max(height, h);
                x += w + S(18);
            }
        }
        if (!captioned)
            width += SignWidth(groups[0].Block);
        return (placed, new Size(S(6) * 2 + width, S(5) * 2 + height));
    }

    public Size Size(IReadOnlyList<Gauge> gauges) => Place(gauges).Size;

    /// <summary>The arrange mode as Draw sees it; null outside the mode. Provider and Key: the gauge being
    /// dragged; Source: the caption of the source being dragged; Ghost: where the dragged cell's top-left
    /// would be, in DIPs, before it is kept inside the window.</summary>
    public sealed record Arranging(string? Provider, string? Key, string? Source, Point? Ghost);

    public Arranging? Mode { get; set; }

    public virtual void Draw(DrawingContext dc, IReadOnlyList<Gauge> gauges)
    {
        var (blocks, size) = Place(gauges);
        var mode = Mode;
        (Gauge Gauge, Rect Cell)? lifted = null;
        foreach (var block in blocks)
        {
            var (caption, at, name, left, cells, _) = block;
            if (badges.TryGetValue(caption, out var letters))
                Badge(dc, letters, at, name);
            else
                TextW(dc, caption, at.X, at.Y, small, left ? theme.Text : theme.Dim);
            if (cells.Any(c => c.Gauge.AsOf is not null))
            {
                if (caption.Length > 0)
                    Sign(dc, at.X + name.Width + S(SignPad), at.Y);
                else
                    Sign(dc, size.Width - S(6) - S(SignSize), at.Y);
            }
            var moving = mode is not null && caption.Length > 0 && caption == mode.Source;
            if (mode is not null && caption.Length > 0 && !moving)
                Outline(dc, CaptionBox(block), dashes);
            foreach (var (gauge, cell) in cells)
            {
                if (mode is not null && gauge.Key == mode.Key && gauge.Provider == mode.Provider)
                {
                    // the slot it would drop into
                    dc.DrawRectangle(Brush(theme.Track), null, CellBox(cell));
                    Outline(dc, CellBox(cell), Pen(theme.TickColor, Device));
                    lifted = (gauge, cell);
                    continue;
                }
                DrawCell(dc, cell.X, cell.Y, cell.Width, cell.Height, gauge);
                if (mode is not null && !moving)
                    Outline(dc, CellBox(cell), dashes);
            }
            if (moving)
                Outline(dc, cells.Select(c => CellBox(c.Cell)).Aggregate(CaptionBox(block), Rect.Union), Pen(theme.TickColor, Device));
        }
        if (lifted is not { } g || mode?.Ghost is not { } spot)
            return;
        // the ghost follows the pointer on a plate of the background, kept inside the window
        var home = CellBox(g.Cell);
        var plate = CellBox(new Rect(spot, g.Cell.Size));
        var x = Px(Math.Max(0, Math.Min(plate.X, size.Width - plate.Width)));
        var y = Px(Math.Max(0, Math.Min(plate.Y, size.Height - plate.Height)));
        plate = new Rect(x, y, plate.Width, plate.Height);
        dc.DrawRectangle(Brush(theme.Bg), null, plate);
        Outline(dc, plate, Pen(theme.TickColor, Device));
        DrawCell(dc, g.Cell.X + plate.X - home.X, g.Cell.Y + plate.Y - home.Y, g.Cell.Width, g.Cell.Height, g.Gauge);
    }

    // --- arrange mode ----------------------------------------------------
    /// <summary>What a press takes in the arrange mode: a gauge, by its frame, with its cell; or a source,
    /// by the band of its caption, with the first gauge of its block and Caption set.</summary>
    public sealed record Hit(Gauge Gauge, Rect Cell, string? Caption);

    /// <summary>Null over the margins and the gaps.</summary>
    public Hit? HitTest(IReadOnlyList<Gauge> gauges, Point p)
    {
        var blocks = Place(gauges).Blocks;
        foreach (var (gauge, cell) in blocks.SelectMany(b => b.Cells))
            if (new Rect(cell.X - S(3), cell.Y, cell.Width + 2 * S(3), cell.Height).Contains(p))
                return new Hit(gauge, cell, null);
        foreach (var block in blocks.Where(b => b.Caption.Length > 0 && b.Cells.Count > 0))
        {
            var first = block.Cells[0].Cell;
            // above the block: its width; on the left: the caption column. The caption is in the middle of its height.
            var band = new Rect(block.Block.X, block.Block.Y, block.Left ? first.X - block.Block.X : block.Block.Width,
                                2 * (block.At.Y - block.Block.Y));
            if (band.Contains(p))
                return new Hit(block.Cells[0].Gauge, band, block.Caption);
        }
        return null;
    }

    /// <summary>Where a dragged gauge goes: the index of its own source's cell nearest to p, wherever p is.</summary>
    public int SlotOf(IReadOnlyList<Gauge> gauges, string provider, Point p)
    {
        static double Away(Rect r, Point p) =>
            Math.Pow(Math.Max(0, Math.Max(r.Left - p.X, p.X - r.Right)), 2) + Math.Pow(Math.Max(0, Math.Max(r.Top - p.Y, p.Y - r.Bottom)), 2);
        return Place(gauges).Blocks.SelectMany(b => b.Cells).Where(c => c.Gauge.Provider == provider)
                            .Select((c, i) => (Distance: Away(c.Cell, p), Index: i)).DefaultIfEmpty().MinBy(c => c.Distance).Index;
    }

    /// <summary>Where a dragged source goes among the others: how many of their middles p has passed
    /// along the flow, down in Stacked and Table, right in Side by side and One line.</summary>
    public int SourceSlot(IReadOnlyList<Gauge> gauges, string caption, Point p)
    {
        var down = Arrange is "stack" or "table";
        return Place(gauges).Blocks.Count(b => b.Caption != caption
            && (down ? b.Block.Y + b.Block.Height / 2 < p.Y : b.Block.X + b.Block.Width / 2 < p.X));
    }

    /// <summary>A cell's frame: S(3) wider on each side, a device pixel short of the line above and below,
    /// so the frames of two lines keep two pixels apart.</summary>
    Rect CellBox(Rect cell) =>
        new(new Point(Px(cell.X - S(3)), Px(cell.Y) + Device), new Point(Px(cell.Right + S(3)), Px(cell.Bottom) - Device));

    /// <summary>The same around a caption. Around a badge it keeps clear of the plate where the lines leave room.</summary>
    Rect CaptionBox(Placed block)
    {
        var (at, name) = (block.At, block.Name);
        var half = badges.ContainsKey(block.Caption) ? Math.Min(at.Y - block.Block.Y, name.Height / 2 + S(2)) : name.Height / 2;
        return new(new Point(Px(at.X - S(3)), Px(at.Y - half) + Device),
                   new Point(Px(at.X + name.Width + S(3)), Px(at.Y + half) - Device));
    }

    /// <summary>One device pixel inside the edges, four lines along the axes on pixel centers: a WPF
    /// rectangle with a pen lands on other pixels.</summary>
    void Outline(DrawingContext dc, Rect r, Pen pen)
    {
        var half = Device / 2;
        dc.DrawLine(pen, new Point(r.Left, r.Top + half), new Point(r.Right, r.Top + half));
        dc.DrawLine(pen, new Point(r.Left, r.Bottom - half), new Point(r.Right, r.Bottom - half));
        dc.DrawLine(pen, new Point(r.Left + half, r.Top), new Point(r.Left + half, r.Bottom));
        dc.DrawLine(pen, new Point(r.Right - half, r.Top), new Point(r.Right - half, r.Bottom));
    }

    // --- shared helpers --------------------------------------------------
    /// <summary>usage: by the fraction spent; pace: by the projection at reset time, see <see cref="Model.PaceColor"/>.</summary>
    protected Color ColorOf(Gauge gauge)
    {
        if (colorMode == "pace" && Model.PaceColor(gauge, theme.PaceLevels) is { } color)
            return color;
        return Model.LevelColor(gauge.Value, theme.Levels, theme.Dim);
    }

    protected string Label(Gauge gauge) => i18n.GaugeLabel(gauge);

    protected static string PctText(Gauge gauge) => Model.Percent(gauge) is { } pct ? $"{pct}%" : "—";

    protected string ResetText(Gauge gauge) => showReset ? Model.Countdown(gauge.ResetsAt, i18n.Units) : "";

    protected double LabelWidth(IReadOnlyList<Gauge> gauges) => gauges.Select(g => Measure(Label(g), norm)).DefaultIfEmpty(0).Max();

    /// <summary>The % column is sized by the widest actual number: "3%" must not take the room of "100%".</summary>
    protected double PctWidth(IReadOnlyList<Gauge> gauges) => gauges.Select(g => Measure(PctText(g), bold)).DefaultIfEmpty(0).Max();

    protected double ResetWidth(IReadOnlyList<Gauge> gauges) =>
        showReset ? gauges.Select(ResetText).Append("00d00h").Max(t => Measure(t, small)) : 0;

    protected double DotWidth => S(DotPad) + S(6);

    /// <summary>Dot after the percentage, colored by the projection at reset time. Hollow while
    /// there is no projection yet: the window has just started and the pace is noise.</summary>
    protected void StatusDot(DrawingContext dc, double x, double cy, Gauge gauge)
    {
        double r = S(3);
        if (Model.PaceColor(gauge, theme.PaceLevels) is not { } color)
        {
            Oval(dc, x, cy - r, x + 2 * r, cy + r, null, theme.Dim, Device);
            return;
        }
        Oval(dc, x, cy - r, x + 2 * r, cy + r, color, null);
    }

    /// <summary>A source's letters on a plate of the track color: our own mark, not the source's logo.</summary>
    void Badge(DrawingContext dc, string letters, Point at, Size size)
    {
        var plate = new Rect(new Point(Px(at.X), Px(at.Y - size.Height / 2)), size);
        var radius = size.Height * 0.22;
        dc.DrawRoundedRectangle(Brush(theme.Track), null, plate, radius, radius);
        // letters without descenders stand low in their line box: raised to the middle of the plate
        var font = BadgeFont(size.Height);
        TextC(dc, letters, plate.X + size.Width / 2, at.Y - font.Size * 0.07, font, theme.Text);
    }

    /// <summary>The warning sign, centered on cy: an amber triangle with a dark exclamation mark, the same in every
    /// palette. Its own shape rather than a glyph: no font to miss, and it reads on light and dark. Whole
    /// device pixels, the mark in the middle column.</summary>
    void Sign(DrawingContext dc, double x, double cy)
    {
        var stem = Math.Max(1, TkDraw.Round(S(SignSize) * pixelsPerDip * 0.14));
        var w = TkDraw.Round(S(SignSize) * pixelsPerDip);
        if ((w - stem) % 2 != 0)
            w++;
        var h = TkDraw.Round(w * 0.9);
        double left = Dev(x), top = Dev(cy) - h / 2;
        Point At(double px, double py) => new((left + px) * Device, (top + py) * Device);
        var triangle = new StreamGeometry();
        using (var g = triangle.Open())
        {
            // half the width of the pen inside, so the rounded corners end on the box
            var inset = stem / 2.0;
            g.BeginFigure(At(w / 2.0, inset), true, true);
            g.LineTo(At(w - inset, h - inset), true, false);
            g.LineTo(At(inset, h - inset), true, false);
        }
        triangle.Freeze();
        var edge = new Pen(Brush(SignColor), stem * Device) { LineJoin = PenLineJoin.Round };
        edge.Freeze();
        dc.DrawGeometry(Brush(SignColor), edge, triangle);
        var column = (w - stem) / 2;
        int from = TkDraw.Round(h * 0.33), dot = h - Math.Max(1, TkDraw.Round(h * 0.1)) - stem, gap = Math.Max(1, stem / 2);
        dc.DrawRectangle(Brush(SignInk), null, new Rect(At(column, from), At(column + stem, dot - gap)));
        dc.DrawRectangle(Brush(SignInk), null, new Rect(At(column, dot), At(column + stem, dot + stem)));
    }

    /// <summary>A bar with rounded ends, horizontal or vertical: the radius follows the short side.
    /// Built the way Tk builds it: an oval at each end and a rectangle between them.</summary>
    protected void RoundRect(DrawingContext dc, double x0, double y0, double x1, double y1, Color color)
    {
        double width = x1 - x0, height = y1 - y0;
        if (width <= 0 || height <= 0)
            return;
        if (width >= height)
        {
            var r = height / 2;
            if (width <= 2 * r)
            {
                Oval(dc, x0, y0, x1, y1, color, null);
                return;
            }
            Oval(dc, x0, y0, x0 + 2 * r, y1, color, null);
            Oval(dc, x1 - 2 * r, y0, x1, y1, color, null);
            Box(dc, x0 + r, y0, x1 - r, y1, color);
            return;
        }
        var half = width / 2;
        Oval(dc, x0, y0, x1, y0 + 2 * half, color, null);
        Oval(dc, x0, y1 - 2 * half, x1, y1, color, null);
        Box(dc, x0, y0 + half, x1, y1 - half, color);
    }

    // --- Tk shapes -------------------------------------------------------
    /// <summary>Tk's oval, filled or outlined; the outline width is in DIPs.</summary>
    protected void Oval(DrawingContext dc, double x0, double y0, double x1, double y1, Color? fill, Color? outline,
                        double width = 0)
    {
        var (left, right) = TkDraw.Span(x0 * pixelsPerDip, x1 * pixelsPerDip);
        var (top, bottom) = TkDraw.Span(y0 * pixelsPerDip, y1 * pixelsPerDip);
        if (fill is { } color)
            Stamp(dc, TkDraw.FillOval(left, top, right, bottom, color));
        if (outline is { } line)
            Stamp(dc, TkDraw.OutlineOval(left, top, right, bottom, LineWidth(width), line));
    }

    /// <summary>Tk's arc with style=arc: degrees counterclockwise from three o'clock.</summary>
    protected void Arc(DrawingContext dc, double x0, double y0, double x1, double y1, double start, double extent,
                       Color color, double width) =>
        Stamp(dc, TkDraw.Arc(Dev(x0), Dev(y0), Dev(x1), Dev(y1), start, extent, LineWidth(width), color));

    /// <summary>Tk's line from one point to another.</summary>
    protected void Line(DrawingContext dc, double x0, double y0, double x1, double y1, Color color, double width) =>
        Stamp(dc, TkDraw.Line(Dev(x0), Dev(y0), Dev(x1), Dev(y1), LineWidth(width), color));

    /// <summary>Tk's rectangle: whole device pixels, the far edges excluded.</summary>
    void Box(DrawingContext dc, double x0, double y0, double x1, double y1, Color color)
    {
        var (left, right) = TkDraw.Span(x0 * pixelsPerDip, x1 * pixelsPerDip);
        var (top, bottom) = TkDraw.Span(y0 * pixelsPerDip, y1 * pixelsPerDip);
        dc.DrawRectangle(Brush(color), null, new Rect(left * Device, top * Device, (right - left) * Device, (bottom - top) * Device));
    }

    /// <summary>A shape GDI drew, put back on its device pixels.</summary>
    void Stamp(DrawingContext dc, TkDraw.Stamp? stamp)
    {
        if (stamp is { } s)
            dc.DrawImage(s.Image, new Rect(s.X * Device, s.Y * Device, s.Image.PixelWidth * Device, s.Image.PixelHeight * Device));
    }

    /// <summary>A DIP coordinate in device pixels, rounded as Tk rounds it.</summary>
    int Dev(double dip) => TkDraw.Round(dip * pixelsPerDip);

    /// <summary>Tk_ConfigOutlineGC: the width in whole device pixels.</summary>
    int LineWidth(double dip) => (int)(dip * pixelsPerDip + 0.5);

    protected void Bar(DrawingContext dc, double x, double y, double w, double h, Gauge gauge)
    {
        RoundRect(dc, x, y, x + w, y + h, theme.Track);
        if (gauge.Value is { } value && value != 0)
            RoundRect(dc, x, y, x + w * value, y + h, ColorOf(gauge));
        PaceTick(dc, x, y, w, h, gauge);
    }

    /// <summary>A tick where the fill would be if the window were spent evenly. Fill to the right of
    /// the tick means spending faster than the limit resets.</summary>
    protected void PaceTick(DrawingContext dc, double x, double y, double w, double h, Gauge gauge)
    {
        if (!showPace || Model.Pace(gauge) is not { } forecast)
            return;
        var tick = Px(x + w * forecast.Elapsed) + Device / 2;
        dc.DrawLine(Pen(theme.TickColor, Device), new Point(tick, Px(y - S(2))), new Point(tick, Px(y + h + S(2))));
    }

    /// <summary>One device pixel in DIPs: the width of a crisp 1 px line.</summary>
    protected double Device => 1 / pixelsPerDip;

    /// <summary>Tk's rounding of a coordinate: half up, to a whole device pixel.</summary>
    protected double Px(double dip) => TkText.Snap(dip, pixelsPerDip);

    // --- text ------------------------------------------------------------
    TkText.Run Format(string text, Font font, Color color) =>
        TkText.Format(text, font.Size, font.Bold, Brush(color), pixelsPerDip);

    protected double Measure(string text, Font font) =>
        text.Length == 0 ? 0 : Format(text, font, Colors.Black).Width;

    void Text(DrawingContext dc, string text, double x, double cy, Font font, Color color, TkText.Anchor anchor)
    {
        if (text.Length > 0)
            TkText.Draw(dc, Format(text, font, color), x, cy, font.Size, anchor, pixelsPerDip);
    }

    /// <summary>Text with its left edge at x, centered on cy.</summary>
    protected void TextW(DrawingContext dc, string text, double x, double cy, Font font, Color color) =>
        Text(dc, text, x, cy, font, color, TkText.Anchor.W);

    /// <summary>Text with its right edge at x, centered on cy.</summary>
    protected void TextE(DrawingContext dc, string text, double x, double cy, Font font, Color color) =>
        Text(dc, text, x, cy, font, color, TkText.Anchor.E);

    /// <summary>Text centered on (cx, cy).</summary>
    protected void TextC(DrawingContext dc, string text, double cx, double cy, Font font, Color color) =>
        Text(dc, text, cx, cy, font, color, TkText.Anchor.Center);

    protected SolidColorBrush Brush(Color color)
    {
        if (!brushes.TryGetValue(color, out var brush))
        {
            brush = new SolidColorBrush(color);
            brush.Freeze();
            brushes[color] = brush;
        }
        return brush;
    }

    protected Pen Pen(Color color, double width)
    {
        if (!pens.TryGetValue((color, width), out var pen))
        {
            pen = new Pen(Brush(color), width) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
            pen.Freeze();
            pens[(color, width)] = pen;
        }
        return pen;
    }
}
