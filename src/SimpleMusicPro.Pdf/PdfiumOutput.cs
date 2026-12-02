using System.Runtime.CompilerServices;
using SimpleMusicPro.Drawing;
using SimpleMusicPro.Engraving;
using Engine = PdfEditor.Core;

namespace SimpleMusicPro.Pdf;

/// <summary>Writes a drawn score through the PDF engine: each page's paths and text, in order.</summary>
public static class PdfiumOutput
{
    /// <summary>The score as a PDF document (the caller disposes of it).</summary>
    public static Engine.PdfDocument ToPdf(this EngravedScore score)
    {
        var doc = Engine.PdfDocument.Create();
        try
        {
            foreach (var page in score.Pages)
            {
                doc.AddPage(page.Width, page.Height);
                doc.Draw(doc.PageCount - 1, canvas =>
                {
                    foreach (var op in page.Ops)
                        switch (op)
                        {
                            case PathOp p when p.Placed: canvas.PlacedPath(Steps(p.Steps), Style(p.Style), p.Scale, p.X, p.Y); break;
                            case PathOp p: canvas.Path(Steps(p.Steps), Style(p.Style)); break;
                            case TextOp t: canvas.Text(t.X, t.Baseline, t.Text, Style(t.Style)); break;
                        }
                });
            }
            return doc;
        }
        catch
        {
            doc.Dispose();
            throw;
        }
    }

    // A glyph's outline is the same list each time it is drawn: converted once.
    private static readonly ConditionalWeakTable<IReadOnlyList<ShapeStep>, Engine.ShapeStep[]> Converted = new();

    private static Engine.ShapeStep[] Steps(IReadOnlyList<ShapeStep> steps) =>
        Converted.GetValue(steps, s => s.Select(x => new Engine.ShapeStep(x.Kind, Point(x.End), Point(x.Control1), Point(x.Control2))).ToArray());

    private static Engine.PdfPoint Point(PdfPoint p) => new(p.X, p.Y);

    private static Engine.PdfColor Colour(PdfColor c) => new(c.R, c.G, c.B, c.A);

    private static Engine.PathStyle Style(PathStyle s) => new()
    {
        Fill = s.Fill is { } f ? Colour(f) : null,
        Stroke = s.Stroke is { } k ? Colour(k) : null,
        StrokeWidth = s.StrokeWidth,
        EvenOdd = s.EvenOdd,
        RoundEnds = s.RoundEnds,
    };

    private static Engine.TextStyle Style(TextStyle s) => new()
    {
        Font = (Engine.StandardFont)(int)s.Font,
        Bold = s.Bold,
        Italic = s.Italic,
        Size = s.Size,
        Color = Colour(s.Color),
    };
}
