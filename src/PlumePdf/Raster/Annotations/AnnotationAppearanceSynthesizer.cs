using PlumePdf.Objects;

namespace PlumePdf.Raster.Annotations;

/// <summary>
/// The seam through which a non-widget annotation with no usable <c>/AP</c> normal appearance
/// can be given one in memory at render time. <see cref="AnnotationReader"/> offers every such
/// annotation, whatever its <c>/Subtype</c>, to an injected <see cref="Resolver"/>; the resolver
/// decides which subtypes it answers for.
/// </summary>
/// <remarks>
/// <para>
/// The rasterizer paints appearance streams only. Building one from an annotation's own entries
/// needs text layout and font encoding, which live in <c>PlumePdf.Documents</c> — a layer above
/// <c>PlumePdf.Raster</c> — so the capability is injected, exactly as
/// <see cref="WidgetAppearanceSynthesizer.Resolver"/> and
/// <see cref="RasterInterpreter.ImageResolver"/> are.
/// </para>
/// <para>
/// An implementation must leave the opened document untouched: anything it allocates goes
/// through a scratch registry (<c>Raster.ScratchObjectRegistry.CreateFor</c>), never the
/// document's own. The returned stream is painted against the document's real registry, so
/// everything it references — fonts in its <c>/Resources</c> above all — must either be a direct
/// (inline) object or already exist in the document; a reference to a scratch-allocated object
/// does not resolve at paint time (the widget seam differs: it hands its scratch registry back
/// to paint through). It must not throw for a document-shaped failure; it declines
/// instead.
/// </para>
/// </remarks>
internal static class AnnotationAppearanceSynthesizer
{
    /// <summary>
    /// Supplies a normal appearance for <paramref name="annotation"/> as a ready-to-interpret
    /// form XObject stream, or declines. Three outcomes:
    /// a stream — it is painted;
    /// <see langword="null"/> with <paramref name="declineReason"/> <see langword="null"/> — no
    /// appearance is synthesized for this annotation subtype;
    /// <see langword="null"/> with a reason — synthesis was attempted and could not produce an
    /// appearance, and the reason is reported in the <c>PLUME7732</c> diagnostic.
    /// </summary>
    /// <param name="annotation">The annotation dictionary, already resolved.</param>
    /// <param name="diagnostics">Where the implementation records a recoverable deviation of a synthesized appearance (not the skip itself — <see cref="AnnotationReader"/> records that).</param>
    /// <param name="declineReason">Why an attempted synthesis produced nothing; <see langword="null"/> otherwise.</param>
    public delegate PdfStream? Resolver(PdfDictionary annotation, DiagnosticCollection? diagnostics, out string? declineReason);
}
