using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PlumePdf.Documents;
using PlumePdf.Documents.Forms;
using PlumePdf.Documents.Forms.Appearances;
using PlumePdf.Objects;
using Xunit;

namespace PlumePdf.Tests.Forms.Appearances;

/// <summary>
/// <see cref="AppearanceGenerator.GenerateFreeTextAppearance"/> on its own: every decline reason, every
/// entry that falls back to a default, font choice, layout boundaries and the diagnostics a
/// successful synthesis may (and may not) leave behind. Assertions read the returned stream's
/// content and resources; pixels are covered by the rasterize tests.
/// </summary>
public class FreeTextAppearanceGenerationTests
{
    private static readonly Regex TdPattern = new(@"(-?[\d.]+) (-?[\d.]+) Td", RegexOptions.CultureInvariant);

    [Fact]
    public void Success_ReturnsAFormStreamWithInlineResources_AndNoDiagnostics()
    {
        var diagnostics = new DiagnosticCollection();

        var stream = Generate(Annot("Hello"), diagnostics, out var reason);

        Assert.NotNull(stream);
        Assert.Null(reason);
        Assert.Empty(diagnostics);
        Assert.Equal("Form", ((PdfName)stream!.Dictionary[PdfName.Subtype]).Value);
        var bbox = (PdfArray)stream.Dictionary[PdfName.Get("BBox")];
        Assert.Equal(new double[] { 0, 0, 100, 40 }, bbox.Select(n => ((PdfNumber)n).Value));
        Assert.Contains("(Hello) Tj", Content(stream));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("wrongType")]
    [InlineData("threeNumbers")]
    [InlineData("nonNumber")]
    [InlineData("zeroWidth")]
    [InlineData("zeroHeight")]
    public void UnusableRect_Declines(string shape)
    {
        var annot = Annot("Hello");
        annot.Remove(PdfName.Get("Rect"));
        switch (shape)
        {
            case "wrongType": annot.Set(PdfName.Get("Rect"), PdfNumber.Get(5)); break;
            case "threeNumbers": annot.Set(PdfName.Get("Rect"), Nums(0, 0, 10)); break;
            case "nonNumber": annot.Set(PdfName.Get("Rect"), new PdfArray([PdfNumber.Get(0), PdfName.Get("X"), PdfNumber.Get(5), PdfNumber.Get(5)])); break;
            case "zeroWidth": annot.Set(PdfName.Get("Rect"), Nums(10, 10, 10, 50)); break;
            case "zeroHeight": annot.Set(PdfName.Get("Rect"), Nums(10, 10, 50, 10)); break;
        }

        var stream = Generate(annot, null, out var reason);

        Assert.Null(stream);
        Assert.Equal("no usable /Rect", reason);
    }

    [Fact]
    public void ReversedRectCorners_AreNormalised()
    {
        var annot = Annot("Hello");
        annot.Set(PdfName.Get("Rect"), Nums(110, 50, 10, 10));

        var stream = Generate(annot, null, out _);

        var bbox = (PdfArray)stream!.Dictionary[PdfName.Get("BBox")];
        Assert.Equal(new double[] { 0, 0, 100, 40 }, bbox.Select(n => ((PdfNumber)n).Value));
    }

    [Fact]
    public void CjkText_DeclinesNamingTheCharacter()
    {
        var stream = Generate(Annot("中"), null, out var reason);

        Assert.Null(stream);
        Assert.Equal("character U+4E2D has no code in font 'Helvetica'", reason);
    }

    [Fact]
    public void ControlCharacter_Declines()
    {
        var stream = Generate(Annot("a\u0001b"), null, out var reason);

        Assert.Null(stream);
        Assert.Equal("character U+0001 has no code in font 'Helvetica'", reason);
    }

