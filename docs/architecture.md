# PlumePDF Architecture Blueprint

This document describes the internal architecture; the public surface is documented in
`docs/spec.md`.

## Layers

One *runtime* assembly (`PlumePdf.dll`), one NuGet package — the package additionally carries a
build-time-only Roslyn analyzer assembly under `analyzers/dotnet/cs/`; the
analyzer never loads into a consuming application's process. Layering is enforced by
namespace-dependency architecture tests in CI — a lower layer never references a higher one:

```
8  PlumePdf            static Pdf task verbs (thin, built on 6/7)
7  PlumePdf.Layout     Manuscript element tree, layout engine, Compose veneer
6  PlumePdf.Documents  PdfDocument hub: pages, forms, extraction, stamping
5  PlumePdf.Raster     page rasterizer: display list, scan converter, glyph/shading paint
4  PlumePdf.Content    content-stream operators, graphics state, text runs
3  PlumePdf.Fonts      SFNT/OpenType parsing, embedding, subsetting, shaping; render-path outline interpreters (TrueType glyf, bare CFF by name or CID, Type 1) and the bundled substitute-font store (12 Liberation TrueType + 2 Foxit CFF faces, two generated manifests)
2  PlumePdf.Objects    object model, tokenizer, parser, xref, writer
1  PlumePdf.Filters    filter registry + codecs (public extension seam)
0  PlumePdf.IO         byte sources (mmap/stream), pooling, scanning primitives
```

Filters sits **below** Objects: cross-reference streams and object streams (`/ObjStm`)
are themselves Flate-compressed, so the Objects layer cannot parse them without Filters already
being available underneath it — the reverse order is unimplementable, not just undesirable.

**Fonts sits above Objects and below Content:** a subsetted font's `/FontFile2` stream
needs Flate encode (Filters) before it becomes a PDF object, so Fonts depends on Objects/Filters;
both Content (glyph IDs in `TJ` operators) and Layout (glyph metrics for measurement) consume
Fonts' output, so Fonts sits strictly beneath both.

**Raster sits above Content and below Documents (Phase 8):** the rasterizer's display-list
builder reuses the existing `Content.ContentStreamReader` operator stream rather than
re-tokenizing it, so Raster depends on
Content (and, transitively, Fonts/Filters/Objects for glyph outlines and image/shading data); the
`doc.Pages[i].Rasterize`/`Pdf.Rasterize` verbs are thin wrappers a Documents-layer/root-namespace
caller invokes, so nothing in Documents or above may be a dependency Raster itself needs — Raster
sits strictly beneath Documents, mechanically identical to the Fonts insertion above.

**Namespace policy:** every *public* type — the whole `doc.Objects` object-model surface
(`PdfObject` and its subtypes, `IndirectReference`, `ObjectRegistry`), `PdfOptions`,
`PdfDiagnostic`/`DiagnosticCollection`, `PdfFilterRegistry`/`IPdfFilter`, `PdfFont`,
`PdfRasterizeOptions`/`RasterColor` (Phase 8), and the hub types (`PdfDocument`,
`Manuscript`, `Pdf`, `PdfPage`, `PageCollection`, `SplitResult`) — lives in the root `PlumePdf`
namespace, regardless of which layer's folder its source file sits in. The eight layer namespaces
above (`PlumePdf.IO` … `PlumePdf.Layout`) hold internals only: tokenizer, parser, cross-reference
reader, filter codecs, font parsers/subsetters/shapers, content-stream operators, the rasterizer's
display list/scan converter, and the rest of each layer's implementation, all `internal`.
**Two deliberate exceptions** (Phase 2): the element vocabulary lives in `PlumePdf.Elements`
(`Element`, `Section`, `Text`, `Row`, `Column`, `Table`, `Image`, `PageBreak`, `Watermark`,
`Stamp`) and the Compose descriptors in `PlumePdf.Compose` — both public. Their names are
deliberately generic (a root-namespace `Text` or `Image` would collide with BCL and consumer
types and pollute the hub's IntelliSense), they are consumed through `Manuscript`/`Compose`
rather than discovered as entry points, and the ratified element-tree prototype already
used them via a namespace import. Both namespaces sit in the layering test's order (Elements
between Documents and Layout — pure data, no dependency on either direction's internals;
Compose above Layout as the veneer) so the dependency rules cover them.
A type's *folder* reflects which layer owns and maintains it; its *namespace* reflects whether it
is part of the public contract. This is why a plain `"PlumePdf"` namespace-prefix layering rule is
unusable — it would match every public type in the codebase — and why
`tests/PlumePdf.ArchitectureTests/LayeringTests.cs` also carries an enumerated façade rule naming
the specific higher-layer hub types (`PdfDocument`, `PdfPage`, `PageCollection`, `Manuscript`,
`Pdf`, `SplitResult`, `PdfFont`) that no lower internal layer namespace may depend on, alongside
the namespace-to-namespace rule above.

