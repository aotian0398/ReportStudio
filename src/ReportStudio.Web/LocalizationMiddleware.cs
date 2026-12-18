using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ReportStudio.Localization;

namespace ReportStudio;

/// <summary>
/// Applies Accept-Language for the whole request and localizes message-bearing string
/// fields in JSON API responses. Binary downloads pass straight through without buffering.
/// </summary>
public sealed class LocalizationMiddleware
{
    private readonly RequestDelegate _next;

    private static readonly HashSet<string> MessageProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "error",
        "message",
        "note",
        "warning",
        "warnings",
        "lastMessage",
        "errorMessage",
        "displayName",
        "connectionHint",
        "location",
    };

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public LocalizationMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var language = Loc.ResolveLanguage(context.Request.Headers.AcceptLanguage.ToString());
        using var scope = Loc.UseLanguage(language);

        if (string.Equals(language, Loc.DefaultLanguage, StringComparison.OrdinalIgnoreCase) ||
            !context.Request.Path.StartsWithSegments("/api"))
        {
            await _next(context);
            return;
        }

        context.Response.Headers.ContentLanguage = language;
        var originalBody = context.Response.Body;
        var proxy = new LocalizingResponseStream(context, originalBody);
        context.Response.Body = proxy;
        try
        {
            await _next(context);
            await proxy.FinishAsync();
        }
        finally
        {
            context.Response.Body = originalBody;
        }
    }

    private static void LocalizeNode(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(pair => pair.Key).ToList())
            {
                var value = obj[key];
                if (MessageProperties.Contains(key))
                {
                    obj[key] = LocalizeValue(value);
                    continue;
                }
                if (value is JsonObject or JsonArray) LocalizeNode(value);
            }
            return;
        }
        if (node is JsonArray arr)
        {
            foreach (var item in arr)
            {
                if (item is JsonObject or JsonArray) LocalizeNode(item);
            }
        }
    }

    private static JsonNode? LocalizeValue(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var text))
            return JsonValue.Create(Loc.Translate(text));
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(pair => pair.Key).ToList())
                obj[key] = LocalizeValue(obj[key]);
            return obj;
        }
        if (node is JsonArray arr)
        {
            for (var i = 0; i < arr.Count; i++) arr[i] = LocalizeValue(arr[i]);
            return arr;
        }
        return node;
    }

    private sealed class LocalizingResponseStream : Stream
    {
        private readonly HttpContext _context;
        private readonly Stream _inner;
        private bool _decided;
        private bool _buffered;
        private MemoryStream? _memory;
        private bool _finished;

        public LocalizingResponseStream(HttpContext context, Stream inner)
        {
            _context = context;
            _inner = inner;
        }

        private bool ShouldBuffer()
        {
            if (_decided) return _buffered;
            _decided = true;
            var contentType = _context.Response.ContentType ?? "";
            _buffered = contentType.Contains("json", StringComparison.OrdinalIgnoreCase);
            if (_buffered) _memory = new MemoryStream();
            return _buffered;
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
            if (_decided && !_buffered) _inner.Flush();
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            if (_decided && !_buffered) return _inner.FlushAsync(cancellationToken);
            return Task.CompletedTask;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (ShouldBuffer()) _memory!.Write(buffer, offset, count);
            else _inner.Write(buffer, offset, count);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (ShouldBuffer())
            {
                _memory!.Write(buffer, offset, count);
                return Task.CompletedTask;
            }
            return _inner.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (ShouldBuffer())
            {
                _memory!.Write(buffer.Span);
                return ValueTask.CompletedTask;
            }
            return _inner.WriteAsync(buffer, cancellationToken);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public async Task FinishAsync()
        {
            if (_finished) return;
            _finished = true;
            if (!_decided || !_buffered)
            {
                await _inner.FlushAsync();
                return;
            }

            var original = _memory!.ToArray();
            var data = original;
            if (original.Length > 0)
            {
                try
                {
                    var node = JsonNode.Parse(original);
                    if (node is not null)
                    {
                        LocalizeNode(node);
                        data = JsonSerializer.SerializeToUtf8Bytes(node, SerializerOptions);
                    }
                }
                catch (JsonException)
                {
                    data = original;
                }
            }

            _context.Response.ContentLength = data.Length;
            if (data.Length > 0) await _inner.WriteAsync(data);
            await _inner.FlushAsync();
        }
    }
}
