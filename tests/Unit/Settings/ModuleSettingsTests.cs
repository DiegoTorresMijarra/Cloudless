using DeviceCloud.Backup.Infrastructure.Settings;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Infrastructure.Settings;
using DeviceCloud.Ingest.Application;
using DeviceCloud.Ingest.Infrastructure.Settings;
using DeviceCloud.Settings.Application;
using DeviceCloud.Settings.Contracts;
using DeviceCloud.Storage.Infrastructure.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace DeviceCloud.Unit.Tests.Settings;

/// <summary>Issue 0138: the catalog of each module, its adapter over Settings and its startup validation.</summary>
public sealed class ModuleSettingsTests
{
    private const long MiB = 1024L * 1024, GiB = 1024L * MiB, TiB = 1024L * GiB;

    private static readonly ISettingCatalogContribution[] Contributions =
        [new StorageSettingCatalog(), new BackupSettingCatalog(), new IdentitySettingCatalog(), new IngestSettingCatalog()];

    private static IReadOnlyList<SettingDefinition> All => [.. Contributions.SelectMany(c => c.Definitions)];

    // settings.md section 2: key, kind, default, minimum, maximum, nullable.
    public static TheoryData<string, SettingKind, string, string?, string?, bool> Catalog => new()
    {
        { "Storage:DefaultTrashDays", SettingKind.Integer, "30", "1", "3650", false },
        { "Storage:DefaultUserQuotaBytes", SettingKind.Bytes, "null", "0", null, true },
        { "Storage:Zip:MaxBytes", SettingKind.Bytes, $"{20 * GiB}", $"{GiB}", $"{TiB}", false },
        { "Storage:Zip:MaxFiles", SettingKind.Integer, "10000", "100", "1000000", false },
        { "Backup:MassDeletionMaxFiles", SettingKind.Integer, "100", "1", "100000", false },
        { "Backup:MassDeletionMaxPercent", SettingKind.Percent, "20", "1", "100", false },
        { "Backup:MassDeletionMinSourceFiles", SettingKind.Integer, "50", "1", "100000", false },
        { "Identity:LockoutDuration", SettingKind.Duration, "\"PT15M\"", "\"PT1M\"", "\"P1D\"", false },
        { "Identity:AccountLockoutThresholdInternet", SettingKind.Integer, "50", "20", "500", false },
        { "Ingest:MaxFileBytes", SettingKind.Bytes, $"{10 * GiB}", $"{MiB}", $"{TiB}", false },
        { "Ingest:MaxPatchBytes", SettingKind.Bytes, $"{64 * MiB}", $"{MiB}", $"{512 * MiB}", false },
        { "Ingest:UploadInactivityExpiry", SettingKind.Duration, "\"P1D\"", "\"PT1H\"", "\"P7D\"", false },
        { "Ingest:MaxConcurrentPatchesPerDevice", SettingKind.Integer, "4", "1", "32", false },
        { "Ingest:MaxOpenUploadsPerDevice", SettingKind.Integer, "8", "1", "64", false },
        { "Ingest:MaxStagedBytesPerDevice", SettingKind.Bytes, $"{20 * GiB}", $"{GiB}", $"{TiB}", false },
        { "Ingest:MaxConcurrentPatchesPerUser", SettingKind.Integer, "4", "1", "32", false },
        { "Ingest:MaxOpenUploadsPerUser", SettingKind.Integer, "8", "1", "64", false },
        { "Ingest:MaxStagedBytesPerUser", SettingKind.Bytes, $"{20 * GiB}", $"{GiB}", $"{TiB}", false },
    };

    [Theory]
    [MemberData(nameof(Catalog))]
    public void A_setting_is_declared_with_the_documented_default_and_range(string key, SettingKind kind, string @default, string? min, string? max, bool nullable)
    {
        var definition = All.SingleOrDefault(d => d.Key == key);

        Assert.NotNull(definition);
        Assert.Equal((kind, @default, min, max, nullable, key.Split(':')[0]),
            (definition.Kind, definition.DefaultValueJson, definition.MinValueJson, definition.MaxValueJson, definition.Nullable, definition.Module));
    }

