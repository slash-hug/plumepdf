using System.Globalization;
using System.Text;
using PlumePdf.Content;
using PlumePdf.Fonts.Reading;
using PlumePdf.Objects;

namespace PlumePdf.Documents.Forms.Appearances;

/// <summary>
/// The real <see cref="IAppearanceGenerator"/>: generates a widget's normal
/// appearance stream as a Form XObject — <c>/MK</c> background/border, then variable text laid
/// out per <see cref="VariableTextLayout"/> (quadding, <c>0 Tf</c> auto-size, multiline wrap)
/// in the effective <c>/DA</c> font/size/color, encoded through the same tables the decode
/// direction uses (<see cref="FontEncoder"/>). Buttons draw ZapfDingbats marks (check for a
/// checkbox on-state, a filled disc for a radio on-state). Failures throw coded exceptions the
/// filler catches to degrade to the <c>/NeedAppearances</c> escape hatch with a diagnostic —
/// generation never silently produces a wrong appearance.
/// </summary>
internal sealed class AppearanceGenerator : IAppearanceGenerator
{
    private static readonly PdfName TypeName = PdfName.Type;
    private static readonly PdfName XObjectName = PdfName.Get("XObject");
    private static readonly PdfName FormName = PdfName.Get("Form");
    private static readonly PdfName FontDirName = PdfName.Get("Font");
    private static readonly PdfName MKName = PdfName.Get("MK");
    private static readonly PdfName BGName = PdfName.Get("BG");
    private static readonly PdfName BCName = PdfName.Get("BC");
    private static readonly PdfName CName = PdfName.Get("C");
    private static readonly PdfName BSName = PdfName.Get("BS");
    private static readonly PdfName WName = PdfName.W;
    private const string TextFontResource = "PlumeF0";
    private const string DingbatsResource = "PlumeZaDb";
    private const int RadioFlagBit = 1 << 15; // /Ff bit 16 (ISO 32000-1 Table 226)
    private const int MultilineFlagBit = 1 << 12; // /Ff bit 13 (Table 228)

    private readonly IObjectSource _objects;
    private DocumentFontResolver? _fontResolver;
    private PdfObject? _dingbatsFontValue;

    public AppearanceGenerator(IObjectSource objects)
    {
        ArgumentNullException.ThrowIfNull(objects);
        _objects = objects;
    }

    /// <inheritdoc/>
    public IndirectReference GenerateAppearance(
        FieldValue value,
        PdfDictionary widget,
        string defaultAppearance,
        PdfDictionary resources,
        ObjectRegistry registry,
        PdfOptions options,
        DiagnosticCollection? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(widget);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(options);

        var (width, height) = ReadRect(widget);

        var csb = new ContentStreamBuilder();
        var streamResources = new PdfDictionary();
        PaintBackgroundAndBorder(csb, widget, width, height);

        if (value.Kind == FormFieldKind.Button)
        {
            GenerateButtonMark(csb, widget, width, height, streamResources, registry);
        }
        else
        {
            GenerateVariableText(csb, value, widget, defaultAppearance, resources, width, height, streamResources, options, diagnostics);
        }

        var operators = csb.Build();
        if (operators.Length > options.MaxGeneratedAppearanceBytes)
        {
            throw new PlumePdfException("PLUME6045", $"Generated appearance stream is {operators.Length} bytes, exceeding PdfOptions.MaxGeneratedAppearanceBytes ({options.MaxGeneratedAppearanceBytes}).");
        }

        var stream = BuildFormStream(operators, width, height, streamResources);

        var reference = registry.AllocateNumber();
        registry.RegisterNew(reference, stream);
        return reference;
    }

