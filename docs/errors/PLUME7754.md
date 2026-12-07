# PLUME7754 — embedded TrueType font has no usable cmap subtable; substitute used (diagnostic)

**Cause:** While rasterizing text, a simple (non-CID) font carried an embedded TrueType or
OpenType program (`/FontFile2`, or `/FontFile3` `/OpenType`) whose `cmap` table offers no
subtable PlumePDF can read — the table is missing, or every subtable is in a format other than
0, 4, 6 or 12, or is malformed. Without one, no character code in the content stream maps to a
glyph in that program. Rather than painting nothing, the font is rendered through a bundled
substitute face, exactly as an embedded program that fails to parse is; the accompanying
[`PLUME7510`](PLUME7510.md) names the face chosen. Recorded at `Warning` severity because the
glyph shapes on the page are not the document's own.

The Macintosh Roman `(1,0)` subtable in format 6 or 0 — the only subtable macOS Preview/Quartz
writes into its subset fonts — **is** read (ISO 32000-1 §9.6.6.4), so those documents render with
their own glyphs and never record this code.

**Example:**

```csharp
// A page whose /F1 font embeds a TrueType program with a single format 2 cmap subtable.
var image = document.Pages[0].Rasterize();
// image.Diagnostics includes PLUME7754 (Warning):
// "Font 'Example' has an embedded TrueType/OpenType program whose 'cmap' table has no usable
//  subtable (formats 0, 4, 6 and 12 are read), so no character code maps to a glyph; falling
//  back to a bundled substitute face."
// ...followed by PLUME7510 naming the substitute.
```

**Fix:** No action is needed if the substitute rendering is acceptable. To render the document's
own glyphs, re-export the PDF from a producer that writes a standard `cmap` subtable into its
embedded fonts.

**Recovery attempted:** The embedded program is set aside and a bundled substitute face is
selected by the font descriptor's style flags, so the text stays visible and positioned.
