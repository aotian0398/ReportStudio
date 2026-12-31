using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace ReportStudio.Storage.Persistence.Postgres;

/// <summary>
/// PostgreSQL session advisory lock: <c>pg_try_advisory_lock</c> on a stable 64-bit key derived from
/// the scope. The lock dies with the connection, so a crashed instance cannot block the others.
/// </summary>
public sealed class PostgresSweepLock : ISweepLock
{
    private readonly PostgresDatabase _database;

    public PostgresSweepLock(PostgresDatabase database) => _database = database;

    public IDisposable? TryAcquire(string scope)
    {
        var key = KeyFor(scope);
        var connection = _database.Open();
        var locked = false;
        try
        {
            using var command = new NpgsqlCommand("select pg_try_advisory_lock(@key)", connection);
            command.Parameters.AddWithValue("@key", key);
            command.CommandTimeout = 10;
            locked = command.ExecuteScalar() is true;
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        if (!locked)
        {
            connection.Dispose();
            return null;
        }

        return new Releaser(connection, key);
    }

    /// <summary>Stable across processes and restarts (unlike <c>string.GetHashCode</c>).</summary>
    public static long KeyFor(string scope)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("reportstudio:sweep:" + scope));
        return BitConverter.ToInt64(hash, 0);
    }

    private sealed class Releaser : IDisposable
    {
        private readonly NpgsqlConnection _connection;
        private readonly long _key;
        private bool _released;

        public Releaser(NpgsqlConnection connection, long key)
        {
            _connection = connection;
            _key = key;
        }

        public void Dispose()
        {
            if (_released) return;
            _released = true;
            try
            {
                using var command = new NpgsqlCommand("select pg_advisory_unlock(@key)", _connection);
                command.Parameters.AddWithValue("@key", _key);
                command.CommandTimeout = 10;
                command.ExecuteScalar();
            }
            catch
            {
                // Closing the connection releases the lock as well.
            }
            finally
            {
                _connection.Dispose();
            }
        }
    }
}
