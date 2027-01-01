using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace ReportStudio.BiAgent;

public sealed class KnowledgeStatus
{
    public bool Indexing { get; set; }
    public string Phase { get; set; } = "idle";
    public string? CurrentFile { get; set; }
    public int Progress { get; set; }
    public int TotalDocuments { get; set; }
    public int TotalChunks { get; set; }
    public int EmbeddedChunks { get; set; }
    public bool EmbeddingConfigured { get; set; }
    public string EmbeddingModel { get; set; } = "";
    public string? LastIndexedAt { get; set; }
    public string? LastError { get; set; }
}

public sealed class KnowledgeDocumentInfo
{
    public string Path { get; set; } = "";
    public string Title { get; set; } = "";
    public long Size { get; set; }
    public long Mtime { get; set; }
    public int Chunks { get; set; }
    public bool Embedded { get; set; }
    public string? Error { get; set; }
    public string UpdatedAt { get; set; } = "";
}

public sealed class KnowledgeChunk
{
    public int Ord { get; set; }
    public string Heading { get; set; } = "";
    public string Content { get; set; } = "";
    public int CharStart { get; set; }
}

public sealed class KnowledgeHit
{
    public long ChunkId { get; set; }
    public string Path { get; set; } = "";
    public string Title { get; set; } = "";
    public string Heading { get; set; } = "";
    public string Snippet { get; set; } = "";
    public string Content { get; set; } = "";
    public double Score { get; set; }
    public int? KeywordRank { get; set; }
    public int? VectorRank { get; set; }
}

public sealed class KnowledgeSearchResult
{
    public string Query { get; set; } = "";
    public string Mode { get; set; } = "hybrid";
    public bool EmbeddingUsed { get; set; }
    public string? Warning { get; set; }
    public List<KnowledgeHit> Hits { get; set; } = new();
}

/// <summary>
/// Workspace knowledge base: documents under <c>{workspace}/knowledge</c> are extracted, chunked
/// and stored in SQLite (<c>state/kb.db</c>) with an FTS5 trigram index and optional embedding
/// vectors from any OpenAI-compatible <c>/embeddings</c> endpoint. Search fuses BM25 keyword
/// ranking with cosine similarity (reciprocal rank fusion) and degrades to keyword-only when no
/// embedding model is configured or reachable.
/// </summary>
public sealed class KnowledgeBase
{
    private readonly string _root;
    private readonly string _knowledgeDir;
    private readonly string _dbPath;
    private readonly Func<IEmbeddingClient?> _embeddingProvider;
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly object _statusLock = new();
    private readonly object _cacheLock = new();
    private KnowledgeStatus _status = new() { Phase = "idle" };

    private string _cacheModel = "";
    private long _cacheVersion = -1;
    private long _vectorVersion;
    private List<(long ChunkId, float[] Vector)> _vectorCache = new();

    public KnowledgeBase(string workspaceRoot, Func<IEmbeddingClient?>? embeddingProvider = null)
    {
        _root = Path.GetFullPath(workspaceRoot);
        _knowledgeDir = Path.Combine(_root, "knowledge");
        var stateDir = Path.Combine(_root, "state");
        Directory.CreateDirectory(_knowledgeDir);
        Directory.CreateDirectory(stateDir);
        _dbPath = Path.Combine(stateDir, "kb.db");
        _embeddingProvider = embeddingProvider ?? (() => null);
        Initialize();
    }

    public string KnowledgeDirectory => _knowledgeDir;
    public string DatabasePath => _dbPath;

    /// <summary>
    /// Optional hook executed inside the sync before files are enumerated (used to regenerate the
    /// read-only mirrors of saved definitions). Exceptions are swallowed so indexing continues.
    /// </summary>
    public Action? BeforeSync { get; set; }

