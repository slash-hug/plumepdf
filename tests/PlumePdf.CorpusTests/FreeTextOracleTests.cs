using PlumePdf.Filters;
using Xunit;

namespace PlumePdf.CorpusTests;

/// <summary>
/// The armed oracle gate for viewer-synthesized <c>FreeText</c> appearances: each
/// <c>Fixtures/freetext-*.pdf</c> carries one <c>/FreeText</c> annotation with no <c>/AP</c>, and is
/// rendered with <c>RenderAnnotations = true</c> against the pinned PDFium shim's plain
/// <c>--render</c> verb (which paints annotations and, observed against the pinned chromium/8009
/// shim, generates an appearance for such an annotation itself — no form-fill environment needed).
/// </summary>
/// <remarks>
/// A mostly-white page clears the SSIM floor even when the annotation is missing, so every leg also
/// asserts ink inside the annotation's <c>/Rect</c> on both renders, an empty
/// <c>PLUME7732</c>/<c>PLUME6046</c> diagnostic set, and an armed-versus-disarmed guard (the same
/// document with <c>RenderAnnotations = false</c> must score measurably lower inside the rectangle).
/// The fixtures deliberately stay inside the regime both renderers agree on: single-line text that
/// fits, Helvetica-family fonts. Wrapped text, explicit line breaks and non-Helvetica base fonts are
/// not oracle-gated; they are asserted by unit tests only.
/// </remarks>
public class FreeTextOracleTests
{
    private const int PixelWidth = 800;
    private const double PageHeight = 100; // freetext-*.pdf MediaBox is 200 x 100 pt.
    private const double PageWidth = 200;

    // The annotation's /Rect in user space, and the same box inset past the widest border (3 pt) so
    // the border itself never counts as "text ink".
    private static readonly (double X0, double Y0, double X1, double Y1) Rect = (10, 10, 190, 90);
    private static readonly (double X0, double Y0, double X1, double Y1) Inner = (15, 15, 185, 85);

    private static readonly string[] FixtureNames =
    [
        "freetext-single.pdf",
        "freetext-q1.pdf",
        "freetext-c.pdf",
        "freetext-bs3.pdf",
        "freetext-autosize.pdf",
        "freetext-da-color.pdf",
        "freetext-noda.pdf",
    ];

