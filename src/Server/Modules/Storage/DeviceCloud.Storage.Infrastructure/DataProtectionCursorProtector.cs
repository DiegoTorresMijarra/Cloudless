using DeviceCloud.Storage.Application.Ports;
using Microsoft.AspNetCore.DataProtection;

namespace DeviceCloud.Storage.Infrastructure;

/// <summary><see cref="ICursorProtector"/> over ASP.NET Core Data Protection (issue 0139).</summary>
public sealed class DataProtectionCursorProtector(IDataProtectionProvider provider, TimeProvider time) : ICursorProtector
{
    // Skeleton of issue 0139: not used yet.
    private readonly IDataProtectionProvider _provider = provider;
    private readonly TimeProvider _time = time;

    public string Protect(CursorPurpose purpose, Guid userId, string query, string position, TimeSpan lifetime) => position;

    public string? Unprotect(CursorPurpose purpose, Guid userId, string query, string cursor) => cursor;
}
