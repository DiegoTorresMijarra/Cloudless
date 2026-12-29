using DeviceCloud.Approvals.Application.Ports;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Approvals.Infrastructure;

/// <summary>The primary key makes a token redeemable once, also across restarts.</summary>
internal sealed class ConfirmationNonceStore(ApprovalsDbContext db) : IConfirmationNonceStore
{
    public async Task<bool> TryConsumeAsync(Guid jti, Guid credentialId, DateTimeOffset expiresAt, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO approvals.confirmation_nonces ("Jti", "CredentialId", "ExpiresAt")
            VALUES ({jti}, {credentialId}, {expiresAt}) ON CONFLICT ("Jti") DO NOTHING
            """, ct) == 1;

    public Task<int> PurgeExpiredAsync(DateTimeOffset now, CancellationToken ct) =>
        db.Nonces.Where(x => x.ExpiresAt <= now).ExecuteDeleteAsync(ct);
}