    private static PdfStream BuildFormStream(byte[] operators, double width, double height, PdfDictionary streamResources)
    {
        var dict = new PdfDictionary();
        dict.Set(TypeName, XObjectName);
        dict.Set(PdfName.Subtype, FormName);
        dict.Set(AcroFormNames.BBox, new PdfArray([PdfNumber.Get(0), PdfNumber.Get(0), PdfNumber.Get(width), PdfNumber.Get(height)]));
        if (streamResources.Count > 0)
        {
            dict.Set(AcroFormNames.Resources, streamResources);
        }

        dict.Set(PdfName.Length, PdfNumber.Get(operators.Length));
        return new PdfStream(dict, operators);
    }

    private (double Width, double Height) ReadRect(PdfDictionary widget)
    {
        if (Resolve(widget.TryGetValue(AcroFormNames.Rect, out var rectValue) ? rectValue : null) is not PdfArray rect
            || rect.Count < 4
            || !TryNumber(rect[0], out var x1) || !TryNumber(rect[1], out var y1)
            || !TryNumber(rect[2], out var x2) || !TryNumber(rect[3], out var y2))
        {
            throw new PlumePdfException("PLUME6042", "Widget annotation has no usable /Rect; an appearance stream cannot be sized.");
        }

        var width = Math.Abs(x2 - x1);
        var height = Math.Abs(y2 - y1);
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
        {
            throw new PlumePdfException("PLUME6042", $"Widget /Rect resolves to a degenerate {width}x{height} box; an appearance stream cannot be sized.");
        }

        return (width, height);
    }

    private void PaintBackgroundAndBorder(ContentStreamBuilder csb, PdfDictionary widget, double width, double height)
    {
        if (Resolve(widget.TryGetValue(MKName, out var mkValue) ? mkValue : null) is not PdfDictionary mk)
        {
            return;
        }

        if (TryReadColor(mk, BGName, out var bg))
        {
            csb.SaveState();
            ApplyFillColor(csb, bg);
            csb.Rectangle(0, 0, width, height).Fill().RestoreState();
        }

        if (TryReadColor(mk, BCName, out var bc))
        {
            var borderWidth = 1.0;
            if (Resolve(widget.TryGetValue(BSName, out var bsValue) ? bsValue : null) is PdfDictionary bs
                && bs.TryGetValue(WName, out var w) && TryNumber(w, out var declared) && declared >= 0)
            {
                borderWidth = declared;
            }

            if (borderWidth > 0)
            {
                csb.SaveState().SetLineWidth(borderWidth);
                ApplyStrokeColor(csb, bc);
                csb.Rectangle(borderWidth / 2, borderWidth / 2, width - borderWidth, height - borderWidth).Stroke().RestoreState();
            }
        }
    }

    private void GenerateVariableText(
        ContentStreamBuilder csb,
        FieldValue value,
        PdfDictionary widget,
        string defaultAppearance,
        PdfDictionary resources,
        double width,
        double height,
        PdfDictionary streamResources,
        PdfOptions options,
        DiagnosticCollection? diagnostics)
    {
        var text = value.Text ?? string.Empty;
        if (text.Length == 0)
        {
            return; // an empty value paints background/border only — a valid, empty appearance
        }

        var parsed = DefaultAppearanceParser.Parse(defaultAppearance);
        var fontName = parsed.FontResourceName;
        var fontSize = parsed.FontSize;
        if (fontName is null)
        {
            // Real-world forms frequently omit /DA entirely; Acrobat falls back to a /DR
            // font rather than refusing. Mirror that, loudly: first /DR /Font entry,
            // auto-sized, with a diagnostic naming the substitution.
            fontName = FirstFontResourceName(resources);
            fontSize = 0;
            if (fontName is null)
            {
                throw new PlumePdfException("PLUME6043", "The field's effective /DA declares no usable font (no Tf operator) and the AcroForm's /DR has no /Font entries to fall back to; cannot generate a text appearance.");
            }

            diagnostics?.Add(new PdfDiagnostic("PLUME6043", DiagnosticSeverity.Info, $"No effective /DA named a font; fell back to /DR font '/{fontName}' at auto size for the generated appearance."));
        }

        _fontResolver ??= new DocumentFontResolver(_objects, options, diagnostics);
        var font = _fontResolver.Resolve(fontName, resources)
            ?? throw new PlumePdfException("PLUME6043", $"/DA font '/{fontName}' could not be resolved in the AcroForm's /DR (missing, malformed, or a composite font — encode direction for Type0 fonts arrives with complex-script support).");

        if (!font.Encoder.TryEncode(text, out _, out var unencodable))
        {
            throw new PlumePdfException("PLUME6044", $"Character U+{unencodable:X4} in the fill value has no code in /DA font '/{fontName}'; refusing to generate a wrong appearance (use a /DR font covering the text, or the NeedAppearances escape hatch).");
        }

        var quadding = 0;
        if (widget.TryGetValue(AcroFormNames.Q, out var qValue) && qValue is PdfNumber q && q.TryToInt32(out var declaredQ) && declaredQ is >= 0 and <= 2)
        {
            quadding = declaredQ;
        }

        var multiline = widget.TryGetValue(AcroFormNames.Ff, out var ffValue)
            && ffValue is PdfNumber ff && ff.TryToInt32(out var flags) && (flags & MultilineFlagBit) != 0;

        var truncated = EmitText(csb, text, parsed, font, quadding, multiline, width, height, streamResources);
        if (truncated)
        {
            diagnostics?.Add(new PdfDiagnostic("PLUME6046", DiagnosticSeverity.Warning, "Multiline fill value did not fit the widget's rectangle; trailing lines were omitted from the generated appearance (the full value is still in /V)."));
        }
    }