Cross-cutting internal services with seams: **Crypto** (encryption handlers, signing) is real
from Phase 1 for encryption (an internal `ISecurityHandler` seam) and from Phase 5 for signing —
CMS/byte-range/DER core lives in `PlumePdf.Objects.Signing`, sign/verify/DSS orchestration in
`PlumePdf.Documents.Signing`, and the external-signer/timestamp/revocation seams
(`IPdfSigner`, `ITimestampAuthority`, `IRevocationFetcher`) are public, root-namespace, top-level
types — genuinely cross-cutting contracts any layer may implement or consume, the same
"shared contract every layer legitimately depends on" treatment `PdfOptions`/`PdfFilterRegistry`
already get, so they are not enumerated in `LayeringTests.FacadeTypes`. **Fonts** (parsing,
embedding, subsetting, shaping) is real from Phase 2 — its own layer (above), with the internal
`IFontMetrics`/`ILineShaper` seams and the public `PdfFont` facade; the
extension seam (a third party plugging in their own font source) stays internal until a
1.x backlog item makes it public. The **filter registry is public in v1** — it is the
seam where a community codec can plug into a filter PlumePDF doesn't ship itself; Phase 2 adds a
parallel public *encode*-side seam, `IPdfEncodingFilter`, leaving the existing decode-only
`IPdfFilter` unbroken. CCITT and JBIG2 were community-seam examples through Phase 6;
from Phase 7 they are PlumePDF's own in-house managed codecs, registered by default.
**`JPXDecode` (JPEG
2000) followed the same path**: charted as the seam's standing example, and — unlike
CCITT/JBIG2/DCT — deferred longest (patent/complexity),
it is now a fourth in-house managed codec — an internal, dependency-free
JPEG 2000 Part 1 decoder (`Filters/Jpx`, layer index 1, the JBIG2 shape) registered by default
on `PdfFilterRegistry.Default`. The seam itself does not
retire — it still exists for a vendor filter PlumePDF has never heard of at all, and a caller can
still register their own decoder over any of the four in-house codecs (JBIG2, CCITT, DCT, JPX
included) to override PlumePDF's default. Phase 7
also adds a second, PDF-free imaging facade sitting in the Filters layer itself
(`PlumePdf.RasterImage`, folder `src/PlumePdf/Filters/`, layer index 1) — it decodes/encodes
PNG/JPEG/TIFF bytes independent of any `PdfDocument`, which is exactly why it lives at the
Filters layer rather than the Documents layer alongside `ExtractedImage`.

## Reading pipeline

