using ReportStudio.Agent;
using ReportStudio.Data;
using ReportStudio.Docx;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Storage;
using ReportStudio.Tables;

namespace ReportStudio.BiAgent;

/// <summary>
/// A standalone BI workspace: ReportStudio definitions, knowledge documents, generated reports and
/// run state in one folder. All engines come from ReportStudio.Core; no web host or tenant is involved.
/// </summary>
public sealed class BiWorkspace : IBiDatabaseWorkspace
{
    public string Root { get; }
    public string OutputDir { get; }
    public string StateDir { get; }
    public string TempDir { get; }
    public string KnowledgeDir { get; }

    public BiConfig Config { get; }
    public AppPaths Paths { get; }
    public IDataFileStore Files { get; }
    public ReportStore Store { get; }
    public FileBlobStore Blobs { get; }
    public XlsxService Xlsx { get; }
    public MetricEngine Metrics { get; }
    public TableEngine Tables { get; }
    public HtmlTemplateRenderer Html { get; }
    public DocxRenderer Docx { get; }
    public PptxRenderer Pptx { get; }
    public JsonAgentSkillStore Skills { get; }
    public AgentOptions AgentOptions { get; }
    public IChatCompletionClient? Chat { get; }
    public IEmbeddingClient? Embedding { get; }
    public AgentToolCatalog Catalog { get; }
    public KnowledgeBase Knowledge { get; }
    public DefinitionNoteMirror Notes { get; }

    private BiWorkspace(string root, BiConfig config, IChatCompletionClient? chat, IEmbeddingClient? embedding)
    {
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
        OutputDir = Path.Combine(Root, "output");
        StateDir = Path.Combine(Root, "state");
        TempDir = Path.Combine(StateDir, "tmp");
        KnowledgeDir = Path.Combine(Root, "knowledge");
        Directory.CreateDirectory(OutputDir);
        Directory.CreateDirectory(StateDir);
        Directory.CreateDirectory(TempDir);
        Directory.CreateDirectory(KnowledgeDir);

        Config = config.Clone().Normalize();
        Paths = new AppPaths(Path.Combine(Root, "data"));
        Files = new BiWorkspaceFileStore(Root, Paths);
        Store = new ReportStore(Paths);
        Blobs = new FileBlobStore(Paths);
        Xlsx = new XlsxService(Files, Store);
        Metrics = new MetricEngine(Store, Xlsx);
        Tables = new TableEngine(Store, Xlsx);
        Html = new HtmlTemplateRenderer(Metrics, Tables, Store);
        Docx = new DocxRenderer(Store, Xlsx, Metrics, Tables);
        Pptx = new PptxRenderer(Metrics, Tables);
        Skills = new JsonAgentSkillStore(Path.Combine(Paths.DataDir, "agent"));

        AgentOptions = new AgentOptions
        {
            Enabled = true,
            BaseUrl = Config.BaseUrl,
            ApiKey = Config.ApiKey,
            Model = Config.Model,
            MaxSteps = Config.MaxSteps,
            TimeoutSeconds = Config.TimeoutSeconds,
            Temperature = Config.Temperature,
            MaxToolResultChars = Config.MaxToolResultChars,
            MaxHistoryMessages = 12,
            MaxHistoryChars = 24_000,
            OutputSql = true,
            SessionHeaderName = "",
            Instructions = Config.Instructions
        };

        var timeout = TimeSpan.FromSeconds(Math.Clamp(Config.TimeoutSeconds, 10, 600) + 15);
        Chat = chat ?? (Config.IsConfigured
            ? new OpenAiCompatibleChatClient(new HttpClient { Timeout = timeout }, AgentOptions)
            : null);
        Embedding = embedding ?? (Config.IsEmbeddingConfigured
            ? new OpenAiCompatibleEmbeddingClient(new HttpClient { Timeout = timeout },
                Config.EffectiveEmbeddingBaseUrl, Config.EffectiveEmbeddingApiKey, Config.EmbeddingModel,
                Config.TimeoutSeconds)
            : null);
        Catalog = new AgentToolCatalog(Store, Xlsx, Metrics, Tables, AgentOptions, blobs: Blobs);
        Knowledge = new KnowledgeBase(Root, () => Embedding);
        Notes = new DefinitionNoteMirror(Store, Knowledge.KnowledgeDirectory);
        Knowledge.BeforeSync = () => Notes.ReconcileAll();
    }

    /// <summary>Opens (or creates the folders for) a workspace at <paramref name="root"/>.</summary>
    public static BiWorkspace Open(string root, BiConfig? config = null, IChatCompletionClient? chatClient = null,
        IEmbeddingClient? embeddingClient = null)
    {
        var full = Path.GetFullPath(root);
        Directory.CreateDirectory(full);
        var resolved = (config ?? BiConfig.Load(full)).Clone().Normalize();
        return new BiWorkspace(full, resolved, chatClient, embeddingClient);
    }

    /// <summary>Creates the workspace skeleton and writes a default <c>biagent.json</c> when missing.</summary>
    public static BiWorkspace Init(string root, BiConfig? config = null)
    {
        var full = Path.GetFullPath(root);
        Directory.CreateDirectory(full);
        var workspace = Open(full, config);
        var path = Path.Combine(full, BiConfig.FileName);
        if (!File.Exists(path)) workspace.Config.Save(full);
        return workspace;
    }

    public static bool IsWorkspace(string root)
    {
        var full = Path.GetFullPath(root);
        return File.Exists(Path.Combine(full, BiConfig.FileName)) && Directory.Exists(Path.Combine(full, "data"));
    }

    public string RelativeToRoot(string path) =>
        Path.GetRelativePath(Root, Path.GetFullPath(path)).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>Finds a connection by id or exact name.</summary>
    public DatabaseConnection FindConnection(string? key)
    {
        var text = (key ?? "").Trim();
        if (text.Length == 0) throw new InvalidOperationException("请提供数据库连接 id 或名称。");
        var connection = Store.DatabaseConnections.FirstOrDefault(item =>
                             string.Equals(item.Id, text, StringComparison.OrdinalIgnoreCase))
                         ?? Store.DatabaseConnections.FirstOrDefault(item =>
                             string.Equals(item.Name, text, StringComparison.OrdinalIgnoreCase));
        return connection ?? throw new InvalidOperationException(
            $"数据库连接不存在：{text}。" +
            (Store.DatabaseConnections.Count == 0
                ? "请先在「数据源」页面添加数据库连接。"
                : "可用连接：" + string.Join("、", Store.DatabaseConnections.Select(item => item.Id))));
    }
}
