using System.Text;
using PlumePdf.Objects;
using PlumePdf.Raster;
using PlumePdf.Raster.Annotations;
using PlumePdf.Raster.OptionalContent;
using Xunit;

namespace PlumePdf.Tests.Raster;

/// <summary>
/// The <see cref="AnnotationAppearanceSynthesizer.Resolver"/> seam in
/// <see cref="AnnotationReader"/>, driven with stub resolvers: which annotations are offered,
/// that a returned stream paints, and the two <c>PLUME7732</c> message forms. Every "painted"
/// assertion reads pixels back.
/// </summary>
public class AnnotationAppearanceResolverTests
{
    private const string GenericSkip = "no appearance is synthesized for this annotation subtype";

    [Fact]
    public void NoApNonWidget_ResolverReturnsStream_PaintsItAndRecordsNoSkip()
    {
        var diagnostics = new DiagnosticCollection();
        var frame = Rasterize([Annotation("FreeText")], BlueResolver(out _), diagnostics);

        AssertBlue(frame, expected: true);
        Assert.DoesNotContain(diagnostics, d => d.Code == "PLUME7732");
    }

    [Fact]
    public void NoApNonWidget_ResolverDeclinesWithoutReason_RecordsGenericSkip()
    {
        var diagnostics = new DiagnosticCollection();
        AnnotationAppearanceSynthesizer.Resolver resolver = (PdfDictionary _, DiagnosticCollection? _, out string? reason) =>
        {
            reason = null;
            return null;
        };

        var frame = Rasterize([Annotation("FreeText")], resolver, diagnostics);

        AssertBlue(frame, expected: false);
        var diagnostic = Assert.Single(diagnostics, d => d.Code == "PLUME7732");
        Assert.Equal(DiagnosticSeverity.Info, diagnostic.Severity);
        Assert.Equal($"A /FreeText annotation has no usable /AP normal appearance; skipped ({GenericSkip}).", diagnostic.Message);
    }

    [Fact]
    public void NoApNonWidget_NoResolver_RecordsGenericSkip()
    {
        var diagnostics = new DiagnosticCollection();

        Rasterize([Annotation("Square")], resolver: null, diagnostics);

        var diagnostic = Assert.Single(diagnostics, d => d.Code == "PLUME7732");
        Assert.Contains(GenericSkip, diagnostic.Message);
    }

    [Fact]
    public void NoApNonWidget_ResolverDeclinesWithReason_RecordsTheReason()
    {
        var diagnostics = new DiagnosticCollection();
        AnnotationAppearanceSynthesizer.Resolver resolver = (PdfDictionary _, DiagnosticCollection? _, out string? reason) =>
        {
            reason = "no usable /Rect";
            return null;
        };

        Rasterize([Annotation("FreeText")], resolver, diagnostics);

        var diagnostic = Assert.Single(diagnostics, d => d.Code == "PLUME7732");
        Assert.Equal("A /FreeText annotation has no usable /AP normal appearance and one could not be synthesized (no usable /Rect); skipped.", diagnostic.Message);
        Assert.DoesNotContain(GenericSkip, diagnostic.Message);
    }

    [Fact]
    public void UsableAp_ResolverIsNeverInvoked_AndFrameIsUnchanged()
    {
        var red = Form("1 0 0 rg 0 0 80 80 re f");
        var annotation = Annotation("FreeText");
        var ap = new PdfDictionary();
        ap.Set(PdfName.N, red);
        annotation.Set(PdfName.AP, ap);

        var withResolver = Rasterize([annotation], BlueResolver(out var calls), diagnostics: null);
        var without = Rasterize([annotation], resolver: null, diagnostics: null);

        Assert.Equal(0, calls());
        Assert.True(withResolver.Pixels.Span.SequenceEqual(without.Pixels.Span));
        AssertBlue(withResolver, expected: false);
    }

