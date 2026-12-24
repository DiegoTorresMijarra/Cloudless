using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DeviceCloud.Backup.Application.Restore;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Ingest.Application.Tus;
using Xunit;

namespace DeviceCloud.Unit.Tests.ProtocolSamples;

/// <summary>
/// Issue 0225: the JSON samples of the protocol v1 in <c>tests/Fixtures/protocol-v1/</c>, the source of parity of the Kotlin DTOs.
/// The samples are built from <c>DeviceCloud.Contracts</c> and serialized like on the wire; see the README of the folder.
/// </summary>
public sealed class ProtocolSampleTests
{
    private const string RegenerateVariable = "DEVICECLOUD_REGENERATE_PROTOCOL_SAMPLES";

    [Fact]
    public async Task The_repository_files_match_the_samples()
    {
        var samples = await ProtocolSampleFiles.BuildAsync();
        Assert.NotEmpty(samples);
        var folder = FixtureFolder();

        if (Environment.GetEnvironmentVariable(RegenerateVariable) == "1")
            foreach (var (name, content) in samples)
                File.WriteAllText(Path.Combine(folder, name), content);

        var stale = samples
            .Where(s => !File.Exists(Path.Combine(folder, s.Key)) || Normalize(File.ReadAllText(Path.Combine(folder, s.Key))) != s.Value)
            .Select(s => s.Key).ToList();

        Assert.True(stale.Count == 0,
            $"Samples out of date: {string.Join(", ", stale)}. Regenerate them with {RegenerateVariable}=1 (tests/Fixtures/protocol-v1/README.md).");
    }

    [Fact]
    public async Task The_folder_has_no_file_without_a_sample()
    {
        var expected = (await ProtocolSampleFiles.BuildAsync()).Keys.Append("README.md");

        var extra = Directory.EnumerateFileSystemEntries(FixtureFolder()).Select(p => Path.GetFileName(p)!).Except(expected, StringComparer.Ordinal).ToList();

        Assert.True(extra.Count == 0, $"Files without a sample: {string.Join(", ", extra)}");
    }

    [Fact]
    public void Every_public_DTO_of_the_protocol_has_a_sample()
    {
        var dtos = typeof(ProtocolJson).Assembly.GetExportedTypes()
            .Where(t => !t.IsEnum && !(t.IsAbstract && t.IsSealed) && !typeof(JsonConverter).IsAssignableFrom(t))
            // Not a message: the DTOs carry the hash as a string ("sha256:<hex>").
            .Where(t => t != typeof(ContentHash));

        var missing = dtos.Except(Walk().Types).Select(t => t.Name).Order().ToList();

        Assert.True(missing.Count == 0, $"DTOs without a sample: {string.Join(", ", missing)}");
    }

    [Fact]
    public void Every_value_of_every_enumeration_appears()
    {
        var values = typeof(ProtocolJson).Assembly.GetExportedTypes().Where(t => t.IsEnum)
            .SelectMany(t => Enum.GetValues(t).Cast<object>());

        var missing = values.Except(Walk().EnumValues).Select(v => $"{v.GetType().Name}.{v}").ToList();

        Assert.True(missing.Count == 0, $"Enum values without a sample: {string.Join(", ", missing)}");
    }

    [Fact]
    public void Every_optional_property_appears_both_present_and_absent()
    {
        var walk = Walk();
        var nullability = new NullabilityInfoContext();
        var optional = walk.Types.SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Where(p => Nullable.GetUnderlyingType(p.PropertyType) is not null || nullability.Create(p).ReadState == NullabilityState.Nullable)
            .Select(p => $"{p.DeclaringType!.Name}.{p.Name}").ToList();

        var missing = optional.Where(p => !walk.Present.Contains(p) || !walk.Absent.Contains(p)).Order().ToList();

        Assert.NotEmpty(optional);
        Assert.True(missing.Count == 0, $"Optional properties not seen both ways: {string.Join(", ", missing)}");
    }

    [Fact]
    public async Task Every_error_of_the_protocol_has_a_problem_sample_with_its_status()
    {
        // Per entry only (protocolo-backup.md 4.5 and 4.10): they are never an HTTP response.
        string[] perEntry = [ProtocolErrorCodes.ClientSourceNotFound, ProtocolErrorCodes.FileChanging];
        // Interactive uploads of the PWA only, not part of the protocol of a Device.
        string[] pwaOnly = [TusErrorCodes.UserStagingLimit];
        string[] required =
        [
            .. Constants(typeof(ProtocolErrorCodes)).Except(perEntry),
            .. Constants(typeof(TusErrorCodes)).Except(pwaOnly),
            .. Constants(typeof(RestoreErrorCodes)),
            // protocolo-backup.md 4.8, 8.3, 8.5 and 8.7: codes without a constant in the contracts.
            "session_kind_not_allowed", "invalid_at", "not_a_file", "invalid_path", "invalid_cursor", "node_not_found", "invalid_request", "package_not_found",
        ];

        var problems = await ProtocolProblemSamples.BuildAsync();

        var missing = required.Distinct().Except(problems.Select(p => p.Code)).Order().ToList();
        Assert.True(missing.Count == 0, $"Error codes without a Problem Details sample: {string.Join(", ", missing)}");
        Assert.All(problems, p => Assert.True(p.ExpectedStatus == p.Status, $"{p.Code}: the server answers {p.Status}, the protocol says {p.ExpectedStatus}"));
        Assert.All(problems, p => Assert.Equal(p.Code, p.Body["code"]!.GetValue<string>()));
    }

    [Fact]
    public async Task The_finalize_and_unlink_messages_of_the_app_have_a_sample()
    {
        var files = await ProtocolSampleFiles.BuildAsync();

        Assert.Contains("upload-finalize.json", files.Keys);
        Assert.Contains("device-unlink.json", files.Keys);
        Assert.Contains("\"finalName\"", files["upload-status.json"]);
        Assert.Contains("\"isCurrent\"", files["upload-status.json"]);
        Assert.Contains("\"uploadResults\"", files["constants.json"]);
    }

    private static IEnumerable<string> Constants(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!);

    private sealed record Coverage(HashSet<Type> Types, HashSet<object> EnumValues, HashSet<string> Present, HashSet<string> Absent);

    private static Coverage Walk()
    {
        var coverage = new Coverage([], [], [], []);
        foreach (var message in ProtocolMessageSamples.All.SelectMany(s => s.Cases)) Visit(message, coverage);
        return coverage;
    }

    private static void Visit(object? value, Coverage coverage)
    {
        switch (value)
        {
            case null or string:
                return;
            case Enum:
                coverage.EnumValues.Add(value);
                return;
            case IEnumerable items and not IDictionary:
                foreach (var item in items) Visit(item, coverage);
                return;
        }
        var type = value.GetType();
        if (type.Assembly != typeof(ProtocolJson).Assembly) return;
        coverage.Types.Add(type);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var child = property.GetValue(value);
            (child is null ? coverage.Absent : coverage.Present).Add($"{type.Name}.{property.Name}");
            Visit(child, coverage);
        }
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string FixtureFolder()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "DeviceCloud.slnx")))
            directory = directory.Parent;
        return Path.Combine(directory!.FullName, "tests", "Fixtures", "protocol-v1");
    }
}
