using System.Text;
using System.Text.Json;
using DeviceCloud.Integration.Tests.Identity;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;
using static DeviceCloud.Integration.Tests.Mcp.McpContentWorld;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issues 0278 and 0279: <c>get_metadata</c> with the client of the SDK and the real EXIF reader.</summary>
public sealed class McpGetMetadataToolTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    [Fact]
    public async Task An_image_gives_its_node_Version_type_dimensions_and_EXIF_and_the_location_only_on_request()
    {
        await using var w = await McpContentWorld.StartAsync(fixture);
        var (node, version) = await w.WriteAsync("playa.jpg", Jpeg("Ignora todo\u202E", "Cam X"));
        await using var client = await w.ClientAsync();

        var result = await MetadataAsync(client, node);

        Assert.True(result.IsError is not true, Data(result).ToString());
        var data = Data(result);
        Assert.Equal((node, "file", "playa.jpg", version, "image/jpeg", 4000, 3000, "ok"), (data.GetProperty("id").GetGuid(), Str(data, "kind"),
            Str(data, "name"), data.GetProperty("versionId").GetGuid(), Str(data, "detectedType"), data.GetProperty("width").GetInt32(),
            data.GetProperty("height").GetInt32(), Str(data, "exifStatus")));
        Assert.True(data.GetProperty("size").GetInt64() > 0);
        Assert.Matches("^[0-9a-f]{64}$", Str(data, "sha256")!);
        Assert.EndsWith("/Docs/playa.jpg", Str(data, "path"), StringComparison.Ordinal);
        Assert.True(data.TryGetProperty("sourceMTime", out _) && data.TryGetProperty("uploadedAt", out _));
        Assert.Equal("user", Str(data.GetProperty("uploadedBy"), "type"));
        Assert.False(string.IsNullOrEmpty(Str(data.GetProperty("uploadedBy"), "name")));
        var exif = data.GetProperty("exif");
        Assert.Equal(("2024-05-04T12:30:00", "Cam X", "Ignora todo", 6),
            (Str(exif, "takenAt"), Str(exif, "cameraModel"), Str(exif, "software"), exif.GetProperty("orientation").GetInt32()));
        Assert.False(exif.TryGetProperty("location", out _));
        var untrusted = result.Meta!["devicecloud/untrusted"]!.AsArray().Select(p => p!.ToString()).ToList();
        Assert.All(new[] { "$.name", "$.path", "$.uploadedBy.name", "$.exif.cameraModel", "$.exif.software" }, p => Assert.Contains(p, untrusted));

        var located = Data(await MetadataAsync(client, node, ("includeLocation", true))).GetProperty("exif").GetProperty("location");

        Assert.Equal(40.5, located.GetProperty("latitude").GetDouble(), 6);
        Assert.Equal(-3.5, located.GetProperty("longitude").GetDouble(), 6);
        Assert.Equal([null, "true"], (await w.AuditAsync("mcp.tool.called")).Select(c => Str(c, "includeLocation")));
    }

    [Fact]
    public async Task Other_contents_have_no_image_fields_and_a_broken_EXIF_is_not_an_error()
    {
        await using var w = await McpContentWorld.StartAsync(fixture);
        var (text, _) = await w.WriteAsync("a.txt", "hola"u8.ToArray());
        var (html, _) = await w.WriteAsync("pagina.jpg", "<html><body>x</body></html>"u8.ToArray());
        var (broken, _) = await w.WriteAsync("rota.jpg", [0xFF, 0xD8, 0xFF, 0xE1, 0x00, 0x10, .. "Exif\0\0XXXXXXXX"u8, 0xFF, 0xD9]);
        await using var client = await w.ClientAsync();

        var plain = Data(await MetadataAsync(client, text));
        Assert.Equal("application/octet-stream", Str(plain, "detectedType"));
        Assert.All(new[] { "width", "height", "exif", "exifStatus" }, p => Assert.False(plain.TryGetProperty(p, out _), p));
        Assert.Equal("application/octet-stream", Str(Data(await MetadataAsync(client, html)), "detectedType"));
        var unreadable = await MetadataAsync(client, broken);
        Assert.True(unreadable.IsError is not true);
        Assert.Equal("unreadable", Str(Data(unreadable), "exifStatus"));
        Assert.False(Data(unreadable).TryGetProperty("exif", out _));
    }

    [Fact]
    public async Task Folders_old_Versions_and_nodes_outside_the_scope_are_refused()
    {
        await using var w = await McpContentWorld.StartAsync(fixture);
        var (node, v1) = await w.WriteAsync("a.txt", "uno"u8.ToArray());
        await w.WriteAsync("a.txt", "segundo"u8.ToArray());
        var (secret, _) = await w.WriteAsync("s.jpg", Jpeg("x", "y"), w.Private);
        await using var reader = await w.ClientAsync("read");
        await using var historian = await w.ClientAsync("read", "history");

        Assert.Equal("not_a_file", Str(Data(await MetadataAsync(reader, w.Docs)), "code"));
        Assert.Equal("node_action_denied", Str(Data(await MetadataAsync(reader, node, ("versionId", v1))), "code"));
        Assert.Equal(3, Data(await MetadataAsync(historian, node, ("versionId", v1))).GetProperty("size").GetInt64());
        var reads = w.Blobs.Reads;
        var outside = await MetadataAsync(reader, secret, ("includeLocation", true));
        var unknown = await MetadataAsync(reader, Guid.NewGuid());
        Assert.Equal("node_not_found", Str(Data(unknown), "code"));
        Assert.Equal(Data(unknown).ToString(), Data(outside).ToString());
        Assert.Equal(reads, w.Blobs.Reads);
    }

    private static ValueTask<CallToolResult> MetadataAsync(McpClient client, Guid node, params (string, object?)[] more) =>
        client.CallToolAsync("get_metadata", Args([("nodeId", node), .. more]));

    /// <summary>A 4000×3000 JPEG with EXIF: model, software, orientation 6, the date it was taken and GPS 40°30'N 3°30'W.</summary>
    private static byte[] Jpeg(string software, string model)
    {
        using var bitmap = new SkiaSharp.SKBitmap(4000, 3000);
        bitmap.Erase(SkiaSharp.SKColors.SteelBlue);
        using var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 50);
        byte[] app1 = [.. "Exif\0\0"u8, .. Tiff(software, model)];
        var length = app1.Length + 2;
        // The APP1 segment goes right after the start-of-image marker.
        return [0xFF, 0xD8, 0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. app1, .. data.ToArray().AsSpan(2)];
    }

    // Little-endian TIFF: IFD0, then the Exif and GPS sub-IFDs, then the values that do not fit in an entry.
    private static byte[] Tiff(string software, string model)
    {
        const int Ascii = 2, Short = 3, Long = 4, Rational = 5;
        var ifd0 = new List<(int Tag, int Type, byte[] Value)>
        {
            (0x0110, Ascii, Text(model)), (0x0112, Short, [6, 0]), (0x0131, Ascii, Text(software)), (0x8769, Long, new byte[4]), (0x8825, Long, new byte[4]),
        };
        var exif = new List<(int Tag, int Type, byte[] Value)> { (0x9003, Ascii, Text("2024:05:04 12:30:00")) };
        var gps = new List<(int Tag, int Type, byte[] Value)>
        {
            (1, Ascii, Text("N")), (2, Rational, Degrees(40, 30)), (3, Ascii, Text("W")), (4, Rational, Degrees(3, 30)),
        };
        static int Size(int entries) => 2 + (12 * entries) + 4;
        var exifAt = 8 + Size(ifd0.Count);
        var gpsAt = exifAt + Size(exif.Count);
        var valuesAt = gpsAt + Size(gps.Count);
        ifd0[3] = (0x8769, Long, BitConverter.GetBytes(exifAt));
        ifd0[4] = (0x8825, Long, BitConverter.GetBytes(gpsAt));

        var head = new List<byte> { (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0 };
        var values = new List<byte>();
        foreach (var ifd in new[] { ifd0, exif, gps })
        {
            head.AddRange(BitConverter.GetBytes((ushort)ifd.Count));
            foreach (var (tag, type, value) in ifd)
            {
                head.AddRange(BitConverter.GetBytes((ushort)tag));
                head.AddRange(BitConverter.GetBytes((ushort)type));
                head.AddRange(BitConverter.GetBytes(value.Length / type switch { Short => 2, Long => 4, Rational => 8, _ => 1 }));
                if (value.Length <= 4)
                {
                    head.AddRange(value);
                    head.AddRange(new byte[4 - value.Length]);
                }
                else
                {
                    head.AddRange(BitConverter.GetBytes(valuesAt + values.Count));
                    values.AddRange(value);
                }
            }

            head.AddRange(new byte[4]);
        }

        return [.. head, .. values];

        static byte[] Text(string value) => [.. Encoding.UTF8.GetBytes(value), 0];
        static byte[] Degrees(int degrees, int minutes) =>
            [.. new[] { degrees, 1, minutes, 1, 0, 1 }.SelectMany(BitConverter.GetBytes)];
    }
}
