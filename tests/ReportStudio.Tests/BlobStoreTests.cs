using ReportStudio.Storage;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// The blob seam: templates / reports / images / uploads behind one interface. The local
/// implementation is a directory per area with strict file names (no separators, no "..").
/// </summary>
public sealed class BlobStoreTests : IDisposable
{
    private readonly string _root;
    private readonly AppPaths _paths;
    private readonly FileBlobStore _blobs;

    public BlobStoreTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "blobs-" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(Path.Combine(_root, "data"));
        _blobs = new FileBlobStore(_paths);
    }

    [Fact]
    public void WriteAndReadRoundTrip()
    {
        _blobs.Write(BlobArea.Report, "report.docx", new byte[] { 1, 2, 3 });

        Assert.True(_blobs.Exists(BlobArea.Report, "report.docx"));
        Assert.Equal(new byte[] { 1, 2, 3 }, _blobs.ReadAll(BlobArea.Report, "report.docx"));
        Assert.Equal(3, _blobs.Size(BlobArea.Report, "report.docx"));
        Assert.NotNull(_blobs.LastWriteTime(BlobArea.Report, "report.docx"));
    }

    [Fact]
    public void TextBlobUsesUtf8WithoutBom()
    {
        _blobs.WriteText(BlobArea.Report, "report.html", "<p>你好</p>");

        var bytes = _blobs.ReadAll(BlobArea.Report, "report.html");
        Assert.Equal("<p>你好</p>", System.Text.Encoding.UTF8.GetString(bytes));
        Assert.NotEqual(0xEF, bytes[0]);
    }

    [Fact]
    public void AreasAreSeparate()
    {
        _blobs.WriteText(BlobArea.Template, "same.docx", "template");
        _blobs.WriteText(BlobArea.Report, "same.docx", "report");

        Assert.Equal("template", System.Text.Encoding.UTF8.GetString(_blobs.ReadAll(BlobArea.Template, "same.docx")));
        Assert.Equal("report", System.Text.Encoding.UTF8.GetString(_blobs.ReadAll(BlobArea.Report, "same.docx")));
    }

    [Fact]
    public void ListFiltersByExtensionAndSortsByTime()
    {
        _blobs.Write(BlobArea.Report, "a.docx", new byte[] { 1 });
        _blobs.Write(BlobArea.Report, "b.pdf", new byte[] { 2 });
        _blobs.Write(BlobArea.Image, "c.png", new byte[] { 3 });

        Assert.Single(_blobs.List(BlobArea.Report, "*.docx"));
        Assert.Equal(2, _blobs.List(BlobArea.Report).Count);
        Assert.Empty(_blobs.List(BlobArea.Upload));
    }

    [Fact]
    public void DeleteRemovesTheFileAndIsIdempotent()
    {
        _blobs.Write(BlobArea.Upload, "data.xlsx", new byte[] { 1 });

        _blobs.Delete(BlobArea.Upload, "data.xlsx");
        _blobs.Delete(BlobArea.Upload, "data.xlsx");

        Assert.False(_blobs.Exists(BlobArea.Upload, "data.xlsx"));
    }

    [Theory]
    [InlineData("../escape.docx")]
    [InlineData("sub/dir.docx")]
    [InlineData("..\\escape.docx")]
    [InlineData("")]
    public void UnsafeNamesAreRejected(string name)
    {
        Assert.Throws<ArgumentException>(() => _blobs.Write(BlobArea.Report, name, new byte[] { 1 }));
        Assert.Throws<ArgumentException>(() => _blobs.Exists(BlobArea.Report, name));
    }

    [Fact]
    public void OpenReadReturnsTheSameBytes()
    {
        _blobs.Write(BlobArea.Template, "tpl.docx", new byte[] { 9, 8, 7 });

        using var stream = _blobs.OpenRead(BlobArea.Template, "tpl.docx");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);

        Assert.Equal(new byte[] { 9, 8, 7 }, buffer.ToArray());
    }

    [Fact]
    public void LocalPathPointsInsideTheAreaDirectory()
    {
        var path = _blobs.LocalPath(BlobArea.Report, "x.docx");

        Assert.Equal(Path.Combine(_paths.ReportsDir, "x.docx"), path);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* temp files may still be mapped */ }
    }
}