    /// <summary>Width of <paramref name="s"/> at font size 1: its encoded bytes' advances summed in glyph space, over 1000.</summary>
    private static double MeasureAtOne(ResolvedFormFont font, string s)
    {
        if (!font.Encoder.TryEncode(s, out var bytes, out _) || bytes is null)
        {
            return 0;
        }

        var total = 0.0;
        var span = bytes.AsSpan();
        while (!span.IsEmpty)
        {
            font.Metrics.DecodeNext(span, out var consumed, out _, out var advance);
            total += advance;
            span = span[Math.Max(consumed, 1)..];
        }

        return total / 1000.0;
    }

    /// <summary>
    /// The shared text emit: lays <paramref name="text"/> out in a <paramref name="width"/> x
    /// <paramref name="height"/> box and writes the positioned, colored <c>Tj</c> lines plus the
    /// stream's font resource. Returns whether a multiline layout had to omit trailing lines.
    /// </summary>
    private static bool EmitText(
        ContentStreamBuilder csb,
        string text,
        DefaultAppearanceParser.Parsed parsed,
        ResolvedFormFont font,
        int quadding,
        bool multiline,
        double width,
        double height,
        PdfDictionary streamResources,
        double? freeTextBorderWidth = null)
    {
        var (effectiveSize, lines) = VariableTextLayout.Layout(text, s => MeasureAtOne(font, s), width, height, parsed.FontSize, quadding, multiline, out var truncated, freeTextBorderWidth);

        var fontDir = new PdfDictionary();
        fontDir.Set(PdfName.Get(TextFontResource), font.ResourceValue);
        streamResources.Set(FontDirName, fontDir);

        csb.SaveState();
        ApplyColorOperators(csb, parsed.ColorOperators);
        csb.BeginText().SetFont(TextFontResource, effectiveSize);
        double lastX = 0, lastY = 0;
        foreach (var line in lines)
        {
            csb.MoveText(line.X - lastX, line.Y - lastY);
            font.Encoder.TryEncode(line.Text, out var lineBytes, out _);
            csb.ShowText(lineBytes);
            lastX = line.X;
            lastY = line.Y;
        }

        csb.EndText().RestoreState();
        return truncated;
    }

