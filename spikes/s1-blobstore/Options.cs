namespace S1.BlobStore.Harness;

/// <summary>Harness parameters. Defaults are the "default parameters" of the issue; shrink them for a quick run.</summary>
public sealed record HarnessOptions
{
    public string[] Engines { get; init; } = ["seaweedfs", "rustfs"];
    public int LargeMiB { get; init; } = 512;
    public int SmallCount { get; init; } = 2000;
    public int SmallKiB { get; init; } = 16;
    public int Concurrency { get; init; } = 8;
    public int IdleSeconds { get; init; } = 20;
    public int KillAfterSeconds { get; init; } = 10;
    public int KillLargeMiB { get; init; } = 1024;
    public int KillBlobKiB { get; init; } = 1024;
    public string? Out { get; init; }

    /// <summary>Image per engine, to pin a tag (<c>--image rustfs=rustfs/rustfs:1.0.0</c>); the default is the image of deploy/docker-compose.yml.</summary>
    public Dictionary<string, string> Images { get; init; } = [];

    public static HarnessOptions Parse(string[] args)
    {
        var o = new HarnessOptions();
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
            o = args[i] switch
            {
                "--engines" => o with { Engines = Next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) },
                "--large-mib" => o with { LargeMiB = int.Parse(Next()) },
                "--small-count" => o with { SmallCount = int.Parse(Next()) },
                "--small-kib" => o with { SmallKiB = int.Parse(Next()) },
                "--concurrency" => o with { Concurrency = int.Parse(Next()) },
                "--idle-seconds" => o with { IdleSeconds = int.Parse(Next()) },
                "--kill-after-seconds" => o with { KillAfterSeconds = int.Parse(Next()) },
                "--kill-large-mib" => o with { KillLargeMiB = int.Parse(Next()) },
                "--kill-blob-kib" => o with { KillBlobKiB = int.Parse(Next()) },
                "--out" => o with { Out = Next() },
                "--image" => WithImage(o, Next()),
                "--help" or "-h" => throw new ArgumentException(Usage),
                var other => throw new ArgumentException($"Unknown argument {other}.\n{Usage}"),
            };
        }

        return o;
    }

    private static HarnessOptions WithImage(HarnessOptions o, string value)
    {
        var parts = value.Split('=', 2);
        if (parts.Length != 2 || parts[1].Length == 0)
            throw new ArgumentException("--image expects <engine>=<image>.");
        return o with { Images = new Dictionary<string, string>(o.Images) { [parts[0].ToLowerInvariant()] = parts[1] } };
    }

    public const string Usage = """
        Usage: dotnet run --project spikes/s1-blobstore -c Release -- [options]
          --engines seaweedfs,rustfs   engines to evaluate (default both)
          --large-mib 512              size of the large Blob (throughput)
          --small-count 2000           number of small Blobs
          --small-kib 16               size of each small Blob
          --concurrency 8              parallel requests for the small Blobs
          --idle-seconds 20            idle sampling window
          --kill-after-seconds 10      seconds of writes before docker kill -s KILL
          --kill-large-mib 1024        size of the large Blob being written when the kill happens
          --kill-blob-kib 1024         size of the Blobs written sequentially during the kill test
          --image rustfs=repo:tag      image to use for an engine (repeatable; default: deploy/docker-compose.yml)
          --out path.json             output file (default spikes/s1-blobstore/results/s1-<UTC timestamp>.json)
        Exit code: 0 all engines evaluated, 2 some engine "not evaluated" (the JSON says why), 1 usage error.
        """;
}
