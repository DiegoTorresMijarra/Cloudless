using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Identity.Application.Setup;

namespace DeviceCloud.Identity.Infrastructure.Setup;

/// <summary>Where the installation code is shown to the operator. The shipped sink is the container's standard output.</summary>
public interface IInstallationCodeOutput
{
    void Write(string code);
}

/// <summary>
/// Writes the code straight to standard output, never through <c>ILogger</c>, so OpenTelemetry (issue 0011) cannot export
/// it (Q23). Read it with <c>docker compose logs devicecloud-server</c>.
/// </summary>
public sealed class ConsoleInstallationCodeOutput : IInstallationCodeOutput
{
    public void Write(string code)
    {
        var output = Console.Out;
        output.WriteLine();
        output.WriteLine("============================================================");
        output.WriteLine(" Device Cloud: first start pending.");
        output.WriteLine($" Installation code: {code}");
        output.WriteLine(" Enter it in the setup wizard to create the superadmin.");
        output.WriteLine(" It is valid until the wizard completes or the server restarts.");
        output.WriteLine("============================================================");
        output.WriteLine();
        output.Flush();
    }
}

/// <summary>
/// In-memory <see cref="IInstallationCodeStore"/> (Q23, local decision): 12 Crockford base32 symbols (60 bits) shown as
/// <c>XXXX-XXXX-XXXX</c>. Nothing is persisted, so a restart invalidates the previous code.
/// </summary>
public sealed class InstallationCodeStore : IInstallationCodeStore
{
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    private const int Length = 12;

    private readonly Lock _gate = new();
    private byte[]? _current; // canonical form (12 ASCII symbols)

    /// <summary>Generates a new code, replacing any previous one, and returns it formatted for display.</summary>
    public string Issue()
    {
        var symbols = new char[Length];
        for (var i = 0; i < Length; i++)
            symbols[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        var canonical = new string(symbols);
        lock (_gate) _current = Encoding.ASCII.GetBytes(canonical);
        return $"{canonical[..4]}-{canonical[4..8]}-{canonical[8..]}";
    }

    public bool Verify(string? code)
    {
        byte[]? current;
        lock (_gate) current = _current;
        // Always compare 12 bytes so that timing does not depend on how much of the input matched.
        var typed = new byte[Length];
        var normalized = Normalize(code);
        var lengthOk = normalized.Length == Length;
        if (lengthOk) Encoding.ASCII.GetBytes(normalized, typed);
        var matches = CryptographicOperations.FixedTimeEquals(typed, current ?? new byte[Length]);
        return current is not null && lengthOk && matches;
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            if (_current is not null) CryptographicOperations.ZeroMemory(_current);
            _current = null;
        }
    }

    /// <summary>Upper case, without separators or spaces, <c>O</c> read as <c>0</c> and <c>I</c>/<c>L</c> as <c>1</c>.</summary>
    public static string Normalize(string? typed)
    {
        if (string.IsNullOrEmpty(typed)) return "";
        var builder = new StringBuilder(typed.Length);
        foreach (var raw in typed)
        {
            if (raw == '-' || char.IsWhiteSpace(raw)) continue;
            var c = char.ToUpperInvariant(raw);
            builder.Append(c switch { 'O' => '0', 'I' or 'L' => '1', _ => c });
        }
        return builder.ToString();
    }
}
