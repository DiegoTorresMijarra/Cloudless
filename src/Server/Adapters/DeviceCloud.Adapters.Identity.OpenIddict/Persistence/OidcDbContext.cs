using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using OpenIddict.EntityFrameworkCore.Models;

namespace DeviceCloud.Adapters.Identity.OpenIddict.Persistence;

/// <summary>
/// Storage of the authorization server (issue 0022): the OpenIddict stores (<c>oidc_*</c>), the server keys and the Data
/// Protection ring, all in the <c>identity</c> schema with their own migration history (identity.md 2.2).
/// </summary>
public sealed class OidcDbContext(DbContextOptions<OidcDbContext> options) : DbContext(options), IDataProtectionKeyContext
{
    public const string Schema = "identity";
    public const string MigrationsHistoryTable = "__ef_migrations_history_oidc";

    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<OidcServerKey> ServerKeys => Set<OidcServerKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.UseOpenIddict<Guid>();

        modelBuilder.Entity<OpenIddictEntityFrameworkCoreApplication<Guid>>().ToTable("oidc_applications");
        modelBuilder.Entity<OpenIddictEntityFrameworkCoreAuthorization<Guid>>().ToTable("oidc_authorizations");
        modelBuilder.Entity<OpenIddictEntityFrameworkCoreScope<Guid>>().ToTable("oidc_scopes");
        modelBuilder.Entity<OpenIddictEntityFrameworkCoreToken<Guid>>().ToTable("oidc_tokens");

        modelBuilder.Entity<DataProtectionKey>().ToTable("data_protection_keys");

        modelBuilder.Entity<OidcServerKey>(e =>
        {
            e.ToTable("oidc_keys");
            e.HasKey(k => k.Id);
            e.Property(k => k.Purpose).HasMaxLength(32).IsRequired();
            e.Property(k => k.ProtectedPrivateKey).IsRequired();
            e.HasIndex(k => k.Purpose).IsUnique();
        });
    }
}

/// <summary>A signing or encryption key of the server; the private part is protected with Data Protection.</summary>
public sealed class OidcServerKey
{
    public const string Signing = "signing";
    public const string Encryption = "encryption";

    public Guid Id { get; set; }
    public string Purpose { get; set; } = "";
    public string ProtectedPrivateKey { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
