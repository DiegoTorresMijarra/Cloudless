using DeviceCloud.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DeviceCloud.Identity.Infrastructure.Persistence;

/// <summary>
/// EF Core mapping of the Identity aggregates to the PostgreSQL schema <c>identity</c> (ADR-0006). The domain does not
/// reference EF Core: everything the model needs (converters, <c>RowVersion</c> as the <c>xmin</c> system column,
/// partial indexes) lives here. Sessions and the OpenIddict tables belong to the adapter (docs/modules/identity.md 2.2).
/// </summary>
public sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : DbContext(options)
{
    public const string Schema = "identity";
    public const string MigrationsHistoryTable = "__ef_migrations_history";

    public const string UserNameIndex = "ux_users_normalized_username";
    public const string InstallationKey = "pk_installation";

    /// <summary>Name of the shadow property that maps PostgreSQL's <c>xmin</c> (optimistic concurrency token).</summary>
    public const string RowVersion = "RowVersion";

    public DbSet<User> Users => Set<User>();
    public DbSet<UserCredential> UserCredentials => Set<UserCredential>();
    public DbSet<Installation> Installation => Set<Installation>();
    public DbSet<Invitation> Invitations => Set<Invitation>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<DeviceLinkCode> DeviceLinkCodes => Set<DeviceLinkCode>();
    public DbSet<ReauthenticationProof> ReauthenticationProofs => Set<ReauthenticationProof>();
    public DbSet<ClientGrant> ClientGrants => Set<ClientGrant>();
    public DbSet<Token> Tokens => Set<Token>();
    public DbSet<PasswordResetNotice> PasswordResetNotices => Set<PasswordResetNotice>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<User>(b =>
        {
            b.ToTable("users");
            b.HasKey(u => u.Id);
            b.Property(u => u.Id).HasConversion(Converters.UserId).ValueGeneratedNever();
            b.Property(u => u.UserName).HasConversion(Converters.UserName).HasMaxLength(Domain.UserName.MaxLength);
            b.Property(u => u.NormalizedUserName).HasConversion(Converters.NormalizedUserName)
                .HasMaxLength(Domain.UserName.MaxLength);
            b.HasIndex(u => u.NormalizedUserName).IsUnique().HasDatabaseName(UserNameIndex);
            b.Property(u => u.DisplayName).HasMaxLength(Domain.User.MaxDisplayNameLength);
            b.Property(u => u.Role).HasConversion<string>().HasMaxLength(16);
            b.Property(u => u.Status).HasConversion<string>().HasMaxLength(32);
            b.Property(u => u.SecurityStamp).HasMaxLength(64);
            b.Property(u => u.CreatedByUserId).HasConversion(Converters.UserId);
            b.Property(u => u.DeactivatedByUserId).HasConversion(Converters.UserId);
            b.HasIndex(u => new { u.Role, u.Status });
            RowVersionColumn(b);
        });

        modelBuilder.Entity<UserCredential>(b =>
        {
            b.ToTable("user_credentials");
            b.HasKey(c => c.Id);
            b.Property(c => c.Id).HasConversion(Converters.UserCredentialId).ValueGeneratedNever();
            b.Property(c => c.UserId).HasConversion(Converters.UserId);
            b.Property(c => c.Kind).HasConversion<string>().HasMaxLength(16);
            b.Property(c => c.Secret).HasMaxLength(512);
            b.Property(c => c.ChangedAt);
            b.HasOne<User>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(c => new { c.UserId, c.Kind }).IsUnique().HasDatabaseName("ux_user_credentials_user_kind");
        });

        modelBuilder.Entity<Installation>(b =>
        {
            // Single row: existence of the row is "first run completed". No FK to users: both rows are inserted in one
            // transaction and the primary key is what serializes the race.
            b.ToTable("installation", t => t.HasCheckConstraint("ck_installation_single_row", "\"Id\" = 1"));
            b.HasKey(i => i.Id).HasName(InstallationKey);
            b.Property(i => i.Id).ValueGeneratedNever();
            b.Property(i => i.SuperadminUserId).HasConversion(Converters.UserId);
        });

        modelBuilder.Entity<PasswordResetNotice>(b =>
        {
            b.ToTable("password_reset_notices");
            b.HasKey(n => n.Id);
            b.Property(n => n.Id).HasConversion(Converters.PasswordResetNoticeId).ValueGeneratedNever();
            b.Property(n => n.UserId).HasConversion(Converters.UserId);
            b.Property(n => n.InvitationId).HasConversion(Converters.InvitationId);
            b.Property(n => n.IssuedByUserId).HasConversion(Converters.UserId);
            b.Property(n => n.IssuedAt);
            b.Property(n => n.AcceptedAt);
            b.Property(n => n.AcknowledgedAt);
            b.Property(n => n.AcknowledgedSessionId).HasConversion(Converters.SessionId);
            b.HasOne<User>().WithMany().HasForeignKey(n => n.UserId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<User>().WithMany().HasForeignKey(n => n.IssuedByUserId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Invitation>().WithMany().HasForeignKey(n => n.InvitationId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(n => new { n.UserId, n.AcknowledgedAt }).HasDatabaseName("ix_password_reset_notices_user_acknowledged");
        });

        modelBuilder.Entity<Invitation>(b =>
        {
            b.ToTable("invitations");
            b.HasKey(i => i.Id);
            b.Property(i => i.Id).HasConversion(Converters.InvitationId).ValueGeneratedNever();
            b.Property(i => i.UserId).HasConversion(Converters.UserId);
            b.Property(i => i.Purpose).HasConversion<string>().HasMaxLength(32);
            b.Property(i => i.TokenHash).HasConversion(Converters.SecretHash, Converters.SecretHashComparer);
            b.Property(i => i.CreatedByUserId).HasConversion(Converters.UserId);
            b.HasOne<User>().WithMany().HasForeignKey(i => i.UserId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(i => i.TokenHash).IsUnique().HasDatabaseName("ux_invitations_token_hash");
            b.HasIndex(i => new { i.UserId, i.Purpose }).IsUnique().HasDatabaseName("ux_invitations_current_per_user_purpose")
                .HasFilter("\"ConsumedAt\" IS NULL AND \"InvalidatedAt\" IS NULL");
        });

        modelBuilder.Entity<Device>(b =>
        {
            b.ToTable("devices");
            b.HasKey(d => d.Id);
            b.Property(d => d.Id).HasConversion(Converters.DeviceId).ValueGeneratedNever();
            b.Property(d => d.UserId).HasConversion(Converters.UserId);
            b.Property(d => d.Name).HasMaxLength(100);
            b.Property(d => d.Platform).HasConversion<string>().HasMaxLength(16);
            b.Property(d => d.CredentialId).HasConversion(Converters.SessionId);
            b.Property(d => d.RevokedByUserId).HasConversion(Converters.UserId);
            b.Ignore(d => d.Status);
            b.HasOne<User>().WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(d => d.UserId);
            RowVersionColumn(b);
        });

        modelBuilder.Entity<DeviceLinkCode>(b =>
        {
            b.ToTable("device_link_codes");
            b.HasKey(c => c.Id);
            b.Property(c => c.Id).HasConversion(Converters.DeviceLinkCodeId).ValueGeneratedNever();
            b.Property(c => c.UserId).HasConversion(Converters.UserId);
            b.Property(c => c.CodeHash).HasConversion(Converters.SecretHash, Converters.SecretHashComparer);
            b.Property(c => c.TargetDeviceId).HasConversion(Converters.DeviceId);
            b.Property(c => c.RedeemedDeviceId).HasConversion(Converters.DeviceId);
            b.Ignore(c => c.IsRelinkCode);
            b.HasOne<User>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(c => c.CodeHash).IsUnique().HasDatabaseName("ux_device_link_codes_code_hash");
            b.HasIndex(c => c.UserId).IsUnique().HasDatabaseName("ux_device_link_codes_current_per_user")
                .HasFilter("\"RedeemedAt\" IS NULL AND \"InvalidatedAt\" IS NULL");
            b.HasIndex(c => c.TargetDeviceId).HasFilter("\"TargetDeviceId\" IS NOT NULL");
        });

        modelBuilder.Entity<ReauthenticationProof>(b =>
        {
            b.ToTable("reauthentication_proofs");
            b.HasKey(p => p.Id);
            b.Property(p => p.Id).ValueGeneratedNever();
            b.Property(p => p.UserId).HasConversion(Converters.UserId);
            b.Property(p => p.SessionId).HasConversion(Converters.SessionId);
            b.Property(p => p.Purpose).HasMaxLength(32);
            b.Property(p => p.ProofHash).HasConversion(Converters.SecretHash, Converters.SecretHashComparer);
            b.HasOne<User>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(p => p.ProofHash).IsUnique().HasDatabaseName("ux_reauthentication_proofs_proof_hash");
            b.HasIndex(p => new { p.UserId, p.CreatedAt });
        });

        modelBuilder.Entity<ClientGrant>(b =>
        {
            b.ToTable("client_grants");
            b.HasKey(g => g.Id);
            b.Property(g => g.Id).HasConversion(v => v.Value, v => new ClientGrantId(v)).ValueGeneratedNever();
            b.Property(g => g.UserId).HasConversion(Converters.UserId);
            b.Property(g => g.ClientId).HasMaxLength(100);
            b.Property(g => g.RevokedByUserId).HasConversion(Converters.UserId);
            b.Property(g => g.Version).IsConcurrencyToken();
            b.PrimitiveCollection(g => g.GrantedScopes).HasColumnType("text[]");
            b.ComplexProperty(g => g.Scope, s =>
            {
                s.Property(x => x.ScopeNodeIds).HasColumnName("ScopeNodeIds").HasColumnType("uuid[]");
                s.PrimitiveCollection(x => x.ScopeActions).HasColumnName("ScopeActions").HasColumnType("text[]")
                    .ElementType().HasConversion(Converters.ScopeAction);
            });
            b.HasOne<User>().WithMany().HasForeignKey(g => g.UserId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(g => new { g.UserId, g.ClientId }).IsUnique().HasFilter("\"RevokedAt\" IS NULL").HasDatabaseName("ux_client_grants_live");
            b.HasIndex(g => g.ClientId);
        });

        modelBuilder.Entity<Token>(b =>
        {
            b.ToTable("tokens");
            b.HasKey(t => t.Id);
            b.Property(t => t.Id).HasConversion(Converters.TokenId).ValueGeneratedNever();
            b.Property(t => t.OwnerUserId).HasConversion(Converters.UserId);
            b.Property(t => t.Kind).HasConversion<string>().HasMaxLength(16);
            b.Property(t => t.Name).HasMaxLength(Domain.Token.MaxNameLength);
            b.Property(t => t.Prefix).HasConversion(Converters.TokenPrefix).HasMaxLength(TokenPrefix.Length);
            b.Property(t => t.SecretHash).HasConversion(Converters.SecretHash, Converters.SecretHashComparer);
            b.Property(t => t.RevokedByUserId).HasConversion(Converters.UserId);
            b.ComplexProperty(t => t.Scope, s =>
            {
                s.Property(x => x.ScopeNodeIds).HasColumnName("ScopeNodeIds").HasColumnType("uuid[]");
                s.PrimitiveCollection(x => x.ScopeActions).HasColumnName("ScopeActions").HasColumnType("text[]")
                    .ElementType().HasConversion(Converters.ScopeAction);
            });
            b.HasOne<User>().WithMany().HasForeignKey(t => t.OwnerUserId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(t => t.Prefix).IsUnique().HasDatabaseName("ux_tokens_prefix");
            b.HasIndex(t => t.OwnerUserId);
            RowVersionColumn(b);
        });
    }

    /// <summary><c>RowVersion</c> is not part of the domain: it is a shadow property mapped to the system column xmin.</summary>
    private static void RowVersionColumn<T>(EntityTypeBuilder<T> b) where T : class =>
        b.Property<uint>(RowVersion).HasColumnName("xmin").HasColumnType("xid")
            .ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
}

internal static class Converters
{
    public static readonly ValueConverter<UserId, Guid> UserId = new(v => v.Value, v => new UserId(v));
    public static readonly ValueConverter<UserCredentialId, Guid> UserCredentialId = new(v => v.Value, v => new UserCredentialId(v));
    public static readonly ValueConverter<InvitationId, Guid> InvitationId = new(v => v.Value, v => new InvitationId(v));
    public static readonly ValueConverter<PasswordResetNoticeId, Guid> PasswordResetNoticeId = new(v => v.Value, v => new PasswordResetNoticeId(v));
    public static readonly ValueConverter<DeviceId, Guid> DeviceId = new(v => v.Value, v => new DeviceId(v));
    public static readonly ValueConverter<DeviceLinkCodeId, Guid> DeviceLinkCodeId = new(v => v.Value, v => new DeviceLinkCodeId(v));
    public static readonly ValueConverter<TokenId, Guid> TokenId = new(v => v.Value, v => new TokenId(v));
    public static readonly ValueConverter<SessionId, Guid> SessionId = new(v => v.Value, v => new SessionId(v));

    public static readonly ValueConverter<UserName, string> UserName = new(v => v.Value, v => Domain.UserName.Create(v));
    public static readonly ValueConverter<NormalizedUserName, string> NormalizedUserName =
        new(v => v.Value, v => Domain.NormalizedUserName.FromStored(v));
    public static readonly ValueConverter<TokenPrefix, string> TokenPrefix = new(v => v.Value, v => Domain.TokenPrefix.Create(v));
    public static readonly ValueConverter<ScopeAction, string> ScopeAction = new(v => v.Value, v => Domain.ScopeAction.Parse(v));
    public static readonly ValueConverter<SecretHash, byte[]> SecretHash =
        new(v => ToBytes(v), v => Domain.SecretHash.FromBytes(v));

    public static readonly Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<SecretHash> SecretHashComparer =
        new((a, b) => a.Equals(b), v => v.GetHashCode(), v => v);

    private static byte[] ToBytes(SecretHash hash) => hash.Bytes.ToArray();
}
