using DeviceCloud.Settings.Application;
using DeviceCloud.Settings.Application.Ports;
using DeviceCloud.Settings.Contracts;
using DeviceCloud.Settings.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Settings;

/// <summary>Issue 0136: seeding of the business settings (settings.md 7.1).</summary>
public sealed class SeedSettingsTests
{
    private readonly SettingsWorld _world = new();

    private SettingRecord Row(string key) => Assert.Contains(key, (IDictionary<string, SettingRecord>)_world.Repository.Rows);

    private string Reader(string key) => _world.Snapshot.Current.GetJson(key);

    [Fact]
    public async Task Without_a_row_a_configured_value_is_inserted_as_Environment()
    {
        var report = await _world.SeedAsync((TestCatalog.Limit, "20"));

        var row = Row(TestCatalog.Limit);
        Assert.Equal(("20", SettingSource.Environment, "20", 1), (row.ValueJson, row.Source, row.SeededValueJson, row.Version));
        Assert.Equal("20", Reader(TestCatalog.Limit));
        Assert.Contains(TestCatalog.Limit, report.Created);
        Assert.Empty(report.Notices);
    }

    [Fact]
    public async Task Without_a_row_or_configuration_the_default_is_inserted()
    {
        await _world.SeedAsync();

        var row = Row(TestCatalog.Limit);
        Assert.Equal(("10", SettingSource.Default, null, 1), (row.ValueJson, row.Source, row.SeededValueJson, row.Version));
        Assert.Equal("10", Reader(TestCatalog.Limit));
    }

    [Theory]
    [InlineData(SettingSource.Environment)]
    [InlineData(SettingSource.Default)]
    public async Task A_row_never_edited_takes_the_new_configured_value_and_a_new_version(SettingSource source)
    {
        _world.Repository.Store(TestCatalog.Limit, "20", source);

        var report = await _world.SeedAsync((TestCatalog.Limit, "30"));

        var row = Row(TestCatalog.Limit);
        Assert.Equal(("30", SettingSource.Environment, "30", 2), (row.ValueJson, row.Source, row.SeededValueJson, row.Version));
        Assert.Equal("30", Reader(TestCatalog.Limit));
        Assert.Contains(TestCatalog.Limit, report.Updated);
    }

    [Fact]
    public async Task A_row_never_edited_with_the_same_configured_value_is_not_touched()
    {
        _world.Repository.Store(TestCatalog.Limit, "20", SettingSource.Environment, version: 4);

        var report = await _world.SeedAsync((TestCatalog.Limit, "20"));

        Assert.Equal(4, Row(TestCatalog.Limit).Version);
        Assert.Empty(report.Updated);
        Assert.Equal("20", Reader(TestCatalog.Limit));
    }