- **Byte source:** a path opens a `MemoryMappedFile`; a `Stream` uses buffered random access behind the same internal abstraction. Scratch buffers come from `ArrayPool<T>`; delimiter/whitespace scanning uses `SearchValues<byte>`.
- **Tokenizer:** a forward-only, allocation-free `ref struct` reader modeled on `Utf8JsonReader` (resumable via consumed-count + value-type state).
- **Object access is lazy:** opening a file parses only header, trailer, and cross-reference data. Indirect objects resolve on first access and cache — except that a full-rewrite `Save` walks a stream nothing else has resolved by its dictionary alone, then reads it for its one write and lets it go, so saving holds one stream payload at a time rather than the document; and the read verbs (`ImageExtractor.Extract`, `TextExtractor.Extract` and `PageRasterAdapter.RasterizePageFrame`, behind `PdfPage.ExtractImages`/`ExtractText`/`Rasterize` and `Pdf.Rasterize`) each open a `StreamReadScope` (an `AsyncLocal`, so concurrent calls each have their own), under which a stream the document hasn't cached is parsed into the scope — one instance per call, so identity-keyed per-call caches such as `ImageXObjectResolver`'s still hit — and released when the call returns, while non-stream objects and already-cached streams (a caller's, edits included) behave as before (#42); object streams and cross-reference streams are handled uniformly with classic tables (hybrid files included).
- **Recovery ladder** (lenient by default): well-formed xref → repairable deviations (logged) → full brute-force object scan when cross-reference data is corrupt or missing. Every deviation and repair is recorded in `doc.Diagnostics`; an exception is thrown only when recovery is impossible. `PdfOptions.Strict` turns deviations into failures for validator/compliance scenarios.

## Writing pipeline

- **Incremental update is the default save path for opened documents** (`SaveIncremental`): append changed objects + new cross-reference section, preserving prior revisions (required for signed files). `Save` performs a full rewrite (garbage-collects unreferenced objects, renumbers). The one carve-out is redaction: a redaction-dirty document is full-rewrite-only — `SaveIncremental` refuses with `PLUME5016`, since preserved prior revisions would keep the redacted bytes recoverable. `document.Pages.RemoveAt` is a second, deliberately different case: `SaveIncremental` appends onto a copy of the document's original bytes, so a removed page's bytes stay recoverable in the saved file — this is not refused, because it is how a page is dropped from a signed PDF without invalidating the signature. A caller who needs the removed page gone must use `Save` (see the removed-page barrier below) or `Pdf.Redact` for content that must be unrecoverable.
- **The removed-page barrier:** on a full-rewrite `Save` (plain, `Optimize`, `Linearize`), `PdfDocument.Save` hands the writers an exclusion set: the pages removed since open, every original page-tree node (the writers always replace the tree with a fresh flat `/Pages` node), and what belonged only to the removed pages — their annotations, form widgets placed on them, fields left with no widget, and structure elements whose content was all on them. The writers never follow a reference into the set and write `null` in its place, so nothing that still references a removed page can bring it (or, through its `/Parent`, the rest of the original tree) back. Then a save-time clean-up (`Documents/PageRemoval`, one pass per structure: annotations, form, outlines, named destinations, open action, structure tree) rewrites what pointed at a removed page as copies handed to the writers — the open document is never modified — and `PLUME5021` records what it left out. `SaveIncremental` appends to the original bytes and keeps them.
- The writer streams: source bytes copy through to the output without materializing the whole
  document. **No whole-document *byte* buffer, ever.** Composing
  (`Manuscript.Render`) builds the composed document's in-memory *object graph* (via
  `PdfDocument.CreateSynthetic`) before any bytes are written — that is not a violation of this
  promise: an object graph is not a byte buffer, and each page's content stream is individually
  encoded, not concatenated into one blob. A fused streaming `Render(Stream)`/`RenderTo(Stream)`
  that avoids the object-graph materialization too is deferred to the 1.x backlog, added only if
  real demand appears. Linearization reads
  this promise the same narrow way: its two-pass save stages through the writer's existing
  on-disk temp file — never a whole-document *in-memory* buffer — to back-patch the hint tables.

**Compression: a planning pass, then a full rewrite with a write-time transform.**
`Pdf.Compress` (`Documents/Compression`) is a full-rewrite `Save` with three additions, built
so memory follows the largest image rather than the file:

- **Planning pass.** Before anything is written, a placement scan walks every retained page's
  content (Form XObjects, annotation appearances, soft-mask groups, tiling patterns and Type 3
  glyphs included) tracking the CTM at each image, to measure each image's effective DPI per
  axis at its largest placement; a classifier assigns each image an action or a skip reason; and
  a deduplicator finds byte-identical streams — equal dictionaries once `/Length` is set
  aside and references are read as their canonical numbers, and raw payloads of the same length
  and SHA-256, hashed only within a bucket of equal dictionaries and declared lengths and
  repeated to a fixpoint so parents of merged children merge too. Metadata, cross-reference,
  object and external-file streams and Form XObjects are never merged. It reads only stream dictionaries and one-shot, uncached payloads, so the open
  document's object cache does not grow with image data; the plan holds object numbers and
  sizes, never pixels. A page walk that is cut short (`PLUME6025`, `PLUME7010`, or a content
  stream it can't decode) marks the images it reaches unmeasured rather than guessing.
- **Write-time stream transform.** The full-rewrite writer takes an internal
  `IStreamWriteTransform` (in `Objects/Writing`, with no Documents types), consulted at the one
  point a stream's value is chosen for writing, after any caller or page-removal override and
  never for an excluded object, on both the classic and the `Optimize` body paths. Compress's
  transform decodes, resamples and encodes one planned image, or Flates one unfiltered stream,
  and the writer writes the result and drops it. A replacement may reference only what the
  original did (an internal `PLUME5010` invariant otherwise), and the never-larger rule falls
  back to the original stream. The linearized writer takes no hooks, so Compress refuses
  `Linearize` up front (`PLUME5018`).
- **Duplicate alias map.** The writer also takes a map from a duplicate stream's original
  number to the canonical copy written in its place; it is applied wherever references are
  numbered and translated, so a duplicate is never numbered, walked or written. The writer
  refuses (`PLUME5010`) an alias it can't honour: a self-alias, a duplicate that is the catalog,
  a retained page or an overridden object, or a canonical that is excluded, itself aliased or
  overridden.

Signatures are stripped before planning when the caller allows it (the same stripper `Redact`
uses); every refusal comes before planning. The save has two targets over one core. The
full-rewrite save's stream-target core runs every refusal, the effective options, the
removed-page clean-up and the signature scan, then writes through an internal counting
wrapper (`CountingWriteStream`, `Objects/Writing`, the same type the linearizer measures
with), so the writers' offsets are relative to where writing began: any writable stream
works, seekable or not, already positioned or not. The path target wraps that core in the
ordinary temp-file-then-move `Save`, so a path output is atomic — a failure or cancellation
leaves no partial file. `Pdf.Compress(Stream, Stream)` writes the core straight to the
caller's stream, which can't be atomic: refusals still come before the first byte, but a
failure while writing leaves a partial output for the caller to discard. A seekable input
stream opens in place (`PdfDocument.Open(Stream)`); a non-seekable one is spooled to a
temporary file first, deleted when the call ends, and opened like a path. For the same input
and options, under `Deterministic`, the two targets write the same bytes.

`Pdf.EstimateCompression` (`CompressionEngine.Estimate`, `CompressionEstimator`) is the dry run
over the same pieces: the same refusals, effective options, signature stripping (on its own
opened document only) and planning pass, then, instead of the save, a sampling step that hands
at most 16 planned images — three per group of (encoding read, planned action, soft mask),
groups dealt one sample each in turn, largest first — to the write-time transform itself, one
at a time and read without caching, keeping only each one's small written-image record. Every
other image's size is extrapolated from its group's bytes per planned pixel. With the lossless
levers on, it also walks the graph the writer's discovery would (from `/Root` and `/Info`,
dictionaries only, through canonical copies, with the writer's own `FindReferences`), keeps the
non-image streams the lossless lever's own `IsFlateCandidate` rule admits, trial-Flates the
largest that fit a 32-stream / 32 MiB budget through the same transform, and extrapolates the
rest by the samples' ratio. A sample kept under the never-larger rule contributes its trial
encoding's size (carried as `WrittenImage.TrialBytes`) to its group's ratio. The output size is
then measured, not summed: `PdfDocument.SaveWithWriteHooks` runs with the effective options and
the plan's aliases into a `CountingWriteStream`, with `StandInWriteTransform` as the transform.
It implements `IUnreadStreamWriteTransform`, the writer seam that replaces a stream from the
dictionary discovery already read, so no payload is parsed: a sampled image stands in with the
dictionary its trial write produced (`WrittenImage.WrittenDictionary`), an unsampled one with the
dictionary Compress's branch for it would write (`ImageReencoder.Rewrite`, baking `/Decode` by
`WouldBakeDecode`, or `CompressionWriteTransform.FlatedDictionary`), a stream the Flate lever
would compress at its Flated size with `FlatedDictionary`, any other at its own length. A
stand-in is an internal length-only `PdfStream` (`PdfStream.StandIn`), which `ObjectSerializer` writes as zeros from
a fixed 64 KB buffer, so measuring holds no payload-sized memory. What a rewrite drops (unreached
objects, superseded revisions), object-stream packing or unpacking, and the cross-reference
section are therefore the writer's own, exactly, and the save's late `PLUME2060` under `Strict`
comes through as Compress's does. The report is built by the same decision and summary code
Compress's result is, so the two can't drift apart.

