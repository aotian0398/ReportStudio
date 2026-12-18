using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ReportStudio.Localization;

/// <summary>
/// Server-side message localization based on the request's Accept-Language header.
/// Chinese source strings are the catalog keys, so existing messages keep working
/// unchanged and untranslated entries gracefully fall back to Chinese.
/// Add a language by dropping <c>Localization/messages.&lt;code&gt;.json</c> into Core;
/// the embedded resource is discovered automatically.
/// </summary>
public static class Loc
{
    public const string DefaultLanguage = "zh-CN";

    private sealed class MessageTemplate
    {
        public required string Translation { get; init; }
        public required Regex Pattern { get; init; }
        public required int[] PlaceholderIndexes { get; init; }
        public required int LiteralLength { get; init; }
    }

    private sealed class Catalog
    {
        public Dictionary<string, string> Exact { get; } = new(StringComparer.Ordinal);
        public List<MessageTemplate> Templates { get; } = new();
    }

    private static readonly AsyncLocal<string?> CurrentLanguage = new();
    private static readonly Regex PlaceholderPattern = new(@"\{(\d+)\}", RegexOptions.Compiled);
    private static readonly Lazy<Dictionary<string, Catalog>> Catalogs = new(LoadCatalogs);

    public static string LanguageCode => CurrentLanguage.Value ?? DefaultLanguage;

    public static IReadOnlyList<string> SupportedLanguages
    {
        get
        {
            var list = new List<string> { DefaultLanguage };
            list.AddRange(Catalogs.Value.Keys.OrderBy(code => code, StringComparer.OrdinalIgnoreCase));
            return list;
        }
    }

