using ReportStudio.Rendering;
using Xunit;

namespace ReportStudio.Tests;

public class PdfServiceTests
{
    private static string TempBinary(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, "");
        return path;
    }

    [Fact]
    public void Configured_path_is_used_when_the_file_exists()
    {
        var fake = TempBinary(OperatingSystem.IsWindows() ? "soffice.exe" : "soffice");
        try
        {
            Assert.Equal(fake, PdfService.FindLibreOffice(fake));
        }
        finally { Directory.Delete(Path.GetDirectoryName(fake)!, true); }
    }

    [Fact]
    public void Process_wide_configuration_drives_detection()
    {
        var fake = TempBinary(OperatingSystem.IsWindows() ? "soffice.exe" : "soffice");
        try
        {
            PdfService.Configure(fake);

            Assert.Equal(fake, PdfService.FindLibreOffice());
            Assert.True(PdfService.LibreOfficeAvailable);
            Assert.True(PdfService.Available);
        }
        finally
        {
            PdfService.Configure(null);
            Directory.Delete(Path.GetDirectoryName(fake)!, true);
        }
    }

    [Fact]
    public void Configured_install_directory_resolves_to_the_executable()
    {
        var root = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", Guid.NewGuid().ToString("N"));
        var exe = OperatingSystem.IsWindows()
            ? Path.Combine(root, "program", "soffice.exe")
            : Path.Combine(root, "program", "soffice");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, "");
        try
        {
            Assert.Equal(exe, PdfService.FindLibreOffice(root));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Missing_configured_path_falls_back_to_detection()
    {
        var missing = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", Guid.NewGuid().ToString("N"), "soffice");

        var found = PdfService.FindLibreOffice(missing);

        Assert.True(found is null || File.Exists(found));
    }

    [Fact]
    public void Configured_chromium_path_is_used_when_the_file_exists()
    {
        var fake = TempBinary(OperatingSystem.IsWindows() ? "msedge.exe" : "chromium");
        try
        {
            Assert.Equal(fake, HtmlPdfConverter.FindChromium(fake));
        }
        finally { Directory.Delete(Path.GetDirectoryName(fake)!, true); }
    }
}