    [Fact]
    public void AccentedLatin_EncodesWithTheFallbackFont()
    {
        var stream = Generate(Annot("café"), null, out var reason);

        Assert.NotNull(stream);
        Assert.Null(reason);
        Assert.Contains("(caf\u00E9) Tj", Content(stream!));
    }

    [Fact]
    public void ContentsOverTheCap_Declines_AtTheCapItSucceeds()
    {
        var atCap = Generate(Annot(new string('a', AppearanceGenerator.MaxFreeTextContentsLength)), null, out var okReason);
        var over = Generate(Annot(new string('a', AppearanceGenerator.MaxFreeTextContentsLength + 1)), null, out var reason);

        Assert.NotNull(atCap);
        Assert.Null(okReason);
        Assert.Null(over);
        Assert.Equal("/Contents longer than 32768 characters", reason);
    }

    [Fact]
    public void AppearanceOverTheByteCap_DeclinesWithoutThrowing()
    {
        var options = PdfOptions.Default with { MaxGeneratedAppearanceBytes = 16 };

        var stream = new AppearanceGenerator(Source()).GenerateFreeTextAppearance(Annot("Hello"), null, options, null, out var reason);

        Assert.Null(stream);
        Assert.Equal("generated appearance exceeds MaxGeneratedAppearanceBytes", reason);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(2)]
    public void BackgroundColour_NeedsExactlyOneThreeOrFourNumbers(int arity)
    {
        var annot = Annot("Hi");
        if (arity > 0)
        {
            annot.Set(PdfName.Get("C"), new PdfArray(Enumerable.Repeat<PdfObject>(PdfNumber.Get(0.5), arity).ToArray()));
        }
        else
        {
            annot.Set(PdfName.Get("C"), new PdfArray([]));
        }

        var content = Content(Generate(annot, null, out _)!);

        var hasFill = Regex.IsMatch(content, @"\bf\b");
        Assert.Equal(arity is 1 or 3 or 4, hasFill);
    }

    [Fact]
    public void BackgroundColour_ReadsIndirectArray()
    {
        var annot = Annot("Hi");
        annot.Set(PdfName.Get("C"), new PdfReference(new IndirectReference(9, 0)));
        var source = Source((9, Nums(1, 0, 0)));

        var content = Content(new AppearanceGenerator(source).GenerateFreeTextAppearance(annot, null, PdfOptions.Default, null, out _)!);

        Assert.Contains("1 0 0 rg", content);
    }

    [Theory]
    [InlineData(null, "1 w")]
    [InlineData(3, "3 w")]
    [InlineData(0, null)]
    [InlineData(-2, null)]
    public void BorderWidth_FollowsBsW(int? width, string? expectedLineWidth)
    {
        var annot = Annot("Hi");
        if (width is { } w)
        {
            var bs = new PdfDictionary();
            bs.Set(PdfName.W, PdfNumber.Get(w));
            annot.Set(PdfName.Get("BS"), bs);
        }

        var content = Content(Generate(annot, null, out _)!);

        if (expectedLineWidth is null)
        {
            Assert.DoesNotContain(" w\n", content);
            Assert.DoesNotContain("\nS\n", content);
        }
        else
        {
            Assert.Contains(expectedLineWidth, content);
            Assert.Contains("S", content);
        }
    }

    [Fact]
    public void BorderStrokeColour_FollowsTheDaFillColour()
    {
        var annot = Annot("Hi");
        annot.Set(PdfName.DA, Str("/Helv 12 Tf 1 0 0 rg"));

        var content = Content(Generate(annot, null, out _)!);

        Assert.Contains("1 0 0 RG", content);
        Assert.Contains("1 0 0 rg", content);
    }

    [Fact]
    public void BorderStrokeColour_IsBlackWithoutADa()
    {
        var content = Content(Generate(Annot("Hi"), null, out _)!);

        Assert.Contains("0 G", content);
    }

