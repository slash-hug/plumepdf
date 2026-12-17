using System.Text;
using Xunit;

namespace PlumePdf.Tests;

/// <summary>
/// <see cref="PdfDocument.ReadPageCount(Stream, PdfOptions?)"/> answers from the file's declared
/// count without resolving pages, and walks the page tree only when that count is unusable.
/// </summary>
public class ReadPageCountTests
{
    private const string Catalog = "<< /Type /Catalog /Pages 2 0 R >>";

    // Pages spread through the file with a filler stream after each one, so resolving every
    // page costs a read per page while the declared count costs a fixed handful.
    private static byte[] BuildSpread(int pageCount, string? pagesBody = null)
    {
        var filler = new string('x', 70_000);
        var objects = new List<(int, string)> { (1, Catalog) };
        var kids = new StringBuilder();
        for (var i = 0; i < pageCount; i++)
        {
            var page = 3 + (2 * i);
            kids.Append(page).Append(" 0 R ");
            objects.Add((page, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] >>"));
            objects.Add((page + 1, $"<< /Length {filler.Length} >>\nstream\n{filler}\nendstream"));
        }

        objects.Add((2, pagesBody ?? $"<< /Type /Pages /Count {pageCount} /Kids [{kids}] >>"));
        return PdfFixtureBuilder.BuildClassicXrefPdf(objects, rootObjectNumber: 1);
    }

    private static byte[] BuildSmall(string pagesBody, params (int, string)[] extra)
    {
        var objects = new List<(int, string)>
        {
            (1, Catalog),
            (2, pagesBody),
            (4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] >>"),
            (5, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] >>"),
        };
        objects.AddRange(extra);
        return PdfFixtureBuilder.BuildClassicXrefPdf(objects, rootObjectNumber: 1);
    }

    [Fact]
    public void Stream_ReadsFarFewerTimesThanOpen_AndAgreesWithIt()
    {
        var bytes = BuildSpread(40);

        var forOpen = new CountingStream(bytes);
        int walked;
        using (var doc = PdfDocument.Open(forOpen))
        {
            walked = doc.Pages.Count;
        }

        var forCount = new CountingStream(bytes);
        var counted = PdfDocument.ReadPageCount(forCount);

        Assert.Equal(40, walked);
        Assert.Equal(40, counted);
        Assert.True(forOpen.Reads >= 40, $"Open was expected to read once per spread page, read {forOpen.Reads} times.");
        Assert.True(forCount.Reads <= 6, $"ReadPageCount read {forCount.Reads} times.");
    }

    [Fact]
    public void Stream_IsLeftOpen()
    {
        var stream = new MemoryStream(BuildSpread(2));

        Assert.Equal(2, PdfDocument.ReadPageCount(stream));

        Assert.True(stream.CanRead);
    }

    [Fact]
    public void Memory_And_Path_Agree()
    {
        var bytes = BuildSpread(3);
        var path = Path.Combine(Path.GetTempPath(), $"plumepdf-readpagecount-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        try
        {
            Assert.Equal(3, PdfDocument.ReadPageCount(bytes));
            Assert.Equal(3, PdfDocument.ReadPageCount(path));
            Assert.Equal(3, PdfDocument.ReadPageCount(path, PdfOptions.Default with { PreferStreamIo = true }));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void NestedTree_UsesTheRootCount()
    {
        var bytes = PdfFixtureBuilder.BuildClassicXrefPdf(
        [
            (1, Catalog),
            (2, "<< /Type /Pages /Count 3 /Kids [3 0 R 6 0 R] >>"),
            (3, "<< /Type /Pages /Parent 2 0 R /Count 2 /Kids [4 0 R 5 0 R] >>"),
            (4, "<< /Type /Page /Parent 3 0 R /MediaBox [0 0 200 100] >>"),
            (5, "<< /Type /Page /Parent 3 0 R /MediaBox [0 0 200 100] >>"),
            (6, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] >>"),
        ], rootObjectNumber: 1);

        Assert.Equal(3, PdfDocument.ReadPageCount(bytes));
    }

    [Fact]
    public void IndirectCount_IsResolved()
    {
        var bytes = BuildSmall("<< /Type /Pages /Count 9 0 R /Kids [4 0 R 5 0 R] >>", (9, "2"));

        Assert.Equal(2, PdfDocument.ReadPageCount(bytes));
    }

    [Theory]
    [InlineData("<< /Type /Pages /Kids [4 0 R 5 0 R] >>")] // no /Count
    [InlineData("<< /Type /Pages /Count -1 /Kids [4 0 R 5 0 R] >>")]
    [InlineData("<< /Type /Pages /Count 2.5 /Kids [4 0 R 5 0 R] >>")]
    [InlineData("<< /Type /Pages /Count (two) /Kids [4 0 R 5 0 R] >>")]
    [InlineData("<< /Type /Pages /Count 500000 /Kids [4 0 R 5 0 R] >>")] // more pages than objects
    [InlineData("<< /Type /Pages /Count 0 /Kids [4 0 R 5 0 R] >>")] // zero beside real kids
    public void UnusableDeclaredCount_WalksTheTree(string pagesBody)
    {
        var bytes = BuildSmall(pagesBody);

        Assert.Equal(2, PdfDocument.ReadPageCount(bytes));
    }

    [Fact]
    public void EmptyDocument_IsZero()
    {
        var bytes = PdfFixtureBuilder.BuildClassicXrefPdf([(1, Catalog), (2, "<< /Type /Pages /Count 0 /Kids [] >>")], rootObjectNumber: 1);

        Assert.Equal(0, PdfDocument.ReadPageCount(bytes));
    }

    [Fact]
    public void MissingPageTree_IsZero_LikeOpen()
    {
        var bytes = PdfFixtureBuilder.BuildClassicXrefPdf([(1, "<< /Type /Catalog >>")], rootObjectNumber: 1);

        using var doc = PdfDocument.Open(bytes);
        Assert.Equal(doc.Pages.Count, PdfDocument.ReadPageCount(bytes));
    }

    [Fact]
    public void DamagedCrossReference_IsRecoveredThenCounted()
    {
        var bytes = PdfFixtureBuilder.BuildObjectsOnlyNoXref(
        [
            (1, Catalog),
            (2, "<< /Type /Pages /Count 1 /Kids [4 0 R] >>"),
            (4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] >>"),
        ]);

        Assert.Equal(1, PdfDocument.ReadPageCount(new MemoryStream(bytes)));
    }

    [Fact]
    public void NotAPdf_ThrowsCodedException()
    {
        var stream = new MemoryStream(Encoding.ASCII.GetBytes("this is not a PDF at all"));

        Assert.StartsWith("PLUME", Assert.Throws<PlumePdfException>(() => PdfDocument.ReadPageCount(stream)).Code, StringComparison.Ordinal);
        Assert.True(stream.CanRead);
    }

    [Fact]
    public void NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => PdfDocument.ReadPageCount((Stream)null!));
        Assert.Throws<ArgumentNullException>(() => PdfDocument.ReadPageCount((string)null!));
    }

    // Every committed fixture that opens must report the same count both ways - encrypted
    // ones included, whose page tree may sit in an encrypted object stream.
    [Fact]
    public void EveryCommittedFixture_AgreesWithOpen()
    {
        var fixtures = Path.Combine(FindRepoRoot(), "tests", "PlumePdf.CorpusTests", "Fixtures");
        var checkedCount = 0;
        foreach (var path in Directory.EnumerateFiles(fixtures, "*.pdf", SearchOption.AllDirectories))
        {
            int walked;
            try
            {
                using var doc = PdfDocument.Open(path);
                walked = doc.Pages.Count;
            }
            catch (PlumePdfException)
            {
                Assert.Throws<PlumePdfException>(() => PdfDocument.ReadPageCount(path));
                continue;
            }

            Assert.True(walked == PdfDocument.ReadPageCount(path), $"{Path.GetFileName(path)}: Open walked {walked} pages, ReadPageCount returned {PdfDocument.ReadPageCount(path)}.");
            checkedCount++;
        }

        Assert.True(checkedCount > 20, $"Only {checkedCount} fixtures were compared.");
    }

    [Fact]
    public void StreamReadBufferSize_LargerWindowMeansFewerReads()
    {
        var bytes = BuildSpread(40);

        var small = new CountingStream(bytes);
        using (PdfDocument.Open(small))
        {
        }

        var large = new CountingStream(bytes);
        using (var doc = PdfDocument.Open(large, PdfOptions.Default with { StreamReadBufferSize = 1024 * 1024 }))
        {
            Assert.Equal(40, doc.Pages.Count);
        }

        Assert.True(large.Reads * 4 < small.Reads, $"1 MiB window: {large.Reads} reads; default: {small.Reads}.");
        Assert.True(large.LargestRequest <= 1024 * 1024);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(16)]
    public void StreamReadBufferSize_TooSmall_IsRaisedToTheMinimum(int requested)
    {
        var stream = new CountingStream(BuildSpread(3));

        using var doc = PdfDocument.Open(stream, PdfOptions.Default with { StreamReadBufferSize = requested });

        Assert.Equal(3, doc.Pages.Count);
        Assert.Equal(4096, stream.LargestRequest);
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PlumePdf.sln")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Could not locate the repository root.");
    }

    private sealed class CountingStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public int Reads { get; private set; }

        public int LargestRequest { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Reads++;
            LargestRequest = Math.Max(LargestRequest, count);
            return base.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            Reads++;
            LargestRequest = Math.Max(LargestRequest, buffer.Length);
            return base.Read(buffer);
        }
    }
}
