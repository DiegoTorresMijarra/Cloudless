using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

/// <summary>
/// Plain ADO.NET for the statements EF Core cannot compose: <c>DELETE … RETURNING</c> and <c>UPDATE … RETURNING</c>.
/// It joins the open transaction of the context, if there is one.
/// </summary>
internal static class RawSql
{
    public static async Task<List<T>> QueryAsync<T>(StorageDbContext db, string sql, Func<DbDataReader, T> map, CancellationToken ct,
        params (string Name, object? Value)[] args)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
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
}
