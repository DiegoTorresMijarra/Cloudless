using System.Text.Json;
using System.Text.Json.Serialization;
using DeviceCloud.Contract.Tests.Engines;
using S1.BlobStore.Harness;

HarnessOptions options;
try
{
    options = HarnessOptions.Parse(args);
}
catch (ArgumentException e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

var outPath = options.Out ?? Path.Combine(FindSpikeDirectory(), "results", $"s1-{DateTime.UtcNow:yyyyMMddTHHmmssZ}.json");
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

var reports = new List<EngineReport>();
foreach (var name in options.Engines)
{
    S3EngineSpec spec;
    try
    {
        spec = S3EngineSpec.ByName(name);
    }
    catch (ArgumentException e)
    {
        Console.Error.WriteLine(e.Message);
        return 1;
    }

    if (options.Images.TryGetValue(spec.Name, out var image))
        spec = spec with { Image = image };
    Console.WriteLine($"== {spec.Name} ({spec.Image})");
    var report = await Measurements.EvaluateAsync(spec, options, cts.Token);
    reports.Add(report);
    if (report.Status != "evaluated")
        Console.Error.WriteLine($"ERROR [{spec.Name}] NOT EVALUATED: {report.Cause}");
}

var result = new
{
    harness = "s1-blobstore",
    issue = "0001",
    generatedAtUtc = DateTime.UtcNow,
    host = new { os = System.Runtime.InteropServices.RuntimeInformation.OSDescription, cpus = Environment.ProcessorCount },
    parameters = options,
    engines = reports,
};

Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
var json = JsonSerializer.Serialize(result, new JsonSerializerOptions
{
    WriteIndented = true,
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
});
await File.WriteAllTextAsync(outPath, json);
Console.WriteLine($"Results written to {outPath}");

return reports.All(r => r.Status == "evaluated") ? 0 : 2;

static string FindSpikeDirectory()
{
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        if (File.Exists(Path.Combine(dir.FullName, "S1.BlobStore.Harness.csproj")))
            return dir.FullName;
    return Path.Combine(Directory.GetCurrentDirectory(), "spikes", "s1-blobstore");
}
