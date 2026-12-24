using System.Text;
using DeviceCloud.Agent.Pc.Core.Background;

namespace DeviceCloud.Agent.Pc.Core.Logging;

/// <summary>What any sink receives: without secrets, bounded, and unable to pass for another entry.</summary>
public static class LogText
{
    private const int MaxChars = 16 * 1024;
    private const string Continuation = "\n    ";

    public static string Clean(string text)
    {
        // Redacted before it is cut: half a token would no longer be recognised.
        var redacted = SecretRedactor.Redact(text);
        var clean = new StringBuilder(Math.Min(redacted.Length, MaxChars));
        for (var i = 0; i < redacted.Length; i++)
        {
            if (clean.Length >= MaxChars && !char.IsLowSurrogate(redacted[i]))
                return clean.Append(" [recortado]").ToString();

            var c = redacted[i];
            if (c == '\r' && i + 1 < redacted.Length && redacted[i + 1] == '\n')
                continue;
            if (c is '\n' or '\r' or '\u0085' or '\u2028' or '\u2029')
                clean.Append(Continuation);
            else if (c == '\t')
                clean.Append(' ');
            else
                clean.Append(char.IsControl(c) ? '?' : c);
        }

        return clean.ToString();
    }
}
