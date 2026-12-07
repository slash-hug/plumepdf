using Xunit;

namespace PlumePdf.Tests.Raster;

/// <summary>
/// Render-time synthesis of a check box or radio button's on-state mark, end to end through the
/// public <c>Rasterize</c>: a widget that is on but stores no <c>/AP</c> must paint its mark. The
/// mark's font is allocated by the generator in its scratch registry, so these fail if the
/// synthesized appearance is painted through any registry that cannot see that allocation.
/// </summary>
public class SynthesizedButtonRasterizeTests
{
    private static readonly PdfRasterizeOptions View = new() { Dpi = 72, RenderAnnotations = true };

    private const string Form = " /AcroForm << /Fields [7 0 R] >>";
    private const string FormNeedingAppearances = " /AcroForm << /Fields [7 0 R] /NeedAppearances true >>";

    // /Rect [20 20 60 60] on a 200x100 page at 72 DPI -> device x[20,60], y[40,80].
    private const string CheckBoxOn = "<< /Type /Annot /Subtype /Widget /FT /Btn /T (cb) /V /Yes /AS /Yes /Rect [20 20 60 60] /F 4 >>";
    private const string CheckBoxOff = "<< /Type /Annot /Subtype /Widget /FT /Btn /T (cb) /V /Off /AS /Off /Rect [20 20 60 60] /F 4 >>";
    private const string RadioOn = "<< /Type /Annot /Subtype /Widget /FT /Btn /Ff 32768 /T (rb) /V /Choice1 /AS /Choice1 /Rect [20 20 60 60] /F 4 >>";

    [Theory]
    [InlineData(CheckBoxOn, Form)]
    [InlineData(RadioOn, Form)]
    [InlineData(CheckBoxOn, FormNeedingAppearances)]
    public void OnStateButtonWithoutAp_PaintsItsMarkInsideItsRect(string widget, string acroForm)
    {
        var (frame, diagnostics) = Render(FreeTextRasterizeTests.BuildPdf(acroForm, [widget]));

        var ink = FreeTextRasterizeTests.Ink.Bounds(frame);
        Assert.True(ink.Count > 50, $"expected the on-state mark to paint, found {ink.Count} ink pixels; diagnostics: {string.Join(" | ", diagnostics.Select(d => d.Code))}");
        Assert.True(ink.MinX >= 20 && ink.MaxX <= 60 && ink.MinY >= 40 && ink.MaxY <= 80, $"mark ink x[{ink.MinX},{ink.MaxX}] y[{ink.MinY},{ink.MaxY}] escapes the widget rectangle");
    }

    [Fact]
    public void OffStateButtonWithoutAp_PaintsNothing()
    {
        var (frame, _) = Render(FreeTextRasterizeTests.BuildPdf(Form, [CheckBoxOff]));

        Assert.Equal(0, FreeTextRasterizeTests.Ink.Bounds(frame).Count);
    }

    private static (RasterImageFrame Frame, DiagnosticCollection Diagnostics) Render(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        var image = document.Pages[0].Rasterize(View);
        return (image.Frames[0], image.Diagnostics);
    }
}
