namespace SimpleMusicPro.Drawing;

// The score is drawn onto these, which belong to no PDF library: the pages are kept as lists of paths and text,
// then written out by whichever output is at hand (the PDF engine on the desktop, SVG and a small PDF writer on
// the web). Coordinates are in points, from the top-left of the page, y growing downwards.

/// <summary>RGBA colour, 0-255 per channel.</summary>
public readonly record struct PdfColor(byte R, byte G, byte B, byte A = 255)
{
    public static readonly PdfColor Black = new(0, 0, 0);
}

/// <summary>A rectangle on the page, in points from the top-left, y growing downwards.</summary>
public readonly record struct PdfRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public bool Contains(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;
}

public readonly record struct PdfPoint(double X, double Y);

/// <summary>One step of an outline: 'M' move, 'L' line, 'C' curve (with two control points), 'Z' close.</summary>
public readonly record struct ShapeStep(char Kind, PdfPoint End, PdfPoint Control1 = default, PdfPoint Control2 = default);

/// <summary>How a drawn path is painted. A path with neither a fill nor a stroke is not drawn.</summary>
public sealed record PathStyle
{
    public PdfColor? Fill { get; init; }
    public PdfColor? Stroke { get; init; }
    public double StrokeWidth { get; init; } = 1;
    /// <summary>True fills what lies inside an odd number of outlines; false (the default) what the outlines wind round.</summary>
    public bool EvenOdd { get; init; }
    /// <summary>Round ends and corners on the outline.</summary>
    public bool RoundEnds { get; init; }
}

public enum StandardFont { Helvetica, Times, Courier }

/// <summary>Text in one of the standard PDF fonts.</summary>
public sealed record TextStyle
{
    public StandardFont Font { get; init; } = StandardFont.Helvetica;
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public float Size { get; init; } = 12;
    public PdfColor Color { get; init; } = PdfColor.Black;
}

/// <summary>Something drawn on a page: a path, or a line of text.</summary>
public abstract record DrawOp;

/// <summary>
/// A path. With <see cref="Placed"/> its steps are in units with y upwards (a glyph's outline), scaled by
/// <see cref="Scale"/> and placed with their origin at (<see cref="X"/>, <see cref="Y"/>); otherwise they are in
/// page points and the other three are 1, 0, 0.
/// </summary>
public sealed record PathOp(IReadOnlyList<ShapeStep> Steps, PathStyle Style, bool Placed, double Scale, double X, double Y) : DrawOp;

/// <summary>A line of text with its start on the baseline at (X, Baseline).</summary>
public sealed record TextOp(double X, double Baseline, string Text, TextStyle Style) : DrawOp;

/// <summary>A page of the score: its size in points and what is drawn on it, in order.</summary>
public sealed class ScorePage(double width, double height)
{
    public double Width { get; } = width;
    public double Height { get; } = height;
    public List<DrawOp> Ops { get; } = [];
}

/// <summary>Draws on a <see cref="ScorePage"/>, keeping each mark.</summary>
public sealed class ScoreCanvas(ScorePage page)
{
    public ScorePage Page { get; } = page;

    /// <summary>Draws a path given in page points.</summary>
    public void Path(IReadOnlyList<ShapeStep> steps, PathStyle style)
    {
        if (style.Fill is null && style.Stroke is null) return;
        Page.Ops.Add(new PathOp(steps, style, false, 1, 0, 0));
    }

    /// <summary>Draws an outline given with y upwards, scaled, with its origin at (x, y) on the page.</summary>
    public void PlacedPath(IReadOnlyList<ShapeStep> steps, PathStyle style, double scale, double x, double y)
    {
        if (style.Fill is null && style.Stroke is null) return;
        Page.Ops.Add(new PathOp(steps, style, true, scale, x, y));
    }

    /// <summary>Draws a straight line of the given thickness.</summary>
    public void Line(PdfPoint from, PdfPoint to, double width, PdfColor? colour = null, bool roundEnds = false) =>
        Path([new('M', from), new('L', to)], new PathStyle { Stroke = colour ?? PdfColor.Black, StrokeWidth = width, RoundEnds = roundEnds });

    /// <summary>Draws a filled rectangle.</summary>
    public void Rectangle(double x, double y, double width, double height, PdfColor fill) =>
        Path([new('M', new PdfPoint(x, y)), new('L', new PdfPoint(x + width, y)), new('L', new PdfPoint(x + width, y + height)), new('L', new PdfPoint(x, y + height)), new('Z', new PdfPoint(x, y))],
             new PathStyle { Fill = fill });

    /// <summary>Draws one line of text with its start on the baseline at (x, baseline).</summary>
    public void Text(double x, double baseline, string text, TextStyle? style = null)
    {
        style ??= new TextStyle();
        if (style.Size <= 0) throw new ArgumentOutOfRangeException(nameof(style), "Font size must be positive.");
        if (text.Length == 0) return;
        Page.Ops.Add(new TextOp(x, baseline, text, style));
    }

    /// <summary>The width a line of text takes, in points.</summary>
    public double MeasureText(string text, TextStyle? style = null) => TextMetrics.Measure(text, style ?? new TextStyle());
}
