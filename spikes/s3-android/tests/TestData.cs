using System.Security.Cryptography;
using System.Text;

namespace S3.Spike.Tests;

/// <summary>Deterministic reduced test set (same layout idea as make-testdata.sh) plus its MANIFEST.sha256.</summary>
public sealed class TestData : IDisposable
{
    public string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("s3-testdata-").FullName;
    public string Manifest { get; private set; } = "";
    public long TotalBytes { get; private set; }
    public int FileCount { get; private set; }

    public static TestData Create(int bigMiB, int mediumCount, int mediumKiB, int smallCount)
    {
        var data = new TestData();
        var lines = new List<string>();
        void Add(string rel, long size, int seed)
        {
            var path = Path.Combine(data.Directory, rel);
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var rng = new Random(seed);
            var buffer = new byte[81920];
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var fs = File.Create(path))
            {
                for (long left = size; left > 0;)
                {
                    var n = (int)Math.Min(buffer.Length, left);
                    rng.NextBytes(buffer.AsSpan(0, n));
                    fs.Write(buffer, 0, n);
                    sha.AppendData(buffer, 0, n);
                    left -= n;
                }
            }
            lines.Add($"{Convert.ToHexStringLower(sha.GetHashAndReset())}  ./{rel}");
            data.TotalBytes += size;
            data.FileCount++;
        }

        Add("big/big-0001.bin", bigMiB * 1024L * 1024, 1);
        for (var i = 1; i <= mediumCount; i++) Add($"medium/m-{i:00}.bin", mediumKiB * 1024L, 100 + i);
        for (var i = 1; i <= smallCount; i++) Add($"small/s-{i:000}.bin", (i * 7919 % 900 + 100) * 1024L / 10, 1000 + i);
        lines.Sort(StringComparer.Ordinal);
        data.Manifest = string.Join('\n', lines) + "\n";
        File.WriteAllText(Path.Combine(data.Directory, "MANIFEST.sha256"), data.Manifest, new UTF8Encoding(false));
        return data;
    }

    public void Dispose() { try { System.IO.Directory.Delete(Directory, true); } catch (IOException) { } }
}
