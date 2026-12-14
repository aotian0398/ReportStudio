using System.Diagnostics;
using System.Text;

namespace ReportStudio.Rendering;

/// <summary>
/// Converts a standalone HTML file to PDF with headless Chromium/Edge. Used for dashboards,
/// where Word/LibreOffice HTML import loses SVG charts and CSS layout.
/// </summary>
public static class HtmlPdfConverter
{
    private static volatile string? _configuredPath;

    public static void Configure(string? chromiumPath) =>
        _configuredPath = string.IsNullOrWhiteSpace(chromiumPath) ? null : chromiumPath.Trim();

    public static bool Available => FindChromium() is not null;

    /// <summary>Configured path first, then PATH and the common install locations.</summary>
    public static string? FindChromium(string? configuredPath = null)
    {
        var configured = configuredPath ?? _configuredPath;
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;

        var names = OperatingSystem.IsWindows()
            ? new[] { "msedge.exe", "chrome.exe", "chromium.exe" }
            : new[] { "chromium", "chromium-browser", "google-chrome", "google-chrome-stable", "microsoft-edge" };

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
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
            if (File.Exists(candidate)) return candidate;
        return null;
    }

    private static IEnumerable<string> KnownLocations()
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var root in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                         Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                     })
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                yield return Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe");
                yield return Path.Combine(root, "Google", "Chrome", "Application", "chrome.exe");
                yield return Path.Combine(root, "Chromium", "Application", "chrome.exe");
            }
            yield break;
        }

        if (OperatingSystem.IsMacOS())
        {
            yield return "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";
            yield return "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge";
            yield return "/Applications/Chromium.app/Contents/MacOS/Chromium";
            yield break;
        }

        yield return "/usr/bin/chromium";
        yield return "/usr/bin/chromium-browser";
        yield return "/usr/bin/google-chrome";
        yield return "/usr/bin/google-chrome-stable";
        yield return "/usr/bin/microsoft-edge";
        yield return "/snap/bin/chromium";
    }

    /// <summary>
    /// Renders the HTML at exactly <paramref name="width"/> × <paramref name="height"/> and captures
    /// it as a PNG — used by the dashboard "导出图片" action.
    /// </summary>
    public static byte[] ToPng(string htmlPath, int width, int height, int timeoutSeconds, out string? error)
    {
        error = null;
        var chromium = FindChromium();
        if (chromium is null)
        {
            error = "未找到 Chromium / Edge / Chrome。导出图片需要 Chromium（可配置 Pdf:ChromiumPath），也可以先导出 HTML。";
            return Array.Empty<byte>();
        }

        var workDir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(htmlPath)) ?? Path.GetTempPath(),
            "png_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        var output = Path.Combine(workDir, "dashboard.png");
        var profile = Path.Combine(workDir, "profile");
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = chromium,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("--headless=new");
            startInfo.ArgumentList.Add("--disable-gpu");
            startInfo.ArgumentList.Add("--no-sandbox");
            startInfo.ArgumentList.Add("--hide-scrollbars");
            startInfo.ArgumentList.Add("--force-device-scale-factor=2");
            startInfo.ArgumentList.Add($"--window-size={Math.Clamp(width, 200, 6000)},{Math.Clamp(height, 200, 6000)}");
            startInfo.ArgumentList.Add("--virtual-time-budget=2500");
            startInfo.ArgumentList.Add("--user-data-dir=" + profile);
            startInfo.ArgumentList.Add("--screenshot=" + output);
            startInfo.ArgumentList.Add(new Uri(Path.GetFullPath(htmlPath)).AbsoluteUri);

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                error = "无法启动 Chromium 进程。";
                return Array.Empty<byte>();
            }

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 15, 300))))
            {
                try { process.Kill(true); } catch { }
                error = $"Chromium 导出图片超时（{timeoutSeconds} 秒）。";
                return Array.Empty<byte>();
            }

            string log;
            try { log = stdout.Result + stderr.Result; } catch { log = ""; }
            if (!File.Exists(output))
            {
                error = "Chromium 没有生成图片。" + (log.Length > 0 ? " " + log.Trim() : "");
                return Array.Empty<byte>();
            }

            return File.ReadAllBytes(output);
        }
        finally
        {
            try { Directory.Delete(workDir, true); } catch { }
        }
    }

    public static byte[] ToPdf(string htmlPath, int timeoutSeconds, out string? error)
    {
        error = null;
        var chromium = FindChromium();
        if (chromium is null)
        {
            error = "未找到 Chromium / Edge / Chrome。看板 PDF 需要 Chromium（可配置 Pdf:ChromiumPath），也可以先导出 HTML 离线查看。";
            return Array.Empty<byte>();
        }

        var workDir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(htmlPath)) ?? Path.GetTempPath(),
            "pdf_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        var output = Path.Combine(workDir, "dashboard.pdf");
        var profile = Path.Combine(workDir, "profile");
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = chromium,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("--headless=new");
            startInfo.ArgumentList.Add("--disable-gpu");
            startInfo.ArgumentList.Add("--no-sandbox");
            startInfo.ArgumentList.Add("--hide-scrollbars");
            startInfo.ArgumentList.Add("--disable-extensions");
            startInfo.ArgumentList.Add("--run-all-compositor-stages-before-draw");
            startInfo.ArgumentList.Add("--virtual-time-budget=2500");
            startInfo.ArgumentList.Add("--no-pdf-header-footer");
            startInfo.ArgumentList.Add("--print-to-pdf-no-header");
            startInfo.ArgumentList.Add("--user-data-dir=" + profile);
            startInfo.ArgumentList.Add("--print-to-pdf=" + output);
            startInfo.ArgumentList.Add(new Uri(Path.GetFullPath(htmlPath)).AbsoluteUri);

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                error = "无法启动 Chromium 进程。";
                return Array.Empty<byte>();
            }

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 15, 300))))
            {
                try { process.Kill(true); } catch { }
                error = $"Chromium 导出 PDF 超时（{timeoutSeconds} 秒）。";
                return Array.Empty<byte>();
            }

            string log;
            try { log = (stdout.GetAwaiter().GetResult() + "\n" + stderr.GetAwaiter().GetResult()).Trim(); }
            catch { log = ""; }

            if (process.ExitCode != 0 || !File.Exists(output))
            {
                error = "Chromium 导出 PDF 失败：" + (string.IsNullOrWhiteSpace(log)
                    ? $"退出码 {process.ExitCode}"
                    : Tail(log, 400));
                return Array.Empty<byte>();
            }

            var bytes = File.ReadAllBytes(output);
            if (bytes.Length < 5 || Encoding.ASCII.GetString(bytes, 0, 4) != "%PDF")
            {
                error = "Chromium 生成的 PDF 无效。";
                return Array.Empty<byte>();
            }
            return bytes;
        }
        catch (Exception ex)
        {
            error = $"Chromium 导出 PDF 失败：{ex.Message}";
            return Array.Empty<byte>();
        }
        finally
        {
            try { Directory.Delete(workDir, true); } catch { /* best effort */ }
        }
    }

    private static string Tail(string text, int max)
    {
        var value = text.Trim();
        return value.Length <= max ? value : "…" + value[^max..];
    }
}
