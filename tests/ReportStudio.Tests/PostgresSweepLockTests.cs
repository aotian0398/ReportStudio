using ReportStudio.Storage.Persistence.Postgres;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// Advisory-lock tests for the schedule / alert sweeps. The database part only runs when
/// <c>RS_TEST_PG</c> holds a connection string; otherwise it returns immediately so
/// <c>dotnet test</c> stays green without a database.
/// </summary>
public sealed class PostgresSweepLockTests
{
    private static readonly string? Connection = Environment.GetEnvironmentVariable("RS_TEST_PG");

    [Fact]
    public void Keys_are_stable_and_scope_specific()
    {
        Assert.Equal(PostgresSweepLock.KeyFor("schedules:default"), PostgresSweepLock.KeyFor("schedules:default"));
        Assert.NotEqual(PostgresSweepLock.KeyFor("schedules:default"), PostgresSweepLock.KeyFor("alerts:default"));
    }

    [Fact]
    public void Only_one_holder_per_scope_and_release_frees_it()
    {
        if (string.IsNullOrWhiteSpace(Connection)) return;

        var locks = new PostgresSweepLock(new PostgresDatabase(Connection!));
        var scope = "schedules:test-" + Guid.NewGuid().ToString("N");

        using (var first = locks.TryAcquire(scope))
        {
            Assert.NotNull(first);
            Assert.Null(locks.TryAcquire(scope));

            // A different scope is independent.
            using var other = locks.TryAcquire(scope + ":other");
            Assert.NotNull(other);
        }

        using var again = locks.TryAcquire(scope);
        Assert.NotNull(again);
    }
}
