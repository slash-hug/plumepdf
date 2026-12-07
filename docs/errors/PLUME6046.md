# PLUME6046 — text truncated in a generated appearance (diagnostic)

**Cause:** Generated text needed more lines than its rectangle can hold; trailing lines were
omitted from the painted appearance. Two cases raise this code:

- **Form field widget:** a multiline fill value needed more lines than the widget's rectangle can
  hold. The full value is preserved in `/V`.
- **FreeText annotation** (raised from `Rasterize`, on the result's own diagnostics):
  `FreeText annotation /Contents did not fit the annotation's rectangle; trailing lines were
  omitted from the synthesized appearance (the full text is still in /Contents).` A single word
  wider than the rectangle is not truncated; it overflows and is clipped at the rectangle.

**Severity:** `DiagnosticSeverity.Warning`.

**Fix:** Enlarge the widget or annotation rectangle, shorten the text, or reduce the `/DA` font
size.

**Recovery attempted:** The appearance shows as many leading lines as fit; extraction and viewers
reading `/V` or `/Contents` still see the full text.
