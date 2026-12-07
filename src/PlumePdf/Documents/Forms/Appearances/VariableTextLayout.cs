namespace PlumePdf.Documents.Forms.Appearances;

/// <summary>
/// Lays variable text into a widget's rectangle (ISO 32000-1 §12.7.3.3): quadding
/// (<c>/Q</c> 0 left / 1 center / 2 right), <c>0 Tf</c> auto-sizing for single-line fields,
/// and greedy word-wrap for multiline ones. Geometry is deliberately simple and locked by
/// snapshot tests: a 2pt inset on every side, a 1.15 line pitch, and a baseline placed with
/// a 0.28em descent allowance — the same order of approximation every mainstream filler
/// uses, since §12.7.3.3 specifies no layout algorithm.
/// </summary>
internal static class VariableTextLayout
{
    /// <summary>The padding, in points, left on every side of the box.</summary>
    internal const double Inset = 2.0;
    private const double LinePitch = 1.15;
    private const double DescentAllowance = 0.28;
    private const double MinAutoSize = 4.0;
    private const double MaxAutoSize = 24.0;

    // Single-line vertical placement and auto-size for FreeText: the line box is the font's
    // ascent plus descent (0.905 + 0.212 em for the Helvetica-class faces), centred in the box.
    // Auto-size takes the largest step whose line box fits the box less its border on each side.
    // The step sequence and that fit rule were measured against PDFium renders (sizes 8, 10, 14,
    // 20, 25, 30, 40, 50, 55, 60 and 70 observed across box heights 12-80 with and without a
    // border); the remaining steps follow the same progression unmeasured.
    private const double LineBox = 1.117;
    private const double FreeTextDescent = 0.212;
    private static readonly double[] AutoSizeSteps = [4, 6, 8, 9, 10, 12, 14, 18, 20, 25, 30, 35, 40, 45, 50, 55, 60, 70, 80, 90, 100, 110, 120, 130, 144];

    /// <summary>One positioned line: the text and its baseline origin in the appearance's BBox space.</summary>
    internal readonly record struct Line(string Text, double X, double Y);

    /// <summary>
    /// Lays out <paramref name="text"/>. <paramref name="measure"/> returns a string's width
    /// at font size 1 (i.e. glyph-space widths / 1000 summed). Returns the effective font
    /// size and the positioned lines; <paramref name="truncated"/> is set when a multiline
    /// field had more lines than fit. A non-null <paramref name="freeTextBorderWidth"/> switches a
    /// single line to the FreeText placement (line box centred; stepped auto-size inside the
    /// border); the default keeps the widget geometry exactly.
    /// </summary>
    public static (double FontSize, IReadOnlyList<Line> Lines) Layout(
        string text,
        Func<string, double> measure,
        double width,
        double height,
        double requestedSize,
        int quadding,
        bool multiline,
        out bool truncated,
        double? freeTextBorderWidth = null)
    {
        truncated = false;
        var availableWidth = Math.Max(width - (2 * Inset), 1);
        var availableHeight = Math.Max(height - (2 * Inset), 1);
        var freeTextMetrics = freeTextBorderWidth is not null;

        if (!multiline)
        {
            var size = requestedSize > 0
                ? requestedSize
                : freeTextMetrics ? SteppedAutoSize(text, measure, Math.Max(width - (2 * freeTextBorderWidth!.Value), 1), Math.Max(height - (2 * freeTextBorderWidth.Value), 1)) : AutoSize(text, measure, availableWidth, availableHeight);
            var textWidth = measure(text) * size;
            var x = Inset + (quadding switch
            {
                1 => Math.Max(0, (availableWidth - textWidth) / 2),
                2 => Math.Max(0, availableWidth - textWidth),
                _ => 0,
            });
            var y = freeTextMetrics
                ? ((height - (LineBox * size)) / 2) + (FreeTextDescent * size)
                : ((height - size) / 2) + (DescentAllowance * size);
            return (size, [new Line(text, x, y)]);
        }

        var lineSize = requestedSize > 0 ? requestedSize : 12;
        var wrapped = Wrap(text, measure, availableWidth, lineSize);
        var pitch = lineSize * LinePitch;
        var lines = new List<Line>(wrapped.Count);
        for (var i = 0; i < wrapped.Count; i++)
        {
            var y = height - Inset - ((i + 1) * pitch) + (DescentAllowance * lineSize);
            if (y < Inset - (DescentAllowance * lineSize))
            {
                truncated = true;
                break;
            }

            var lineWidth = measure(wrapped[i]) * lineSize;
            var x = Inset + (quadding switch
            {
                1 => Math.Max(0, (availableWidth - lineWidth) / 2),
                2 => Math.Max(0, availableWidth - lineWidth),
                _ => 0,
            });
            lines.Add(new Line(wrapped[i], x, y));
        }

        return (lineSize, lines);
    }

    // The largest step whose single line (ascent + descent, in em) fits the available height and
    // whose text fits the available width — the stepped auto-size reference renderers use for a
    // 0-size /DA, rather than a continuous shrink-to-fit capped at 24.
    private static double SteppedAutoSize(string text, Func<string, double> measure, double availableWidth, double availableHeight)
    {
        var unit = measure(text);
        var chosen = AutoSizeSteps[0];
        foreach (var step in AutoSizeSteps)
        {
            if ((LineBox * step > availableHeight) || (unit * step > availableWidth))
            {
                break;
            }

            chosen = step;
        }

        return chosen;
    }

    private static double AutoSize(string text, Func<string, double> measure, double availableWidth, double availableHeight)
    {
        var size = Math.Min(availableHeight / LinePitch, MaxAutoSize);
        var unit = measure(text);
        if (unit > 0 && unit * size > availableWidth)
        {
            size = availableWidth / unit;
        }

        return Math.Max(size, MinAutoSize);
    }

    private static List<string> Wrap(string text, Func<string, double> measure, double availableWidth, double size)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Split('\n'))
        {
            var current = string.Empty;
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = current.Length == 0 ? word : current + " " + word;
                if (current.Length > 0 && measure(candidate) * size > availableWidth)
                {
                    lines.Add(current);
                    current = word;
                }
                else
                {
                    current = candidate;
                }
            }

            lines.Add(current);
        }

        return lines;
    }
}
