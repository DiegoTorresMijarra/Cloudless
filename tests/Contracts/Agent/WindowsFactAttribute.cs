using Xunit.Abstractions;
using Xunit.Sdk;

namespace DeviceCloud.Contract.Tests.Agent;

/// <summary>A fact of category <c>Windows</c>: runs on Windows runners and is skipped, visibly, elsewhere (ADR-0017).</summary>
[TraitDiscoverer("DeviceCloud.Contract.Tests.Agent.WindowsCategoryDiscoverer", "DeviceCloud.Contract.Tests")]
[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowsFactAttribute : FactAttribute, ITraitAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = WindowsCategory.SkipReason;
    }
}

/// <summary>Theory counterpart of <see cref="WindowsFactAttribute"/>.</summary>
[TraitDiscoverer("DeviceCloud.Contract.Tests.Agent.WindowsCategoryDiscoverer", "DeviceCloud.Contract.Tests")]
[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowsTheoryAttribute : TheoryAttribute, ITraitAttribute
{
    public WindowsTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = WindowsCategory.SkipReason;
    }
}

public static class WindowsCategory
{
    public const string Name = "Windows";
    public const string SkipReason = "Requires Windows (category Windows).";
}

public sealed class WindowsCategoryDiscoverer : ITraitDiscoverer
{
    public IEnumerable<KeyValuePair<string, string>> GetTraits(IAttributeInfo traitAttribute) =>
        [new("Category", WindowsCategory.Name)];
}
