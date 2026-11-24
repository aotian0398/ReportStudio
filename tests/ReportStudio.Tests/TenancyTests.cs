using ReportStudio.Models;
using ReportStudio.Tenancy;
using Xunit;

namespace ReportStudio.Tests;

public class TenancyTests
{
    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "tenancy", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    [Fact]
    public void Creates_a_default_tenant_with_a_bootstrap_key()
    {
        var root = NewRoot();
        try
        {
            var registry = new TenantRegistry(root);

            var tenant = Assert.Single(registry.Tenants);
            Assert.Equal(TenantRegistry.DefaultTenantId, tenant.Id);
            Assert.True(File.Exists(registry.BootstrapKeyFile));

            var key = File.ReadAllText(registry.BootstrapKeyFile).Trim();
            Assert.StartsWith("rsk_", key);
            Assert.NotNull(registry.Authenticate(key));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Migrates_a_legacy_data_directory()
    {
        var root = NewRoot();
        try
        {
            var legacy = Path.Combine(root, "data");
            Directory.CreateDirectory(legacy);
            File.WriteAllText(Path.Combine(legacy, "datasources.json"), """
                [{"id":"ds_old","name":"旧数据","filePath":"samples/old.xlsx","sheet":"Sheet1","headerRow":1}]
                """);
            Directory.CreateDirectory(Path.Combine(legacy, "reports"));
            File.WriteAllText(Path.Combine(legacy, "reports", "old.docx"), "x");

            var registry = new TenantRegistry(legacy);
            var store = registry.StoreFor(TenantRegistry.DefaultTenantId);

            var source = Assert.Single(store.DataSources);
            Assert.Equal("ds_old", source.Id);
            Assert.True(File.Exists(Path.Combine(registry.PathsFor(TenantRegistry.DefaultTenantId).ReportsDir, "old.docx")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Tenants_are_isolated_and_have_independent_keys()
    {
        var root = NewRoot();
        try
        {
            var registry = new TenantRegistry(root);
            var (a, keyA) = registry.Create("租户 A", seedSamples: false);
            var (b, keyB) = registry.Create("租户 B", seedSamples: false);

            Assert.NotEqual(keyA, keyB);
            Assert.Equal(a.Id, registry.Authenticate(keyA)!.Id);
            Assert.Equal(b.Id, registry.Authenticate(keyB)!.Id);

            registry.StoreFor(a.Id).DataSources.Add(new DataSourceDefinition { Id = "ds_a", Name = "A 的数据源" });
            registry.StoreFor(a.Id).SaveAll();

            Assert.Single(registry.StoreFor(a.Id).DataSources);
            Assert.Empty(registry.StoreFor(b.Id).DataSources);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Rotating_a_key_invalidates_the_old_one()
    {
        var root = NewRoot();
        try
        {
            var registry = new TenantRegistry(root);
            var (tenant, oldKey) = registry.Create("轮换", seedSamples: false);

            var newKey = registry.RotateKey(tenant.Id);

            Assert.NotNull(newKey);
            Assert.Null(registry.Authenticate(oldKey));
            Assert.Equal(tenant.Id, registry.Authenticate(newKey!)!.Id);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Disabled_tenants_cannot_authenticate()
    {
        var root = NewRoot();
        try
        {
            var registry = new TenantRegistry(root);
            var (tenant, key) = registry.Create("停用", seedSamples: false);

            registry.SetDisabled(tenant.Id, true);
            Assert.Null(registry.Authenticate(key));

            registry.SetDisabled(tenant.Id, false);
            Assert.NotNull(registry.Authenticate(key));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Rejects_unknown_keys()
    {
        var root = NewRoot();
        try
        {
            var registry = new TenantRegistry(root);
            Assert.Null(registry.Authenticate("rsk_not-a-real-key"));
            Assert.Null(registry.Authenticate(""));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Tenant_paths_stay_inside_the_tenant_root()
    {
        var root = NewRoot();
        try
        {
            var registry = new TenantRegistry(root);
            var paths = registry.PathsFor(TenantRegistry.DefaultTenantId);

            Assert.Throws<InvalidOperationException>(() => paths.Resolve("../../../outside.xlsx"));
            Assert.StartsWith(paths.Root, paths.Resolve("data/uploads/a.xlsx"), StringComparison.OrdinalIgnoreCase);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Relative_paths_use_forward_slashes_and_both_separators_resolve()
    {
        var root = NewRoot();
        try
        {
            var registry = new TenantRegistry(root);
            var paths = registry.PathsFor(TenantRegistry.DefaultTenantId);

            var relative = paths.ToRelative(Path.Combine(paths.UploadsDir, "a.xlsx"));

            Assert.Equal("data/uploads/a.xlsx", relative);
            Assert.Equal(paths.Resolve("data/uploads/a.xlsx"), paths.Resolve("data\\uploads\\a.xlsx"));
        }
        finally { Directory.Delete(root, true); }
    }
}