    [Fact]
    public async Task An_edited_row_wins_over_a_different_configured_value_with_a_notice()
    {
        _world.Repository.Store(TestCatalog.Limit, "50", SettingSource.Edited, version: 3);

        var report = await _world.SeedAsync((TestCatalog.Limit, "30"));

        Assert.Equal(("50", 3), (Row(TestCatalog.Limit).ValueJson, Row(TestCatalog.Limit).Version));
        Assert.Equal("50", Reader(TestCatalog.Limit));
        var notice = Assert.Single(report.Notices);
        Assert.Equal((SeedNoticeKind.ConfiguredValueDiffers, TestCatalog.Limit, "50", "30"),
            (notice.Kind, notice.Key, notice.StoredJson, notice.ConfiguredJson));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_invalid_configured_value_stops_the_seeding_unless_the_setting_is_edited(bool hasEnvironmentRow)
    {
        if (hasEnvironmentRow)
            _world.Repository.Store(TestCatalog.Limit, "20", SettingSource.Environment);

        var error = await Assert.ThrowsAsync<SettingsStartupException>(() => _world.SeedAsync((TestCatalog.Limit, "500")));

        Assert.Contains(TestCatalog.Limit, error.Message);
        Assert.Contains("1..100", error.Message);
        Assert.Equal(hasEnvironmentRow ? 1 : 0, _world.Repository.Rows.Count); // nothing is written
    }

    [Fact]
    public async Task An_invalid_configured_value_of_an_edited_setting_is_only_a_notice()
    {
        _world.Repository.Store(TestCatalog.Limit, "50", SettingSource.Edited);

        var report = await _world.SeedAsync((TestCatalog.Limit, "500"));

        Assert.Equal("50", Reader(TestCatalog.Limit));
        var notice = Assert.Single(report.Notices);
        Assert.Equal((SeedNoticeKind.InvalidConfiguredValue, TestCatalog.Limit), (notice.Kind, notice.Key));
        Assert.Contains("500", notice.ConfiguredJson);
        Assert.NotEmpty(notice.Reason);
    }

    [Fact]
    public async Task A_stored_value_no_longer_valid_reads_as_the_default_and_the_row_is_kept()
    {
        _world.Repository.Store(TestCatalog.Limit, "150", SettingSource.Edited, version: 2);

        var report = await _world.SeedAsync();

        Assert.Equal("10", Reader(TestCatalog.Limit));
        Assert.Equal(("150", 2), (Row(TestCatalog.Limit).ValueJson, Row(TestCatalog.Limit).Version));
        var notice = Assert.Single(report.Notices);
        Assert.Equal((SeedNoticeKind.InvalidStoredValue, TestCatalog.Limit), (notice.Kind, notice.Key));
    }

    // User decision of 2026-12-22: a broken rule between settings none of which is edited stops the Host.
    [Fact]
    public async Task A_broken_rule_with_no_setting_edited_stops_the_seeding_naming_rule_and_keys()
    {
        var error = await Assert.ThrowsAsync<SettingsStartupException>(() => _world.SeedAsync((TestCatalog.Patch, "200")));

        Assert.Contains(PatchNotAboveFile.Name, error.Message);
        Assert.Contains(TestCatalog.Patch, error.Message);
        Assert.Contains(TestCatalog.File, error.Message);
        Assert.Empty(_world.Repository.Rows);
    }

    // User decision of 2026-12-22: with one of them edited the Host starts and every setting of the rule reads its default.
    [Fact]
    public async Task A_broken_rule_with_a_setting_edited_starts_with_the_defaults_of_every_setting_of_the_rule()
    {
        _world.Repository.Store(TestCatalog.Patch, "20", SettingSource.Default);
        _world.Repository.Store(TestCatalog.File, "15", SettingSource.Edited, version: 2);

        var report = await _world.SeedAsync();

        Assert.Equal(("10", "100"), (Reader(TestCatalog.Patch), Reader(TestCatalog.File)));
        Assert.Equal(("20", "15"), (Row(TestCatalog.Patch).ValueJson, Row(TestCatalog.File).ValueJson));
        Assert.Equal([TestCatalog.File, TestCatalog.Patch],
            report.Notices.Where(n => n.Kind == SeedNoticeKind.InvalidStoredValue).Select(n => n.Key).Order());
        Assert.All(report.Notices, n => Assert.Contains(PatchNotAboveFile.Name, n.Reason));
    }

    [Fact]
    public void Duplicate_keys_across_catalogs_are_rejected()
    {
        var error = Assert.Throws<SettingsStartupException>(() => new SettingCatalog([new TestCatalog(), new TestCatalog()], []));

        Assert.Contains(TestCatalog.Limit, error.Message);
    }

    [Fact]
    public async Task The_snapshot_never_goes_back_to_an_older_version()
    {
        var older = new SettingRecord(TestCatalog.Limit, "20", SettingSource.Edited, null, DateTimeOffset.UnixEpoch, null, 5);
        await _world.Snapshot.ApplyAsync([older with { ValueJson = "30", Version = 6 }], CancellationToken.None);
        var revision = _world.Snapshot.Current.Revision;

        await _world.Snapshot.ApplyAsync([older], CancellationToken.None);

        Assert.Equal("30", Reader(TestCatalog.Limit));
        Assert.Equal((1L, 1L), (revision, _world.Snapshot.Current.Revision));
    }
}