    [Fact]
    public void BorderWidth_ReadsIndirectBsAndW()
    {
        var annot = Annot("Hi");
        annot.Set(PdfName.Get("BS"), new PdfReference(new IndirectReference(9, 0)));
        var bs = new PdfDictionary();
        bs.Set(PdfName.W, new PdfReference(new IndirectReference(10, 0)));
        var source = Source((9, bs), (10, PdfNumber.Get(4)));

        var content = Content(new AppearanceGenerator(source).GenerateFreeTextAppearance(annot, null, PdfOptions.Default, null, out _)!);

        Assert.Contains("4 w", content);
    }

    [Fact]
    public void Quadding_MovesTheLineRight()
    {
        double X(int? q)
        {
            var annot = Annot("Hi");
            annot.Set(PdfName.DA, Str("/Helv 12 Tf 0 g"));
            if (q is { } v)
            {
                annot.Set(PdfName.Q, PdfNumber.Get(v));
            }

            var m = TdPattern.Match(Content(Generate(annot, null, out _)!));
            return double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        }

        var left = X(0);
        var center = X(1);
        var right = X(2);

        Assert.Equal(2, left);
        Assert.True(left < center && center < right);
        Assert.Equal(left, X(null));
        Assert.Equal(left, X(7)); // out of range falls back to left
    }

    [Theory]
    [InlineData("a\nb")]
    [InlineData("a\rb")]
    [InlineData("a\r\nb")]
    public void LineBreaks_EachGiveTwoLines(string text)
    {
        var content = Content(Generate(Annot(text), null, out _)!);

        Assert.Equal(2, Regex.Matches(content, @"\) Tj").Count);
        Assert.Contains("(a) Tj", content);
        Assert.Contains("(b) Tj", content);
    }

    [Fact]
    public void Tab_BecomesOneSpace()
    {
        var content = Content(Generate(Annot("a\tb"), null, out _)!);

        Assert.Contains("(a b) Tj", content);
    }

    [Fact]
    public void Contents_DecodesUtf16WithBomAndPdfDocEncoding()
    {
        var utf16 = new PdfDictionary();
        utf16.Set(PdfName.Get("Rect"), Nums(10, 10, 110, 50));
        utf16.Set(AcroFormNames.Contents, PdfString.FromLiteral([0xFE, 0xFF, 0x00, 0x48, 0x00, 0x69]));
        var pdfDoc = new PdfDictionary();
        pdfDoc.Set(PdfName.Get("Rect"), Nums(10, 10, 110, 50));
        pdfDoc.Set(AcroFormNames.Contents, PdfString.FromLiteral([0x48, 0x69]));

        Assert.Contains("(Hi) Tj", Content(Generate(utf16, null, out _)!));
        Assert.Contains("(Hi) Tj", Content(Generate(pdfDoc, null, out _)!));
    }

    [Fact]
    public void IndirectContentsDaRect_AreResolved()
    {
        var annot = new PdfDictionary();
        annot.Set(PdfName.Get("Rect"), new PdfReference(new IndirectReference(9, 0)));
        annot.Set(AcroFormNames.Contents, new PdfReference(new IndirectReference(10, 0)));
        annot.Set(PdfName.DA, new PdfReference(new IndirectReference(11, 0)));
        var source = Source((9, Nums(0, 0, 100, 30)), (10, Str("Hey")), (11, Str("/Cour 9 Tf 0 0 1 rg")));

        var stream = new AppearanceGenerator(source).GenerateFreeTextAppearance(annot, null, PdfOptions.Default, null, out var reason);

        Assert.NotNull(stream);
        Assert.Contains("(Hey) Tj", Content(stream!));
        Assert.Contains("0 0 1 rg", Content(stream!));
        Assert.Equal("Courier", BaseFontOf(stream!));
    }

