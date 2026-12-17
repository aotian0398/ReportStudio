using Microsoft.Data.Sqlite;
using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Security;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// Row-level security: a WHERE fragment per datasource, applied only for the listed roles.
/// API keys / scheduled renders have no role, so role-scoped rules do not apply to them.
/// </summary>
public class RowSecurityTests
{
    // ---------------------------------------------------------------- matching

    [Fact]
    public void An_empty_role_list_applies_to_everyone()
    {
        Assert.True(RowSecurity.Applies(new List<string>(), "Member"));
        Assert.True(RowSecurity.Applies(new List<string>(), null));
        Assert.True(RowSecurity.Applies(null, "Owner"));
    }

    [Fact]
    public void A_rule_only_applies_to_its_roles()
    {
        var roles = new List<string> { "Member" };

        Assert.True(RowSecurity.Applies(roles, "Member"));
        Assert.True(RowSecurity.Applies(roles, "member"));
        Assert.False(RowSecurity.Applies(roles, "Owner"));
        Assert.False(RowSecurity.Applies(roles, null));
    }

    [Fact]
    public void Only_matching_clauses_are_collected()
    {
        var source = new DataSourceDefinition
        {
            RowSecurity =
            {
                new RowSecurityRule { Name = "公开", Clause = "\"类别\" = '甲'", Roles = new List<string>() },
                new RowSecurityRule { Name = "仅成员", Clause = "\"数量\" > 1", Roles = new List<string> { "Member" } },
                new RowSecurityRule { Name = "仅所有者", Clause = "\"数量\" > 2", Roles = new List<string> { "Owner" } }
            }
        };

        Assert.Equal(2, RowSecurity.Clauses(source, "Member").Count);
        Assert.Equal(2, RowSecurity.Clauses(source, "Owner").Count);
        Assert.Single(RowSecurity.Clauses(source, null));
    }

    [Fact]
    public void Clauses_are_validated_against_write_operations()
    {
        Assert.Null(RowSecurity.ValidateClause("\"公司\" = '浦东'"));
        Assert.Null(RowSecurity.ValidateClause("\"数量\" > 1 AND \"类别\" IN ('甲','乙')"));

        Assert.NotNull(RowSecurity.ValidateClause(""));
        Assert.NotNull(RowSecurity.ValidateClause("\"a\" = 1; DROP TABLE t"));
        Assert.NotNull(RowSecurity.ValidateClause("\"a\" = 1 -- 注释"));
        Assert.NotNull(RowSecurity.ValidateClause("1 = 1 DELETE FROM t"));
    }

    // ---------------------------------------------------------------- excel source

    [Fact]
    public void A_role_scoped_rule_filters_excel_rows()
    {
        using var env = new TestEnv();
        var source = env.Store.DataSources.First(item => item.Id == TestEnv.SourceId);
        source.RowSecurity.Add(new RowSecurityRule
        {
            Name = "只看甲", Clause = "\"类别\" = '甲'", Roles = new List<string> { "Member" }
        });

        var member = new XlsxService(env.Files, env.Store, new RowSecurityContext { Role = "Member" });
        var owner = new XlsxService(env.Files, env.Store, new RowSecurityContext { Role = "Owner" });
        var system = new XlsxService(env.Files, env.Store);

        Assert.Equal(2, member.Read(source).Rows.Count);   // 甲 appears twice
        Assert.Equal(3, owner.Read(source).Rows.Count);    // rule targets Member only
        Assert.Equal(3, system.Read(source).Rows.Count);   // API key / scheduled render
    }

    [Fact]
    public void A_rule_without_roles_also_filters_system_reads()
    {
        using var env = new TestEnv();
        var source = env.Store.DataSources.First(item => item.Id == TestEnv.SourceId);
        source.RowSecurity.Add(new RowSecurityRule { Name = "全局", Clause = "\"数量\" > 1" });

        Assert.Equal(2, new XlsxService(env.Files, env.Store).Read(source).Rows.Count);
    }

    // ---------------------------------------------------------------- tenant-defined roles

