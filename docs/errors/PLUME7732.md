# PLUME7732 — non-widget annotation has no usable `/AP`; skipped (diagnostic)

**Cause:** `Raster.Annotations.AnnotationReader`'s universal `/Annots` walk found a visible,
non-`Hidden`/`NoView` annotation whose `/Subtype` is not `/Widget` and which has no usable `/AP`
`/N` normal appearance: no `/AP` `/N` entry at all, or an appearance-state dictionary whose
selected state (`/AS`; with no `/AS`, `/V` then `/Off`) has no stream. Only a widget has a
legitimate "off" state that draws nothing; for any other annotation an unresolvable state means
there is no appearance. The rasterizer paints appearance streams only, so before skipping, the
annotation is offered to an in-memory appearance builder. For a subtype it can build (today:
`FreeText`) the appearance is built from the annotation's own entries and painted; this code is
recorded only when none is built, and the message says why:

- No builder for the subtype: `A /{Subtype} annotation has no usable /AP normal appearance;
  skipped (no appearance is synthesized for this annotation subtype).`
- A builder declined: `A /{Subtype} annotation has no usable /AP normal appearance and one could
  not be synthesized ({reason}); skipped.`

`/Widget` has its own path (render-time synthesis of form-field appearances) and never raises
this code.

**Severity:** `DiagnosticSeverity.Info` — this is not a deviation from a well-formed PDF. Many
real-world producers write markup annotations without `/AP` entries as a matter of course;
flagging it at `Warning` would flood `doc.Diagnostics` on ordinary documents.

**Subtypes:**

| Subtype | Without `/AP` |
|---|---|
| `FreeText` | Synthesized from `/Contents`, `/DA`, `/DR`, `/C`, `/Q`, `/BS` and `/Rect` unless one of the reasons below applies |
| `Square`, `Circle`, `Highlight`, `Underline`, `StrikeOut`, `Squiggly`, `Ink`, `Text` | Skipped today; building an appearance for these is planned |
| `Line`, `Polygon`, `PolyLine`, `Stamp`, `Link` | Skipped by design |

**Reasons a `FreeText` appearance is not built** (the text in the message's parentheses):

| Reason | What you can do |
|---|---|
| `no usable /Rect` | The `/Rect` is missing, not an array of four finite numbers, or has zero or negative extent once reversed corners are normalised. Fix the rectangle in the source. |
| `character U+XXXX has no code in font '{name}'` | The text contains a character the chosen font cannot encode. Text outside WinAnsi (CJK, Cyrillic, emoji, ...) is not synthesized yet. Supply an `/AP` in the source. |
| `generated appearance exceeds MaxGeneratedAppearanceBytes` | The text would need a larger stream than `PdfOptions.MaxGeneratedAppearanceBytes` allows. Raise the cap or shorten `/Contents`. |
| `/Contents longer than 32768 characters` | The text is over the fixed length cap. Supply an `/AP` in the source. |
| `appearance generation failed` | The appearance could not be produced for another reason. Supply an `/AP` in the source. |

These are not declines; each falls back to a default and the annotation still paints: no `/DA`,
an unparseable `/DA`, a `/DA` font name missing from `/DR`, a `/DR` entry that is a composite
font or cannot encode the text (Helvetica is used), a `/C` that is absent, empty or has the
wrong number of components, a `/Q` out of range, and a document with no `AcroForm`.

**Example:**

```csharp
// /Annots [<< /Subtype /Squiggly /QuadPoints [...] /F 4 >>] — no /AP entry.
var image = document.Pages[0].Rasterize(PdfRasterizeOptions.Default with { RenderAnnotations = true });
// diagnostics include PLUME7732 (Info); the annotation contributes no ink, the rest of the
// page renders normally.
```

**Fix:** If the annotation's ink matters for the rasterized output and its subtype is not
synthesized, the source PDF needs a producer-written `/AP` stream (most authoring tools write
one automatically; some do not for certain markup subtypes). For a `FreeText` skipped with a
reason, see the table above.

**Notes:**

- A synthesized `FreeText` appearance exists only for the duration of the `Rasterize` call. Other
  verbs (`FlattenForm`, `Stamp`, `Save`) do not build it, so it paints in `Rasterize` output only
  and the document is never changed.
- Text-pattern redaction does not match annotation `/Contents`. A `FreeText` annotation whose
  text was previously invisible in `Rasterize` output now paints it, so rasterized output can show
  annotation text that redaction did not target.

**Recovery attempted:** None needed — this is correct behavior, not a failure to recover from.
The annotation is skipped and the rest of the page renders.