    [Fact]
    public void DrFont_NamedByTheDa_IsSharedByReference()
    {
        var annot = Annot("Hi");
        annot.Set(PdfName.DA, Str("/F9 12 Tf 0 g"));
        var fontRef = new PdfReference(new IndirectReference(9, 0));
        var dr = DrWith("F9", fontRef);
        var source = Source((9, Type1("Helvetica")));

        var stream = new AppearanceGenerator(source).GenerateFreeTextAppearance(annot, dr, PdfOptions.Default, null, out _);

        var font = FontEntry(stream!);
        Assert.IsType<PdfReference>(font);
        Assert.Equal(9, ((PdfReference)font).Target.Number);
    }

    [Fact]
    public void DrWithoutTheName_FallsBackToAnInlineStandard14()
    {
        var annot = Annot("Hi");
        annot.Set(PdfName.DA, Str("/Nope 12 Tf 0 g"));
        var dr = DrWith("Other", Type1("Courier"));

        var stream = Generate(annot, dr, null, out _);

        Assert.IsType<PdfDictionary>(FontEntry(stream!));
        Assert.Equal("Helvetica", BaseFontOf(stream!));
    }

    [Fact]
    public void DrType0Font_FallsBackToStandard14()
    {
        var annot = Annot("Hi");
        annot.Set(PdfName.DA, Str("/F9 12 Tf 0 g"));
        var type0 = new PdfDictionary();
        type0.Set(PdfName.Subtype, PdfName.Get("Type0"));
        type0.Set(PdfName.Get("BaseFont"), PdfName.Get("Whatever"));

        var stream = Generate(annot, DrWith("F9", type0), null, out var reason);

        Assert.Null(reason);
        Assert.IsType<PdfDictionary>(FontEntry(stream!));
    }

    [Fact]
    public void DrFontThatCannotEncodeTheText_FallsBackToStandard14()
    {
        // ZapfDingbats' built-in encoding has no Latin letters.
        var annot = Annot("café");
        annot.Set(PdfName.DA, Str("/F9 12 Tf 0 g"));

        var stream = Generate(annot, DrWith("F9", Type1("ZapfDingbats")), null, out var reason);

        Assert.Null(reason);
        Assert.IsType<PdfDictionary>(FontEntry(stream!));
        Assert.Equal("Helvetica", BaseFontOf(stream!));
    }

    [Theory]
    [InlineData("/TiRo 12 Tf", "Times-Roman")]
    [InlineData("/Cour 12 Tf", "Courier")]
    [InlineData("/Helv 12 Tf", "Helvetica")]
    [InlineData("/Mystery 12 Tf", "Helvetica")]
    [InlineData(null, "Helvetica")]
    public void FallbackFont_IsChosenByTheDaName(string? da, string expected)
    {
        var annot = Annot("Hi");
        if (da is not null)
        {
            annot.Set(PdfName.DA, Str(da));
        }

        var stream = Generate(annot, null, out _);

        Assert.IsType<PdfDictionary>(FontEntry(stream!)); // direct dictionary, never a reference
        Assert.Equal(expected, BaseFontOf(stream!));
        Assert.Equal("WinAnsiEncoding", ((PdfName)((PdfDictionary)FontEntry(stream!))[PdfName.Get("Encoding")]).Value);
    }