**Mutation and the dirty-object set (Phase 4):**
`ObjectRegistry` (`doc.Objects`) gains a general-purpose `MarkDirty(reference)` (for a
`PdfDictionary`/`PdfArray`/`PdfStream` already mutated in place — these containers were always
mutable) and `Allocate(value)` (for a brand-new indirect object, honouring
the cross-reference free list before minting a fresh number). Both writers (`IncrementalUpdateWriter`,
`FullRewriteWriter`) derive their "what changed" set from this registry-owned collection instead
of a single-purpose flag, closing a real silent-data-loss gap the flag-only design had: mutating
an already-open document's object graph through `doc.Objects` and calling `SaveIncremental`
previously produced a byte-identical file with the mutation silently dropped, because the writer
had no general signal that anything had changed. Allocation order is stable under
`PdfOptions.Deterministic`. This is the machinery Phase 4's forms mutation surface, `Pdf.Merge`'s
`/AcroForm` fix, and opened-document stamping all share — built generally once rather than
forms-scoped now and widened twice more later. The v1.0 opened-document-stamping commitment
(deferred from Phase 2) shipped in Phase 6: `PdfDocument.Stamp`/`Pdf.Stamp`
append a per-page stamp content stream — wrapping the original content in `q`/`Q`, never
rewriting existing bytes — so it is purely additive and works through `SaveIncremental`, the
signature-preserving path (unlike redaction, which is forced through the full rewrite).

**The same narrow reading applies read-side, to extraction (Phase 3):** `page.ExtractText()`/`page.ExtractImages()`
materialize exactly one page's result at a time — never more than one page's letters/words/lines
or images simultaneously. `Pdf.ExtractText(path)`, the flattened-string convenience door,
streams page-by-page into a pooled builder rather than holding every page's letter graph at
once; its XML docs state plainly that the *returned string* is unavoidably whole-document — that
materialization is the documented cost of the convenience API, not a hidden violation of this
promise.

## Raster pipeline

`Rasterizer.Rasterize` runs two phases with a hard rule about which per-call knob belongs to
which one:
**build-time** inputs (`PrintIntent`, optional-content `/OCProperties` resolution) are consumed
once while `RasterInterpreter.BuildDisplayList` walks the content stream and decide what enters
the display list at all — they never reach a paint call. **Paint-time** inputs govern how
something already in the display list is drawn, and live on one internal
`readonly record struct RasterPaintContext(ImageResamplingMode Resampling, bool AntiAlias)`,
built once per call in `Documents.PageRasterAdapter` from the validated
`PdfRasterizeOptions` and threaded explicitly through every paint entry point — `Paint`/
`PaintObject` and its transparency-group/tiling-pattern/soft-mask recursions,
`PaintPathObject`/`PaintTextObject`, `ImagePainter.Paint`, `GlyphRasterizer.Paint`,
`ScanlineRasterizer.Sweep`, and `AnnotationReader.RenderAnnotations`. There is no ambient
default read mid-paint: a Cecil architecture test (`RasterPaintContextWiringTests`) bans a
flag-less `Sweep`/`Paint` overload and bans any `PlumePdf.Raster` method other than the
adapter from calling `RasterPaintContext.Default`, so a knob added to the struct is
mechanically guaranteed to reach every painter rather than silently defaulting on a call site
someone forgot. The next per-call render knob follows the same test either way: paint-time →
add a field to `RasterPaintContext`; build-time → a `BuildDisplayList` parameter.

