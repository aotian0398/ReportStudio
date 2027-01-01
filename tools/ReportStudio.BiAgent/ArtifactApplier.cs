using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ReportStudio.Agent;
using ReportStudio.Models;
using ReportStudio.Storage;
using StorageJson = ReportStudio.Storage.Json;

namespace ReportStudio.BiAgent;

public sealed class BiSavedArtifact
{
    /// <summary>metric | table | datasource | dashboard | schedule | alert | template</summary>
    public string Kind { get; set; } = "";
    /// <summary>saved | failed</summary>
    public string Action { get; set; } = "saved";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Message { get; set; }
}

/// <summary>
/// Persists the draft artifacts returned by the shared <see cref="AgentToolCatalog"/> (which in the
/// web UI are Save/Cancel cards) directly into the standalone workspace: definitions go through
/// ReportStore.Save, template drafts become template blobs + TemplateDefinition rows.
/// </summary>
public sealed class ArtifactApplier
{
    private readonly BiWorkspace _workspace;

    public ArtifactApplier(BiWorkspace workspace) => _workspace = workspace;

    public List<BiSavedArtifact> Apply(AgentToolResult result)
    {
        var applied = new List<BiSavedArtifact>();
        var artifacts = new List<AgentArtifact>();
        if (result.Artifacts is { Count: > 0 }) artifacts.AddRange(result.Artifacts);
        else if (result.Artifact is not null) artifacts.Add(result.Artifact);

        foreach (var artifact in artifacts)
        {
            if (artifact?.Data is not JsonObject data) continue;
            try
            {
                if (string.Equals(artifact.Kind, "definitionDraft", StringComparison.OrdinalIgnoreCase))
                {
                    var saved = ApplyDefinition(artifact, data);
                    if (saved is not null) applied.Add(saved);
                }
                else if (string.Equals(artifact.Kind, "templateDraft", StringComparison.OrdinalIgnoreCase))
                {
                    applied.Add(ApplyTemplate(artifact, data));
                }
            }
            catch (Exception ex)
            {
                applied.Add(new BiSavedArtifact
                {
                    Kind = artifact?.Kind ?? "artifact",
                    Action = "failed",
                    Name = artifact?.Title ?? "",
                    Message = ex.Message
                });
            }
        }
        return applied;
    }

    private BiSavedArtifact? ApplyDefinition(AgentArtifact artifact, JsonObject data)
    {
        var kind = (data["definitionKind"]?.GetValue<string>() ?? "").Trim().ToLowerInvariant();
        if (data["definition"] is not JsonObject node) return null;
        var json = node.ToJsonString();
        switch (kind)
        {
            case "metric":
            {
                var metric = JsonSerializer.Deserialize<MetricDefinition>(json, StorageJson.Options)!;
                _workspace.Store.Save(metric);
                TryMirrorNote("metric", metric.Id);
                return Saved("metric", metric.Id, metric.Name, "度量已保存");
            }
            case "table":
            {
                var table = JsonSerializer.Deserialize<TableDefinition>(json, StorageJson.Options)!;
                _workspace.Store.Save(table);
                TryMirrorNote("table", table.Id);
                return Saved("table", table.Id, table.Name, "表格已保存");
            }
            case "datasource":
            {
                var datasource = JsonSerializer.Deserialize<DataSourceDefinition>(json, StorageJson.Options)!;
                _workspace.Store.Save(datasource);
                TryMirrorNote("datasource", datasource.Id);
                return Saved("datasource", datasource.Id, datasource.Name, "数据源已保存");
            }
            case "dashboard":
            {
                var dashboard = JsonSerializer.Deserialize<DashboardDefinition>(json, StorageJson.Options)!;
                _workspace.Store.Save(dashboard);
                return Saved("dashboard", dashboard.Id, dashboard.Name, "看板已保存");
            }
            case "schedule":
            {
                var schedule = JsonSerializer.Deserialize<ScheduleDefinition>(json, StorageJson.Options)!;
                _workspace.Store.Save(schedule);
                return Saved("schedule", schedule.Id, schedule.Name, "定时任务已保存");
            }
            case "alert":
            {
                var alert = JsonSerializer.Deserialize<AlertDefinition>(json, StorageJson.Options)!;
                _workspace.Store.Save(alert);
                return Saved("alert", alert.Id, alert.Name, "告警已保存");
            }
            case "parameter":
            {
                var parameter = JsonSerializer.Deserialize<ParameterDefinition>(json, StorageJson.Options)!;
                _workspace.Store.Save(parameter);
                return Saved("parameter", parameter.Id, parameter.Name, "参数已保存");
            }
            default:
                return null;
        }
    }

