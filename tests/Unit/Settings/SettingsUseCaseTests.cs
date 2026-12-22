using System.Collections.Concurrent;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Settings.Application;
using DeviceCloud.Settings.Application.Ports;
using DeviceCloud.Settings.Contracts;
using DeviceCloud.Settings.Domain;
using DeviceCloud.Settings.Infrastructure;
using DeviceCloud.Unit.Tests.Identity;
using DeviceCloud.Unit.Tests.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Unit.Tests.Settings;

/// <summary>Issue 0137: ListSettings, UpdateSetting and ResetSetting over fakes, with the real registration of the module.</summary>
public sealed class SettingsUseCaseTests
{
    private const string Limit = TestCatalog.Limit;
    private const string Patch = TestCatalog.Patch;
    private const string File = TestCatalog.File;

    private readonly Harness _h = new();

    [Fact]
    public async Task List_shows_value_default_origin_configured_value_author_version_and_schema()
    {
        var author = _h.Identities.Add("sara", GlobalRole.Superadmin);
        _h.Repository.Rows[Limit] = new(Limit, "40", SettingSource.Edited, "20", DateTimeOffset.UnixEpoch, author.Id, 3);
        _h.Repository.Store(Patch, "1", SettingSource.Default, 1);
        _h.Repository.Store(File, "100", SettingSource.Default, 1);
        _h.Configure((Limit, "20"), ("Test:Unknown", "1"));

        var result = await _h.ListAsync(Superadmin(author.Id));

        Assert.Null(result.Code);
        Assert.Equal([Limit, Patch, File], result.Value!.Select(s => s.Key));
        var limit = result.Value![0];
        Assert.Equal(("Test", "Integer", "40", "10", "Edited", "20"),
            (limit.Module, limit.Kind, limit.ValueJson, limit.DefaultValueJson, limit.Source, limit.ConfiguredValueJson));
        Assert.True(limit.EnvDiffers);
        Assert.False(limit.Invalid);
        Assert.Equal(new SettingAuthor(author.Id, "sara"), limit.UpdatedBy);
        Assert.Equal(3, limit.Version);
        Assert.Equal(("1", "100", false, (string?)null), (limit.Schema.MinJson, limit.Schema.MaxJson, limit.Schema.Nullable, limit.Schema.Unit));
        var patch = result.Value![1];
        Assert.Null(patch.ConfiguredValueJson);
        Assert.False(patch.EnvDiffers);
        Assert.Null(patch.UpdatedBy);
    }

    [Fact]
    public async Task List_marks_an_invalid_stored_value_and_shows_the_default_in_force()
    {
        _h.Repository.Store(Limit, "500", SettingSource.Edited, 2);
        _h.Configure((Limit, "abc"));

        var limit = (await _h.ListAsync(Superadmin())).Value![0];

        Assert.True(limit.Invalid);
        Assert.Equal("10", limit.ValueJson);
        Assert.NotNull(limit.ConfiguredValueJson);
        Assert.True(limit.EnvDiffers);
    }

    [Fact]
    public async Task Update_saves_the_value_applies_it_publishes_and_audits_old_and_new()
    {
        _h.Repository.Rows[Limit] = new(Limit, "20", SettingSource.Environment, "20", DateTimeOffset.UnixEpoch, null, 3);
        var user = Guid.NewGuid();

        var result = await _h.UpdateAsync(Superadmin(user), Limit, "40", 3);

        Assert.Null(result.Code);
        Assert.Equal(new SettingChange(4, "40", "Edited"), result.Value);
        Assert.Equal(new SettingRecord(Limit, "40", SettingSource.Edited, "20", _h.Clock.Now, user, 4), _h.Repository.Rows[Limit]);
        Assert.Equal("40", _h.Read(Limit));
        var published = Assert.Single(_h.Publisher.Events);
        Assert.Equal((Limit, _h.Revision, (Guid?)user), (published.Key, published.Revision, published.ChangedByUserId));
        var audit = Assert.Single(_h.Audit.Records);
        Assert.Equal(("settings.changed", AuditOutcome.Succeeded, AuditPrincipal.User(user)), (audit.Action, audit.Outcome, audit.Principal));
        Assert.Equal((Limit, "20", "40", "Environment"), (audit.Details["key"], audit.Details["oldValue"], audit.Details["newValue"], audit.Details["oldSource"]));
        Assert.Equal("192.0.2.7", audit.SourceAddress);
    }

