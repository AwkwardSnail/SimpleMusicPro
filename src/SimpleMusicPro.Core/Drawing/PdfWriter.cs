using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace SimpleMusicPro.Drawing;

/// <summary>
/// Writes drawn pages as a PDF file, with no PDF library: paths and text in the standard fonts (which every PDF
/// reader has, so none is embedded). Used where the PDF engine is not at hand, as in the web version.
/// </summary>
public static class PdfWriter
{
    private static readonly string[] FontNames =
    [
        "Helvetica", "Helvetica-Bold", "Helvetica-Oblique", "Helvetica-BoldOblique",
        "Times-Roman", "Times-Bold", "Times-Italic", "Times-BoldItalic",
        "Courier", "Courier-Bold", "Courier-Oblique", "Courier-BoldOblique",
    ];

    public static byte[] Write(IReadOnlyList<ScorePage> pages, string title = "")
    {
        var objects = new List<byte[]>();   // object n is objects[n - 1]
        int Reserve() { objects.Add([]); return objects.Count; }
        void Set(int n, string body) => objects[n - 1] = Latin1(body);

        int catalog = Reserve(), pageTree = Reserve(), info = Reserve();
        var fonts = FontNames.Select(_ => Reserve()).ToArray();
        for (int i = 0; i < fonts.Length; i++)
            Set(fonts[i], $"<< /Type /Font /Subtype /Type1 /BaseFont /{FontNames[i]}{(i < 8 ? " /Encoding /WinAnsiEncoding" : "")} >>");
        string fontResources = string.Join(" ", fonts.Select((n, i) => $"/F{i} {n} 0 R"));

        var kids = new List<int>();
        foreach (var page in pages)
        {
            int pageObject = Reserve(), content = Reserve();
            kids.Add(pageObject);
            byte[] stream = Compress(Latin1(Content(page)));
            objects[content - 1] = [.. Latin1($"<< /Length {stream.Length} /Filter /FlateDecode >>\nstream\n"), .. stream, .. Latin1("\nendstream")];
            Set(pageObject, $"<< /Type /Page /Parent {pageTree} 0 R /MediaBox [0 0 {N(page.Width)} {N(page.Height)}] " +
                            $"/Resources << /Font << {fontResources} >> >> /Contents {content} 0 R >>");
        }
        Set(pageTree, $"<< /Type /Pages /Kids [{string.Join(" ", kids.Select(k => $"{k} 0 R"))}] /Count {kids.Count} >>");
        Set(catalog, $"<< /Type /Catalog /Pages {pageTree} 0 R >>");
        Set(info, $"<< /Producer (SimpleMusic Pro){(title.Length > 0 ? $" /Title ({EscapeText(title)})" : "")} >>");

        using var file = new MemoryStream();
        void Put(string text) { var b = Latin1(text); file.Write(b, 0, b.Length); }
        Put("%PDF-1.4\n%âãÏÓ\n");
        var offsets = new long[objects.Count];
        for (int i = 0; i < objects.Count; i++)
        {
            offsets[i] = file.Position;
            Put($"{i + 1} 0 obj\n");
            file.Write(objects[i], 0, objects[i].Length);
            Put("\nendobj\n");
        }
        long xref = file.Position;
        var table = new StringBuilder($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (long o in offsets) table.Append(o.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        Put(table.ToString());
        Put($"trailer\n<< /Size {objects.Count + 1} /Root {catalog} 0 R /Info {info} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return file.ToArray();
    }

    /// <summary>A page's drawing, in the page's own terms: y turned to grow downwards from the top, as drawn.</summary>
    private static string Content(ScorePage page)
    {
        var c = new StringBuilder();
        c.Append("1 0 0 -1 0 ").Append(N(page.Height)).Append(" cm\n");
        foreach (var op in page.Ops)
        {
            switch (op)
            {
                case PathOp p:
                    c.Append("q\n");
                    if (p.Placed) c.Append(N(p.Scale)).Append(" 0 0 ").Append(N(-p.Scale)).Append(' ').Append(N(p.X)).Append(' ').Append(N(p.Y)).Append(" cm\n");
                    var s = p.Style;
                    if (s.Fill is { } f) c.Append(Rgb(f)).Append(" rg\n");
                    if (s.Stroke is { } k)
                    {
                        c.Append(Rgb(k)).Append(" RG ").Append(N(s.StrokeWidth)).Append(" w ");
                        c.Append(s.RoundEnds ? "1 J 1 j\n" : "0 J 0 j\n");
                    }
                    foreach (var step in p.Steps)
                        switch (step.Kind)
                        {
                            case 'M': c.Append(N(step.End.X)).Append(' ').Append(N(step.End.Y)).Append(" m\n"); break;
                            case 'L': c.Append(N(step.End.X)).Append(' ').Append(N(step.End.Y)).Append(" l\n"); break;
                            case 'C':
                                c.Append(N(step.Control1.X)).Append(' ').Append(N(step.Control1.Y)).Append(' ')
                                 .Append(N(step.Control2.X)).Append(' ').Append(N(step.Control2.Y)).Append(' ')
                                 .Append(N(step.End.X)).Append(' ').Append(N(step.End.Y)).Append(" c\n");
                                break;
                            case 'Z': c.Append("h\n"); break;
                        }
                    c.Append((s.Fill is not null, s.Stroke is not null, s.EvenOdd) switch
                    {
                        (true, true, false) => "B\n", (true, true, true) => "B*\n",
                        (true, false, false) => "f\n", (true, false, true) => "f*\n",
                        _ => "S\n",
                    });
                    c.Append("Q\n");
                    break;
                case TextOp t:
                    int font = (int)t.Style.Font * 4 + (t.Style.Bold ? 1 : 0) + (t.Style.Italic ? 2 : 0);
                    c.Append("BT ").Append(Rgb(t.Style.Color)).Append(" rg /F").Append(font).Append(' ').Append(N(t.Style.Size)).Append(" Tf ")
                     .Append("1 0 0 -1 ").Append(N(t.X)).Append(' ').Append(N(t.Baseline)).Append(" Tm (").Append(EscapeText(t.Text)).Append(") Tj ET\n");
                    break;
            }
        }
        return c.ToString();
    }

    private static string Rgb(PdfColor c) => $"{N(c.R / 255.0)} {N(c.G / 255.0)} {N(c.B / 255.0)}";

    /// <summary>Text in WinAnsi (Latin-1 and the few extra characters it has), with ( ) \ escaped; others become ?.</summary>
    private static string EscapeText(string text)
    {
        var e = new StringBuilder();
        foreach (char ch in text)
        {
            char code = ch switch
            {
                '€' => '\u0080', '‚' => '\u0082', 'ƒ' => '\u0083', '„' => '\u0084', '…' => '\u0085', '†' => '\u0086', '‡' => '\u0087',
                'ˆ' => '\u0088', '‰' => '\u0089', 'Š' => '\u008a', '‹' => '\u008b', 'Œ' => '\u008c', 'Ž' => '\u008e',
                '‘' => '\u0091', '’' => '\u0092', '“' => '\u0093', '”' => '\u0094', '•' => '\u0095', '–' => '\u0096', '—' => '\u0097',
                '˜' => '\u0098', '™' => '\u0099', 'š' => '\u009a', '›' => '\u009b', 'œ' => '\u009c', 'ž' => '\u009e', 'Ÿ' => '\u009f',
                _ when ch < 0x20 => ' ',
                _ when ch is >= '\u0080' and < ' ' => '?',
                _ when ch > 'ÿ' => '?',
                _ => ch,
            };
            if (code is '(' or ')' or '\\') e.Append('\\');
            e.Append(code);
        }
        return e.ToString();
    }

    private static byte[] Compress(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data, 0, data.Length);
        return output.ToArray();
    }

    private static byte[] Latin1(string s) => Encoding.Latin1.GetBytes(s);

    private static string N(double v) => Math.Round(v, 4).ToString("0.####", CultureInfo.InvariantCulture);
}