    private BiSavedArtifact ApplyTemplate(AgentArtifact artifact, JsonObject data)
    {
        var format = (data["format"]?.GetValue<string>() ?? "html").Trim().ToLowerInvariant();
        if (format is not ("html" or "docx" or "pptx"))
            throw new InvalidOperationException($"不支持的模板格式：{format}");
        var title = (artifact.Title ?? "").Trim();
        if (title.Length == 0) title = "未命名模板";
        var summary = artifact.Summary ?? data["summary"]?.GetValue<string>();
        var project = ProjectDefaults.Normalize(data["project"]?.GetValue<string>());

        byte[] bytes;
        if (format == "html")
        {
            var content = data["content"]?.GetValue<string>() ?? "";
            if (content.Trim().Length == 0) throw new InvalidOperationException("HTML 模板内容为空");
            bytes = new UTF8Encoding(false).GetBytes(content);
        }
        else
        {
            var base64 = data["base64"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(base64)) throw new InvalidOperationException("模板草稿缺少二进制内容");
            bytes = Convert.FromBase64String(base64);
        }

        var existing = _workspace.Store.Templates.FirstOrDefault(template =>
            string.Equals(template.Name, title, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(template.Type, format, StringComparison.OrdinalIgnoreCase));
        var id = existing?.Id ?? "tpl_" + Guid.NewGuid().ToString("N")[..10];
        var fileName = existing?.FileName;
        if (string.IsNullOrWhiteSpace(fileName))
            fileName = SafeSlug(title) + "-" + id[^6..] + "." + format;
        _workspace.Blobs.Write(BlobArea.Template, fileName, bytes);

        var definition = new TemplateDefinition
        {
            Id = id,
            Name = title,
            Project = project,
            FileName = fileName,
            Size = bytes.Length,
            Description = summary,
            Type = format,
            UploadedAt = existing?.UploadedAt ?? DateTime.Now,
            UpdatedAt = DateTime.Now,
            Version = existing?.Version ?? 0
        };
        _workspace.Store.Save(definition);
        return Saved("template", definition.Id, definition.Name,
            $"模板已保存（{format.ToUpperInvariant()}，{bytes.Length} 字节）");
    }

    /// <summary>Mirrors the saved definition into the knowledge folder; a mirror failure never fails the save.</summary>
    private void TryMirrorNote(string kind, string id)
    {
        try
        {
            _workspace.Notes.SyncOne(kind, id);
        }
        catch
        {
            // The next knowledge sync reconciles all mirrors from the definition store.
        }
    }

    private static BiSavedArtifact Saved(string kind, string id, string name, string message) => new()
    {
        Kind = kind,
        Action = "saved",
        Id = id,
        Name = name,
        Message = message
    };

    private static string SafeSlug(string text)
    {
        var builder = new StringBuilder();
        foreach (var ch in text.Trim())
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_') builder.Append(ch);
            else if (ch is ' ' or '/' or '\\' or ':' or '：') builder.Append('-');
            if (builder.Length >= 40) break;
        }
        var slug = builder.ToString().Trim('-');
        return slug.Length == 0 ? "template" : slug;
    }

    /// <summary>Adds a machine-readable note about auto-saved artifacts to the tool result sent to the model.</summary>
    public static string AnnotateResult(string content, IReadOnlyList<BiSavedArtifact> applied)
    {
        if (applied.Count == 0) return content;
        try
        {
            if (JsonNode.Parse(content) is JsonObject node)
            {
                var array = new JsonArray();
                foreach (var item in applied)
                    array.Add(JsonSerializer.SerializeToNode(item, ToolJson.Options));
                node["savedToWorkspace"] = array;
                return node.ToJsonString();
            }
        }
        catch
        {
            // Not JSON: fall back to a trailing note below.
        }
        var notes = applied.Select(item => item.Action == "saved"
            ? $"saved {item.Kind} \"{item.Name}\" (id={item.Id})"
            : $"failed {item.Kind} \"{item.Name}\": {item.Message}");
        return content + "\n\n[shell] " + string.Join("; ", notes);
    }
}