    [Theory]
    [InlineData("0", "range")]
    [InlineData("101", "range")]
    [InlineData("\"40\"", "type")]
    [InlineData("null", "nullable")]
    [InlineData(null, "type")]
    public async Task Update_refuses_an_invalid_value_and_changes_nothing(string? value, string rule)
    {
        _h.Repository.Store(Limit, "20", SettingSource.Environment, 3);

        var result = await _h.UpdateAsync(Superadmin(), Limit, value, 3);

        Assert.Equal("invalid_setting_value", result.Code);
        var error = Assert.Single(result.Errors);
        Assert.Equal(rule, error.Rule);
        Assert.NotEmpty(error.Message);
        _h.AssertUntouched(Limit, "20", 3);
    }

    [Fact]
    public async Task Update_refuses_a_value_that_breaks_a_rule_with_another_setting()
    {
        _h.Repository.Store(Patch, "10", SettingSource.Default);

        var result = await _h.UpdateAsync(Superadmin(), Patch, "200", 1);

        Assert.Equal("invalid_setting_value", result.Code);
        Assert.Equal(PatchNotAboveFile.Name, Assert.Single(result.Errors).Rule);
        _h.AssertUntouched(Patch, "10", 1);
    }

    [Fact]
    public async Task A_broken_rule_between_other_settings_does_not_block_an_edit_and_a_fix_clears_the_invalid_mark()
    {
        _h.Repository.Store(Limit, "10", SettingSource.Default);
        _h.Repository.Store(Patch, "200", SettingSource.Edited);
        _h.Repository.Store(File, "100", SettingSource.Default);
        Assert.Equal([false, true, true], (await _h.ListAsync(Superadmin())).Value!.Select(s => s.Invalid));

        Assert.Null((await _h.UpdateAsync(Superadmin(), Limit, "50", 1)).Code);
        Assert.Equal("invalid_setting_value", (await _h.UpdateAsync(Superadmin(), File, "150", 1)).Code);
        Assert.Null((await _h.UpdateAsync(Superadmin(), File, "300", 1)).Code);

        Assert.Equal([false, false, false], (await _h.ListAsync(Superadmin())).Value!.Select(s => s.Invalid));
        Assert.Equal("200", _h.Read(Patch));
    }

    [Fact]
    public async Task Update_with_an_old_version_is_refused_with_the_value_in_force()
    {
        _h.Repository.Store(Limit, "50", SettingSource.Edited, 5);

        var result = await _h.UpdateAsync(Superadmin(), Limit, "60", 4);

        Assert.Equal("setting_version_mismatch", result.Code);
        Assert.Equal("50", result.CurrentJson);
        _h.AssertUntouched(Limit, "50", 5);
    }

    [Theory]
    [InlineData("Test:Missing")]
    [InlineData("ConnectionStrings:Default")]
    public async Task A_key_outside_the_catalog_is_not_found(string key)
    {
        _h.Configure(("ConnectionStrings:Default", "Host=db"));

        Assert.Equal("setting_not_found", (await _h.UpdateAsync(Superadmin(), key, "1", 1)).Code);
        Assert.Equal("setting_not_found", (await _h.ResetAsync(Superadmin(), key, 1)).Code);
        Assert.Empty(_h.Repository.Rows);
    }

