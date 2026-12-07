# PLUME8008 — no usable cmap subtable

**Cause:** The font's `cmap` table has no subtable PlumePDF can use as a Unicode map — format 4 or format 12 on any platform, or format 0 or format 6 on a non-Macintosh platform — so there is no way to map a Unicode codepoint to a glyph ID at all.

**Example:** A font whose only `cmap` subtable is a Macintosh Roman `(1,0)` subtable in format 0 or format 6 (keyed by Mac OS Roman character code, not Unicode), or a `cmap` table with zero subtables.

**Fix:** Use a font that ships a standard Unicode `cmap` subtable (format 4 and/or format 12 — every mainstream font-authoring tool produces these).

**Recovery attempted:** None when embedding a font — without a Unicode `cmap`, no text drawn through this font can be resolved to glyphs. This code is thrown on the creation path only. Rasterizing an *existing* PDF never surfaces it: an embedded Macintosh-Roman-only font is read through that subtable (ISO 32000-1 §9.6.6.4), and one with no readable subtable at all falls back to a substitute face with [`PLUME7754`](PLUME7754.md).
