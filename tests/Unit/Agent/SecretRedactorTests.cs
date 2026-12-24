using DeviceCloud.Agent.Pc.Core.Background;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

public sealed class SecretRedactorTests
{
    [Theory]
    [InlineData("{\"link_code\":\"ABCD-1234\"}", "ABCD-1234")]
    [InlineData("link_code=ABCD-1234&client_id=x", "ABCD-1234")]
    [InlineData("LinkRequest { linkCode = ABCD-1234 }", "ABCD-1234")]
    [InlineData("Authorization: Basic dXNlcjpwYXNz", "dXNlcjpwYXNz")]
    [InlineData("authorization=DPoP s3cr3t", "s3cr3t")]
    [InlineData("Authorization: s3cr3t", "s3cr3t")]
    [InlineData("Authorization: Digest username=\"u\", response=\"s3cr3t\"", "s3cr3t")]
    [InlineData("Upload-Metadata: itemId MDE5OA==,sha256 c2VjcmV0", "c2VjcmV0")]
    [InlineData("jwe eyJhbGciOiJSU0EtT0FFUCJ9..aXZpdml2.Y2lwaGVy.dGFn rejected", "Y2lwaGVy")]
    [InlineData("Authorization: Bearer abc.def-123", "abc.def-123")]
    [InlineData("grant_type=refresh_token&refresh_token=s3cr3t&client_id=x", "s3cr3t")]
    [InlineData("{\"access_token\":\"s3cr3t\",\"expires_in\":900}", "s3cr3t")]
    [InlineData("token eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiIxIn0.c2lnbmF0dXJl rejected", "eyJzdWIiOiIxIn0")]
    [InlineData("proxy http://user:s3cr3t@proxy.lan:3128/ refused", "s3cr3t")]
    [InlineData("HTTPS_PROXY=https://DOM%5Cuser:p%40ss%3Aw0rd@proxy.lan", "p%40ss%3Aw0rd")]
    [InlineData("socks5://user:pa@ss@10.0.0.1:1080", "pa@ss")]
    public void A_secret_never_reaches_the_log(string line, string secret)
    {
        var redacted = SecretRedactor.Redact(line);

        Assert.DoesNotContain(secret, redacted, StringComparison.Ordinal);
        Assert.Contains("***", redacted, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Job «Fotos»: 3 files uploaded")]
    [InlineData("GET https://cloud.lan:8443/api/a@b?mail=ana@example.org failed")]
    [InlineData("contact ana@example.org or mailto:ana@example.org")]
    [InlineData("http://[::1]:8080/path")]
    public void An_ordinary_line_is_left_alone(string line) => Assert.Equal(line, SecretRedactor.Redact(line));
}