    [Fact]
    public async Task Update_and_reset_require_the_version()
    {
        _h.Repository.Store(Limit, "20", SettingSource.Edited, 3);

        Assert.Equal("setting_version_required", (await _h.UpdateAsync(Superadmin(), Limit, "40", null)).Code);
        Assert.Equal("setting_version_required", (await _h.ResetAsync(Superadmin(), Limit, null)).Code);
        _h.AssertUntouched(Limit, "20", 3);
    }

    [Fact]
    public async Task Reset_returns_to_the_configured_value()
    {
        _h.Repository.Rows[Limit] = new(Limit, "40", SettingSource.Edited, "30", DateTimeOffset.UnixEpoch, Guid.NewGuid(), 3);
        _h.Configure((Limit, "20"));
        var user = Guid.NewGuid();

        var result = await _h.ResetAsync(Superadmin(user), Limit, 3);

        Assert.Null(result.Code);
        Assert.Equal(new SettingChange(4, "20", "Environment"), result.Value);
        Assert.Equal(new SettingRecord(Limit, "20", SettingSource.Environment, "20", _h.Clock.Now, null, 4), _h.Repository.Rows[Limit]);
        Assert.Equal("20", _h.Read(Limit));
        Assert.Equal(Limit, Assert.Single(_h.Publisher.Events).Key);
        var audit = Assert.Single(_h.Audit.Records);
        Assert.Equal(("settings.reset", AuditOutcome.Succeeded, AuditPrincipal.User(user)), (audit.Action, audit.Outcome, audit.Principal));
        Assert.Equal((Limit, "40", "20", "Edited"), (audit.Details["key"], audit.Details["oldValue"], audit.Details["newValue"], audit.Details["oldSource"]));
    }

    [Fact]
    public async Task Reset_without_a_configured_value_returns_to_the_default()
    {
        _h.Repository.Rows[Limit] = new(Limit, "40", SettingSource.Edited, "30", DateTimeOffset.UnixEpoch, Guid.NewGuid(), 3);

        var result = await _h.ResetAsync(Superadmin(), Limit, 3);

        Assert.Equal(new SettingChange(4, "10", "Default"), result.Value);
        Assert.Equal(new SettingRecord(Limit, "10", SettingSource.Default, null, _h.Clock.Now, null, 4), _h.Repository.Rows[Limit]);
    }

    [Fact]
    public async Task Reset_applies_the_version_range_and_rule_checks()
    {
        _h.Repository.Store(Patch, "5", SettingSource.Edited, 2);
        _h.Repository.Store(File, "5", SettingSource.Edited, 2);

        Assert.Equal("setting_version_mismatch", (await _h.ResetAsync(Superadmin(), Patch, 1)).Code);
        var rule = await _h.ResetAsync(Superadmin(), Patch, 2); // default 10 above File 5
        Assert.Equal(("invalid_setting_value", PatchNotAboveFile.Name), (rule.Code, Assert.Single(rule.Errors).Rule));
        _h.Configure((Patch, "5000"));
        var range = await _h.ResetAsync(Superadmin(), Patch, 2);
        Assert.Equal(("invalid_setting_value", "range"), (range.Code, Assert.Single(range.Errors).Rule));
        _h.AssertUntouched(Patch, "5", 2);
    }

