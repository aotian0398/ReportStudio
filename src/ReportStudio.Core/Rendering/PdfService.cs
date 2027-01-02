using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ReportStudio.Rendering;

/// <summary>
/// Converts a rendered DOCX to PDF. Microsoft Word (COM) is preferred on Windows; when Word
/// is unavailable the converter falls back to LibreOffice headless (<c>soffice --convert-to pdf</c>),
/// which is what Linux servers normally use.
/// </summary>
public sealed class PdfService
{
    private static readonly object Gate = new();
    private static volatile string? _configuredLibreOfficePath;

    private readonly AppPaths _paths;
    private readonly string? _libreOfficePath;
    private readonly int _timeoutSeconds;

    public PdfService(AppPaths paths, string? libreOfficePath = null, int timeoutSeconds = 120)
    {
        _paths = paths;
        _libreOfficePath = string.IsNullOrWhiteSpace(libreOfficePath) ? null : libreOfficePath.Trim();
        _timeoutSeconds = timeoutSeconds is >= 10 and <= 600 ? timeoutSeconds : 120;
    }

    /// <summary>Process-wide LibreOffice path from <c>Pdf:LibreOfficePath</c>.</summary>
    public static void Configure(string? libreOfficePath) =>
        _configuredLibreOfficePath = string.IsNullOrWhiteSpace(libreOfficePath) ? null : libreOfficePath.Trim();

    /// <summary>True when either Word or LibreOffice can produce PDF.</summary>
    public static bool Available => WordAvailable || LibreOfficeAvailable;

