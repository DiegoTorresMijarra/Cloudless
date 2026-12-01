using System.Reflection;
using DeviceCloud.Identity.Domain.Errors;
using Xunit;
using IdentityErrorCodes = DeviceCloud.Identity.Contracts.IdentityErrorCodes;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>
/// The domain cannot see <c>Identity.Contracts</c>, so it keeps its own copy of the codes it raises (final review of E1, 0016). Every
/// one of them must be in the public catalog with the same value, or an adapter would translate a code that nobody documents.
/// </summary>
public class ErrorCodeCatalogTests
{
    private static Dictionary<string, string> Codes(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!);

    [Fact]
    public void Every_code_of_the_domain_is_in_the_catalog_with_the_same_value()
    {
        var domain = Codes(typeof(DomainErrorCodes));
        var catalog = Codes(typeof(IdentityErrorCodes));

        Assert.NotEmpty(domain);
        Assert.All(domain, code =>
        {
            Assert.True(catalog.TryGetValue(code.Key, out var value), $"{code.Key} is not in IdentityErrorCodes");
            Assert.Equal(code.Value, value);
        });
    }

    [Fact]
    public void The_catalog_has_no_repeated_value() =>
        Assert.Equal(Codes(typeof(IdentityErrorCodes)).Count, Codes(typeof(IdentityErrorCodes)).Values.Distinct().Count());
}
