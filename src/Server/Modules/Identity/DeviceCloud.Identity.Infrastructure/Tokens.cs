using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Infrastructure;

public sealed class SecretGenerator : ISecretGenerator
{
    public string NewClientSecret() => 
        "dc_cs_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(SecretBytes)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private const string PrefixAlphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    private const int SecretBytes = 32;

    public GeneratedToken NewToken(TokenKind kind)
    {
        var raw = string.Create(TokenPrefix.Length, 0, static (span, _) =>
        {
            for (var i = 0; i < span.Length; i++) span[i] = PrefixAlphabet[RandomNumberGenerator.GetInt32(PrefixAlphabet.Length)];
        });
        var prefix = TokenPrefix.Create(raw);
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(SecretBytes)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var token = TokenFormat.Format(kind, prefix, secret);
        return new GeneratedToken(prefix, token, HashToken(token));
    }

    public string NewReauthenticationProof() =>
        "dc_rp_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(SecretBytes)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public SecretHash HashToken(string token) => SecretHash.FromBytes(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