    [Fact]
    public void UnparseableDa_FallsBackToDefaults_WithoutDecliningOrDiagnostics()
    {
        var annot = Annot("Hi");
        annot.Set(PdfName.DA, Str("this is not a default appearance"));
        var diagnostics = new DiagnosticCollection();

        var stream = Generate(annot, diagnostics, out var reason);

        Assert.NotNull(stream);
        Assert.Null(reason);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void EmptyContents_PaintsBackgroundAndBorderOnly()
    {
        var annot = Annot(string.Empty);
        annot.Set(PdfName.Get("C"), Nums(1, 1, 0));

        var stream = Generate(annot, null, out var reason);

        Assert.NotNull(stream);
        Assert.Null(reason);
        var content = Content(stream!);
        Assert.DoesNotContain("Tj", content);
        Assert.Contains("1 1 0 rg", content);
        Assert.DoesNotContain(PdfName.Get("Resources"), (IEnumerable<PdfName>)stream!.Dictionary.Keys);
    }

    [Fact]
    public void MissingContents_IsNotADecline()
    {
        var annot = Annot("x");
        annot.Remove(AcroFormNames.Contents);

        var stream = Generate(annot, null, out var reason);

        Assert.NotNull(stream);
        Assert.Null(reason);
    }

    // Layout boundaries ----------------------------------------------------------------------

    // Helvetica "Hello" is 667+556+222+222+556 = 2223 units: 22.23pt at 10pt-size... measured at
    // 100 units wide the box below puts the line exactly at the boundary.
    private static (string Content, int Lines) Layout(string text, string da, double width)
    {
        var annot = new PdfDictionary();
        annot.Set(PdfName.Get("Rect"), Nums(0, 0, width, 60));
        annot.Set(AcroFormNames.Contents, Str(text));
        annot.Set(PdfName.DA, Str(da));
        var content = Content(Generate(annot, null, out _)!);
        return (content, Regex.Matches(content, @"\) Tj").Count);
    }

    [Fact]
    public void Boundary_OneUnitUnderAvailableWidth_IsSingleLine_CentredVertically()
    {
        // "Hello" at 10pt = 22.23pt wide; available = width - 4.
        var (content, lines) = Layout("Hello", "/Helv 10 Tf 0 g", 22.23 + 4 + 1);

        Assert.Equal(1, lines);
        var y = double.Parse(TdPattern.Match(content).Groups[2].Value, CultureInfo.InvariantCulture);
        Assert.Equal(((60 - (1.117 * 10)) / 2.0) + (0.212 * 10), y, 3);
    }

    [Fact]
    public void Boundary_OneUnitOverAvailableWidth_WrapsAndStacksFromTheTop()
    {
        var (content, lines) = Layout("Hello World", "/Helv 10 Tf 0 g", 22.23 + 4 - 1);

        Assert.Equal(2, lines);
        var y = double.Parse(TdPattern.Match(content).Groups[2].Value, CultureInfo.InvariantCulture);
        Assert.Equal(60 - 2 - 11.5 + 2.8, y, 3);
    }

    [Fact]
    public void AutoSize_WithoutALineBreak_StaysSingleLine()
    {
        var (content, lines) = Layout("Hello World", "/Helv 0 Tf 0 g", 40);

        Assert.Equal(1, lines);
        Assert.Matches(@"/PlumeF0 [\d.]+ Tf", content);
    }

    [Fact]
    public void AutoSize_PicksTheLargestStepThatFitsTheBox()
    {
        // Available height 56: a 50pt line box (55.85) fits, 55pt (61.4) does not.
        var (content, _) = Layout("Hi", "/Helv 0 Tf 0 g", 160);

        Assert.Contains("/PlumeF0 50 Tf", content);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("no font named here")]
    public void NoUsableDa_UsesTwelvePoints(string? da)
    {
        var annot = Annot("Hi");
        if (da is not null)
        {
            annot.Set(PdfName.DA, Str(da));
        }

        var content = Content(Generate(annot, null, out _)!);

        Assert.Contains("/PlumeF0 12 Tf", content);
    }

    [Fact]
    public void AutoSize_WithALineBreak_IsMultilineAtTheDefaultSize()
    {
        var (content, lines) = Layout("a\nb", "/Helv 0 Tf 0 g", 100);

        Assert.Equal(2, lines);
        Assert.Contains("/PlumeF0 12 Tf", content);
    }

    [Fact]
    public void OverLongSingleWord_OverflowsOnOneLine_ClippedByTheBBox()
    {
        var (content, lines) = Layout("Supercalifragilistic", "/Helv 12 Tf 0 g", 30);

        Assert.Equal(1, lines);
        Assert.Contains("(Supercalifragilistic) Tj", content);
    }

    [Fact]
    public void Truncation_RecordsExactlyOneFreeTextWarning()
    {
        var annot = Annot(string.Join("\n", Enumerable.Repeat("line", 20)));
        annot.Set(PdfName.DA, Str("/Helv 12 Tf 0 g"));
        var diagnostics = new DiagnosticCollection();

        var stream = Generate(annot, diagnostics, out _);

        Assert.NotNull(stream);
        var warning = Assert.Single(diagnostics);
        Assert.Equal("PLUME6046", warning.Code);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal("FreeText annotation /Contents did not fit the annotation's rectangle; trailing lines were omitted from the synthesized appearance (the full text is still in /Contents).", warning.Message);
    }

    [Fact]
    public void NeverEmitsMissingFontDiagnostic()
    {
        var annot = Annot("Hi");
        annot.Set(PdfName.DA, Str("/Gone 12 Tf 0 g"));
        var diagnostics = new DiagnosticCollection();

        Generate(annot, DrWith("Other", Type1("Helvetica")), diagnostics, out _);

        Assert.DoesNotContain(diagnostics, d => d.Code == "PLUME6043");
        Assert.Empty(diagnostics);
    }

    // Helpers --------------------------------------------------------------------------------

    private static PdfDictionary Annot(string text)
    {
        var annot = new PdfDictionary();
        annot.Set(PdfName.Get("Rect"), Nums(10, 10, 110, 50));
        annot.Set(AcroFormNames.Contents, Str(text));
        return annot;
    }

    // Latin-1 text is stored as PDFDocEncoding-style single bytes; anything wider as UTF-16BE with a BOM.
    private static PdfString Str(string text) =>
        text.All(c => c < 256)
            ? PdfString.FromLiteral(Encoding.Latin1.GetBytes(text))
            : PdfString.FromLiteral([0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(text)]);

    private static PdfArray Nums(params double[] values) =>
        new(values.Select(v => (PdfObject)PdfNumber.Get(v)).ToArray());

    private static InMemoryObjectSource Source(params (int Number, PdfObject Value)[] objects) =>
        new(new PdfDictionary(), objects.ToDictionary(o => o.Number, o => o.Value));

    private static PdfStream? Generate(PdfDictionary annot, DiagnosticCollection? diagnostics, out string? reason) =>
        Generate(annot, null, diagnostics, out reason);

    private static PdfStream? Generate(PdfDictionary annot, PdfDictionary? dr, DiagnosticCollection? diagnostics, out string? reason) =>
        new AppearanceGenerator(Source()).GenerateFreeTextAppearance(annot, dr, PdfOptions.Default, diagnostics, out reason);

    private static string Content(PdfStream stream) => Encoding.Latin1.GetString(stream.RawBytes.Span);

    private static PdfObject FontEntry(PdfStream stream)
    {
        var resources = (PdfDictionary)stream.Dictionary[PdfName.Get("Resources")];
        var fonts = (PdfDictionary)resources[PdfName.Get("Font")];
        return fonts[PdfName.Get("PlumeF0")];
    }

    private static string BaseFontOf(PdfStream stream) =>
        ((PdfName)((PdfDictionary)FontEntry(stream))[PdfName.Get("BaseFont")]).Value;

    private static PdfDictionary Type1(string baseFont)
    {
        var font = new PdfDictionary();
        font.Set(PdfName.Get("Type"), PdfName.Get("Font"));
        font.Set(PdfName.Subtype, PdfName.Get("Type1"));
        font.Set(PdfName.Get("BaseFont"), PdfName.Get(baseFont));
        return font;
    }

    private static PdfDictionary DrWith(string name, PdfObject font)
    {
        var fonts = new PdfDictionary();
        fonts.Set(PdfName.Get(name), font);
        var dr = new PdfDictionary();
        dr.Set(PdfName.Get("Font"), fonts);
        return dr;
    }
}
