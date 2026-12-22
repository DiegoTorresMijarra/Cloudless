using DeviceCloud.Settings.Application.Ports;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Settings.Infrastructure.Persistence;

public sealed class SettingsDbContext(DbContextOptions<SettingsDbContext> options) : DbContext(options)
{
    public const string Schema = "settings";
    public const string MigrationsHistoryTable = "__ef_migrations_history";

    public DbSet<SettingRecord> Settings => Set<SettingRecord>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema(Schema);
        model.Entity<SettingRecord>(b =>
        {
            b.ToTable("Setting");
            b.HasKey(s => s.Key);
            b.Property(s => s.Key).HasMaxLength(200);
            b.Property(s => s.ValueJson).HasColumnType("jsonb");
            b.Property(s => s.Source).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.SeededValueJson).HasColumnType("jsonb");
        });
    }
}

internal sealed class SettingsDbContextFactory : Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory<SettingsDbContext>
{
    public SettingsDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SettingsDbContext>()
            .UseNpgsql("Host=localhost;Database=design_time_only", n => n.MigrationsHistoryTable(SettingsDbContext.MigrationsHistoryTable, SettingsDbContext.Schema))
            .Options);
}