    private void GenerateButtonMark(ContentStreamBuilder csb, PdfDictionary widget, double width, double height, PdfDictionary streamResources, ObjectRegistry registry)
    {
        var isRadio = widget.TryGetValue(AcroFormNames.Ff, out var ffValue)
            && ffValue is PdfNumber ff && ff.TryToInt32(out var flags) && (flags & RadioFlagBit) != 0;

        // ZapfDingbats check (code 0x34, '4') for a checkbox; filled disc (0x6C, 'l') for a
        // radio on-state — the marks every mainstream filler draws. Their AFM widths are 791
        // and 791 units respectively (Adobe Core-14 metrics, already vendored for Standard-14).
        var code = isRadio ? (byte)0x6C : (byte)0x34;
        const double GlyphWidthFraction = 0.791;
        const double CapHeightFraction = 0.7;

        if (_dingbatsFontValue is null)
        {
            var dingbats = new PdfDictionary();
            dingbats.Set(TypeName, PdfName.Get("Font"));
            dingbats.Set(PdfName.Subtype, PdfName.Get("Type1"));
            dingbats.Set(PdfName.Get("BaseFont"), PdfName.Get("ZapfDingbats"));
            var reference = registry.AllocateNumber();
            registry.RegisterNew(reference, dingbats);
            _dingbatsFontValue = new PdfReference(reference);
        }

        var fontDir = new PdfDictionary();
        fontDir.Set(PdfName.Get(DingbatsResource), _dingbatsFontValue);
        streamResources.Set(FontDirName, fontDir);

        var size = Math.Min(width, height) * 0.8;
        var x = (width - (size * GlyphWidthFraction)) / 2;
        var y = (height - (size * CapHeightFraction)) / 2;

        csb.SaveState().SetFillGray(0)
            .BeginText().SetFont(DingbatsResource, size).MoveText(x, y);
        csb.ShowText([code]);
        csb.EndText().RestoreState();
    }

    /// <summary>The most decoded <c>/Contents</c> characters a synthesized FreeText appearance will lay out.</summary>
    internal const int MaxFreeTextContentsLength = 32768;

    private const double DefaultBorderWidth = 1.0;
    private const double DefaultFreeTextSize = 12.0;

    /// <summary>
    /// Builds a normal appearance for a <c>/FreeText</c> annotation from its own entries —
    /// <c>/Rect</c>, <c>/C</c> (background), <c>/BS</c> (border width), <c>/Q</c>, <c>/DA</c> and
    /// <c>/Contents</c> — without registering anything anywhere: the returned form XObject stream
    /// carries inline <c>/Resources</c>, and its font is either the AcroForm <c>/DR</c> entry the
    /// annotation's own <c>/DA</c> names (shared by reference, when it can encode the text) or an
    /// inline Standard-14 dictionary with <c>/WinAnsiEncoding</c>. It never throws for a
    /// document-shaped problem: it returns <see langword="null"/> and a
    /// <paramref name="declineReason"/> instead.
    /// </summary>
    /// <remarks>
    /// Layout is single-line when the text has no line break and either the <c>/DA</c> size is 0
    /// (auto-size) or the text measured at that size fits inside the box minus its padding; any
    /// other text is word-wrapped at the <c>/DA</c> size (12 when the size is 0). A single word
    /// wider than the box is not broken: it overflows and the appearance's <c>/BBox</c> clips it.
    /// </remarks>
    /// <param name="annotation">The annotation dictionary.</param>
    /// <param name="drResources">The AcroForm's resolved <c>/DR</c> resource dictionary, or <see langword="null"/> when the document has none.</param>
    /// <param name="options">Supplies the generated-appearance size cap and the filter registry fonts decode through.</param>
    /// <param name="diagnostics">Receives a warning when trailing lines had to be omitted.</param>
    /// <param name="declineReason">Why no appearance was produced; <see langword="null"/> when one was.</param>
    internal PdfStream? GenerateFreeTextAppearance(PdfDictionary annotation, PdfDictionary? drResources, PdfOptions options, DiagnosticCollection? diagnostics, out string? declineReason)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        ArgumentNullException.ThrowIfNull(options);
        declineReason = null;

        if (!TryReadFreeTextRect(annotation, out var width, out var height))
        {
            declineReason = "no usable /Rect";
            return null;
        }