    [Fact]
    public void Custom_roles_are_deny_by_default()
    {
        using var env = new TestEnv();
        var source = env.Store.DataSources.First(item => item.Id == TestEnv.SourceId);
        source.RowSecurity.Add(new RowSecurityRule
        {
            Name = "只看甲", Clause = "\"类别\" = '甲'", Roles = new List<string> { "华东区" }
        });

        var east = new XlsxService(env.Files, env.Store, new RowSecurityContext { Role = "华东区" });
        var south = new XlsxService(env.Files, env.Store, new RowSecurityContext { Role = "华南区" });
        var owner = new XlsxService(env.Files, env.Store, new RowSecurityContext { Role = "Owner" });
        var member = new XlsxService(env.Files, env.Store, new RowSecurityContext { Role = "Member" });

        Assert.Equal(2, east.Read(source).Rows.Count);   // a rule names this role
        Assert.Empty(south.Read(source).Rows);           // no rule grants this role anything
        Assert.Equal(3, owner.Read(source).Rows.Count);  // built-ins keep the historical behaviour
        Assert.Equal(3, member.Read(source).Rows.Count);
        Assert.Equal(RowSecurity.DenyAllClause, Assert.Single(RowSecurity.Clauses(source, "华南区")));
        Assert.True(new RowSecurityContext { Role = "华东区" }.IsRestricted);
        Assert.False(new RowSecurityContext { Role = "Member" }.IsRestricted);
    }

    [Fact]
    public void A_global_rule_grants_a_custom_role_its_filtered_rows()
    {
        using var env = new TestEnv();
        var source = env.Store.DataSources.First(item => item.Id == TestEnv.SourceId);
        source.RowSecurity.Add(new RowSecurityRule { Name = "全局", Clause = "\"数量\" > 1" });

        var east = new XlsxService(env.Files, env.Store, new RowSecurityContext { Role = "华东区" });
        Assert.Equal(2, east.Read(source).Rows.Count); // 数量 > 1 applies to everyone, including custom roles
        Assert.DoesNotContain(RowSecurity.DenyAllClause, RowSecurity.Clauses(source, "华东区"));
    }

    [Fact]
    public void Scope_visibility_is_limited_to_the_same_custom_role()
    {
        Assert.True(RowSecurity.CanSeeScope(null, "华东区"));      // system / API key
        Assert.True(RowSecurity.CanSeeScope("Owner", null));        // Owner sees every scope
        Assert.True(RowSecurity.CanSeeScope("Member", "华东区"));   // Member is unrestricted too
        Assert.True(RowSecurity.CanSeeScope("华东区", "华东区"));
        Assert.False(RowSecurity.CanSeeScope("华东区", null));      // system jobs / snapshots
        Assert.False(RowSecurity.CanSeeScope("华南区", "华东区"));
        Assert.False(new RowSecurityContext { Role = "华东区" }.CanSeeScope(null));
        Assert.True(new RowSecurityContext { Role = "Owner" }.CanSeeScope(null));
    }

    // ---------------------------------------------------------------- database source

    [Fact]
    public void The_rule_is_pushed_into_the_database_query()
    {
        using var env = new TestEnv();
        var path = env.PathOf("samples/rls.db");
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE sales (id INTEGER PRIMARY KEY, company TEXT, qty REAL);
                INSERT INTO sales VALUES (1,'浦东',10),(2,'浦东',20),(3,'闵行',5);
                """;
            command.ExecuteNonQuery();
        }

        var source = new DataSourceDefinition
        {
            Id = "ds_rls",
            Name = "行级安全测试",
            Type = "sqlite",
            FilePath = "samples/rls.db",
            Table = "sales",
            Columns =
            {
                new DataSourceColumn { Name = "id", Type = "Number" },
                new DataSourceColumn { Name = "company", Type = "Text" },
                new DataSourceColumn { Name = "qty", Type = "Number" }
            },
            RowSecurity =
            {
                new RowSecurityRule { Name = "只看浦东", Clause = "\"company\" = '浦东'", Roles = new List<string> { "Member" } },
                new RowSecurityRule { Name = "自定义角色也只看浦东", Clause = "\"company\" = '浦东'", Roles = new List<string> { "华东区" } }
            }
        };

        var member = new XlsxService(env.Files, env.Store, new RowSecurityContext { Role = "Member" });
        var owner = new XlsxService(env.Files, env.Store, new RowSecurityContext { Role = "Owner" });
        var east = new XlsxService(env.Files, env.Store, new RowSecurityContext { Role = "华东区" });
        var south = new XlsxService(env.Files, env.Store, new RowSecurityContext { Role = "华南区" });

        Assert.Equal(2, member.Read(source).Rows.Count);
        Assert.Equal(3, owner.Read(source).Rows.Count);
        Assert.Equal(2, east.Read(source).Rows.Count);   // matched rule, pushed into SQL
        Assert.Empty(south.Read(source).Rows);           // no grant: deny-by-default, pushed into SQL
    }
}
