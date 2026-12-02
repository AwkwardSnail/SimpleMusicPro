using System.Globalization;
using System.Text;

namespace SimpleMusicPro.Drawing;

/// <summary>
/// Writes a drawn page as SVG, for showing in a web page. Each glyph's outline is written once, in the page's
/// definitions, and used wherever it is drawn. Text keeps the width it was laid out with (the standard PDF fonts'
/// widths), whichever font the browser draws it in.
/// </summary>
public static class SvgWriter
{
    public static string Write(ScorePage page)
    {
        var defs = new StringBuilder();
        var body = new StringBuilder();
        var ids = new Dictionary<IReadOnlyList<ShapeStep>, string>(ReferenceEqualityComparer.Instance);
        foreach (var op in page.Ops)
        {
            switch (op)
            {
                case PathOp p when p.Placed:
                    if (!ids.TryGetValue(p.Steps, out string? id))
                    {
                        id = "g" + ids.Count;
                        ids[p.Steps] = id;
                        defs.Append("<path id=\"").Append(id).Append("\" d=\"").Append(PathData(p.Steps)).Append("\"/>");
                    }
                    body.Append("<use href=\"#").Append(id).Append("\" transform=\"matrix(")
                        .Append(N(p.Scale)).Append(" 0 0 ").Append(N(-p.Scale)).Append(' ').Append(N(p.X)).Append(' ').Append(N(p.Y)).Append(")\"")
                        .Append(Paint(p.Style)).Append("/>");
                    break;
                case PathOp p:
                    body.Append("<path d=\"").Append(PathData(p.Steps)).Append('"').Append(Paint(p.Style)).Append("/>");
                    break;
                case TextOp t:
                    double width = TextMetrics.Measure(t.Text, t.Style);
                    body.Append("<text x=\"").Append(N(t.X)).Append("\" y=\"").Append(N(t.Baseline))
                        .Append("\" font-family=\"").Append(Family(t.Style.Font)).Append("\" font-size=\"").Append(N(t.Style.Size)).Append('"');
                    if (t.Style.Bold) body.Append(" font-weight=\"bold\"");
                    if (t.Style.Italic) body.Append(" font-style=\"italic\"");
                    if (width > 0) body.Append(" textLength=\"").Append(N(width)).Append("\" lengthAdjust=\"spacingAndGlyphs\"");
                    body.Append(" fill=\"").Append(Colour(t.Style.Color)).Append("\" xml:space=\"preserve\">").Append(Escape(t.Text)).Append("</text>");
                    break;
            }
        }
        var svg = new StringBuilder();
        svg.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 ").Append(N(page.Width)).Append(' ').Append(N(page.Height))
           .Append("\" width=\"").Append(N(page.Width)).Append("\" height=\"").Append(N(page.Height)).Append("\">")
           .Append("<rect width=\"100%\" height=\"100%\" fill=\"#fff\"/>");
        if (defs.Length > 0) svg.Append("<defs>").Append(defs).Append("</defs>");
        svg.Append(body).Append("</svg>");
        return svg.ToString();
    }

    private static string PathData(IReadOnlyList<ShapeStep> steps)
    {
        var d = new StringBuilder();
        foreach (var s in steps)
            switch (s.Kind)
            {
                case 'M': d.Append('M').Append(N(s.End.X)).Append(' ').Append(N(s.End.Y)); break;
                case 'L': d.Append('L').Append(N(s.End.X)).Append(' ').Append(N(s.End.Y)); break;
                case 'C':
                    d.Append('C').Append(N(s.Control1.X)).Append(' ').Append(N(s.Control1.Y)).Append(' ')
                     .Append(N(s.Control2.X)).Append(' ').Append(N(s.Control2.Y)).Append(' ')
                     .Append(N(s.End.X)).Append(' ').Append(N(s.End.Y));
                    break;
                case 'Z': d.Append('Z'); break;
            }
        return d.ToString();
    }

    private static string Paint(PathStyle s)
    {
        var a = new StringBuilder();
        a.Append(" fill=\"").Append(s.Fill is { } f ? Colour(f) : "none").Append('"');
        if (s.Fill is { A: < 255 } fa) a.Append(" fill-opacity=\"").Append(N(fa.A / 255.0)).Append('"');
        if (s.EvenOdd) a.Append(" fill-rule=\"evenodd\"");
        if (s.Stroke is { } k)
        {
            a.Append(" stroke=\"").Append(Colour(k)).Append("\" stroke-width=\"").Append(N(s.StrokeWidth)).Append('"');
            if (k.A < 255) a.Append(" stroke-opacity=\"").Append(N(k.A / 255.0)).Append('"');
            a.Append(s.RoundEnds ? " stroke-linecap=\"round\" stroke-linejoin=\"round\"" : " stroke-linecap=\"butt\" stroke-linejoin=\"miter\"");
        }
        return a.ToString();
    }

    private static string Family(StandardFont font) => font switch
    {
        StandardFont.Times => "'Times New Roman', Times, 'Liberation Serif', serif",
        StandardFont.Courier => "'Courier New', Courier, monospace",
        _ => "Helvetica, Arial, 'Liberation Sans', sans-serif",
    };

    private static string Colour(PdfColor c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";

    private static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string N(double v) => Math.Round(v, 3).ToString(CultureInfo.InvariantCulture);
}
