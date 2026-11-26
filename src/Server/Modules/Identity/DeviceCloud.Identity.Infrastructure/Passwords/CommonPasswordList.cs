using System.Text;
using DeviceCloud.Identity.Application.Ports;

namespace DeviceCloud.Identity.Infrastructure.Passwords;

/// <summary>
/// In-memory set of common passwords (Q15, Q66). The shipped list is the 100 000 most common passwords of SecLists
/// (<c>Passwords/Common-Credentials/100k-most-used-passwords-NCSC.txt</c>, MIT licence, see <c>SecLists-LICENSE.txt</c>),
/// embedded in this assembly and loaded once. Lookup ignores letter case; entries are stored in NFKC.
/// </summary>
public sealed class CommonPasswordList : ICommonPasswordList
{
    private const string ResourceSuffix = ".100k-most-used-passwords-NCSC.txt";

    private static readonly Lazy<CommonPasswordList> Embedded = new(LoadFromResource, LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly HashSet<string> _entries = new(StringComparer.OrdinalIgnoreCase);

    public CommonPasswordList(IEnumerable<string> passwords)
    {
        ArgumentNullException.ThrowIfNull(passwords);
        foreach (var line in passwords)
        {
            var entry = line.Trim();
            if (entry.Length == 0)
                continue;
            try
            {
                _entries.Add(entry.Normalize(NormalizationForm.FormKC));
            }
            catch (ArgumentException)
            {
                // ill-formed entry: it can never match a valid password
            }
        }
    }

    public int Count => _entries.Count;

    /// <summary>The list shipped with the assembly; read from the embedded resource on first use and shared afterwards.</summary>
    public static CommonPasswordList LoadEmbedded() => Embedded.Value;

    public bool Contains(string normalizedPassword) => _entries.Contains(normalizedPassword);

    private static CommonPasswordList LoadFromResource()
    {
        var assembly = typeof(CommonPasswordList).Assembly;
        var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith(ResourceSuffix, StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var lines = new List<string>(100_000);
        while (reader.ReadLine() is { } line)
            lines.Add(line);
        return new CommonPasswordList(lines);
    }
}
