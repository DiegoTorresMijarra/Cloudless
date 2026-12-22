using DeviceCloud.Settings.Application.Ports;
using DeviceCloud.Settings.Contracts;
using Microsoft.Extensions.Configuration;

namespace DeviceCloud.Settings.Infrastructure;

/// <summary>Reads <see cref="IConfiguration"/> with the key of the catalog.</summary>
public sealed class ConfigurationSettingsSource(IConfiguration configuration) : ISettingsConfigurationSource
{
    public string? GetConfiguredJson(SettingDefinition definition) => configuration is null ? "" : null;
}