    [Fact]
    public void The_catalog_of_the_modules_is_exactly_the_documented_one()
    {
        var expected = Catalog.Select(row => (string)row[0]).Append("Storage:DefaultVersioning").Order(StringComparer.Ordinal);

        _ = new SettingCatalog(Contributions, [new IngestSettingRules()]);

        Assert.Equal(expected, All.Select(d => d.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Default_versioning_is_a_composite_of_three_fields()
    {
        var definition = All.SingleOrDefault(d => d.Key == "Storage:DefaultVersioning");

        Assert.NotNull(definition);
        Assert.Equal(SettingKind.Composite, definition.Kind);
        Assert.Equal("""{"Enabled":true,"MaxVersions":10,"MaxAgeDays":90}""", definition.DefaultValueJson);
        Assert.Equal(
            [
                new SettingFieldDefinition("Enabled", SettingKind.Boolean, null, null, false),
                new SettingFieldDefinition("MaxVersions", SettingKind.Integer, "1", "1000", true),
                new SettingFieldDefinition("MaxAgeDays", SettingKind.Integer, "1", "3650", true),
            ],
            definition.Fields);
    }

    [Theory]
    [InlineData(100, 200, 20, 20, "MaxPatchBytes ≤ MaxFileBytes")]
    [InlineData(2048, 64, 1, 20, "MaxFileBytes ≤ MaxStagedBytesPerDevice")]
    [InlineData(2048, 64, 20, 1, "MaxFileBytes ≤ MaxStagedBytesPerUser")]
    public void A_broken_ingest_rule_is_reported(int fileMiB, int patchMiB, int deviceGiB, int userGiB, string rule)
    {
        var reader = new FakeReader
        {
            ["Ingest:MaxFileBytes"] = $"{fileMiB * MiB}",
            ["Ingest:MaxPatchBytes"] = $"{patchMiB * MiB}",
            ["Ingest:MaxStagedBytesPerDevice"] = $"{deviceGiB * GiB}",
            ["Ingest:MaxStagedBytesPerUser"] = $"{userGiB * GiB}",
        };

        var violation = Assert.Single(new IngestSettingRules().Check(reader.Current));

        Assert.Equal(rule, violation.Rule);
    }

    [Fact]
    public void The_storage_adapter_takes_business_values_from_Settings_and_the_rest_from_the_configuration()
    {
        var reader = new FakeReader
        {
            ["Storage:DefaultVersioning"] = """{"Enabled":false,"MaxVersions":null,"MaxAgeDays":7}""",
            ["Storage:DefaultTrashDays"] = "7",
            ["Storage:DefaultUserQuotaBytes"] = "123",
            ["Storage:Zip:MaxBytes"] = $"{2 * GiB}",
            ["Storage:Zip:MaxFiles"] = "500",
        };
        var configured = new StorageOptions { DefaultTrashDays = 99, MaxNodeDepth = 64 };

        var s = new StorageSettings(new Monitor<StorageOptions>(configured), reader).Current;

        Assert.Equal((7, 123L, 64), (s.DefaultTrashDays, s.DefaultUserQuotaBytes, s.MaxNodeDepth));
        Assert.Equal((false, null, 7), (s.DefaultVersioning.Enabled, s.DefaultVersioning.MaxVersions, s.DefaultVersioning.MaxAgeDays));
        Assert.Equal((2 * GiB, 500), (s.Zip.MaxBytes, s.Zip.MaxFiles));
    }

    [Fact]
    public void The_backup_adapter_takes_business_values_from_Settings_and_the_rest_from_the_configuration()
    {
        var reader = new FakeReader
        {
            ["Backup:MassDeletionMaxFiles"] = "50",
            ["Backup:MassDeletionMaxPercent"] = "30",
            ["Backup:MassDeletionMinSourceFiles"] = "10",
        };

        var s = new BackupSettings(new Monitor<BackupOptions>(new() { MaxJobsPerDevice = 3 }), reader).Current;

        Assert.Equal((50, 30, 10, 3), (s.MassDeletionMaxFiles, s.MassDeletionMaxPercent, s.MassDeletionMinSourceFiles, s.MaxJobsPerDevice));
    }

    [Fact]
    public void The_identity_adapter_takes_business_values_from_Settings_and_the_rest_from_the_configuration()
    {
        var reader = new FakeReader { ["Identity:LockoutDuration"] = "\"PT2H\"", ["Identity:AccountLockoutThresholdInternet"] = "30" };
        var configured = new IdentityOptions { LockoutScope = LockoutScope.AccountAndSourceAddress };

        var s = new IdentitySettings(new Monitor<IdentityOptions>(configured), reader).Current;

        Assert.Equal((TimeSpan.FromHours(2), 30, LockoutScope.AccountAndSourceAddress), (s.LockoutDuration, s.AccountLockoutThresholdInternet, s.LockoutScope));
    }

    [Fact]
    public void The_ingest_adapter_takes_business_values_from_Settings_and_the_rest_from_the_configuration()
    {
        var reader = IngestReader();

        var s = new IngestSettings(new Monitor<IngestOptions>(new() { Staging = { RootPath = "/srv/s" } }), reader).Current;

        Assert.Equal((100 * MiB, 2 * MiB, TimeSpan.FromHours(2), "/srv/s"), (s.MaxFileBytes, s.MaxPatchBytes, s.UploadInactivityExpiry, s.StagingRootPath));
        Assert.Equal((1, 2, 3 * GiB), (s.MaxConcurrentPatchesPerDevice, s.MaxOpenUploadsPerDevice, s.MaxStagedBytesPerDevice));
        Assert.Equal((5, 6, 7 * GiB), (s.MaxConcurrentPatchesPerUser, s.MaxOpenUploadsPerUser, s.MaxStagedBytesPerUser));
    }

    [Fact]
    public void The_typed_object_is_kept_until_the_revision_or_the_configuration_changes()
    {
        var reader = IngestReader();
        var monitor = new Monitor<IngestOptions>(new() { StoreRetryAttempts = 1 });
        var adapter = new IngestSettings(monitor, reader);

        var first = adapter.Current;
        Assert.Same(first, adapter.Current);

        reader["Ingest:MaxOpenUploadsPerDevice"] = "40";
        var edited = adapter.Current;
        Assert.Equal((2, 40), (first.MaxOpenUploadsPerDevice, edited.MaxOpenUploadsPerDevice));

        monitor.CurrentValue = new() { StoreRetryAttempts = 9 };
        Assert.Equal((9, 40), (adapter.Current.StoreRetryAttempts, adapter.Current.MaxOpenUploadsPerDevice));
    }

    [Fact]
    public void Without_Settings_the_configuration_gives_the_business_values()
    {
        var s = new StorageSettings(new Monitor<StorageOptions>(new() { DefaultTrashDays = 45 })).Current;

        Assert.Equal(45, s.DefaultTrashDays);
    }

    // With a database the environment only seeds: Settings validates it, and an edited value wins over a wrong one.
    [Fact]
    public void With_Settings_a_module_validator_checks_only_the_infrastructure_values()
    {
        var services = new Registered(typeof(ISettingsReader));

        Assert.True(new StorageOptionsValidator(services).Validate(null, new() { DefaultTrashDays = 0 }).Succeeded);
        Assert.True(new BackupOptionsValidator(services).Validate(null, new() { MassDeletionMaxFiles = 0 }).Succeeded);
        Assert.True(new IdentityOptionsValidator(services).Validate(null, new() { AccountLockoutThresholdInternet = 1, PublicUrls = ["http://localhost:8080"] }).Succeeded);
        Assert.True(new IngestOptionsValidator(services).Validate(null, new() { MaxPatchBytes = 0 }).Succeeded);
        Assert.True(new StorageOptionsValidator(services).Validate(null, new() { MaxNodeDepth = 1 }).Failed);
        Assert.True(new BackupOptionsValidator(services).Validate(null, new() { MaxJobsPerDevice = 0 }).Failed);
        Assert.True(new IdentityOptionsValidator(services).Validate(null, new() { RateLimitPerMinute = 0, PublicUrls = ["http://localhost:8080"] }).Failed);
        Assert.True(new IngestOptionsValidator(services).Validate(null, new() { FinalizeLease = TimeSpan.Zero }).Failed);
    }

    [Fact]
    public void Without_Settings_a_module_validator_checks_the_business_values_too()
    {
        var services = new Registered();

        Assert.True(new StorageOptionsValidator(services).Validate(null, new() { Zip = { MaxFiles = 1 } }).Failed);
        Assert.True(new BackupOptionsValidator(services).Validate(null, new() { MassDeletionMaxFiles = 0 }).Failed);
        Assert.True(new IngestOptionsValidator(services).Validate(null, new() { MaxStagedBytesPerUser = 1 }).Failed);
    }

    // ingest.md section 8: MaxPatchBytes is 1-512 MiB and never above MaxFileBytes.
    [Theory]
    [InlineData(10 * GiB, MiB - 1)]
    [InlineData(2 * MiB, 3 * MiB)]
    public void A_patch_limit_under_1_MiB_or_above_the_file_limit_is_rejected(long file, long patch)
    {
        var errors = IngestSettingsValidator.Validate(new() { MaxFileBytes = file, MaxPatchBytes = patch });

        Assert.Contains(errors, e => e.Contains("Ingest:MaxPatchBytes"));
    }

    // Decision 0138: a variable of deploy/ that reaches a non-nullable business setting empty would stop the Host.
    [Fact]
    public void Deploy_never_passes_an_empty_value_to_a_non_nullable_business_setting()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "DeviceCloud.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var lines = new[] { "docker-compose.yml", ".env.example" }
            .SelectMany(f => File.ReadAllLines(Path.Combine(root.FullName, "deploy", f)))
            .Select(l => l.Trim()).Where(l => !l.StartsWith('#')).ToList();
        Assert.Contains(lines, l => l.StartsWith("Storage__DataPath:", StringComparison.Ordinal));

        var keys = new ISettingCatalogContribution[] { new StorageSettingCatalog(), new IdentitySettingCatalog(), new BackupSettingCatalog(), new IngestSettingCatalog() }
            .SelectMany(c => c.Definitions).Where(d => d.Key != "Storage:DefaultUserQuotaBytes")
            .Select(d => d.Key.Replace(":", "__", StringComparison.Ordinal));
        Assert.NotEmpty(keys);
        foreach (var key in keys)
        {
            var empty = new System.Text.RegularExpressions.Regex(
                $@"^(- )?{key}(__\w+)?\s*(=\s*(""""|'')?$|:\s*(""""|''|\$\{{\w+(:?-)?\}})?$)");
            Assert.DoesNotContain(lines, l => empty.IsMatch(l));
        }
    }

    private static FakeReader IngestReader() => new()
    {
        ["Ingest:MaxFileBytes"] = $"{100 * MiB}",
        ["Ingest:MaxPatchBytes"] = $"{2 * MiB}",
        ["Ingest:UploadInactivityExpiry"] = "\"PT2H\"",
        ["Ingest:MaxConcurrentPatchesPerDevice"] = "1",
        ["Ingest:MaxOpenUploadsPerDevice"] = "2",
        ["Ingest:MaxStagedBytesPerDevice"] = $"{3 * GiB}",
        ["Ingest:MaxConcurrentPatchesPerUser"] = "5",
        ["Ingest:MaxOpenUploadsPerUser"] = "6",
        ["Ingest:MaxStagedBytesPerUser"] = $"{7 * GiB}",
    };

    private sealed class FakeReader : ISettingsReader
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        private long _revision = 1;
        private ISettingsSnapshot? _current;

        public string this[string key]
        {
            set
            {
                _values[key] = value;
                _revision++;
                _current = null;
            }
        }

        public ISettingsSnapshot Current => _current ??= new Snapshot(new(_values), _revision);

        private sealed class Snapshot(Dictionary<string, string> values, long revision) : ISettingsSnapshot
        {
            public long Revision => revision;

            public string GetJson(string key) => values[key];
        }
    }

    private sealed class Monitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue { get; set; } = value;

        public T Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class Registered(params Type[] types) : IServiceProviderIsService
    {
        public bool IsService(Type serviceType) => types.Contains(serviceType);
    }
}