    public static bool WordAvailable
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            try { return Type.GetTypeFromProgID("Word.Application") is not null; }
            catch { return false; }
        }
    }

    public static bool LibreOfficeAvailable => FindLibreOffice() is not null;

    /// <summary>
    /// Finds the LibreOffice executable: an explicit path wins when it exists (either the
    /// executable itself or the LibreOffice install directory), otherwise PATH and the usual
    /// install locations are probed.
    /// </summary>
    public static string? FindLibreOffice(string? configuredPath = null)
    {
        var configured = configuredPath ?? _configuredLibreOfficePath;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var resolved = ResolveConfigured(configured.Trim());
            if (resolved is not null) return resolved;
        }

        var names = OperatingSystem.IsWindows() ? new[] { "soffice.exe" } : new[] { "soffice", "libreoffice" };
        var pathVariable = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var directory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                try
                {
                    var candidate = Path.Combine(directory.Trim('"'), name);
                    if (File.Exists(candidate)) return candidate;
                }
                catch
                {
                    // Ignore malformed PATH entries.
                }
            }
        }

        foreach (var candidate in KnownLocations())
        {
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string? ResolveConfigured(string configured)
    {
        try
        {
            if (File.Exists(configured)) return configured;
            if (!Directory.Exists(configured)) return null;
            var candidates = OperatingSystem.IsWindows()
                ? new[] { Path.Combine("program", "soffice.exe"), "soffice.exe" }
                : OperatingSystem.IsMacOS()
                    ? new[]
                    {
                        Path.Combine("Contents", "MacOS", "soffice"), Path.Combine("program", "soffice"),
                        "soffice", "libreoffice"
                    }
                    : new[]
                    {
                        Path.Combine("program", "soffice"), Path.Combine("program", "libreoffice"),
                        "soffice", "libreoffice"
                    };
            foreach (var relative in candidates)
            {
                var candidate = Path.Combine(configured, relative);
                if (File.Exists(candidate)) return candidate;
            }
        }
        catch
        {
            // Malformed configured path: fall back to PATH / known locations.
        }
        return null;
    }

    private static IEnumerable<string> KnownLocations()
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var root in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
                     })
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                yield return Path.Combine(root, "LibreOffice", "program", "soffice.exe");
                yield return Path.Combine(root, "LibreOffice 7", "program", "soffice.exe");
                yield return Path.Combine(root, "LibreOffice 6", "program", "soffice.exe");
            }
            yield break;
        }

        if (OperatingSystem.IsMacOS())
        {
            yield return "/Applications/LibreOffice.app/Contents/MacOS/soffice";
            yield break;
        }

        yield return "/usr/bin/soffice";
        yield return "/usr/bin/libreoffice";
        yield return "/usr/local/bin/soffice";
        yield return "/usr/lib/libreoffice/program/soffice";
        yield return "/opt/libreoffice/program/soffice";
        yield return "/snap/bin/libreoffice";
    }

    public byte[] ToPdf(string docxPath, out string? error)
    {
        lock (Gate)
        {
            try
            {
                if (WordAvailable)
                {
                    var wordBytes = ConvertWithWord(docxPath, out error);
                    if (wordBytes.Length > 0) return wordBytes;

                    var wordError = error ?? "未知原因";
                    var fallback = FindLibreOffice(_libreOfficePath);
                    if (fallback is null) return wordBytes;

                    var fallbackBytes = ConvertWithLibreOffice(docxPath, fallback, out error);
                    if (fallbackBytes.Length == 0)
                        error = $"Word 转换失败（{wordError}），LibreOffice 兜底也失败（{error ?? "未知原因"}）。";
                    return fallbackBytes;
                }

                var soffice = FindLibreOffice(_libreOfficePath);
                if (soffice is not null) return ConvertWithLibreOffice(docxPath, soffice, out error);

                error = OperatingSystem.IsWindows()
                    ? "未找到 PDF 转换器：请安装 Microsoft Word 或 LibreOffice（可配置 Pdf:LibreOfficePath）。"
                    : "未找到 PDF 转换器：请安装 LibreOffice（soffice），或配置 Pdf:LibreOfficePath 指向可执行文件。";
                return Array.Empty<byte>();
            }
            catch (Exception ex)
            {
                error = $"PDF 转换失败：{ex.Message}";
                return Array.Empty<byte>();
            }
        }
    }

    // ---------------------------------------------------------------- Word

    private byte[] ConvertWithWord(string docxPath, out string? error)
    {
        error = null;
        var pdfPath = Path.Combine(_paths.TempDir, $"preview_{Guid.NewGuid():N}.pdf");
        byte[]? result = null;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            object? appObject = null;
            object? docObject = null;
            try
            {
                var wordType = Type.GetTypeFromProgID("Word.Application")
                               ?? throw new InvalidOperationException("服务器未安装 Microsoft Word，无法转换 PDF。");
                appObject = Activator.CreateInstance(wordType)!;
                dynamic app = appObject;
                app.Visible = false;
                app.DisplayAlerts = 0;
                app.ScreenUpdating = false;

                docObject = app.Documents.Open(docxPath, false, true);
                dynamic doc = docObject;
                doc.ExportAsFixedFormat(pdfPath, 17);
                doc.Close(false);
                docObject = null;
                app.Quit(false);
                appObject = null;

                result = File.ReadAllBytes(pdfPath);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                if (docObject is not null)
                {
                    try { ((dynamic)docObject).Close(false); } catch { }
                    Marshal.ReleaseComObject(docObject);
                }
                if (appObject is not null)
                {
                    try { ((dynamic)appObject).Quit(false); } catch { }
                    Marshal.ReleaseComObject(appObject);
                }
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        if (!thread.Join(TimeSpan.FromSeconds(_timeoutSeconds)))
        {
            error = $"PDF 转换超时（{_timeoutSeconds} 秒），请重试或直接下载 DOCX。";
            return Array.Empty<byte>();
        }

        try { if (File.Exists(pdfPath)) File.Delete(pdfPath); } catch { }
        if (failure is not null)
        {
            error = $"PDF 转换失败：{failure.Message}";
            return Array.Empty<byte>();
        }
        return result ?? Array.Empty<byte>();
    }

    // ---------------------------------------------------------------- LibreOffice

    private byte[] ConvertWithLibreOffice(string docxPath, string sofficePath, out string? error)
    {
        error = null;
        var workDir = Path.Combine(_paths.TempDir, "lo_" + Guid.NewGuid().ToString("N"));
        var outDir = Path.Combine(workDir, "out");
        var profileDir = Path.Combine(workDir, "profile");
        Directory.CreateDirectory(outDir);
        Directory.CreateDirectory(profileDir);

        var expected = Path.Combine(outDir, Path.GetFileNameWithoutExtension(docxPath) + ".pdf");
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = sofficePath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = workDir
            };
            startInfo.ArgumentList.Add("--headless");
            startInfo.ArgumentList.Add("--norestore");
            startInfo.ArgumentList.Add("--nolockcheck");
            startInfo.ArgumentList.Add("--nodefault");
            startInfo.ArgumentList.Add("--nofirststartwizard");
            // A private profile keeps concurrent/repeated conversions from fighting over ~/.config.
            startInfo.ArgumentList.Add("-env:UserInstallation=" + new Uri(profileDir).AbsoluteUri);
            startInfo.ArgumentList.Add("--convert-to");
            startInfo.ArgumentList.Add("pdf");
            startInfo.ArgumentList.Add("--outdir");
            startInfo.ArgumentList.Add(outDir);
            startInfo.ArgumentList.Add(docxPath);

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                error = "无法启动 LibreOffice 进程。";
                return Array.Empty<byte>();
            }

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromSeconds(_timeoutSeconds)))
            {
                try { process.Kill(true); } catch { }
                error = $"LibreOffice 转换超时（{_timeoutSeconds} 秒）。";
                return Array.Empty<byte>();
            }

            // Some builds of soffice.exe detach and return before the PDF is written.
            if (!File.Exists(expected) && process.ExitCode == 0)
            {
                var deadline = DateTime.UtcNow.AddSeconds(_timeoutSeconds);
                while (!File.Exists(expected) && DateTime.UtcNow < deadline)
                    Thread.Sleep(200);
            }

            string output;
            try { output = (stdout.GetAwaiter().GetResult() + "\n" + stderr.GetAwaiter().GetResult()).Trim(); }
            catch { output = ""; }

            if (process.ExitCode != 0 || !File.Exists(expected))
            {
                var reason = string.IsNullOrWhiteSpace(output) ? $"退出码 {process.ExitCode}" : output;
                error = "LibreOffice 转换失败：" + Tail(reason, 400);
                return Array.Empty<byte>();
            }

            // The converter may still be flushing the file.
            for (var attempt = 0; ; attempt++)
            {
                try { return File.ReadAllBytes(expected); }
                catch (IOException) when (attempt < 9) { Thread.Sleep(200); }
            }
        }
        catch (Exception ex)
        {
            error = $"LibreOffice 转换失败：{ex.Message}";
            return Array.Empty<byte>();
        }
        finally
        {
            try { Directory.Delete(workDir, true); } catch { /* best effort */ }
        }
    }

    private static string Tail(string text, int max)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= max ? trimmed : "…" + trimmed[^max..];
    }
}
