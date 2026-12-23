using System.Globalization;
using DeviceCloud.Agent.Pc.Core.State;
using Microsoft.Data.Sqlite;

namespace DeviceCloud.Agent.Pc.State.Sqlite;

/// <summary>The files of the state: opening, inspection, setting a damaged database aside and migrations (agente-pc.md 3.3).</summary>
internal static class StateDatabase
{
    private const string CorruptInfix = ".corrupt-";

    private const int KeptCorruptCopies = 2;

    private static readonly string[] Companions = ["-wal", "-shm"];

    // Errors of the environment, not of the database: nothing is set aside for them.
    // PERM, BUSY, LOCKED, READONLY, IOERR, FULL, CANTOPEN.
    private static readonly int[] EnvironmentErrors = [3, 5, 6, 8, 10, 13, 14];

    public static bool IsDamage(SqliteException error) => !EnvironmentErrors.Contains(error.SqliteErrorCode);

    public static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false, // no file handle may outlive the store: the file can be renamed
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public static void Execute(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public static int ReadVersion(SqliteConnection connection) =>
        Scalar(connection, "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'SchemaVersion'") is null
            ? 0
            : Convert.ToInt32(Scalar(connection, "SELECT COALESCE(MAX(Version), 0) FROM SchemaVersion"), CultureInfo.InvariantCulture);

    /// <summary>
    /// Reads the database without modifying it. Returns its schema version, or null if it is damaged.
    /// A newer version is returned without further checks, so that it is never set aside.
    /// </summary>
    public static int? Inspect(string path, bool quickCheck)
    {
        try
        {
            using var connection = Open(path, SqliteOpenMode.ReadOnly);
            var version = ReadVersion(connection);
            if (version > Schema.Migrations.Count || !quickCheck)
                return version;

            return Scalar(connection, "PRAGMA quick_check") is "ok" ? version : null;
        }
        catch (SqliteException error) when (IsDamage(error))
        {
            return null;
        }
    }

    public static void Migrate(SqliteConnection connection, DateTimeOffset now, int? indexGeneration, Action? beforeCommit)
    {
        var version = ReadVersion(connection);
        if (version == Schema.Migrations.Count && indexGeneration is null)
            return;

        using var transaction = connection.BeginTransaction();
        Execute(connection, Schema.VersionTable, transaction);
        for (var next = version + 1; next <= Schema.Migrations.Count; next++)
        {
            Execute(connection, Schema.Migrations[next - 1], transaction);
            Execute(
                connection,
                string.Create(CultureInfo.InvariantCulture, $"INSERT INTO SchemaVersion(Version, AppliedAt) VALUES ({next}, '{now.UtcDateTime:O}')"),
                transaction);
        }

        if (indexGeneration is { } generation)
        {
            Execute(
                connection,
                string.Create(CultureInfo.InvariantCulture, $"INSERT OR REPLACE INTO AgentConfig(Key, Value) VALUES ('{AgentConfigKeys.IndexGeneration}', '{generation}')"),
                transaction);
        }

        beforeCommit?.Invoke();
        transaction.Commit();
    }

    /// <summary>
    /// Renames the damaged database, keeps the last two copies and returns the index generation of the new one:
    /// one more than what can still be read from the damaged database.
    /// </summary>
    public static int SetAside(string path, DateTimeOffset now)
    {
        var generation = ReadGeneration(path) + 1;

        var stamp = now.UtcDateTime;
        string target;
        do
        {
            target = path + CorruptInfix + stamp.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture);
            stamp = stamp.AddMilliseconds(1);
        }
        while (File.Exists(target));

        File.Move(path, target);
        foreach (var suffix in Companions.Where(suffix => File.Exists(path + suffix)))
            File.Move(path + suffix, target + suffix, overwrite: true);

        Prune(path, target);
        return generation;
    }

    /// <summary>The generation a rebuild has to use if a damaged copy exists, or null if there is none.</summary>
    public static int? PendingGeneration(string path) =>
        Directory.Exists(Path.GetDirectoryName(path)) && CorruptCopies(path).FirstOrDefault() is { } newest
            ? ReadGeneration(newest) + 1
            : null;

    /// <summary>A WAL left behind by a database that no longer exists must not be applied to the new one.</summary>
    public static void DeleteCompanions(string path)
    {
        foreach (var suffix in Companions)
            File.Delete(path + suffix);
    }

    private static int ReadGeneration(string path)
    {
        try
        {
            using var connection = Open(path, SqliteOpenMode.ReadOnly);
            var value = Scalar(connection, $"SELECT Value FROM AgentConfig WHERE Key = '{AgentConfigKeys.IndexGeneration}'") as string;
            return int.TryParse(value, CultureInfo.InvariantCulture, out var generation) ? generation : 0;
        }
        catch (SqliteException)
        {
            return 0;
        }
    }

    private static void Prune(string path, string newest)
    {
        foreach (var file in CorruptCopies(path).Where(file => file != newest).Skip(KeptCorruptCopies - 1))
        {
            File.Delete(file);
            DeleteCompanions(file);
        }
    }

    // Newest first: the names carry the date.
    private static IEnumerable<string> CorruptCopies(string path) => Directory
        .GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + CorruptInfix + "*")
        .Where(file => !Companions.Any(suffix => file.EndsWith(suffix, StringComparison.Ordinal)))
        .OrderDescending(StringComparer.Ordinal);
}