        var csb = new ContentStreamBuilder();
        var streamResources = new PdfDictionary();
        var parsed = ReadFreeTextDefaultAppearance(annotation);

        if (TryReadNumberArray(Resolve(annotation.TryGetValue(CName, out var cValue) ? cValue : null), out var background)
            && background.Length is 1 or 3 or 4)
        {
            csb.SaveState();
            ApplyFillColor(csb, background);
            csb.Rectangle(0, 0, width, height).Fill().RestoreState();
        }

        var borderWidth = DefaultBorderWidth;
        if (Resolve(annotation.TryGetValue(BSName, out var bsValue) ? bsValue : null) is PdfDictionary bs
            && Resolve(bs.TryGetValue(WName, out var wValue) ? wValue : null) is PdfNumber declared
            && double.IsFinite(declared.Value))
        {
            borderWidth = declared.Value;
        }

        if (borderWidth > 0)
        {
            csb.SaveState().SetLineWidth(borderWidth);
            ApplyColorOperators(csb, parsed.ColorOperators, stroke: true);
            csb.Rectangle(borderWidth / 2, borderWidth / 2, Math.Max(width - borderWidth, 0), Math.Max(height - borderWidth, 0)).Stroke().RestoreState();
        }

        var text = Resolve(annotation.TryGetValue(AcroFormNames.Contents, out var contentsValue) ? contentsValue : null) is PdfString contents
            ? contents.GetText()
            : string.Empty;
        if (text.Length > MaxFreeTextContentsLength)
        {
            declineReason = $"/Contents longer than {MaxFreeTextContentsLength} characters";
            return null;
        }

        text = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\t', ' ');

        if (text.Length > 0)
        {
            var font = ResolveFreeTextFont(parsed.FontResourceName, drResources, text, options, diagnostics, out var fontDisplayName, out var unencodable);
            if (font is null)
            {
                declineReason = $"character U+{unencodable:X4} has no code in font '{fontDisplayName}'";
                return null;
            }

            var quadding = 0;
            if (Resolve(annotation.TryGetValue(AcroFormNames.Q, out var qValue) ? qValue : null) is PdfNumber q && q.TryToInt32(out var declaredQ) && declaredQ is >= 0 and <= 2)
            {
                quadding = declaredQ;
            }

            var available = Math.Max(width - (2 * VariableTextLayout.Inset), 1);
            var multiline = text.Contains('\n')
                || (parsed.FontSize > 0 && MeasureAtOne(font, text) * parsed.FontSize > available);

            var truncated = EmitText(csb, text, parsed, font, quadding, multiline, width, height, streamResources, freeTextBorderWidth: Math.Max(borderWidth, 0));
            if (truncated)
            {
                diagnostics?.Add(new PdfDiagnostic("PLUME6046", DiagnosticSeverity.Warning, "FreeText annotation /Contents did not fit the annotation's rectangle; trailing lines were omitted from the synthesized appearance (the full text is still in /Contents)."));
            }
        }