    [Theory]
    [InlineData(false)] // /AP << /N << >> >> — an empty states dictionary.
    [InlineData(true)]  // /AS names a state /N does not hold.
    public void NonWidgetWhoseApStateResolvesToNothing_IsOffered(bool withUnmatchedState)
    {
        var annotation = Annotation("FreeText");
        var states = new PdfDictionary();
        if (withUnmatchedState)
        {
            states.Set(PdfName.Get("A"), Form("1 0 0 rg 0 0 80 80 re f"));
            annotation.Set(PdfName.AS, PdfName.Get("Zzz"));
        }

        var ap = new PdfDictionary();
        ap.Set(PdfName.N, states);
        annotation.Set(PdfName.AP, ap);

        var frame = Rasterize([annotation], BlueResolver(out var calls), diagnostics: null);

        Assert.Equal(1, calls());
        AssertBlue(frame, expected: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Widget_IsNeverOfferedToTheAnnotationResolver(bool needAppearances)
    {
        var diagnostics = new DiagnosticCollection();
        var frame = Rasterize([Annotation("Widget")], BlueResolver(out var calls), diagnostics, needAppearances: needAppearances);

        Assert.Equal(0, calls());
        AssertBlue(frame, expected: false);
        Assert.Empty(diagnostics); // A widget with no /AP and no widget synthesis degrades silently.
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
    public void EveryNonWidgetSubtype_IsOffered_TheReaderDoesNotFilter(string subtype)
    {
        Rasterize([Annotation(subtype)], BlueResolver(out var calls), diagnostics: null);

        Assert.Equal(1, calls());
    }

    [Theory]
    [InlineData(null, false, true)]  // /F absent, view.
    [InlineData(0, false, true)]
    [InlineData(4, false, true)]     // Print.
    [InlineData(0, true, false)]     // Print intent needs the Print flag.
    [InlineData(4, true, true)]
    [InlineData(2, false, false)]    // Hidden.
    [InlineData(2, true, false)]
    [InlineData(32, false, false)]   // NoView.
    public void FlagMatrix_GatesTheOffer(int? flags, bool printIntent, bool expectedOffered)
    {
        var annotation = Annotation("FreeText");
        if (flags is { } f)
        {
            annotation.Set(PdfName.Get("F"), PdfNumber.Get(f));
        }

        var frame = Rasterize([annotation], BlueResolver(out var calls), diagnostics: null, printIntent: printIntent);

        Assert.Equal(expectedOffered ? 1 : 0, calls());
        AssertBlue(frame, expectedOffered);
    }

    [Fact]
    public void OptionalContentOff_AnnotationIsNotOffered()
    {
        var ocgRef = new IndirectReference(10, 0);
        var objects = new ObjectRegistry(new InMemoryObjectSource(new PdfDictionary(), new Dictionary<int, PdfObject> { [10] = new PdfDictionary() }));
        var d = new PdfDictionary();
        d.Set(PdfName.Get("OFF"), new PdfArray([new PdfReference(ocgRef)]));
        var ocProperties = new PdfDictionary();
        ocProperties.Set(PdfName.Get("D"), d);
        var config = OptionalContentConfig.Parse(ocProperties, objects, null);

        var annotation = Annotation("FreeText");
        annotation.Set(PdfName.Get("OC"), new PdfReference(ocgRef));

        var frame = Rasterize([annotation], BlueResolver(out var calls), diagnostics: null, objects: objects, optionalContent: config);

        Assert.Equal(0, calls());
        AssertBlue(frame, expected: false);
    }

    // A resolver that paints the whole /Rect blue for anything it is offered, counting offers.
    private static AnnotationAppearanceSynthesizer.Resolver BlueResolver(out Func<int> calls)
    {
        var count = 0;
        calls = () => count;
        var blue = Form("0 0 1 rg 0 0 80 80 re f");
        return (PdfDictionary _, DiagnosticCollection? _, out string? reason) =>
        {
            count++;
            reason = null;
            return blue;
        };
    }

    private static PdfDictionary Annotation(string subtype)
    {
        var annotation = new PdfDictionary();
        annotation.Set(PdfName.Type, PdfName.Get("Annot"));
        annotation.Set(PdfName.Subtype, PdfName.Get(subtype));
        annotation.Set(PdfName.Get("Rect"), new PdfArray([PdfNumber.Get(10), PdfNumber.Get(10), PdfNumber.Get(90), PdfNumber.Get(90)]));
        return annotation;
    }

    private static PdfStream Form(string content)
    {
        var dict = new PdfDictionary();
        dict.Set(PdfName.Type, PdfName.Get("XObject"));
        dict.Set(PdfName.Subtype, PdfName.Get("Form"));
        dict.Set(PdfName.Get("BBox"), new PdfArray([PdfNumber.Get(0), PdfNumber.Get(0), PdfNumber.Get(80), PdfNumber.Get(80)]));
        return new PdfStream(dict, Encoding.ASCII.GetBytes(content));
    }

    private static RasterImageFrame Rasterize(
        PdfDictionary[] annotations,
        AnnotationAppearanceSynthesizer.Resolver? resolver,
        DiagnosticCollection? diagnostics,
        bool printIntent = false,
        bool needAppearances = false,
        ObjectRegistry? objects = null,
        OptionalContentConfig? optionalContent = null)
    {
        var options = new AnnotationRenderOptions(new PdfArray([.. annotations]), printIntent, needAppearances, WidgetAppearanceResolver: null, AnnotationAppearanceResolver: resolver);
        return Rasterizer.Rasterize(
            ReadOnlyMemory<byte>.Empty,
            resources: null,
            mediaBoxWidth: 100,
            mediaBoxHeight: 100,
            pixelWidth: 100,
            pixelHeight: 100,
            PdfOptions.Default, RasterPaintContext.Default,
            diagnostics,
            objects ?? new ObjectRegistry(new InMemoryObjectSource(new PdfDictionary(), new Dictionary<int, PdfObject>())),
            annotationOptions: options,
            optionalContent: optionalContent);
    }

    private static void AssertBlue(RasterImageFrame frame, bool expected)
    {
        var offset = ((50 * frame.Width) + 50) * 4;
        var span = frame.Pixels.Span;
        var (r, g, b) = (span[offset], span[offset + 1], span[offset + 2]);
        if (expected)
        {
            Assert.True(r < 40 && g < 40 && b > 200, $"expected blue ink at the /Rect centre, got rgb({r},{g},{b})");
        }
        else
        {
            Assert.False(r < 40 && g < 40 && b > 200, $"expected no blue ink at the /Rect centre, got rgb({r},{g},{b})");
        }
    }
}