    /// <summary>Every generated FreeText fixture an oracle leg gates. Kept in step with the directory by <see cref="FixtureSet_MatchesDirectory"/>.</summary>
    public static TheoryData<string> Fixtures
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var name in FixtureNames)
            {
                data.Add(name);
            }

            return data;
        }
    }

    [Fact]
    public void FixtureSet_MatchesDirectory()
    {
        var onDisk = Directory.EnumerateFiles(CorpusFixture.FixturesRoot, "freetext-*.pdf").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(FixtureNames);
        Assert.Equal(onDisk, FixtureNames.OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void FreeText_RasterizeVsPdfium_MeetsFloor_AndPaintsInsideRect(string fixtureName)
    {
        if (!PdfiumOracle.PdfiumAvailableOrFailIfRequired())
        {
            Console.WriteLine($"SKIPPED (pdfium shim not installed at {PdfiumOracle.ShimPath})");
            return;
        }

        var pdfPath = Path.Combine(CorpusFixture.FixturesRoot, fixtureName);
        Assert.True(File.Exists(pdfPath), $"Curated fixture missing: {fixtureName}");

        var pdfiumPng = Path.Combine(Path.GetTempPath(), $"plumepdf-freetext-{Guid.NewGuid():N}.png");
        try
        {
            Assert.True(PdfiumOracle.TryRenderPage(pdfPath, 0, PixelWidth, pdfiumPng), $"pdfium failed to render {fixtureName}");
            var pdfiumFrame = RasterImage.Decode(File.ReadAllBytes(pdfiumPng)).Frames[0];

            var armed = PdfRasterizeOptions.Default with { PixelWidth = pdfiumFrame.Width, PixelHeight = pdfiumFrame.Height, Dpi = null, RenderAnnotations = true };
            var oursImage = Pdf.Rasterize(pdfPath, armed);
            var ours = oursImage.Frames[0];

            // (1) Ink inside the rect on BOTH renders: border/fill ink in the rect, and dark text ink in its interior.
            Assert.True(NonWhitePixels(pdfiumFrame, Rect) > 0, $"{fixtureName}: PDFium painted nothing inside /Rect — the fixture or the oracle render is wrong.");
            Assert.True(DarkPixels(pdfiumFrame, Inner) > 0, $"{fixtureName}: PDFium painted no text inside /Rect.");
            Assert.True(NonWhitePixels(ours, Rect) > 0, $"{fixtureName}: PlumePDF painted nothing inside /Rect. Diagnostics: {string.Join("; ", oursImage.Diagnostics.Select(static d => d.Code + " " + d.Message))}");
            Assert.True(DarkPixels(ours, Inner) > 0, $"{fixtureName}: PlumePDF painted no text inside /Rect.");

            // (2) A clean diagnostic set: no skipped annotation, no truncation warning.
            Assert.DoesNotContain(oursImage.Diagnostics, static d => d.Code is "PLUME7732" or "PLUME6046");

            // (3) The floor, then the armed-versus-disarmed guard: with annotations off the rect is empty
            // and the crop scores measurably worse, so a regression that paints nothing cannot hide behind
            // the page's white margins.
            var score = RasterSsim.ComputeFrames(ours, pdfiumFrame);
            var floor = RasterSsim.LoadCalibratedFloor();
            Console.WriteLine($"[SSIM] {fixtureName,-32} score={score:0.0000} (FreeText leg)");
            Assert.True(score >= floor, $"{fixtureName}: SSIM {score:0.0000} vs PDFium is below the calibrated floor {floor:0.0000}.");

            var disarmed = Pdf.Rasterize(pdfPath, armed with { RenderAnnotations = false }).Frames[0];
            Assert.Equal(0, NonWhitePixels(disarmed, Rect));
            var armedCrop = RasterSsim.ComputeFrames(Crop(ours, Rect), Crop(pdfiumFrame, Rect));
            var disarmedCrop = RasterSsim.ComputeFrames(Crop(disarmed, Rect), Crop(pdfiumFrame, Rect));
            Console.WriteLine($"[SSIM] {fixtureName,-32} rect-armed={armedCrop:0.0000} rect-disarmed={disarmedCrop:0.0000}");
            Assert.True(armedCrop > disarmedCrop + 0.05, $"{fixtureName}: rect SSIM armed {armedCrop:0.0000} is not measurably above disarmed {disarmedCrop:0.0000} — the gate would be vacuous.");
        }
        finally
        {
            File.Delete(pdfiumPng);
        }
    }

    private static (int Left, int Top, int Right, int Bottom) ToPixels(RasterImageFrame frame, (double X0, double Y0, double X1, double Y1) box)
    {
        var sx = frame.Width / PageWidth;
        var sy = frame.Height / PageHeight;
        return (
            Math.Clamp((int)Math.Floor(box.X0 * sx), 0, frame.Width),
            Math.Clamp((int)Math.Floor((PageHeight - box.Y1) * sy), 0, frame.Height), // PDF y-up -> raster y-down
            Math.Clamp((int)Math.Ceiling(box.X1 * sx), 0, frame.Width),
            Math.Clamp((int)Math.Ceiling((PageHeight - box.Y0) * sy), 0, frame.Height));
    }

    private static int CountPixels(RasterImageFrame frame, (double X0, double Y0, double X1, double Y1) box, Func<int, int, int, bool> predicate)
    {
        var (left, top, right, bottom) = ToPixels(frame, box);
        var bpp = RasterImageFrame.BytesPerPixel(frame.Format);
        var pixels = frame.Pixels.Span;
        var count = 0;
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                var o = ((y * frame.Width) + x) * bpp;
                var (r, g, b) = bpp == 1 ? (pixels[o], pixels[o], pixels[o]) : (pixels[o], pixels[o + 1], pixels[o + 2]);
                if (predicate(r, g, b))
                {
                    count++;
                }
            }
        }

        return count;
    }

    // Any channel visibly below white: border, fill or text.
    internal static int NonWhitePixels(RasterImageFrame frame, (double X0, double Y0, double X1, double Y1) box) =>
        CountPixels(frame, box, static (r, g, b) => Math.Min(r, Math.Min(g, b)) < 200);

    // Luma below mid-grey: dark or saturated text, never a pale fill.
    internal static int DarkPixels(RasterImageFrame frame, (double X0, double Y0, double X1, double Y1) box) =>
        CountPixels(frame, box, static (r, g, b) => ((r * 299) + (g * 587) + (b * 114)) / 1000 < 128);

    private static RasterImageFrame Crop(RasterImageFrame frame, (double X0, double Y0, double X1, double Y1) box)
    {
        var (left, top, right, bottom) = ToPixels(frame, box);
        var bpp = RasterImageFrame.BytesPerPixel(frame.Format);
        var width = right - left;
        var height = bottom - top;
        var output = new byte[width * height * bpp];
        var source = frame.Pixels.Span;
        for (var y = 0; y < height; y++)
        {
            source.Slice((((top + y) * frame.Width) + left) * bpp, width * bpp).CopyTo(output.AsSpan(y * width * bpp, width * bpp));
        }

        return new RasterImageFrame(output, width, height, frame.Format);
    }
}
