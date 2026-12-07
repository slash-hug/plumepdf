using System.Text;
using PlumePdf.Documents;
using PlumePdf.Documents.Redaction;
using Xunit;

namespace PlumePdf.Tests.Raster;

/// <summary>
/// A <c>/FreeText</c> annotation with no <c>/AP</c> gets an appearance built from its own entries
/// when a page is rasterized. Every test drives the public <c>doc.Pages[i].Rasterize</c> /
/// <c>Pdf.Rasterize</c> surface over a document built in the test and reads pixels back.
/// </summary>
public class FreeTextRasterizeTests
{
    private const string FreeText = "<< /Type /Annot /Subtype /FreeText /Rect [20 20 180 80] /Contents (Hello World) /DA (/Helv 12 Tf 0 g) >>";

    private static readonly PdfRasterizeOptions View = new() { Dpi = 72, RenderAnnotations = true };

    // Where ink may and may not be ---------------------------------------------------------

    [Theory]
    [InlineData("none")]
    [InlineData("zeroFields")]
    [InlineData("fieldsWithDr")]
    public void FreeTextWithoutAp_PaintsInsideItsRect_AndNowhereElse(string acroForm)
    {
        var catalogExtra = acroForm switch
        {
            "zeroFields" => " /AcroForm << /Fields [] >>",
            "fieldsWithDr" => " /AcroForm << /Fields [8 0 R] /DR << /Font << /Helv 6 0 R >> >> /DA (/Helv 0 Tf 0 g) >>",
            _ => string.Empty,
        };
        var annotations = acroForm == "fieldsWithDr"
            ? new[] { FreeText, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (f) /Rect [0 0 10 10] >>" }
            : new[] { FreeText };

        var (frame, _) = Render(BuildPdf(catalogExtra, annotations), View);

        var bounds = Ink.Bounds(frame);
        Assert.True(bounds.Count > 0, "the synthesized appearance should leave ink");
        AssertWithin(bounds, 19, 19, 181, 81);
    }

    [Theory]
    [InlineData(null, false, true)]
    [InlineData(0, false, true)]
    [InlineData(4, false, true)]
    [InlineData(0, true, false)]
    [InlineData(4, true, true)]
    public void FlagMatrix_DecidesWhetherItPaints(int? flags, bool printIntent, bool expectInk)
    {
        var flagText = flags is { } f ? $" /F {f}" : string.Empty;
        var annotation = $"<< /Type /Annot /Subtype /FreeText{flagText} /Rect [20 20 180 80] /Contents (Hello) /DA (/Helv 12 Tf 0 g) >>";

        var (frame, _) = Render(BuildPdf(string.Empty, [annotation]), View with { PrintIntent = printIntent });

        Assert.Equal(expectInk, Ink.Bounds(frame).Count > 0);
    }

    [Fact]
    public void RenderAnnotationsFalse_PaintsNothing()
    {
        var (frame, _) = Render(BuildPdf(string.Empty, [FreeText]), new PdfRasterizeOptions { Dpi = 72, RenderAnnotations = false });

        Assert.Equal(0, Ink.Bounds(frame).Count);
    }

    [Fact]
    public void UsableAp_IsPaintedAsIs_AndContentsDoNotMatter()
    {
        const string Ap = "/AP << /N 8 0 R >>";
        const string Stream = "<< /Type /XObject /Subtype /Form /BBox [0 0 160 60] /Length 24 >>\nstream\n0 0 1 rg 0 0 160 60 re f\nendstream";

        var first = Render(BuildPdf(string.Empty, [$"<< /Type /Annot /Subtype /FreeText /Rect [20 20 180 80] /Contents (One) /DA (/Helv 12 Tf 0 g) {Ap} >>"], extraObjects: [(8, Stream)]), View).Frame;
        var second = Render(BuildPdf(string.Empty, [$"<< /Type /Annot /Subtype /FreeText /Rect [20 20 180 80] /Contents (Something else entirely) /DA (/Courier 30 Tf 1 0 0 rg) {Ap} >>"], extraObjects: [(8, Stream)]), View).Frame;

        Assert.True(first.Pixels.Span.SequenceEqual(second.Pixels.Span));
        Assert.True(Ink.Bounds(first).Count > 0);
    }

    [Fact]
    public void NeedAppearances_DoesNotAlterAFreeTextThatHasAnAp()
    {
        const string Stream = "<< /Type /XObject /Subtype /Form /BBox [0 0 160 60] /Length 24 >>\nstream\n0 1 0 rg 0 0 160 60 re f\nendstream";
        const string Annotation = "<< /Type /Annot /Subtype /FreeText /Rect [20 20 180 80] /Contents (Hi) /DA (/Helv 12 Tf 0 g) /AP << /N 8 0 R >> >>";

        var plain = Render(BuildPdf(" /AcroForm << /Fields [] >>", [Annotation], extraObjects: [(8, Stream)]), View).Frame;
        var needs = Render(BuildPdf(" /AcroForm << /Fields [] /NeedAppearances true >>", [Annotation], extraObjects: [(8, Stream)]), View).Frame;

        Assert.True(plain.Pixels.Span.SequenceEqual(needs.Pixels.Span));
    }

    // Layout -------------------------------------------------------------------------------

    [Fact]
    public void LongText_WrapsOntoSeveralRows_InsideTheBox()
    {
        var text = string.Join(' ', Enumerable.Repeat("wrapping", 8));
        var annotation = $"<< /Type /Annot /Subtype /FreeText /Rect [20 20 120 90] /Contents ({text}) /DA (/Helv 12 Tf 0 g) /BS << /W 0 >> >>";

        var (frame, _) = Render(BuildPdf(string.Empty, [annotation]), View);

        var bounds = Ink.Bounds(frame);
        AssertWithin(bounds, 19, 9, 121, 81);
        Assert.True(Ink.RowBands(frame, 20, 120, 10, 80) > 1, "wrapped text should occupy more than one row of ink");
    }

    [Fact]
    public void OverLongWord_IsClippedByTheBox()
    {
        var annotation = "<< /Type /Annot /Subtype /FreeText /Rect [20 20 60 60] /Contents (Supercalifragilisticexpialidocious) /DA (/Helv 12 Tf 0 g) /BS << /W 0 >> >>";

        var (frame, _) = Render(BuildPdf(string.Empty, [annotation]), View);

        var bounds = Ink.Bounds(frame);
        Assert.True(bounds.Count > 0);
        AssertWithin(bounds, 19, 39, 61, 81);
    }

    [Fact]
    public void BackgroundColour_FillsTheBox()
    {
        var annotation = "<< /Type /Annot /Subtype /FreeText /Rect [20 20 180 80] /C [1 0 0] /BS << /W 0 >> >>";

        var (frame, _) = Render(BuildPdf(string.Empty, [annotation]), View);

        var (r, g, b) = Ink.Pixel(frame, 100, 50);
        Assert.True(r > 200 && g < 60 && b < 60, $"expected red fill, got rgb({r},{g},{b})");
        AssertWithin(Ink.Bounds(frame), 19, 19, 181, 81);
    }

    [Fact]
    public void BorderWidthZero_LeavesNoBorderInk_AndDefaultDoes()
    {
        var none = "<< /Type /Annot /Subtype /FreeText /Rect [20 20 180 80] /BS << /W 0 >> >>";
        var defaulted = "<< /Type /Annot /Subtype /FreeText /Rect [20 20 180 80] >>";

        Assert.Equal(0, Ink.Bounds(Render(BuildPdf(string.Empty, [none]), View).Frame).Count);
        Assert.True(Ink.Bounds(Render(BuildPdf(string.Empty, [defaulted]), View).Frame).Count > 0);
    }

    [Fact]
    public void FallbackFontFamilies_RenderVisiblyDifferentInk()
    {
        byte[] Pixels(string da) => Render(
            BuildPdf(string.Empty, [$"<< /Type /Annot /Subtype /FreeText /Rect [20 20 180 80] /Contents (Hello World) /DA ({da}) /BS << /W 0 >> >>"]),
            View).Frame.Pixels.ToArray();

        var helv = Pixels("/Helv 14 Tf 0 g");
        var tiro = Pixels("/TiRo 14 Tf 0 g");
        var cour = Pixels("/Cour 14 Tf 0 g");

        Assert.False(helv.AsSpan().SequenceEqual(tiro));
        Assert.False(helv.AsSpan().SequenceEqual(cour));
        Assert.False(tiro.AsSpan().SequenceEqual(cour));
    }

    // Declines -----------------------------------------------------------------------------

    [Fact]
    public void CjkText_PaintsNothing_AndReportsTheCharacter()
    {
        var annotation = "<< /Type /Annot /Subtype /FreeText /Rect [20 20 180 80] /Contents <FEFF4E2D> /DA (/Helv 12 Tf 0 g) >>";

        var (frame, diagnostics) = Render(BuildPdf(string.Empty, [annotation]), View);

        Assert.Equal(0, Ink.Bounds(frame).Count);
        var skip = Assert.Single(diagnostics, d => d.Code == "PLUME7732");
        Assert.Contains("U+4E2D", skip.Message);
        Assert.DoesNotContain("PLUME6043", diagnostics.Select(d => d.Code));
    }

    [Theory]
    [InlineData("Square")]
    [InlineData("Circle")]
    [InlineData("Highlight")]
    [InlineData("Underline")]
    [InlineData("StrikeOut")]
    [InlineData("Squiggly")]
    [InlineData("Ink")]
    [InlineData("Text")]
    [InlineData("Line")]
    [InlineData("Polygon")]
    [InlineData("PolyLine")]
    [InlineData("Stamp")]
    [InlineData("Link")]
    public void OtherSubtypesWithoutAp_AreSkippedWithTheGenericMessage(string subtype)
    {
        var annotation = $"<< /Type /Annot /Subtype /{subtype} /Rect [20 20 180 80] /Contents (Hello) >>";

        var (frame, diagnostics) = Render(BuildPdf(string.Empty, [annotation]), View);

        Assert.Equal(0, Ink.Bounds(frame).Count);
        var skip = Assert.Single(diagnostics, d => d.Code == "PLUME7732");
        Assert.Equal($"A /{subtype} annotation has no usable /AP normal appearance; skipped (no appearance is synthesized for this annotation subtype).", skip.Message);
    }

    [Fact]
    public void RedactedFreeText_IsNotRepaintedWithItsText()
    {
        var annotation = "<< /Type /Annot /Subtype /FreeText /Rect [20 20 180 80] /Contents (Secret) /DA (/Helv 24 Tf 0 g) /BS << /W 0 >> >>";
        var bytes = BuildPdf(string.Empty, [annotation]);
        using var document = PdfDocument.Open(bytes);
        var before = Ink.Bounds(document.Pages[0].Rasterize(View).Frames[0]);

        document.Redact([RedactionTarget.Region(0, new PdfRectangle(0, 0, 200, 100))]);
        var after = Ink.Bounds(document.Pages[0].Rasterize(View).Frames[0]);

        Assert.True(before.Count > 0);
        Assert.Equal(0, after.Count);
    }

    // Geometry -----------------------------------------------------------------------------

    [Fact]
    public void TwoDpis_GiveProportionallyIdenticalInkBounds()
    {
        var bytes = BuildPdf(string.Empty, [FreeText]);

        var low = Ink.Bounds(Render(bytes, View).Frame);
        var high = Ink.Bounds(Render(bytes, View with { Dpi = 144 }).Frame);

        Assert.InRange(high.MinX, (low.MinX * 2) - 2, (low.MinX * 2) + 2);
        Assert.InRange(high.MaxX, (low.MaxX * 2) - 2, (low.MaxX * 2) + 2);
        Assert.InRange(high.MinY, (low.MinY * 2) - 2, (low.MinY * 2) + 2);
        Assert.InRange(high.MaxY, (low.MaxY * 2) - 2, (low.MaxY * 2) + 2);
    }

    [Fact]
    public void RotatedPage_PlacesInkInTheRotatedRect()
    {
        // /Rotate 90 on a 200x100 page displays 100x200: page (x, y) lands at display (y, 200 - x).
        var (frame, _) = Render(BuildPdf(string.Empty, [FreeText], pageExtra: " /Rotate 90"), View);

        Assert.Equal(100, frame.Width);
        Assert.Equal(200, frame.Height);
        var bounds = Ink.Bounds(frame);
        Assert.True(bounds.Count > 0);
        AssertWithin(bounds, 19, 19, 81, 181);
    }

    [Fact]
    public void Pdf_Rasterize_ByPath_PaintsTheSameAsThePageVerb()
    {
        var path = Path.Combine(Path.GetTempPath(), $"plumepdf-freetext-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, BuildPdf(string.Empty, [FreeText]));
        try
        {
            var viaPath = Pdf.Rasterize(path, View).Frames[0];
            var viaPage = Render(File.ReadAllBytes(path), View).Frame;

            Assert.True(viaPath.Pixels.Span.SequenceEqual(viaPage.Pixels.Span));
            Assert.True(Ink.Bounds(viaPath).Count > 0);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Helpers ------------------------------------------------------------------------------

    private static void AssertWithin(Ink.Box bounds, int minX, int minY, int maxX, int maxY)
    {
        Assert.True(bounds.MinX >= minX && bounds.MaxX <= maxX && bounds.MinY >= minY && bounds.MaxY <= maxY,
            $"ink bounds x[{bounds.MinX},{bounds.MaxX}] y[{bounds.MinY},{bounds.MaxY}] escape x[{minX},{maxX}] y[{minY},{maxY}]");
    }

    private static (RasterImageFrame Frame, DiagnosticCollection Diagnostics) Render(byte[] pdf, PdfRasterizeOptions options)
    {
        using var document = PdfDocument.Open(pdf);
        var image = document.Pages[0].Rasterize(options);
        return (image.Frames[0], image.Diagnostics);
    }

    /// <summary>A one-page 200x100 document; annotation <c>i</c> is object <c>7 + i</c>.</summary>
    internal static byte[] BuildPdf(string catalogExtra, string[] annotations, string pageExtra = "", (int Number, string Body)[]? extraObjects = null)
    {
        var buffer = new List<byte>();
        buffer.AddRange(Encoding.ASCII.GetBytes("%PDF-1.7\n%\xE2\xE3\xCF\xD3\n"));
        var offsets = new Dictionary<int, int>();

        void Write(int number, string body)
        {
            offsets[number] = buffer.Count;
            buffer.AddRange(Encoding.Latin1.GetBytes($"{number} 0 obj\n{body}\nendobj\n"));
        }

        var annotRefs = string.Join(' ', annotations.Select((_, i) => $"{7 + i} 0 R"));
        Write(1, $"<< /Type /Catalog /Pages 2 0 R{catalogExtra} >>");
        Write(2, "<< /Type /Pages /Kids [4 0 R] /Count 1 >>");
        Write(4, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << >> /Contents 5 0 R /Annots [{annotRefs}]{pageExtra} >>");
        Write(5, "<< /Length 0 >>\nstream\n\nendstream");
        Write(6, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        for (var i = 0; i < annotations.Length; i++)
        {
            Write(7 + i, annotations[i]);
        }

        foreach (var (number, body) in extraObjects ?? [])
        {
            Write(number, body);
        }

        var size = offsets.Keys.Max() + 1;
        var xref = buffer.Count;
        var sb = new StringBuilder($"xref\n0 {size}\n0000000000 65535 f \n");
        for (var n = 1; n < size; n++)
        {
            sb.Append(offsets.TryGetValue(n, out var offset) ? $"{offset:D10} 00000 n \n" : "0000000000 65535 f \n");
        }

        sb.Append($"trailer\n<< /Size {size} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF");
        buffer.AddRange(Encoding.ASCII.GetBytes(sb.ToString()));
        return [.. buffer];
    }

    /// <summary>Reads "not white" pixels back out of an RGBA frame.</summary>
    internal static class Ink
    {
        internal readonly record struct Box(int Count, int MinX, int MinY, int MaxX, int MaxY);

        public static (byte R, byte G, byte B) Pixel(RasterImageFrame frame, int x, int y)
        {
            var span = frame.Pixels.Span;
            var offset = ((y * frame.Width) + x) * 4;
            return (span[offset], span[offset + 1], span[offset + 2]);
        }

        private static bool IsInk(RasterImageFrame frame, int x, int y)
        {
            var (r, g, b) = Pixel(frame, x, y);
            return Math.Min(r, Math.Min(g, b)) < 215;
        }

        public static Box Bounds(RasterImageFrame frame)
        {
            int count = 0, minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
            for (var y = 0; y < frame.Height; y++)
            {
                for (var x = 0; x < frame.Width; x++)
                {
                    if (!IsInk(frame, x, y))
                    {
                        continue;
                    }

                    count++;
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y);
                    maxY = Math.Max(maxY, y);
                }
            }

            return new Box(count, minX, minY, maxX, maxY);
        }

        /// <summary>How many separate runs of consecutive rows carry ink inside the given window.</summary>
        public static int RowBands(RasterImageFrame frame, int x0, int x1, int y0, int y1)
        {
            var bands = 0;
            var inBand = false;
            for (var y = y0; y < y1; y++)
            {
                var any = false;
                for (var x = x0; x < x1 && !any; x++)
                {
                    any = IsInk(frame, x, y);
                }

                if (any && !inBand)
                {
                    bands++;
                }

                inBand = any;
            }

            return bands;
        }
    }
}
