using Xunit;

namespace PlumePdf.CorpusTests;

/// <summary>
/// PDFium oracle leg for a check box that is on but stores no <c>/AP</c>: <c>Rasterize</c> with
/// <c>RenderAnnotations = true</c> must synthesize and paint its mark, compared against the pinned
/// PDFium shim's form-aware render (the plain render draws no form appearance for this file).
/// SSIM alone would pass on a blank page — the mark is a small share of it — so the leg also
/// asserts dark ink inside the widget rectangle on both renders, and none with annotations off.
/// </summary>
public class SynthesizedButtonOracleTests
{
    private const string FixtureName = "button-noap.pdf";
    private const int PixelWidth = 800;

    // The widget's /Rect on the fixture's 200 x 100 pt page.
    private static readonly (double X0, double Y0, double X1, double Y1) Rect = (70, 20, 130, 80);

    [Fact]
    public void OnCheckBoxWithoutAp_RasterizeVsPdfiumFormAware_MeetsFloor_AndPaintsTheMark()
    {
        if (!PdfiumOracle.PdfiumAvailableOrFailIfRequired())
        {
            Console.WriteLine($"SKIPPED (pdfium shim not installed at {PdfiumOracle.ShimPath})");
            return;
        }

        var pdfPath = Path.Combine(CorpusFixture.FixturesRoot, FixtureName);
        Assert.True(File.Exists(pdfPath), $"Curated fixture missing: {FixtureName}");

        var pdfiumPng = Path.Combine(Path.GetTempPath(), $"plumepdf-button-{Guid.NewGuid():N}.png");
        try
        {
            Assert.True(PdfiumOracle.RenderFormAware(pdfPath, 0, PixelWidth, pdfiumPng), $"pdfium --render-forms failed to render {FixtureName}");
            var pdfiumFrame = RasterImage.Decode(File.ReadAllBytes(pdfiumPng)).Frames[0];

            var armed = PdfRasterizeOptions.Default with { PixelWidth = pdfiumFrame.Width, PixelHeight = pdfiumFrame.Height, Dpi = null, RenderAnnotations = true };
            var oursImage = Pdf.Rasterize(pdfPath, armed);
            var ours = oursImage.Frames[0];

            Assert.True(FreeTextOracleTests.DarkPixels(pdfiumFrame, Rect) > 0, "PDFium painted no mark inside the widget rectangle — the fixture or the oracle render is wrong.");
            Assert.True(
                FreeTextOracleTests.DarkPixels(ours, Rect) > 0,
                $"PlumePDF painted no mark inside the widget rectangle. Diagnostics: {string.Join("; ", oursImage.Diagnostics.Select(static d => d.Code + " " + d.Message))}");
            Assert.DoesNotContain(oursImage.Diagnostics, static d => d.Code == "PLUME7755");

            var score = RasterSsim.ComputeFrames(ours, pdfiumFrame);
            var floor = RasterSsim.LoadCalibratedFloor();
            Console.WriteLine($"[SSIM] {FixtureName,-32} score={score:0.0000} (synthesized button leg)");
            Assert.True(score >= floor, $"{FixtureName}: SSIM {score:0.0000} vs PDFium is below the calibrated floor {floor:0.0000}.");

            var disarmed = Pdf.Rasterize(pdfPath, armed with { RenderAnnotations = false }).Frames[0];
            Assert.Equal(0, FreeTextOracleTests.NonWhitePixels(disarmed, Rect));
        }
        finally
        {
            File.Delete(pdfiumPng);
        }
    }
}
