using DeviceCloud.Agent.Pc.Core.Background;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

public sealed class SecretRedactorTests
{
    [Theory]
    [InlineData("Authorization: Bearer abc.def-123", "abc.def-123")]
    [InlineData("grant_type=refresh_token&refresh_token=s3cr3t&client_id=x", "s3cr3t")]
    [InlineData("{\"access_token\":\"s3cr3t\",\"expires_in\":900}", "s3cr3t")]
    [InlineData("token eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiIxIn0.c2lnbmF0dXJl rejected", "eyJzdWIiOiIxIn0")]
    public void A_secret_never_reaches_the_log(string line, string secret)
    {
        var redacted = SecretRedactor.Redact(line);

        Assert.DoesNotContain(secret, redacted, StringComparison.Ordinal);
        Assert.Contains("***", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void An_ordinary_line_is_left_alone() =>
        Assert.Equal("Job «Fotos»: 3 files uploaded", SecretRedactor.Redact("Job «Fotos»: 3 files uploaded"));
}
