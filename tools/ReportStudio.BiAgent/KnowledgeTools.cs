using ReportStudio.Agent;

namespace ReportStudio.BiAgent;

/// <summary>Knowledge base tools exposed to the agent: hybrid search, reading, listing and note writing.</summary>
public static class KnowledgeTools
{
    public static IReadOnlyList<AgentTool> Create(BiWorkspace workspace) => new List<AgentTool>
    {
        new()
        {
            Name = "kb_search",
            Title = "检索知识库",
            Description = "Search the workspace knowledge base (business glossary, metric definitions, conventions, past reports and docs). Uses hybrid semantic + keyword retrieval when an embedding model is configured, and falls back to keyword search otherwise. Call this before designing a report or defining metrics so you follow the organization's vocabulary, formulas and reporting conventions; cite the returned document paths in your plan/assumptions. Returns the most relevant chunks with their document path, heading and content.",
            ParametersJson = """
            {"type":"object","properties":{
              "query":{"type":"string","description":"What you want to know, e.g. 'GMV 口径' or '月报结构规范'."},
              "limit":{"type":"integer","description":"Maximum hits to return, 1-12 (default 6)."},
              "mode":{"type":"string","enum":["hybrid","keyword","semantic"],"description":"Retrieval mode; default hybrid."}
            },"required":["query"]}
            """,
            Execute = async (args, ct) =>
            {
                try
                {
                    var query = (ToolJson.Str(args, "query") ?? "").Trim();
                    if (query.Length == 0) return ToolJson.Error("请提供 query。");
                    var limit = Math.Clamp(ToolJson.Int(args, "limit") ?? 6, 1, 12);
                    var mode = ToolJson.Str(args, "mode");
                    var result = await workspace.Knowledge.SearchAsync(query, limit, mode, ct);
                    return ToolJson.Ok(new
                    {
                        query = result.Query,
                        mode = result.Mode,
                        embeddingUsed = result.EmbeddingUsed,
                        warning = result.Warning,
                        hits = result.Hits.Select(hit => new
                        {
                            path = hit.Path,
                            title = hit.Title,
                            heading = hit.Heading,
                            snippet = hit.Snippet,
                            content = hit.Content.Length > 1400 ? hit.Content[..1400] + "…" : hit.Content,
                            score = hit.Score
                        }),
                        note = result.Hits.Count == 0
                            ? "没有找到相关知识。可以换一个关键词或 mode=keyword 再试；不要编造知识库内容。"
                            : "Use kb_read(path) to read a full document."
                    }, $"知识库检索「{query}」：{result.Hits.Count} 条结果" + (result.Warning is null ? "" : "（" + result.Warning + "）"));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return ToolJson.Error(ex.Message);
                }
            }
        },
        new()
        {
            Name = "kb_read",
            Title = "读取知识库文档",
            Description = "Read the extracted text of one knowledge base document (by the path returned from kb_search / kb_list) with line numbers. Use offset and limit to page through long documents. Only documents inside the workspace knowledge folder can be read.",
            ParametersJson = """
            {"type":"object","properties":{
              "path":{"type":"string","description":"Knowledge document path as shown by kb_search / kb_list, e.g. notes/gmv-definition.md."},
              "offset":{"type":"integer","description":"1-based first line to return (default 1)."},
              "limit":{"type":"integer","description":"Maximum lines to return, 1-300 (default 120)."}
            },"required":["path"]}
            """,
            Execute = async (args, _) =>
            {
                try
                {
                    var path = (ToolJson.Str(args, "path") ?? "").Trim();
                    var text = workspace.Knowledge.GetDocumentText(path);
                    if (text is null)
                        return ToolJson.Error(
                            $"知识库中没有文档：{path}。可用 kb_list 查看已索引的文档（文件路径相对于工作区 knowledge 目录）。");
                    var offset = Math.Max(1, ToolJson.Int(args, "offset") ?? 1);
                    var limit = Math.Clamp(ToolJson.Int(args, "limit") ?? 120, 1, 300);
                    var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                    var slice = lines.Skip(offset - 1).Take(limit).ToList();
                    var builder = new System.Text.StringBuilder();
                    for (var i = 0; i < slice.Count; i++)
                    {
                        builder.Append(offset + i).Append(": ").AppendLine(slice[i]);
                        if (builder.Length > 14_000)
                        {
                            builder.AppendLine("…（内容过长已截断，请用 offset 继续读取）");
                            break;
                        }
                    }
                    var last = offset + slice.Count - 1;
                    return new AgentToolResult
                    {
                        Ok = true,
                        Content = builder.ToString(),
                        Summary = $"{path} 第 {offset}-{Math.Min(last, lines.Length)} 行 / 共 {lines.Length} 行"
                    };
                }
                catch (Exception ex)
                {
                    return ToolJson.Error(ex.Message);
                }
            }
        },
        new()
        {
            Name = "kb_list",
            Title = "列出知识库文档",
            Description = "List the documents indexed in the workspace knowledge base with their path, title, chunk count and whether vectors were generated. Use it to see what knowledge exists before searching.",
            ParametersJson = """
            {"type":"object","properties":{
              "search":{"type":"string","description":"Optional case-insensitive substring filter on path/title."}
            }}
            """,
            Execute = async (args, _) =>
            {
                try
                {
                    var search = (ToolJson.Str(args, "search") ?? "").Trim();
                    var documents = workspace.Knowledge.ListDocuments();
                    if (search.Length > 0)
                        documents = documents.Where(doc =>
                            doc.Path.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                            doc.Title.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
                    var status = workspace.Knowledge.GetStatus();
                    return ToolJson.Ok(new
                    {
                        count = documents.Count,
                        embedding = new { configured = status.EmbeddingConfigured, model = status.EmbeddingModel },
                        totalChunks = status.TotalChunks,
                        embeddedChunks = status.EmbeddedChunks,
                        indexing = status.Indexing,
                        documents = documents.Take(200).Select(doc => new
                        {
                            path = doc.Path,
                            title = doc.Title,
                            chunks = doc.Chunks,
                            embedded = doc.Embedded,
                            error = doc.Error,
                            updatedAt = doc.UpdatedAt
                        })
                    }, $"知识库 {documents.Count} 篇文档");
                }
                catch (Exception ex)
                {
                    return ToolJson.Error(ex.Message);
                }
            }
        },
        new()
        {
            Name = "kb_write",
            Title = "沉淀知识笔记",
            Description = "Save a durable business knowledge note (confirmed metric definition, naming convention, reporting rule, user-confirmed assumption) as a Markdown document under knowledge/notes/ and index it immediately so future runs can find it. Use only for reusable facts the user has confirmed or that were verified from data; do not dump raw query results or secrets.",
            ParametersJson = """
            {"type":"object","properties":{
              "title":{"type":"string","description":"Short note title, e.g. 'GMV 口径'."},
              "content":{"type":"string","description":"Markdown body of the note."}
            },"required":["title","content"]}
            """,
            Execute = async (args, ct) =>
            {
                try
                {
                    var title = (ToolJson.Str(args, "title") ?? "").Trim();
                    var content = (ToolJson.Str(args, "content") ?? "").Trim();
                    if (title.Length == 0 || content.Length == 0)
                        return ToolJson.Error("请提供 title 和 content。");
                    var path = workspace.Knowledge.WriteNote(title, content);
                    for (var attempt = 0; attempt < 20; attempt++)
                    {
                        if (await workspace.Knowledge.SyncAsync(false, ct)) break;
                        await Task.Delay(300, ct);
                    }
                    return ToolJson.Ok(new { saved = true, path = "knowledge/" + path, title }, $"已写入知识笔记 {title}");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return ToolJson.Error(ex.Message);
                }
            }
        }
    };
}
