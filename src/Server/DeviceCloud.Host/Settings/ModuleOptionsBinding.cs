using DeviceCloud.Settings.Contracts;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Host.Settings;

/// <summary>Binds the section of a module to its options, leaving the business keys to Settings (settings.md 7.1).</summary>
public static class ModuleOptionsBinding
{
    /// <summary>
    /// With <c>ConnectionStrings:DeviceCloud</c> (Settings is registered) the keys of <paramref name="catalog"/> do not go through the
    /// options binder: a text it cannot convert would stop the Host even for an edited setting. Without it, the whole section is bound.
    /// </summary>
    public static WebApplicationBuilder BindModuleOptions<TOptions>(this WebApplicationBuilder builder, string sectionName, ISettingCatalogContribution catalog)
        where TOptions : class
    {
        var section = builder.Configuration.GetSection(sectionName);
        if (string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString(SettingsHostExtensions.ConnectionStringName)))
        {
            builder.Services.Configure<TOptions>(section);
            return builder;
        }

        var business = catalog.Definitions.Select(d => d.Key[(sectionName.Length + 1)..]).ToArray();
        builder.Services.AddSingleton<IOptionsChangeTokenSource<TOptions>>(new ConfigurationChangeTokenSource<TOptions>(section));
        builder.Services.Configure<TOptions>(options => Without(section, business).Bind(options));
        return builder;
    }

    private static IConfiguration Without(IConfigurationSection section, string[] keys)
    {
        // A node without value is implied by its children; kept alone, it would bind null over the defaults of its object.
        var kept = section.AsEnumerable(makePathsRelative: true)
            .Where(p => !keys.Any(k => p.Key.Equals(k, StringComparison.OrdinalIgnoreCase) || p.Key.StartsWith(k + ":", StringComparison.OrdinalIgnoreCase)))
            .Where(p => p.Value is not null || !section.GetSection(p.Key).GetChildren().Any());
        return new ConfigurationBuilder().AddInMemoryCollection(kept).Build();
    }
}
