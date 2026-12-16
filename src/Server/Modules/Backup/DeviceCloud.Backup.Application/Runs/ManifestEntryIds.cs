using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>Deterministic ids of the entries of a manifest batch (backup.md 6.4): an RFC 4122 UUID v5 (SHA-1) in the fixed Backup namespace.</summary>
public static class ManifestEntryIds
{
    /// <summary>Fixed namespace of Backup for the entry ids. Never change it: replays of stored batches depend on it.</summary>
    public static readonly Guid Namespace = new("6f1d3c52-8a47-4b9e-9c0e-5d2a7b1e4f30");

    /// <summary>Entry id for the same body of the same Run; kind is 0 for a file and 1 for a deletion.</summary>
    public static Guid Of(Guid runId, Guid batchId, string requestHash, int kind, int index)
    {
        var name = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{runId:N}|{batchId:N}|{requestHash}|{kind}|{index}"));
        var input = new byte[16 + name.Length];
        Namespace.TryWriteBytes(input, bigEndian: true, out _);
        name.CopyTo(input, 16);
        var id = SHA1.HashData(input).AsSpan(0, 16).ToArray();
        id[6] = (byte)((id[6] & 0x0F) | 0x50);
        id[8] = (byte)((id[8] & 0x3F) | 0x80);
        return new Guid(id, bigEndian: true);
    }
}