    /// <summary>Resolve an Accept-Language header to one of our resource languages.</summary>
    public static string ResolveLanguage(string? acceptLanguage)
    {
        if (string.IsNullOrWhiteSpace(acceptLanguage)) return DefaultLanguage;
        var requested = new List<(string Tag, double Quality, int Index)>();
        var index = 0;
        foreach (var rawPart in acceptLanguage.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = rawPart.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0) continue;
            var tag = parts[0].Trim().Replace('_', '-').ToLowerInvariant();
            if (tag.Length == 0 || tag == "*") continue;
            var quality = 1d;
            foreach (var parameter in parts.Skip(1))
            {
                if (!parameter.StartsWith("q=", StringComparison.OrdinalIgnoreCase)) continue;
                if (double.TryParse(parameter[2..], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                    quality = parsed;
            }
            if (quality > 0) requested.Add((tag, quality, index++));
        }

        foreach (var candidate in requested.OrderByDescending(item => item.Quality).ThenBy(item => item.Index))
        {
            var tag = candidate.Tag;
            if (tag == "zh" || tag.StartsWith("zh-", StringComparison.Ordinal)) return DefaultLanguage;

            var codes = Catalogs.Value.Keys.ToList();
            var exact = codes.FirstOrDefault(code => string.Equals(code, tag, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return exact;

            var baseTag = tag.Split('-')[0];
            var byBase = codes.FirstOrDefault(code =>
                string.Equals(code.Split('-')[0], baseTag, StringComparison.OrdinalIgnoreCase));
            if (byBase is not null) return byBase;
        }
        return DefaultLanguage;
    }

    /// <summary>Sets the ambient language for the current async flow; dispose to restore.</summary>
    public static IDisposable UseLanguage(string? acceptLanguage)
    {
        var previous = CurrentLanguage.Value;
        CurrentLanguage.Value = ResolveLanguage(acceptLanguage);
        return new LanguageScope(previous);
    }

    private sealed class LanguageScope(string? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CurrentLanguage.Value = previous;
        }
    }

    /// <summary>Translate a complete, already formatted message (or return it unchanged).</summary>
    public static string Translate(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        var language = LanguageCode;
        if (string.Equals(language, DefaultLanguage, StringComparison.OrdinalIgnoreCase)) return text;
        if (!Catalogs.Value.TryGetValue(language, out var catalog)) return text;
        return TranslateInternal(text, catalog, 0);
    }

    private const int DepthLimit = 4;

    private static string TranslateInternal(string text, Catalog catalog, int depth)
    {
        if (string.IsNullOrEmpty(text) || depth > DepthLimit) return text;
        if (catalog.Exact.TryGetValue(text, out var exact)) return exact;

        // More than one template can match when a captured value itself contains a full
        // nested message (e.g. "数据源「x」读取失败：数据源「x」中不存在列「y」。"). Prefer the
        // candidate whose first captured value is shortest so the outer wrapper wins.
        MessageTemplate? bestTemplate = null;
        Match? bestMatch = null;
        int[]? bestScore = null;
        foreach (var template in catalog.Templates)
        {
            var match = template.Pattern.Match(text);
            if (!match.Success) continue;
            var score = new int[template.PlaceholderIndexes.Length];
            for (var i = 0; i < score.Length; i++) score[i] = match.Groups[i + 1].Length;
            if (bestScore is not null && CompareScores(score, bestScore) >= 0) continue;
            bestTemplate = template;
            bestMatch = match;
            bestScore = score;
        }
        if (bestTemplate is null || bestMatch is null) return text;
        var selectedTemplate = bestTemplate;
        var selectedMatch = bestMatch;
        return PlaceholderPattern.Replace(selectedTemplate.Translation, placeholder =>
        {
            if (!int.TryParse(placeholder.Groups[1].Value, out var index)) return placeholder.Value;
            var captureIndex = Array.IndexOf(selectedTemplate.PlaceholderIndexes, index);
            if (captureIndex < 0) return placeholder.Value;
            var raw = selectedMatch.Groups[captureIndex + 1].Value;
            return depth < DepthLimit ? TranslateInternal(raw, catalog, depth + 1) : raw;
        });
    }

    private static int CompareScores(int[] left, int[] right)
    {
        var length = Math.Min(left.Length, right.Length);
        for (var i = 0; i < length; i++)
        {
            var compare = left[i].CompareTo(right[i]);
            if (compare != 0) return compare;
        }
        return left.Length.CompareTo(right.Length);
    }

    /// <summary>Translate a source template and optionally apply <see cref="string.Format"/> arguments.</summary>
    public static string T(string source, params object?[] args)
    {
        var translated = Translate(source);
        if (args.Length == 0) return translated;
        try
        {
            return string.Format(CultureInfo.InvariantCulture, translated, args);
        }
        catch (FormatException)
        {
            return translated;
        }
    }

    private static Dictionary<string, Catalog> LoadCatalogs()
    {
        var result = new Dictionary<string, Catalog>(StringComparer.OrdinalIgnoreCase);
        var assembly = typeof(Loc).Assembly;
        foreach (var resourceName in assembly.GetManifestResourceNames())
        {
            const string marker = ".messages.";
            var start = resourceName.LastIndexOf(marker, StringComparison.Ordinal);
            if (start < 0 || !resourceName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            var code = resourceName[(start + marker.Length)..^".json".Length];
            if (string.IsNullOrWhiteSpace(code)) continue;
            code = NormalizeLanguageCode(code);

            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream is null) continue;
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind != JsonValueKind.Object) continue;

            var catalog = new Catalog();
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String) continue;
                var source = property.Name;
                var translation = property.Value.GetString() ?? source;
                if (source.Length == 0 || string.Equals(source, translation, StringComparison.Ordinal)) continue;

                var matches = PlaceholderPattern.Matches(source);
                if (matches.Count == 0)
                {
                    catalog.Exact[source] = translation;
                    continue;
                }

                var pattern = new System.Text.StringBuilder("^");
                var indexes = new List<int>();
                var cursor = 0;
                foreach (Match match in matches)
                {
                    pattern.Append(Regex.Escape(source[cursor..match.Index]));
                    indexes.Add(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture));
                    pattern.Append("(.*?)");
                    cursor = match.Index + match.Length;
                }
                pattern.Append(Regex.Escape(source[cursor..])).Append('$');
                catalog.Templates.Add(new MessageTemplate
                {
                    Translation = translation,
                    Pattern = new Regex(pattern.ToString(),
                        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline),
                    PlaceholderIndexes = indexes.ToArray(),
                    LiteralLength = source.Length - matches.Cast<Match>().Sum(match => match.Length),
                });
            }
            catalog.Templates.Sort((left, right) => right.LiteralLength.CompareTo(left.LiteralLength));
            result[code] = catalog;
        }
        return result;
    }

    private static string NormalizeLanguageCode(string raw)
    {
        var code = raw.Trim().Replace('_', '-');
        if (string.Equals(code, "zh", StringComparison.OrdinalIgnoreCase) ||
            code.StartsWith("zh-", StringComparison.OrdinalIgnoreCase))
            return DefaultLanguage;
        if (code.Length == 2 && code.All(char.IsLetter))
        {
            return code.ToLowerInvariant() switch
            {
                "en" => "en-US",
                _ => code.ToLowerInvariant(),
            };
        }
        var parts = code.Split('-');
        if (parts.Length >= 2)
            return $"{parts[0].ToLowerInvariant()}-{string.Join('-', parts.Skip(1)).ToUpperInvariant()}";
        return code;
    }
}
