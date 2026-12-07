# PLUME7755 — text shown with a font resource that does not resolve; not painted (diagnostic)

**Cause:** While rasterizing, a content stream selected a font with `Tf` and then showed text,
but the font's resource name is missing from the `/Resources` `/Font` dictionary in scope (the
page's, a Form XObject's, or an annotation appearance's), or the entry is not a font dictionary.
With no font there is no glyph to draw, so the text is not painted. Recorded once per resource
name per `Rasterize` call at `Warning` severity, however many strings use the font.

This is a defect in the document, not a font-substitution case: a font that *is* declared but not
embedded renders through a bundled substitute and records [`PLUME7510`](PLUME7510.md) instead.

**Example:**

```csharp
// A page whose content is "BT /F9 12 Tf (Hello) Tj ET" with no /F9 in /Resources /Font.
var image = document.Pages[0].Rasterize();
// image.Diagnostics includes PLUME7755 (Warning):
// "The /Font resource "F9" selected by a Tf operator is missing from /Resources /Font, or is
//  not a dictionary; text shown with it was not painted."
```

**Fix:** Repair the source PDF so the resource dictionary declares the font the content stream
names. Re-saving through the producing application usually does so.

**Recovery attempted:** None for the affected text — it is skipped, and the text position still
advances by nothing, so the rest of the page renders normally.