    // ------------------------------------------------------------------ schema

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Pooling = false,
            DefaultTimeout = 15
        }.ToString());
        connection.Open();
        return connection;
    }

    private void Initialize()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS documents (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              path TEXT NOT NULL UNIQUE,
              title TEXT NOT NULL DEFAULT '',
              mtime INTEGER NOT NULL DEFAULT 0,
              size INTEGER NOT NULL DEFAULT 0,
              sha TEXT NOT NULL DEFAULT '',
              text TEXT NOT NULL DEFAULT '',
              chunk_count INTEGER NOT NULL DEFAULT 0,
              embedded_model TEXT NOT NULL DEFAULT '',
              updated_at TEXT NOT NULL DEFAULT '',
              error TEXT
            );
            CREATE TABLE IF NOT EXISTS chunks (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              doc_id INTEGER NOT NULL,
              ord INTEGER NOT NULL,
              heading TEXT NOT NULL DEFAULT '',
              content TEXT NOT NULL,
              char_start INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS idx_kb_chunks_doc ON chunks(doc_id);
            CREATE VIRTUAL TABLE IF NOT EXISTS chunks_fts USING fts5(
              chunk_id UNINDEXED, heading, content, tokenize='trigram'
            );
            CREATE TABLE IF NOT EXISTS vectors (
              chunk_id INTEGER PRIMARY KEY,
              model TEXT NOT NULL,
              dim INTEGER NOT NULL,
              vector BLOB NOT NULL
            );
            """;
        command.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ status

    public KnowledgeStatus GetStatus()
    {
        var client = _embeddingProvider();
        KnowledgeStatus status;
        lock (_statusLock)
        {
            status = new KnowledgeStatus
            {
                Indexing = _status.Indexing,
                Phase = _status.Phase,
                CurrentFile = _status.CurrentFile,
                Progress = _status.Progress,
                LastIndexedAt = _status.LastIndexedAt,
                LastError = _status.LastError
            };
        }
        status.EmbeddingConfigured = client is not null;
        status.EmbeddingModel = client?.Model ?? "";
        try
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT (SELECT COUNT(*) FROM documents),
                       (SELECT COUNT(*) FROM chunks),
                       (SELECT COUNT(*) FROM vectors WHERE model = $model);
                """;
            command.Parameters.AddWithValue("$model", status.EmbeddingModel);
            using var reader = command.ExecuteReader();
            if (reader.Read())
            {
                status.TotalDocuments = reader.GetInt32(0);
                status.TotalChunks = reader.GetInt32(1);
                status.EmbeddedChunks = reader.GetInt32(2);
            }
        }
        catch
        {
            // Status must never throw (the settings page polls it).
        }
        return status;
    }

    // ------------------------------------------------------------------ documents

    public List<KnowledgeDocumentInfo> ListDocuments()
    {
        var result = new List<KnowledgeDocumentInfo>();
        var model = _embeddingProvider()?.Model ?? "";
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT path, title, size, mtime, chunk_count, embedded_model, error, updated_at
            FROM documents ORDER BY path;
            """;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new KnowledgeDocumentInfo
            {
                Path = reader.GetString(0),
                Title = reader.GetString(1),
                Size = reader.GetInt64(2),
                Mtime = reader.GetInt64(3),
                Chunks = reader.GetInt32(4),
                Embedded = model.Length > 0 && string.Equals(reader.GetString(5), model, StringComparison.Ordinal),
                Error = reader.IsDBNull(6) ? null : reader.GetString(6),
                UpdatedAt = reader.GetString(7)
            });
        }
        return result;
    }

    public string? GetDocumentText(string path)
    {
        var rel = NormalizeRelative(path);
        if (rel is null) return null;
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT text FROM documents WHERE path = $path;";
        command.Parameters.AddWithValue("$path", rel);
        return command.ExecuteScalar() as string;
    }

    public bool DeleteDocument(string path)
    {
        var rel = NormalizeRelative(path);
        if (rel is null) return false;
        var full = Path.Combine(_knowledgeDir, rel.Replace('/', Path.DirectorySeparatorChar));
        var removed = false;
        try
        {
            if (File.Exists(full))
            {
                File.Delete(full);
                removed = true;
            }
        }
        catch
        {
            return false;
        }
        using var connection = Open();
        DeleteDocumentRows(connection, rel);
        Interlocked.Increment(ref _vectorVersion);
        return removed;
    }

    private static void DeleteDocumentRows(SqliteConnection connection, string relPath)
    {
        using var transaction = connection.BeginTransaction();
        using var find = connection.CreateCommand();
        find.Transaction = transaction;
        find.CommandText = "SELECT id FROM documents WHERE path = $path;";
        find.Parameters.AddWithValue("$path", relPath);
        var docId = find.ExecuteScalar() as long?;
        if (docId is not null)
        {
            DeleteChunks(connection, transaction, docId.Value);
            using var deleteDoc = connection.CreateCommand();
            deleteDoc.Transaction = transaction;
            deleteDoc.CommandText = "DELETE FROM documents WHERE id = $id;";
            deleteDoc.Parameters.AddWithValue("$id", docId.Value);
            deleteDoc.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private static void DeleteChunks(SqliteConnection connection, SqliteTransaction transaction, long docId)
    {
        using var fts = connection.CreateCommand();
        fts.Transaction = transaction;
        fts.CommandText = "DELETE FROM chunks_fts WHERE chunk_id IN (SELECT id FROM chunks WHERE doc_id = $doc);";
        fts.Parameters.AddWithValue("$doc", docId);
        fts.ExecuteNonQuery();
        using var vectors = connection.CreateCommand();
        vectors.Transaction = transaction;
        vectors.CommandText = "DELETE FROM vectors WHERE chunk_id IN (SELECT id FROM chunks WHERE doc_id = $doc);";
        vectors.Parameters.AddWithValue("$doc", docId);
        vectors.ExecuteNonQuery();
        using var chunks = connection.CreateCommand();
        chunks.Transaction = transaction;
        chunks.CommandText = "DELETE FROM chunks WHERE doc_id = $doc;";
        chunks.Parameters.AddWithValue("$doc", docId);
        chunks.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ adding files

    /// <summary>Copies files / directories into <c>knowledge/</c>; returns workspace-relative knowledge paths.</summary>
    public List<string> AddPaths(IEnumerable<string> sourcePaths)
    {
        var added = new List<string>();
        foreach (var raw in sourcePaths ?? Enumerable.Empty<string>())
        {
            var source = (raw ?? "").Trim().Trim('"');
            if (source.Length == 0) continue;
            try
            {
                if (File.Exists(source))
                {
                    var target = CopyKnowledgeFile(source, Path.GetFileName(source));
                    if (target is not null) added.Add(target);
                }
                else if (Directory.Exists(source))
                {
                    var folderName = new DirectoryInfo(source).Name;
                    foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                    {
                        if (!KnowledgeExtractor.IsSupported(file)) continue;
                        var relative = Path.GetRelativePath(source, file);
                        if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                            .Any(segment => segment.StartsWith('.') || segment.StartsWith('~'))) continue;
                        var target = CopyKnowledgeFile(file, Path.Combine(folderName, relative));
                        if (target is not null) added.Add(target);
                    }
                }
            }
            catch
            {
                // A single unreadable path must not abort the whole import.
            }
        }
        return added;
    }

    /// <summary>
    /// Adds uploaded documents (for example multipart form files from the desktop enterprise mode)
    /// directly into <c>knowledge/</c>. Returns workspace-relative knowledge paths; identical
    /// content keeps the existing file, different content with the same name gets a unique suffix.
    /// </summary>
    public List<string> AddUploadedFiles(IEnumerable<(string Name, byte[] Content)> files)
    {
        var added = new List<string>();
        foreach (var (rawName, content) in files ?? Enumerable.Empty<(string Name, byte[] Content)>())
        {
            try
            {
                var name = SanitizeSegment(Path.GetFileName((rawName ?? "").Replace('\\', '/')));
                if (name.Length == 0 || content is null || content.LongLength == 0 ||
                    content.LongLength > KnowledgeExtractor.MaxFileBytes || !KnowledgeExtractor.IsSupported(name)) continue;
                Directory.CreateDirectory(_knowledgeDir);
                var targetFull = Path.Combine(_knowledgeDir, name);
                if (File.Exists(targetFull) && new FileInfo(targetFull).Length == content.LongLength &&
                    File.ReadAllBytes(targetFull).AsSpan().SequenceEqual(content))
                {
                    added.Add(name);
                    continue;
                }
                targetFull = UniquePath(targetFull);
                File.WriteAllBytes(targetFull, content);
                added.Add(Path.GetFileName(targetFull));
            }
            catch
            {
                // A single bad upload must not abort the whole batch.
            }
        }
        return added;
    }

    private string? CopyKnowledgeFile(string sourceFile, string relativeName)
    {
        if (!KnowledgeExtractor.IsSupported(sourceFile)) return null;
        var info = new FileInfo(sourceFile);
        if (!info.Exists || info.Length > KnowledgeExtractor.MaxFileBytes) return null;

        var safeParts = relativeName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(SanitizeSegment).Where(part => part.Length > 0).ToList();
        if (safeParts.Count == 0) return null;
        var targetRel = string.Join('/', safeParts);
        var targetFull = Path.Combine(_knowledgeDir, targetRel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(targetFull)!);

        // Same content already imported: keep the existing document.
        if (File.Exists(targetFull) && new FileInfo(targetFull).Length == info.Length)
        {
            if (HashFile(sourceFile) == HashFile(targetFull)) return targetRel;
        }
        targetFull = UniquePath(targetFull);
        File.Copy(sourceFile, targetFull, overwrite: false);
        targetRel = Path.GetRelativePath(_knowledgeDir, targetFull).Replace(Path.DirectorySeparatorChar, '/');
        return targetRel;
    }

    private static string SanitizeSegment(string segment)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(segment.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
        if (cleaned is "." or "..") return "";
        return cleaned.Length > 120 ? cleaned[..120] : cleaned;
    }

    private static string UniquePath(string fullPath)
    {
        if (!File.Exists(fullPath)) return fullPath;
        var directory = Path.GetDirectoryName(fullPath)!;
        var name = Path.GetFileNameWithoutExtension(fullPath);
        var ext = Path.GetExtension(fullPath);
        for (var i = 2; i < 1000; i++)
        {
            var candidate = Path.Combine(directory, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(directory, $"{name}-{Guid.NewGuid():N}{ext}");
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public string WriteNote(string title, string content)
    {
        var cleanTitle = (title ?? "").Trim();
        if (cleanTitle.Length == 0) cleanTitle = "未命名笔记";
        var slug = Slug(cleanTitle);
        var relative = $"notes/{slug}.md";
        var full = Path.Combine(_knowledgeDir, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var body = $"# {cleanTitle}\n\n{(content ?? "").Trim()}\n";
        File.WriteAllText(full, body, new UTF8Encoding(false));
        return relative;
    }

    private static string Slug(string text)
    {
        var builder = new StringBuilder();
        foreach (var ch in text.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_') builder.Append(ch);
            else if (ch is ' ' or '/' or '\\' or ':' or '：' or '·') builder.Append('-');
            if (builder.Length >= 48) break;
        }
        var slug = builder.ToString().Trim('-');
        if (slug.Length == 0) slug = "note";
        return slug + "-" + ShortHash(text)[..6];
    }

    private static string ShortHash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? ""))).ToLowerInvariant();

    // ------------------------------------------------------------------ indexing

    private sealed class DocRow
    {
        public long Id;
        public string Path = "";
        public long Mtime;
        public long Size;
        public string Sha = "";
        public string EmbeddedModel = "";
    }

    /// <summary>
    /// Incrementally indexes knowledge files and embeds changed documents. Returns false when a
    /// sync is already running. Embedding failures do not fail the keyword index: they are kept in
    /// <see cref="KnowledgeStatus.LastError"/> so search degrades to keyword-only with a warning.
    /// </summary>
    public async Task<bool> SyncAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (!await _syncLock.WaitAsync(0, cancellationToken)) return false;
        try
        {
            SetStatus(status =>
            {
                status.Indexing = true;
                status.Phase = "extracting";
                status.Progress = 0;
                status.LastError = null;
                status.CurrentFile = null;
            });
            await Task.Run(() => SyncCore(force, cancellationToken), cancellationToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            SetStatus(status =>
            {
                status.Phase = "cancelled";
                status.LastError = "索引已取消";
            });
            throw;
        }
        catch (Exception ex)
        {
            SetStatus(status =>
            {
                status.Phase = "failed";
                status.LastError = ex.Message;
            });
            throw;
        }
        finally
        {
            SetStatus(status =>
            {
                status.Indexing = false;
                status.CurrentFile = null;
            });
            Interlocked.Increment(ref _vectorVersion);
            _syncLock.Release();
        }
    }

    private void SyncCore(bool force, CancellationToken cancellationToken)
    {
        try
        {
            BeforeSync?.Invoke();
        }
        catch
        {
            // Mirror regeneration is best effort: existing knowledge documents must still index.
        }
        var files = EnumerateKnowledgeFiles();
        using var connection = Open();
        var existing = new Dictionary<string, DocRow>(StringComparer.OrdinalIgnoreCase);
        using (var load = connection.CreateCommand())
        {
            load.CommandText = "SELECT id, path, mtime, size, sha, embedded_model FROM documents;";
            using var reader = load.ExecuteReader();
            while (reader.Read())
            {
                existing[reader.GetString(1)] = new DocRow
                {
                    Id = reader.GetInt64(0),
                    Path = reader.GetString(1),
                    Mtime = reader.GetInt64(2),
                    Size = reader.GetInt64(3),
                    Sha = reader.GetString(4),
                    EmbeddedModel = reader.GetString(5)
                };
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(_knowledgeDir, file).Replace(Path.DirectorySeparatorChar, '/');
            seen.Add(rel);
            index++;
            SetStatus(status =>
            {
                status.CurrentFile = rel;
                status.Progress = files.Count == 0 ? 0 : (int)(index * 60.0 / files.Count);
            });
            try
            {
                var info = new FileInfo(file);
                existing.TryGetValue(rel, out var row);
                if (!force && row is not null && row.Mtime == info.LastWriteTimeUtc.Ticks && row.Size == info.Length)
                    continue;

                var (title, text) = KnowledgeExtractor.Extract(file);
                if (text.Length > 800_000) text = text[..800_000];
                var sha = ShortHash(title + "\u0001" + text);
                if (!force && row is not null && row.Sha == sha)
                {
                    using var touch = connection.CreateCommand();
                    touch.CommandText = "UPDATE documents SET mtime = $mtime, size = $size, updated_at = $now, error = NULL WHERE id = $id;";
                    touch.Parameters.AddWithValue("$mtime", info.LastWriteTimeUtc.Ticks);
                    touch.Parameters.AddWithValue("$size", info.Length);
                    touch.Parameters.AddWithValue("$now", Now());
                    touch.Parameters.AddWithValue("$id", row.Id);
                    touch.ExecuteNonQuery();
                    continue;
                }

                ReplaceDocument(connection, rel, title, text, info, sha, force, row);
                if (row is null)
                {
                    existing[rel] = new DocRow { Path = rel, Mtime = info.LastWriteTimeUtc.Ticks, Size = info.Length, Sha = sha };
                }
                else
                {
                    row.Mtime = info.LastWriteTimeUtc.Ticks;
                    row.Size = info.Length;
                    row.Sha = sha;
                    row.EmbeddedModel = "";
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                RecordDocumentError(connection, rel, ex.Message);
            }
        }

        foreach (var stale in existing.Keys.Where(path => !seen.Contains(path)).ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            DeleteDocumentRows(connection, stale);
        }

        // Vector phase.
        var client = _embeddingProvider();
        if (client is null || client.Model.Length == 0)
        {
            SetStatus(status =>
            {
                status.Phase = "done";
                status.Progress = 100;
                status.LastIndexedAt = Now();
            });
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        SetStatus(status =>
        {
            status.Phase = "embedding";
            status.Progress = 60;
            status.CurrentFile = null;
        });
        try
        {
            EmbedPending(connection, client, cancellationToken);
            SetStatus(status =>
            {
                status.Phase = "done";
                status.Progress = 100;
                status.LastIndexedAt = Now();
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetStatus(status =>
            {
                status.Phase = "done";
                status.Progress = 100;
                status.LastIndexedAt = Now();
                status.LastError = "向量化失败（已保留关键词检索）：" + ex.Message;
            });
        }
    }

    private void ReplaceDocument(SqliteConnection connection, string rel, string title, string text, FileInfo info,
        string sha, bool force, DocRow? row)
    {
        var chunks = ChunkText(text);
        using var transaction = connection.BeginTransaction();
        long docId;
        if (row is not null)
        {
            docId = row.Id;
            DeleteChunks(connection, transaction, docId);
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE documents SET title = $title, mtime = $mtime, size = $size, sha = $sha, text = $text,
                  chunk_count = $chunks, embedded_model = '', updated_at = $now, error = NULL WHERE id = $id;
                """;
            update.Parameters.AddWithValue("$title", title);
            update.Parameters.AddWithValue("$mtime", info.LastWriteTimeUtc.Ticks);
            update.Parameters.AddWithValue("$size", info.Length);
            update.Parameters.AddWithValue("$sha", sha);
            update.Parameters.AddWithValue("$text", text);
            update.Parameters.AddWithValue("$chunks", chunks.Count);
            update.Parameters.AddWithValue("$now", Now());
            update.Parameters.AddWithValue("$id", docId);
            update.ExecuteNonQuery();
        }
        else
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO documents (path, title, mtime, size, sha, text, chunk_count, embedded_model, updated_at, error)
                VALUES ($path, $title, $mtime, $size, $sha, $text, $chunks, '', $now, NULL);
                """;
            insert.Parameters.AddWithValue("$path", rel);
            insert.Parameters.AddWithValue("$title", title);
            insert.Parameters.AddWithValue("$mtime", info.LastWriteTimeUtc.Ticks);
            insert.Parameters.AddWithValue("$size", info.Length);
            insert.Parameters.AddWithValue("$sha", sha);
            insert.Parameters.AddWithValue("$text", text);
            insert.Parameters.AddWithValue("$chunks", chunks.Count);
            insert.Parameters.AddWithValue("$now", Now());
            insert.ExecuteNonQuery();
            using var lastId = connection.CreateCommand();
            lastId.Transaction = transaction;
            lastId.CommandText = "SELECT last_insert_rowid();";
            docId = Convert.ToInt64(lastId.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        foreach (var chunk in chunks)
        {
            using var insertChunk = connection.CreateCommand();
            insertChunk.Transaction = transaction;
            insertChunk.CommandText = """
                INSERT INTO chunks (doc_id, ord, heading, content, char_start) VALUES ($doc, $ord, $heading, $content, $start);
                """;
            insertChunk.Parameters.AddWithValue("$doc", docId);
            insertChunk.Parameters.AddWithValue("$ord", chunk.Ord);
            insertChunk.Parameters.AddWithValue("$heading", chunk.Heading);
            insertChunk.Parameters.AddWithValue("$content", chunk.Content);
            insertChunk.Parameters.AddWithValue("$start", chunk.CharStart);
            insertChunk.ExecuteNonQuery();
            using var lastChunk = connection.CreateCommand();
            lastChunk.Transaction = transaction;
            lastChunk.CommandText = "SELECT last_insert_rowid();";
            var chunkId = Convert.ToInt64(lastChunk.ExecuteScalar(), CultureInfo.InvariantCulture);
            using var insertFts = connection.CreateCommand();
            insertFts.Transaction = transaction;
            insertFts.CommandText = "INSERT INTO chunks_fts (chunk_id, heading, content) VALUES ($id, $heading, $content);";
            insertFts.Parameters.AddWithValue("$id", chunkId);
            insertFts.Parameters.AddWithValue("$heading", chunk.Heading);
            insertFts.Parameters.AddWithValue("$content", chunk.Content);
            insertFts.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private void RecordDocumentError(SqliteConnection connection, string rel, string message)
    {
        try
        {
            using var transaction = connection.BeginTransaction();
            using var find = connection.CreateCommand();
            find.Transaction = transaction;
            find.CommandText = "SELECT id FROM documents WHERE path = $path;";
            find.Parameters.AddWithValue("$path", rel);
            var id = find.ExecuteScalar() as long?;
            if (id is not null)
            {
                DeleteChunks(connection, transaction, id.Value);
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = "UPDATE documents SET chunk_count = 0, embedded_model = '', error = $error, updated_at = $now WHERE id = $id;";
                update.Parameters.AddWithValue("$error", message.Length > 300 ? message[..300] : message);
                update.Parameters.AddWithValue("$now", Now());
                update.Parameters.AddWithValue("$id", id.Value);
                update.ExecuteNonQuery();
            }
            else
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO documents (path, title, mtime, size, sha, text, chunk_count, embedded_model, updated_at, error)
                    VALUES ($path, $title, 0, 0, '', '', 0, '', $now, $error);
                    """;
                insert.Parameters.AddWithValue("$path", rel);
                insert.Parameters.AddWithValue("$title", Path.GetFileNameWithoutExtension(rel));
                insert.Parameters.AddWithValue("$now", Now());
                insert.Parameters.AddWithValue("$error", message.Length > 300 ? message[..300] : message);
                insert.ExecuteNonQuery();
            }
            transaction.Commit();
        }
        catch
        {
            // Recording the error must never abort the sync.
        }
    }

    private void EmbedPending(SqliteConnection connection, IEmbeddingClient client, CancellationToken cancellationToken)
    {
        var pending = new List<long>();
        using (var find = connection.CreateCommand())
        {
            find.CommandText = "SELECT id FROM documents WHERE chunk_count > 0 AND embedded_model <> $model ORDER BY id;";
            find.Parameters.AddWithValue("$model", client.Model);
            using var reader = find.ExecuteReader();
            while (reader.Read()) pending.Add(reader.GetInt64(0));
        }
        var done = 0;
        foreach (var docId in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunks = new List<(long Id, string Heading, string Content)>();
            using (var load = connection.CreateCommand())
            {
                load.CommandText = "SELECT id, heading, content FROM chunks WHERE doc_id = $doc ORDER BY ord;";
                load.Parameters.AddWithValue("$doc", docId);
                using var reader = load.ExecuteReader();
                while (reader.Read()) chunks.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2)));
            }
            const int batchSize = 16;
            for (var offset = 0; offset < chunks.Count; offset += batchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var batch = chunks.Skip(offset).Take(batchSize).ToList();
                var inputs = batch.Select(chunk =>
                    string.IsNullOrWhiteSpace(chunk.Heading) ? chunk.Content : chunk.Heading + "\n" + chunk.Content).ToList();
                var vectors = client.EmbedAsync(inputs, cancellationToken).GetAwaiter().GetResult();
                using var transaction = connection.BeginTransaction();
                for (var i = 0; i < batch.Count && i < vectors.Length; i++)
                {
                    using var upsert = connection.CreateCommand();
                    upsert.Transaction = transaction;
                    upsert.CommandText = """
                        INSERT INTO vectors (chunk_id, model, dim, vector) VALUES ($chunk, $model, $dim, $vector)
                        ON CONFLICT(chunk_id) DO UPDATE SET model = excluded.model, dim = excluded.dim, vector = excluded.vector;
                        """;
                    upsert.Parameters.AddWithValue("$chunk", batch[i].Id);
                    upsert.Parameters.AddWithValue("$model", client.Model);
                    upsert.Parameters.AddWithValue("$dim", vectors[i].Length);
                    upsert.Parameters.AddWithValue("$vector", ToBlob(vectors[i]));
                    upsert.ExecuteNonQuery();
                }
                using (var mark = connection.CreateCommand())
                {
                    mark.Transaction = transaction;
                    mark.CommandText = "UPDATE documents SET embedded_model = $model, updated_at = $now WHERE id = $doc;";
                    mark.Parameters.AddWithValue("$model", client.Model);
                    mark.Parameters.AddWithValue("$now", Now());
                    mark.Parameters.AddWithValue("$doc", docId);
                    mark.ExecuteNonQuery();
                }
                transaction.Commit();
            }
            done++;
            SetStatus(status =>
            {
                var total = Math.Max(1, pending.Count);
                status.Progress = 60 + (int)(35.0 * Math.Min(1.0, (double)done / total));
            });
        }
    }

    private List<string> EnumerateKnowledgeFiles()
    {
        var result = new List<string>();
        if (!Directory.Exists(_knowledgeDir)) return result;
        foreach (var file in Directory.EnumerateFiles(_knowledgeDir, "*", SearchOption.AllDirectories))
        {
            if (!KnowledgeExtractor.IsSupported(file)) continue;
            var relative = Path.GetRelativePath(_knowledgeDir, file);
            if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(segment => segment.StartsWith('.') || segment.StartsWith('~'))) continue;
            try
            {
                if (new FileInfo(file).Length > KnowledgeExtractor.MaxFileBytes) continue;
            }
            catch
            {
                continue;
            }
            result.Add(file);
        }
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    // ------------------------------------------------------------------ chunking

    public static List<KnowledgeChunk> ChunkText(string text)
    {
        const int maxChars = 1100;
        const int overlapChars = 120;
        var chunks = new List<KnowledgeChunk>();
        var normalized = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var headings = new SortedDictionary<int, string>();
        var buffer = new StringBuilder();
        var bufferStart = 0;
        var offset = 0;

        string CurrentHeading() => string.Join(" / ", headings.Values.Where(value => value.Length > 0));

        void Emit(string body, int start)
        {
            var content = body.Trim();
            if (content.Length == 0) return;
            var heading = CurrentHeading();
            if (content.Length > maxChars + 200)
            {
                var pos = 0;
                while (pos < content.Length)
                {
                    var take = Math.Min(maxChars, content.Length - pos);
                    var piece = content.Substring(pos, take).Trim();
                    if (piece.Length > 0)
                        chunks.Add(new KnowledgeChunk { Ord = chunks.Count, Heading = heading, Content = piece, CharStart = start + pos });
                    if (pos + take >= content.Length) break;
                    pos += take - overlapChars;
                }
            }
            else
            {
                chunks.Add(new KnowledgeChunk { Ord = chunks.Count, Heading = heading, Content = content, CharStart = start });
            }
        }

        string TakeTail(string body) => body.Length > overlapChars ? body[^overlapChars..] : "";

        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd();
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith('#'))
            {
                var level = 0;
                while (level < trimmed.Length && trimmed[level] == '#') level++;
                if (level is >= 1 and <= 6 && trimmed.Length > level && trimmed[level] == ' ')
                {
                    if (buffer.Length >= 400)
                    {
                        var previous = buffer.ToString();
                        Emit(previous, bufferStart);
                        buffer.Clear();
                        buffer.Append(TakeTail(previous.Trim()));
                        if (buffer.Length > 0) buffer.AppendLine();
                        bufferStart = offset;
                    }
                    foreach (var key in headings.Keys.Where(key => key >= level).ToList()) headings.Remove(key);
                    headings[level] = trimmed[(level + 1)..].Trim();
                }
            }
            if (buffer.Length > 0 && buffer.Length + line.Length + 1 > maxChars)
            {
                var previous = buffer.ToString();
                Emit(previous, bufferStart);
                buffer.Clear();
                var tail = TakeTail(previous.Trim());
                if (tail.Length > 0) buffer.AppendLine(tail);
                bufferStart = Math.Max(0, offset - tail.Length);
            }
            if (buffer.Length == 0) bufferStart = offset;
            buffer.AppendLine(line);
            offset += line.Length + 1;
        }

        if (buffer.Length > 0)
        {
            var remaining = buffer.ToString().Trim();
            if (remaining.Length > 0)
            {
                var duplicate = chunks.Count > 0 && chunks[^1].Content.EndsWith(remaining, StringComparison.Ordinal);
                if (!duplicate) Emit(buffer.ToString(), bufferStart);
            }
        }
        return chunks;
    }

    // ------------------------------------------------------------------ search

    public async Task<KnowledgeSearchResult> SearchAsync(string query, int limit = 6, string? mode = null,
        CancellationToken cancellationToken = default)
    {
        var text = (query ?? "").Trim();
        var resolvedMode = (mode ?? "hybrid").Trim().ToLowerInvariant();
        if (resolvedMode is not ("hybrid" or "keyword" or "semantic")) resolvedMode = "hybrid";
        limit = Math.Clamp(limit, 1, 20);
        var result = new KnowledgeSearchResult { Query = text, Mode = resolvedMode };
        if (text.Length == 0) return result;

        var candidates = limit * 4;
        var keyword = new List<(long ChunkId, double Score)>();
        string? keywordWarning = null;
        if (resolvedMode != "semantic") keyword = KeywordSearch(text, candidates, out keywordWarning);
        if (keywordWarning is not null) result.Warning = keywordWarning;

        var vector = new List<(long ChunkId, double Score)>();
        if (resolvedMode is "semantic" or "hybrid")
        {
            var client = _embeddingProvider();
            if (client is null || client.Model.Length == 0)
            {
                result.Warning = "未配置 Embedding 模型，已降级为关键词检索。";
            }
            else
            {
                try
                {
                    var queryVector = (await client.EmbedAsync(new[] { text }, cancellationToken)).FirstOrDefault();
                    if (queryVector is null || queryVector.Length == 0)
                    {
                        result.Warning = "Embedding 服务返回空向量，已降级为关键词检索。";
                    }
                    else
                    {
                        vector = VectorSearch(client.Model, queryVector, candidates, out var vectorWarning);
                        result.EmbeddingUsed = true;
                        if (vectorWarning is not null)
                        {
                            result.Warning = result.Warning is null ? vectorWarning : result.Warning + " " + vectorWarning;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    result.Warning = $"语义检索不可用，已降级为关键词检索：{ex.Message}";
                }
            }
        }

        if (resolvedMode == "semantic" && vector.Count == 0 && keyword.Count > 0)
        {
            // Semantic mode still returns something useful when embeddings failed.
            vector = keyword;
            keyword = new List<(long ChunkId, double Score)>();
        }

        var fused = new Dictionary<long, (double Score, int? KeywordRank, int? VectorRank)>();
        for (var i = 0; i < keyword.Count; i++)
        {
            var entry = fused.TryGetValue(keyword[i].ChunkId, out var value) ? value : (0, null, null);
            entry.Score += 1.0 / (60 + i + 1);
            entry.KeywordRank = i + 1;
            fused[keyword[i].ChunkId] = entry;
        }
        for (var i = 0; i < vector.Count; i++)
        {
            var entry = fused.TryGetValue(vector[i].ChunkId, out var value) ? value : (0, null, null);
            entry.Score += 1.0 / (60 + i + 1);
            entry.VectorRank = i + 1;
            fused[vector[i].ChunkId] = entry;
        }

        var top = fused.OrderByDescending(pair => pair.Value.Score).Take(limit).ToList();
        if (top.Count == 0) return result;

        var details = LoadChunkDetails(top.Select(pair => pair.Key).ToList());
        var tokens = ExtractLikeTerms(text);
        foreach (var (chunkId, score) in top)
        {
            if (!details.TryGetValue(chunkId, out var detail)) continue;
            var rank = fused[chunkId];
            result.Hits.Add(new KnowledgeHit
            {
                ChunkId = chunkId,
                Path = detail.Path,
                Title = detail.Title,
                Heading = detail.Heading,
                Content = detail.Content,
                Snippet = BuildSnippet(detail.Content, tokens),
                Score = Math.Round(rank.Score, 6),
                KeywordRank = rank.KeywordRank,
                VectorRank = rank.VectorRank
            });
        }
        return result;
    }

    private List<(long ChunkId, double Score)> KeywordSearch(string query, int limit, out string? warning)
    {
        warning = null;
        var results = new List<(long, double)>();
        try
        {
            using var connection = Open();
            var ftsTerms = ExtractFtsTerms(query);
            if (ftsTerms.Count > 0)
            {
                try
                {
                    var expression = string.Join(" OR ", ftsTerms.Select(term => "\"" + term.Replace("\"", "\"\"") + "\""));
                    using var command = connection.CreateCommand();
                    command.CommandText = """
                        SELECT chunk_id, bm25(chunks_fts) AS score FROM chunks_fts
                        WHERE chunks_fts MATCH $q ORDER BY score LIMIT $limit;
                        """;
                    command.Parameters.AddWithValue("$q", expression);
                    command.Parameters.AddWithValue("$limit", limit);
                    using var reader = command.ExecuteReader();
                    var position = 0;
                    while (reader.Read())
                    {
                        position++;
                        results.Add((reader.GetInt64(0), -reader.GetDouble(1) + 1.0 / (position + 1)));
                    }
                }
                catch (SqliteException)
                {
                    // Trigram queries need >= 3 characters per term; fall through to LIKE below.
                    results.Clear();
                }
            }

            if (results.Count == 0)
            {
                var likeTerms = ExtractLikeTerms(query);
                if (likeTerms.Count > 0)
                {
                    using var command = connection.CreateCommand();
                    var clauses = new List<string>();
                    for (var i = 0; i < likeTerms.Count; i++)
                    {
                        clauses.Add($"(content LIKE $t{i} ESCAPE '\\' OR heading LIKE $t{i} ESCAPE '\\')");
                        command.Parameters.AddWithValue($"$t{i}", "%" + EscapeLike(likeTerms[i]) + "%");
                    }
                    command.CommandText =
                        "SELECT id, heading, content FROM chunks WHERE " + string.Join(" OR ", clauses) + " LIMIT 800;";
                    using var reader = command.ExecuteReader();
                    while (reader.Read())
                    {
                        var content = reader.GetString(2);
                        var heading = reader.GetString(1);
                        double score = 0;
                        foreach (var term in likeTerms)
                        {
                            var hits = CountOccurrences(content, term) + CountOccurrences(heading, term) * 2;
                            if (hits > 0) score += Math.Min(hits, 6);
                        }
                        if (score > 0) results.Add((reader.GetInt64(0), score));
                    }
                    results = results.OrderByDescending(item => item.Item2).Take(limit).ToList();
                }
            }
        }
        catch (Exception ex)
        {
            warning = "关键词检索失败：" + ex.Message;
        }
        return results.Select(item => (item.Item1, item.Item2)).ToList();
    }

    private List<(long ChunkId, double Score)> VectorSearch(string model, float[] queryVector, int limit, out string? warning)
    {
        warning = null;
        List<(long ChunkId, float[] Vector)> vectors;
        lock (_cacheLock)
        {
            var version = Interlocked.Read(ref _vectorVersion);
            if (_cacheVersion != version || !string.Equals(_cacheModel, model, StringComparison.Ordinal))
            {
                _vectorCache = LoadVectors(model);
                _cacheModel = model;
                _cacheVersion = version;
            }
            vectors = _vectorCache;
        }
        if (vectors.Count == 0)
        {
            warning = "知识库尚未生成向量（请重建索引或配置 Embedding 模型）。";
            return new List<(long, double)>();
        }

        var queryNorm = Math.Sqrt(queryVector.Sum(value => (double)value * value));
        if (queryNorm <= 0) return new List<(long, double)>();
        var scored = new List<(long ChunkId, double Score)>();
        var mismatched = 0;
        foreach (var (chunkId, vector) in vectors)
        {
            if (vector.Length != queryVector.Length)
            {
                mismatched++;
                continue;
            }
            double dot = 0, norm = 0;
            for (var i = 0; i < vector.Length; i++)
            {
                dot += (double)vector[i] * queryVector[i];
                norm += (double)vector[i] * vector[i];
            }
            if (norm <= 0) continue;
            scored.Add((chunkId, dot / (Math.Sqrt(norm) * queryNorm)));
        }
        if (mismatched > 0 && scored.Count == 0)
        {
            warning = "向量维度与当前 Embedding 模型不一致，请重建知识库索引。";
            return new List<(long, double)>();
        }
        return scored.OrderByDescending(item => item.Score).Take(limit).ToList();
    }

    private List<(long ChunkId, float[] Vector)> LoadVectors(string model)
    {
        var list = new List<(long, float[])>();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT chunk_id, vector FROM vectors WHERE model = $model;";
        command.Parameters.AddWithValue("$model", model);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            list.Add((reader.GetInt64(0), FromBlob((byte[])reader[1])));
        return list;
    }

    private Dictionary<long, (string Path, string Title, string Heading, string Content)> LoadChunkDetails(List<long> ids)
    {
        var map = new Dictionary<long, (string, string, string, string)>();
        if (ids.Count == 0) return map;
        using var connection = Open();
        using var command = connection.CreateCommand();
        var parameters = new List<string>();
        for (var i = 0; i < ids.Count; i++)
        {
            parameters.Add($"$id{i}");
            command.Parameters.AddWithValue($"$id{i}", ids[i]);
        }
        command.CommandText = $"""
            SELECT c.id, d.path, d.title, c.heading, c.content
            FROM chunks c JOIN documents d ON d.id = c.doc_id
            WHERE c.id IN ({string.Join(", ", parameters)});
            """;
        using var reader = command.ExecuteReader();
        while (reader.Read())
            map[reader.GetInt64(0)] = (reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4));
        return map;
    }

    // ------------------------------------------------------------------ text helpers

    private static bool IsCjk(char ch) =>
        ch is >= '\u4e00' and <= '\u9fff' or >= '\u3400' and <= '\u4dbf' or >= '\uf900' and <= '\ufaff';

    private static List<string> ExtractFtsTerms(string query)
    {
        var terms = new List<string>();
        foreach (var token in Regex.Split(query ?? "", @"[^\p{L}\p{N}_]+").Where(token => token.Length > 0))
        {
            if (token.Any(IsCjk))
            {
                for (var i = 0; i + 3 <= token.Length; i++) terms.Add(token.Substring(i, 3));
                if (token.Length >= 3) terms.Add(token);
            }
            else if (token.Length >= 2)
            {
                terms.Add(token);
            }
        }
        return terms.Distinct(StringComparer.OrdinalIgnoreCase).Take(32).ToList();
    }

    private static List<string> ExtractLikeTerms(string query)
    {
        var terms = new List<string>();
        foreach (var token in Regex.Split(query ?? "", @"[^\p{L}\p{N}_]+").Where(token => token.Length > 0))
        {
            if (token.Any(IsCjk))
            {
                if (token.Length <= 4) terms.Add(token);
                for (var i = 0; i + 2 <= token.Length; i++) terms.Add(token.Substring(i, 2));
            }
            else if (token.Length >= 2)
            {
                terms.Add(token);
            }
        }
        return terms.Distinct(StringComparer.OrdinalIgnoreCase).Take(24).ToList();
    }

    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static int CountOccurrences(string text, string term)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(term)) return 0;
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(term, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            index += term.Length;
        }
        return count;
    }

    private static string BuildSnippet(string content, List<string> tokens)
    {
        var text = (content ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (text.Length <= 320) return text;
        var hit = -1;
        foreach (var token in tokens)
        {
            var index = text.IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (index >= 0 && (hit < 0 || index < hit)) hit = index;
        }
        var start = hit < 0 ? 0 : Math.Max(0, hit - 100);
        var length = Math.Min(320, text.Length - start);
        return (start > 0 ? "…" : "") + text.Substring(start, length) + (start + length < text.Length ? "…" : "");
    }

    private static string? NormalizeRelative(string? path)
    {
        var text = (path ?? "").Trim().Replace('\\', '/');
        if (text.Length == 0 || text.StartsWith('/') || text.Contains(':')) return null;
        var parts = text.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(part => part is ".." or ".")) return null;
        return string.Join('/', parts);
    }

    private static byte[] ToBlob(float[] vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    private static float[] FromBlob(byte[] bytes)
    {
        var vector = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, vector, 0, vector.Length * sizeof(float));
        return vector;
    }

    private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private void SetStatus(Action<KnowledgeStatus> mutate)
    {
        lock (_statusLock) mutate(_status);
    }
}