        var operators = csb.Build();
        if (text.Length > 0)
        {
            // The painter does not clip an annotation appearance to its /BBox, so text that overflows
            // (a single word wider than the box is never broken) is cut off by an explicit clip.
            var open = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"q 0 0 {width:0.####} {height:0.####} re W n\n"));
            var close = "Q\n"u8;
            var wrapped = new byte[open.Length + operators.Length + close.Length];
            open.CopyTo(wrapped, 0);
            operators.CopyTo(wrapped, open.Length);
            close.CopyTo(wrapped.AsSpan(open.Length + operators.Length));
            operators = wrapped;
        }

        if (operators.Length > options.MaxGeneratedAppearanceBytes)
        {
            declineReason = "generated appearance exceeds MaxGeneratedAppearanceBytes";
            return null;
        }

        return BuildFormStream(operators, width, height, streamResources);
    }

    // A /DA that names no font (absent or unparseable) leaves the size at the reference renderers'
    // 12pt; a /DA that does name one keeps its own size, where 0 means auto-size.
    private DefaultAppearanceParser.Parsed ReadFreeTextDefaultAppearance(PdfDictionary annotation)
    {
        var parsed = Resolve(annotation.TryGetValue(AcroFormNames.DA, out var daValue) ? daValue : null) is PdfString da
            ? DefaultAppearanceParser.Parse(da.GetText())
            : DefaultAppearanceParser.Parse(string.Empty);
        return parsed.FontResourceName is null ? parsed with { FontSize = DefaultFreeTextSize } : parsed;
    }

    /// <summary>
    /// Picks the font for FreeText: the <c>/DR</c> entry the <c>/DA</c> names when it resolves and
    /// can encode every line of <paramref name="text"/>, else an inline Standard-14 font (chosen
    /// by the resource name) in WinAnsi. Returns <see langword="null"/> with the first character
    /// that cannot be encoded when neither can.
    /// </summary>
    private ResolvedFormFont? ResolveFreeTextFont(string? fontName, PdfDictionary? drResources, string text, PdfOptions options, DiagnosticCollection? diagnostics, out string displayName, out int unencodable)
    {
        unencodable = 0;
        displayName = fontName ?? "Helvetica";

        if (fontName is not null && drResources is not null)
        {
            var fromResources = new DocumentFontResolver(_objects, options, diagnostics).Resolve(fontName, drResources);
            if (fromResources is not null && TryEncodeLines(fromResources, text, out _))
            {
                return fromResources;
            }
        }

        var baseFont = fontName switch
        {
            not null when fontName.StartsWith("Cour", StringComparison.Ordinal) => "Courier",
            not null when fontName.StartsWith("TiRo", StringComparison.Ordinal) || fontName.StartsWith("Times", StringComparison.Ordinal) => "Times-Roman",
            _ => "Helvetica",
        };
        displayName = baseFont;

        var inline = new PdfDictionary();
        inline.Set(TypeName, FontDirName);
        inline.Set(PdfName.Subtype, PdfName.Get("Type1"));
        inline.Set(PdfName.Get("BaseFont"), PdfName.Get(baseFont));
        inline.Set(PdfName.Get("Encoding"), PdfName.Get("WinAnsiEncoding"));
        var fonts = new PdfDictionary();
        fonts.Set(PdfName.Get(TextFontResource), inline);
        var synthetic = new PdfDictionary();
        synthetic.Set(FontDirName, fonts);

        var fallback = new DocumentFontResolver(_objects, options, null).Resolve(TextFontResource, synthetic);
        if (fallback is null || !TryEncodeLines(fallback, text, out unencodable))
        {
            return null;
        }

        return fallback;
    }

    // Every line must encode on its own (a line break has no code in any font); C0 controls other
    // than the line break are refused rather than drawn as whatever glyph a code happens to hold.
    private static bool TryEncodeLines(ResolvedFormFont font, string text, out int unencodable)
    {
        unencodable = 0;
        foreach (var c in text)
        {
            if (c < 0x20 && c != '\n')
            {
                unencodable = c;
                return false;
            }
        }

        foreach (var line in text.Split('\n'))
        {
            if (!font.Encoder.TryEncode(line, out _, out var bad))
            {
                unencodable = bad;
                return false;
            }
        }

        return true;
    }

    private bool TryReadFreeTextRect(PdfDictionary annotation, out double width, out double height)
    {
        width = height = 0;
        if (Resolve(annotation.TryGetValue(AcroFormNames.Rect, out var rectValue) ? rectValue : null) is not PdfArray rect
            || rect.Count < 4)
        {
            return false;
        }

        var v = new double[4];
        for (var i = 0; i < 4; i++)
        {
            if (!TryNumber(Resolve(rect[i]), out v[i]))
            {
                return false;
            }
        }

        width = Math.Abs(v[2] - v[0]);
        height = Math.Abs(v[3] - v[1]);
        return double.IsFinite(width) && double.IsFinite(height) && width > 0 && height > 0;
    }

    private bool TryReadNumberArray(PdfObject? value, out double[] numbers)
    {
        numbers = [];
        if (value is not PdfArray array)
        {
            return false;
        }

        var result = new double[array.Count];
        for (var i = 0; i < array.Count; i++)
        {
            if (!TryNumber(Resolve(array[i]), out result[i]))
            {
                return false;
            }
        }

        numbers = result;
        return true;
    }

    private string? FirstFontResourceName(PdfDictionary resources)
    {
        if (Resolve(resources.TryGetValue(FontDirName, out var fonts) ? fonts : null) is not PdfDictionary fontDir)
        {
            return null;
        }

        foreach (var key in fontDir.Keys)
        {
            return key.Value;
        }

        return null;
    }

    private static void ApplyColorOperators(ContentStreamBuilder csb, string colorOperators, bool stroke = false)
    {
        var parts = colorOperators.Split(' ');
        var values = new double[parts.Length - 1];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = double.Parse(parts[i], CultureInfo.InvariantCulture);
        }

        switch (parts[^1])
        {
            case "g" when values.Length == 1:
                if (stroke) { csb.SetStrokeGray(values[0]); } else { csb.SetFillGray(values[0]); }
                break;
            case "rg" when values.Length == 3:
                if (stroke) { csb.SetStrokeRgb(values[0], values[1], values[2]); } else { csb.SetFillRgb(values[0], values[1], values[2]); }
                break;
            default:
                // /DA CMYK (k) has no ContentStreamBuilder op yet; approximate via RGB.
                if (values.Length == 4)
                {
                    var (r, g, b) = ((1 - values[0]) * (1 - values[3]), (1 - values[1]) * (1 - values[3]), (1 - values[2]) * (1 - values[3]));
                    if (stroke) { csb.SetStrokeRgb(r, g, b); } else { csb.SetFillRgb(r, g, b); }
                }
                else if (stroke)
                {
                    csb.SetStrokeGray(0);
                }
                else
                {
                    csb.SetFillGray(0);
                }

                break;
        }
    }

    private void ApplyFillColor(ContentStreamBuilder csb, double[] components)
    {
        switch (components.Length)
        {
            case 1: csb.SetFillGray(components[0]); break;
            case 3: csb.SetFillRgb(components[0], components[1], components[2]); break;
            case 4: csb.SetFillRgb((1 - components[0]) * (1 - components[3]), (1 - components[1]) * (1 - components[3]), (1 - components[2]) * (1 - components[3])); break;
            default: csb.SetFillGray(1); break;
        }
    }

    private void ApplyStrokeColor(ContentStreamBuilder csb, double[] components)
    {
        switch (components.Length)
        {
            case 1: csb.SetStrokeGray(components[0]); break;
            case 3: csb.SetStrokeRgb(components[0], components[1], components[2]); break;
            case 4: csb.SetStrokeRgb((1 - components[0]) * (1 - components[3]), (1 - components[1]) * (1 - components[3]), (1 - components[2]) * (1 - components[3])); break;
            default: csb.SetStrokeGray(0); break;
        }
    }

    private bool TryReadColor(PdfDictionary mk, PdfName key, out double[] components)
    {
        components = [];
        if (Resolve(mk.TryGetValue(key, out var value) ? value : null) is not PdfArray array || array.Count is 0 or > 4)
        {
            return false;
        }

        var result = new double[array.Count];
        for (var i = 0; i < array.Count; i++)
        {
            if (!TryNumber(array[i], out result[i]))
            {
                return false;
            }
        }

        components = result;
        return true;
    }

    private static bool TryNumber(PdfObject? value, out double result)
    {
        result = 0;
        if (value is not PdfNumber number || !double.IsFinite(number.Value))
        {
            return false;
        }

        result = number.Value;
        return true;
    }

    private PdfObject? Resolve(PdfObject? value) =>
        value is PdfReference reference ? _objects.Resolve(reference.Target) : value;
}