Two paint-time seams currently read the context. `ImagePainter.Decide(context, image)` picks a
per-axis filter from the placement's real sampling footprint (`ImageResamplingMode.Auto` follows
PDFium parity — footprint box when minifying, 2-tap bilinear when magnifying below an
8×-source-area cut-off or when `/Interpolate true` is set, nearest beyond); `Paint` executes that
same decision and hands the modes to `TryFootprint`, the single per-axis footprint resolver both
the axis-aligned and general paint paths share.
`ScanlineRasterizer.Sweep`'s `antiAlias` flag thresholds fill/stroke/glyph coverage at 50 %
instead of anti-aliasing it. `ClipRegionResolver` is the one documented exemption: it takes no
flag and always anti-aliases clip-region coverage (PDFium parity where it is measurable), so no
cache-key change was needed there for correctness — the per-call invariant that would have
made one necessary holds anyway: `RasterGraphicsState`'s `ClipPath` (which owns the memoized
`ClipChainCoverage`) is constructed only while `BuildDisplayList` runs, and each `Rasterize`
call builds its own display list from scratch, so no `ClipPath` — and no clip coverage cache —
is ever shared across two calls, whatever their options.

## Network I/O (Phase 5)

Offline by default: no code under `src/` opens a socket unless the caller explicitly supplies a
timestamp/revocation client or endpoint configuration — RFC 3161 timestamping and OCSP/CRL fetching for LTV are the first genuinely IO-bound,
network-dependent surface this codebase ships. `src/PlumePdf/IO/Http/` holds the default,
opt-in-only `HttpClient`-backed implementations (`HttpTimestampAuthority`,
`HttpRevocationFetcher`) of the public `ITimestampAuthority`/`IRevocationFetcher` seams; their
mere presence in the tree implies no ambient network behavior, since `Documents.Signing`
orchestration only ever constructs one when `PdfSignOptions`/an LTV call explicitly asks for it.
Both carry required timeouts and response-size caps (`PdfOptions.TimestampTimeout`/
`RevocationTimeout` and companion byte caps) — the same per-hazard resource-limit
discipline already applied to every other untrusted-input surface, extended to a hostile or
merely slow remote responder. CI's gating lane never depends on a live TSA/OCSP responder: an
in-process fake timestamp authority built over `Rfc3161TimestampRequest`/`Rfc3161TimestampToken`
plus a generated test certificate authority stand in, with a hermetic-lane sentinel test that
fails loudly if that fixture set is ever empty; live-network validation (the EU DSS demo
validator) is a separate, explicitly non-gating, manual maintainer lane, mirroring the
benchmark-comparison two-lane pattern already established above.

## Error philosophy

Lenient-by-default with diagnostics, per the recovery ladder above. Failure is reserved for the impossible, not the irregular — "read anything" is a pillar. Exceptions that do escape are actionable: they name the offending object/offset and the recovery that was attempted.