    public static TheoryData<string, string> Refused => new()
    {
        { "admin", "superadmin_required" },
        { "user", "superadmin_required" },
        { "token", "interactive_session_required" },
        { "oauth", "interactive_session_required" },
        { "device", "session_kind_not_allowed" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Only_a_superadmin_in_a_pwa_session_passes(string who, string code)
    {
        var id = Guid.NewGuid();
        var (principal, audited) = who switch
        {
            "admin" => (Pwa(id, GlobalRole.Admin), AuditPrincipal.User(id)),
            "user" => (Pwa(id, GlobalRole.User), AuditPrincipal.User(id)),
            "token" => (new CurrentPrincipal(PrincipalType.Token, id, id, GlobalRole.Superadmin, null, null, null), AuditPrincipal.Token(id, id)),
            "oauth" => (new CurrentPrincipal(PrincipalType.User, id, id, GlobalRole.Superadmin, null, Guid.NewGuid(), SessionKind.OAuthClient), AuditPrincipal.User(id)),
            _ => (new CurrentPrincipal(PrincipalType.Device, id, id, GlobalRole.Superadmin, null, Guid.NewGuid(), SessionKind.Device), AuditPrincipal.Device(id, id)),
        };
        _h.Repository.Store(Limit, "20", SettingSource.Edited, 3);

        Assert.Equal(code, (await _h.ListAsync(principal)).Code);
        Assert.Equal(code, (await _h.UpdateAsync(principal, Limit, "40", 3)).Code);
        Assert.Equal(code, (await _h.ResetAsync(principal, Limit, 3)).Code);

        _h.AssertUntouched(Limit, "20", 3);
        Assert.Equal(["settings.list", "settings.update", "settings.reset"], _h.Audit.Records.Select(r => r.Details["operation"]));
        Assert.All(_h.Audit.Records, r =>
        {
            Assert.Equal(("settings.access.denied", AuditOutcome.Denied, audited, code), (r.Action, r.Outcome, r.Principal, r.Details["reason"]));
        });
    }

    [Fact]
    public async Task A_reload_that_finishes_late_does_not_bring_an_old_value_back()
    {
        var gate = new GatedReload(v => v.Any(r => r.Key == Limit && r.Version == 5));
        var h = new Harness(gate);
        h.Repository.Store(Limit, "20", SettingSource.Edited, 4);

        var first = h.UpdateAsync(Superadmin(), Limit, "50", 4);
        await gate.Entered.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null((await h.UpdateAsync(Superadmin(), Limit, "60", 5)).Code);
        Assert.False(first.IsCompleted);
        gate.Release();
        Assert.Null((await first).Code);

        Assert.Equal("60", h.Read(Limit));
    }

    [Fact]
    public async Task A_failing_event_handler_neither_stops_the_others_nor_fails_the_edit()
    {
        var recorder = new RecordingHandler();
        var h = new Harness(configure: services =>
        {
            services.AddSingleton<ISettingsEventHandler<SettingChanged>>(new FailingHandler());
            services.AddSingleton<ISettingsEventHandler<SettingChanged>>(recorder);
            services.AddScoped<ISettingsEventPublisher, InProcessSettingsEventPublisher>();
        });
        h.Repository.Store(Limit, "20", SettingSource.Edited, 1);

        Assert.Null((await h.UpdateAsync(Superadmin(), Limit, "40", 1)).Code);

        Assert.Equal(Limit, Assert.Single(recorder.Events).Key);
    }

    private static CurrentPrincipal Pwa(Guid userId, GlobalRole role) =>
        new(PrincipalType.User, userId, userId, role, null, Guid.NewGuid(), SessionKind.Pwa);

    private static CurrentPrincipal Superadmin(Guid? userId = null) => Pwa(userId ?? Guid.NewGuid(), GlobalRole.Superadmin);

    private sealed class Harness
    {
        private readonly ServiceProvider _provider;
        private readonly MutableConfigurationSource _configuration = new();

        public FakeSettingRepository Repository { get; } = new();
        public FakeAuditLog Audit { get; } = new();
        public FakeIdentityQueries Identities { get; } = new();
        public RecordingPublisher Publisher { get; } = new();
        public FixedClock Clock { get; } = new();

        public Harness(ISettingsReloadHook? hook = null, Action<IServiceCollection>? configure = null)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<TimeProvider>(Clock);
            if (hook is not null)
                services.AddSingleton(hook);
            services.AddSettingsPersistence(o => o.ConnectionString = "Host=unused");
            services.AddSingleton<ISettingCatalogContribution, TestCatalog>();
            services.AddSingleton<ISettingRuleContribution, PatchNotAboveFile>();
            services.AddSingleton<ISettingRepository>(Repository);
            services.AddSingleton<ISettingsEditLock, FakeEditLock>();
            services.AddSingleton<ISettingsUnitOfWork, PassThroughUnitOfWork>();
            services.AddSingleton<ISettingsConfigurationSource>(_configuration);
            services.AddSingleton<ISettingsEventPublisher>(Publisher);
            services.AddSingleton<IAuditLog>(Audit);
            services.AddSingleton<IIdentityQueries>(Identities);
            configure?.Invoke(services);
            _provider = services.BuildServiceProvider();
        }

        public void Configure(params (string Key, string Value)[] values) => _configuration.Source = new ConfigurationSettingsSource(
            new ConfigurationBuilder().AddInMemoryCollection(values.Select(c => KeyValuePair.Create(c.Key, (string?)c.Value))).Build());

        public async Task<SettingResult<IReadOnlyList<SettingView>>> ListAsync(CurrentPrincipal principal)
        {
            await using var scope = _provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ListSettings>().ExecuteAsync(principal, "192.0.2.7", default);
        }

        public async Task<SettingResult<SettingChange>> UpdateAsync(CurrentPrincipal principal, string key, string? value, int? ifMatch)
        {
            await using var scope = _provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<UpdateSetting>()
                .ExecuteAsync(principal, key, value, ifMatch, "192.0.2.7", default);
        }

        public async Task<SettingResult<SettingChange>> ResetAsync(CurrentPrincipal principal, string key, int? ifMatch)
        {
            await using var scope = _provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ResetSetting>().ExecuteAsync(principal, key, ifMatch, "192.0.2.7", default);
        }

        public string Read(string key) => _provider.GetRequiredService<ISettingsReader>().Current.GetJson(key);

        public long Revision => _provider.GetRequiredService<ISettingsReader>().Current.Revision;

        public void AssertUntouched(string key, string value, int version)
        {
            Assert.Equal((value, version), (Repository.Rows[key].ValueJson, Repository.Rows[key].Version));
            Assert.Empty(Publisher.Events);
            Assert.DoesNotContain(Audit.Records, r => r.Action is "settings.changed" or "settings.reset");
        }
    }

    private sealed class MutableConfigurationSource : ISettingsConfigurationSource
    {
        public ISettingsConfigurationSource Source { get; set; } = new ConfigurationSettingsSource(new ConfigurationBuilder().Build());

        public string? GetConfiguredJson(SettingDefinition definition) => Source.GetConfiguredJson(definition);
    }

    private sealed class FixedClock : TimeProvider
    {
        public DateTimeOffset Now { get; } = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RecordingPublisher : ISettingsEventPublisher
    {
        public ConcurrentQueue<SettingChanged> Events { get; } = new();

        public Task PublishAsync(ISettingsEvent @event, CancellationToken ct)
        {
            Events.Enqueue((SettingChanged)@event);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingHandler : ISettingsEventHandler<SettingChanged>
    {
        public List<SettingChanged> Events { get; } = [];

        public Task HandleAsync(SettingChanged @event, CancellationToken ct)
        {
            Events.Add(@event);
            return Task.CompletedTask;
        }
    }

    private sealed class FailingHandler : ISettingsEventHandler<SettingChanged>
    {
        public Task HandleAsync(SettingChanged @event, CancellationToken ct) => throw new InvalidOperationException("boom");
    }

    private sealed class GatedReload(Func<IReadOnlyList<SettingRecord>, bool> holds) : ISettingsReloadHook
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Entered => _entered.Task;

        public void Release() => _released.SetResult();

        public async Task BeforeApplyAsync(IReadOnlyList<SettingRecord> records, CancellationToken ct)
        {
            if (!holds(records))
                return;
            _entered.TrySetResult();
            await _released.Task;
        }
    }
}
