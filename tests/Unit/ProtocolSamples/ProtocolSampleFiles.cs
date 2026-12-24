using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeviceCloud.Api.Backup;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Unit.Tests.ProtocolSamples;

/// <summary>The content of every file of <c>tests/Fixtures/protocol-v1/</c>, except the README.</summary>
internal static class ProtocolSampleFiles
{
    // The wire options plus indentation: same names, converters and escaping. LF on every platform (.editorconfig).
    private static readonly JsonSerializerOptions Indented = new(ProtocolJson.Options) { WriteIndented = true, NewLine = "\n" };

    /// <summary>File name to content.</summary>
    public static async Task<IReadOnlyDictionary<string, string>> BuildAsync()
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var sample in ProtocolMessageSamples.All)
            files.Add(sample.FileName, Write(Array(sample.Bodies?.Select(b => b.DeepClone())
                ?? sample.Cases.Select(c => JsonSerializer.SerializeToNode(c, c.GetType(), ProtocolJson.Options)))));
        files.Add("upload-finalize.json", Write(Array(ProtocolUploadSamples.Finalize())));
        files.Add("device-unlink.json", Write(Array(ProtocolUploadSamples.Unlink())));

        var problems = await ProtocolProblemSamples.BuildAsync();
        files.Add("problems.json", Write(new JsonArray([.. problems.Select(p => new JsonObject
        {
            ["code"] = p.Code,
            ["status"] = p.Status,
            ["contentType"] = p.ContentType,
            ["headers"] = new JsonObject(p.Headers.Select(h => KeyValuePair.Create(h.Key, (JsonNode?)h.Value))),
            ["body"] = p.Body.DeepClone(),
        })])));
        files.Add("constants.json", Write(Constants()));
        return files;
    }

    private static JsonArray Array(IEnumerable<JsonNode?> items) => new([.. items]);

    private static string Write(JsonNode node) => node.ToJsonString(Indented) + "\n";

    private static JsonObject Constants()
    {
        Type[] types =
        [
            typeof(ProtocolHeaders), typeof(TusMetadataKeys), typeof(FileEntryResults), typeof(DeletionEntryResults),
            typeof(ManifestEntryErrorCodes), typeof(ProtocolErrorCodes), typeof(ClientIssueCodes),
        ];
        var constants = new JsonObject
        {
            ["protocolVersion"] = new JsonObject { ["current"] = ProtocolVersions.Current, ["minimum"] = ProtocolVersions.Minimum },
            ["contentHash"] = new JsonObject { ["prefix"] = ContentHash.Prefix, ["hexLength"] = ContentHash.HexLength },
        };
        foreach (var type in types)
            constants.Add(JsonNamingPolicy.CamelCase.ConvertName(type.Name), new JsonObject(
                type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f =>
                    KeyValuePair.Create(JsonNamingPolicy.CamelCase.ConvertName(f.Name), (JsonNode?)(string)f.GetRawConstantValue()!))));
        constants.Add("uploadResults", new JsonObject(ProtocolUploadSamples.Results.Select(r => KeyValuePair.Create(r, (JsonNode?)r))));
        return constants;
    }
}