**Diagnostics scoping:** `doc.Diagnostics`
is the open/parse-time surface — every deviation tolerated while reading structure, cross-reference
data, and encryption. Extraction results (Phase 3's `ExtractedText` and kin) carry their **own**
result-scoped `Diagnostics` instead of appending to `doc.Diagnostics` per call — a server
extracting the same open document repeatedly would otherwise grow `doc.Diagnostics` without bound
and duplicate entries per pass. `doc.Diagnostics` additionally receives one first-occurrence
summary entry per page per extraction call, so "check `doc.Diagnostics` once" stays true
in substance even though the full detail for a given page's extraction lives on that page's own
result.

## Threading & mutation

- An opened `PdfDocument` supports **thread-safe concurrent reads**: parsed structures are immutable and the lazy object cache is lock-free (`ConcurrentDictionary`/`Interlocked` publication). Parallel page extraction is a first-class server scenario.
- **Mutation is single-threaded by contract**: documented, and guarded by debug-build checks. A mutated document remains readable from the mutating thread only.
- **Page-add** (`doc.Pages.Add`/`Insert` with a page of another document) reads the source without taking any guard on it: other threads may read the source during the call, but nothing may mutate it. The destination is changed only in the commit step, under its own guard, after the copy has been staged under provisional object numbers; a failure before the commit leaves the destination unchanged.
- `Manuscript` is a plain mutable object graph with no thread-safety guarantees.
- **`Rasterize` never mutates the opened document — the scratch-registry read-only invariant
  (Phase 9).** Rendering a
  `/Widget` annotation with a `/V` value but no `/AP` (or any document with `/NeedAppearances`
  set) needs the same appearance-generation code `Pdf.FillForm`/`FlattenForm` use — code written
  exclusively against a mutating, single-writer `ObjectRegistry`. `Raster.ScratchObjectRegistry`
  resolves this without a special-case generator: it wraps the real `document.Objects` as a
  **read-through** resolver but collects every write (`AllocateNumber`/`RegisterNew`) into its
  own private, per-call map, discarded the instant `Rasterize` returns. The generator itself needs
  no Rasterize-aware branch — it just gets handed a registry whose writes go nowhere durable. One
  mechanism buys two guarantees at once: the document is provably unchanged after a `Rasterize`
  call (asserted byte-identical — next-object-number counter, dirty set, and free list — by
  `tests/PlumePdf.Tests/Raster/RasterReadOnlyInvariantTests.cs`), and *N* concurrent threads
  rasterizing the same open document each get their own private scratch registry with no shared
  mutable write path — the same mechanism that proves read-only doubles as the concurrency proof,
  gated by `tests/PlumePdf.CorpusTests/ConcurrencyStressTests.cs`'s parallel-vs-serial
  pixel-identity check. Zero public API surface: the scratch registry is `internal`, invisible to
  callers, who simply see that `Rasterize` — unlike `Pdf.FillForm`/`FlattenForm` — never dirties
  the document it reads from.
  A synthesized widget appearance is also *painted* through that scratch registry: the resolver
  hands it back with the stream, because what the generator allocated in it (a check mark's
  font, the stream itself) resolves nowhere else — painted through the document's own registry,
  those references find nothing and the mark does not paint. The scratch registry lives until
  that one appearance has been painted, then is dropped.
- **Non-widget annotation appearances use a second injected delegate.** The rasterizer paints
  appearance streams only, but a `FreeText` annotation with no `/AP` needs text layout and font
  encoding, which live in `Documents` — above `Raster`. `AnnotationReader` therefore offers every
  non-widget annotation with no usable `/AP` to an injected
  `AnnotationAppearanceSynthesizer.Resolver` (beside the widget one), which builds a form XObject
  stream in memory and answers `null` for any subtype it does not build; `PLUME7732` is recorded
  by the reader when none results. Unlike the widget delegate, this one returns only the stream, which
  is painted against the document's own registry, so everything it references (fonts above all)
  must be inline or resolvable through the document's own registry. The same read-only and concurrency guarantees apply.

## NativeAOT & trimming

`IsAotCompatible=true` from the first commit; the analyzer chain gates CI. No reflection, `Reflection.Emit`, or dynamic codegen anywhere in the core. Any metadata-driven behavior (e.g. `Pdf.FillForm(path, IEnumerable<KeyValuePair<string, string>> values)` mapping field-value pairs) uses explicit overloads, never runtime reflection; a `[FormModel]`-attribute source generator over named partial types remains a possible 1.x addition but is not required for AOT-safety, since the shipped overloads already avoid reflection entirely. A mechanical architecture test bans `System.Reflection` from `src/PlumePdf` outright, closing the gap where a reflection-based shape (`values.GetType().GetProperties()`) would otherwise compile clean and pass the trim analyzer and `aot-smoke` lane without anyone noticing.

## Enforcement & solution layout

```
plumepdf.sln            src/PlumePdf + tests (unit, architecture, corpus)
benchmarks/bench.sln    SEPARATE solution: BenchmarkDotNet suites incl.
                        competitor comparisons (iText7)
```

The benchmark solution is the **AGPL isolation wall**: competitor libraries are package references there and only there — never in the main solution, never vendored. **The wall is solution-level, not project-level:** competitor packages are confined to one designated project inside `bench.sln` — `PlumePdf.Benchmarks.Comparisons`, added in Phase 3 (the first phase a competitor package reference actually exists) — while `PlumePdf.Benchmarks` itself (the PlumePDF-only macro suites below) stays competitor-free so its own build output is never AGPL-linked. CI's per-commit gate is build-only (`dotnet build benchmarks/bench.sln`) — it proves the harness compiles, nothing more. PlumePDF-only macro suites with `[MemoryDiagnoser]` run manually/per-phase against a stored baseline; competitor comparisons (iText7) are manual and informational, also per-phase. A hard per-commit regression gate is deferred until a dedicated, quiet runner exists — shared GitHub-hosted runners are a documented source of false-positive regressions, and a gate the team learns to bypass is worse than no gate. Conformance corpora (Arlington, veraPDF, hand-crafted edge cases) drive the corpus test project per the standards research.
