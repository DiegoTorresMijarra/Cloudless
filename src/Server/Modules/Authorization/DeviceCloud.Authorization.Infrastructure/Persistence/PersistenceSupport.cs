using System.Data.Common;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Application.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using System.Data;

namespace DeviceCloud.Authorization.Infrastructure.Persistence;

/// <summary>Translation of PostgreSQL errors.</summary>
internal static class PersistenceErrors
{
    public static PostgresException? Postgres(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            if (e is PostgresException pg)
                return pg;
        return null;
    }

    /// <summary>Deadlock (<c>40P01</c>) or serialization failure (<c>40001</c>): the unit of work repeats the transaction.</summary>
    public static bool IsRetryable(Exception e) =>
        Postgres(e) is { SqlState: PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure };

    public static bool IsUnique(Exception e, string constraint) =>
        Postgres(e) is { SqlState: PostgresErrorCodes.UniqueViolation } pg && pg.ConstraintName == constraint;
}

/// <summary>
/// Plain ADO.NET over the connection of the context: the statements are explicit so the lock order of authorization.md 7.10 can be read in the
/// code. It joins the open transaction of the context, if there is one.
/// </summary>
internal static class Sql
{
    public static async Task<List<T>> QueryAsync<T>(AuthorizationDbContext db, string sql, Func<DbDataReader, T> map, CancellationToken ct,
        params (string Name, object? Value)[] args)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = Create(db, sql, args);
            var rows = new List<T>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                rows.Add(map(reader));
            return rows;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    public static async Task<int> ExecuteAsync(AuthorizationDbContext db, string sql, CancellationToken ct, params (string Name, object? Value)[] args)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = Create(db, sql, args);
            return await command.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    public static async Task<T?> ScalarAsync<T>(AuthorizationDbContext db, string sql, CancellationToken ct, params (string Name, object? Value)[] args)
    {
        var rows = await QueryAsync(db, sql, r => r.IsDBNull(0) ? default : (T?)Convert.ChangeType(r.GetValue(0), typeof(T)), ct, args);
        return rows.Count == 0 ? default : rows[0];
    }

    public static void RequireTransaction(AuthorizationDbContext db, string operation)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException(
                $"{operation} takes locks that last until the end of the transaction: call it inside IAuthorizationUnitOfWork.ExecuteAsync.");
    }

    private static DbCommand Create(AuthorizationDbContext db, string sql, (string Name, object? Value)[] args)
    {
        var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        foreach (var (name, value) in args)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value switch
            {
                null => DBNull.Value,
                DateTimeOffset at => at.ToUniversalTime(), // timestamptz only takes offset zero
                _ => value,
            };
            command.Parameters.Add(parameter);
        }
        return command;
    }
}

/// <summary>
/// <see cref="IAuthorizationUnitOfWork"/> over the scoped <see cref="AuthorizationDbContext"/> (authorization.md 3.1): SERIALIZABLE, repeated from
/// scratch on <c>40001</c>/<c>40P01</c> with exponential waits and jitter.
/// </summary>
internal sealed class AuthorizationUnitOfWork(AuthorizationDbContext db, IAuthorizationSettings settings, TimeProvider time) : IAuthorizationUnitOfWork
{
    /// <summary>Each wait is this many times longer than the previous one (about 50 ms and 200 ms with the defaults).</summary>
    private const int Growth = 4;

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
            return await work(ct); // nested: the outer unit of work owns the retry

        TransactionRetrySettings retry = settings.Current.TransactionRetry;
        var attempts = Math.Max(1, retry.MaxAttempts);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                var result = await work(ct);
                await tx.CommitAsync(ct);
                return result;
            }
            catch (Exception e)
            {
                db.ChangeTracker.Clear();
                if (!PersistenceErrors.IsRetryable(e) || ct.IsCancellationRequested)
                    throw;
                if (attempt >= attempts)
                    throw new AuthorizationBusyException(
                        $"The transaction was aborted {attempts} time(s) by PostgreSQL ({PersistenceErrors.Postgres(e)?.SqlState}).", e);
                await Task.Delay(Backoff(retry.BaseDelay, attempt), time, ct);
            }
        }
    }

    public async Task<T> ReadSnapshotAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
            return await read(ct);

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await Sql.ExecuteAsync(db, "SET TRANSACTION READ ONLY", ct);
        var result = await read(ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private static TimeSpan Backoff(TimeSpan baseDelay, int attempt)
    {
        var jitter = 0.5 + Random.Shared.NextDouble(); // 0.5 .. 1.5
        return baseDelay * Math.Pow(Growth, attempt - 1) * jitter;
    }
}
