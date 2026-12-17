using System.Text;

namespace DeviceCloud.Upload;

internal static class TusMetadataParser
{
    /// <summary>Parses the raw <c>Upload-Metadata</c> header: <c>key base64(value)</c> pairs separated by commas.</summary>
    public static Dictionary<string, string> Parse(string? raw)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(raw)) return result;
        foreach (var pair in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var space = pair.IndexOf(' ');
            var key = space < 0 ? pair : pair[..space];
            var encoded = space < 0 ? "" : pair[(space + 1)..].Trim();
            try { result[key] = Encoding.UTF8.GetString(Convert.FromBase64String(encoded)); }
            catch (FormatException) { result[key] = ""; }
        }
        return result;
    }
}
