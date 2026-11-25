using Npgsql;
using ReportStudio.Storage.Persistence;
using ReportStudio.Storage.Persistence.Postgres;

// Moves the JSON-backed tenant metadata (tenants, keys, memberships, platform accounts)
// into PostgreSQL, and gives operators a way to inspect the target database.
//
//   dotnet run --project tools\StorageMigrate -- --data data --connection "Host=...;Database=report_studio;Username=...;Password=..." --create-db
//   dotnet run --project tools\StorageMigrate -- --check --connection "..."
//   dotnet run --project tools\StorageMigrate -- --exec "delete from platform_user where email like 'rs-smoke-%'" --connection "..."

Console.OutputEncoding = System.Text.Encoding.UTF8;

var options = CommandLine.Parse(args);
if (options.Help)
{
    Console.WriteLine(CommandLine.HelpText);
    return 0;
}

var connectionString = options.Connection
                       ?? Environment.GetEnvironmentVariable("Storage__Postgres__ConnectionString");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("缺少 PostgreSQL 连接字符串：用 --connection 或设置环境变量 Storage__Postgres__ConnectionString。");
    return 2;
}

try
{
    if (options.Exec is not null)
        return CommandLine.ExecuteSql(connectionString, options.Exec);

    // Connect lazily: the database may not exist yet, in which case --create-db creates it
    // before the schema (auto-migration) runs.
    var database = new PostgresDatabase(connectionString, autoMigrate: false);
    if (options.CreateDatabase)
    {
        var created = database.EnsureDatabase();
        Console.WriteLine(created ? "已创建数据库。" : "数据库已存在，跳过创建。");
    }

    database = new PostgresDatabase(connectionString);

    Console.WriteLine($"目标：{CommandLine.Describe(connectionString)}");

    if (options.CheckOnly)
    {
        foreach (var (table, count) in database.Counts()) Console.WriteLine($"  {table,-16}{count}");
        return 0;
    }

    var systemDir = Path.Combine(Path.GetFullPath(options.DataRoot), "system");
    var tenantsFile = Path.Combine(systemDir, "tenants.json");
    var usersFile = Path.Combine(systemDir, "platform-users.json");

    var tenants = new JsonTenantRepository(tenantsFile).Load();
    var users = new JsonPlatformUserRepository(usersFile).Load();
    Console.WriteLine($"源：{tenantsFile}（{tenants.Count} 个租户，{tenants.Sum(t => t.Members.Count)} 条成员关系）");
    Console.WriteLine($"源：{usersFile}（{users.Count} 个平台账号）");

    new PostgresTenantRepository(database).SaveAll(tenants);
    new PostgresPlatformUserRepository(database).SaveAll(users);

    var dataRoot = Path.GetFullPath(options.DataRoot);
    foreach (var tenant in tenants)
    {
        var tenantData = Path.Combine(dataRoot, "tenants", tenant.Id, "data");
        if (!Directory.Exists(tenantData)) continue;

        var documents = new JsonDefinitionRepository(tenantData).LoadAll()
            .Select(document => document.Version <= 0 ? document with { Version = 1 } : document)
            .ToList();
        if (documents.Count == 0) continue;

        new PostgresDefinitionRepository(database, tenant.Id).SaveAll(documents);
        Console.WriteLine($"  租户 {tenant.Id}：{documents.Count} 个定义");
    }

    foreach (var tenant in tenants)
    {
        var tenantData = Path.Combine(dataRoot, "tenants", tenant.Id, "data");
        if (!Directory.Exists(tenantData)) continue;

        var jobs = new JsonJobRepository(tenantData).Load();
        if (jobs.Count > 0)
        {
            new PostgresJobRepository(database, tenant.Id).SaveAll(jobs);
            Console.WriteLine($"  租户 {tenant.Id}：{jobs.Count} 个渲染任务");
        }

        var jsonSnapshots = new JsonSnapshotRepository(tenantData);
        var pgSnapshots = new PostgresSnapshotRepository(database, tenant.Id);
        var snapshots = 0;
        foreach (var entry in jsonSnapshots.List(null))
        {
            var snapshot = jsonSnapshots.Get(entry.Id);
            if (snapshot is null) continue;
            pgSnapshots.Save(snapshot);
            snapshots++;
        }
        if (snapshots > 0) Console.WriteLine($"  租户 {tenant.Id}：{snapshots} 份快照");
    }

    Console.WriteLine("迁移完成，目标库当前行数：");
    foreach (var (table, count) in database.Counts()) Console.WriteLine($"  {table,-16}{count}");
    Console.WriteLine();
    Console.WriteLine("切换后端：appsettings.json 设 Storage:Provider=postgres，或设置环境变量 Storage__Provider=postgres。");
    return 0;
}
catch (PostgresException ex)
{
    Console.Error.WriteLine($"PostgreSQL 错误 {ex.SqlState}: {ex.MessageText}");
    if (ex.Hint is not null) Console.Error.WriteLine($"提示：{ex.Hint}");
    return 1;
}
catch (NpgsqlException ex)
{
    Console.Error.WriteLine($"无法连接 PostgreSQL：{ex.Message}");
    return 1;
}

internal sealed class CommandLine
{
    public string DataRoot { get; private init; } = "data";
    public string? Connection { get; private init; }
    public bool CreateDatabase { get; private init; }
    public bool CheckOnly { get; private init; }
    public string? Exec { get; private init; }
    public bool Help { get; private init; }

    public const string HelpText = """
        用法：StorageMigrate [选项]

          --data <目录>         JSON 数据根目录（默认 "data"，即 appsettings 里 DataDir 指向的目录）
          --connection <串>     PostgreSQL 连接字符串（默认取环境变量 Storage__Postgres__ConnectionString）
          --create-db           目标数据库不存在时先创建
          --check               只打印连接信息与各表行数，不做任何写入
          --exec "<sql>"        在目标库执行一条 SQL（运维用，例如清理测试数据）
          -h, --help            显示本帮助
        """;

    public static CommandLine Parse(string[] args)
    {
        string dataRoot = "data";
        string? connection = null;
        var createDatabase = false;
        var checkOnly = false;
        string? exec = null;
        var help = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            string Next()
            {
                if (i + 1 >= args.Length) throw new ArgumentException($"{arg} 缺少参数值");
                return args[++i];
            }

            switch (arg)
            {
                case "--data": dataRoot = Next(); break;
                case "--connection": connection = Next(); break;
                case "--create-db": createDatabase = true; break;
                case "--check": checkOnly = true; break;
                case "--exec": exec = Next(); break;
                case "-h" or "--help": help = true; break;
                default: throw new ArgumentException($"未知参数：{arg}");
            }
        }

        return new CommandLine
        {
            DataRoot = dataRoot,
            Connection = connection,
            CreateDatabase = createDatabase,
            CheckOnly = checkOnly,
            Exec = exec,
            Help = help
        };
    }

    public static string Describe(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        var password = string.IsNullOrEmpty(builder.Password) ? "" : "（密码已隐藏）";
        return $"Host={builder.Host};Port={builder.Port};Database={builder.Database};Username={builder.Username}{password}";
    }

    public static int ExecuteSql(string connectionString, string sql)
    {
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        var affected = command.ExecuteNonQuery();
        Console.WriteLine($"{Describe(connectionString)}：影响 {affected} 行。");
        return 0;
    }
}
