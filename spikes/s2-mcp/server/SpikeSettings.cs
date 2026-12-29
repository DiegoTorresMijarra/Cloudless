using System.Security.Cryptography;
using System.Text;

namespace S2.McpServer;

/// <summary>Configuration of the spike. Secrets come from the environment or are generated at startup.</summary>
public sealed class SpikeSettings
{
    public const string McpScope = "dc.mcp";

    /// <summary>A scope that grants nothing on /mcp; only there to prove the rejection.</summary>
    public const string OtherScope = "dc.other";

    /// <summary>Stands for "delete permission": delete_node needs it on top of dc.mcp.</summary>
    public const string DeleteScope = "dc.delete";

    public required IReadOnlyList<Uri> PublicUrls { get; init; }

    public required string ConsentPassword { get; init; }

    public required bool PasswordWasGenerated { get; init; }

    public required string DatabasePath { get; init; }

    public required bool ClientIdMetadataDocuments { get; init; }

    /// <summary>Forces the approval request even for clients with MRTR (mcp.md 5.2).</summary>
    public required bool RequireOutOfBandApproval { get; init; }

    /// <summary>Unset keeps the OpenIddict default; a few minutes lets a real client refresh while watched.</summary>
    public required int? AccessTokenMinutes { get; init; }

    /// <summary>/mcp of every public URL, plus a second resource that only proves audience isolation.</summary>
    public IEnumerable<string> Resources =>
        PublicUrls.SelectMany(url => new[] { Base(url) + "/mcp", Base(url) + "/other" });

    /// <summary>The public URL the request came through; the canonical (first) one otherwise.</summary>
    public string PublicUrlOf(HttpRequest request) => Base(PublicUrls.FirstOrDefault(url =>
        string.Equals(url.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(url.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase)) ?? PublicUrls[0]);

    public bool IsPassword(string? candidate) => CryptographicOperations.FixedTimeEquals(
        SHA256.HashData(Encoding.UTF8.GetBytes(candidate ?? "")),
        SHA256.HashData(Encoding.UTF8.GetBytes(ConsentPassword)));

    public static SpikeSettings From(IConfiguration configuration)
    {
        var password = configuration["Spike:ConsentPassword"];
        var urls = (configuration["Spike:PublicUrls"] ?? "http://localhost:5080")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(url => new Uri(url))
            .ToArray();
        return new SpikeSettings
        {
            PublicUrls = urls,
            PasswordWasGenerated = string.IsNullOrEmpty(password),
            ConsentPassword = string.IsNullOrEmpty(password)
                ? Convert.ToHexString(RandomNumberGenerator.GetBytes(12))
                : password,
            DatabasePath = configuration["Spike:DatabasePath"] ?? Path.Combine(Path.GetTempPath(), "s2-mcp.db"),
            ClientIdMetadataDocuments = configuration.GetValue("Spike:ClientIdMetadataDocuments", true),
            RequireOutOfBandApproval = configuration.GetValue("Spike:RequireOutOfBandApproval", false),
            AccessTokenMinutes = configuration.GetValue<int?>("Spike:AccessTokenMinutes"),
        };
    }

    private static string Base(Uri url) => url.GetLeftPart(UriPartial.Authority);
}
