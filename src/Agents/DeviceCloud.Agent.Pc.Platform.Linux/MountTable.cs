using System.Globalization;
using System.Text;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary>A line of <c>/proc/self/mountinfo</c>.</summary>
/// <param name="Options">The options of the superblock, which for btrfs name the subvolume.</param>
internal sealed record Mount(
    ulong Id, (uint Major, uint Minor) Device, string Point, string Type, string Source, string Options);

/// <summary>The mounts of the process at one moment.</summary>
internal sealed class MountTable
{
    private readonly List<Mount> _mounts;
    private readonly HashSet<string> _points;

    private MountTable(List<Mount> mounts)
    {
        _mounts = mounts;
        _points = mounts.Select(m => m.Point).ToHashSet(StringComparer.Ordinal);
    }

    public static MountTable Read(string path)
    {
        var mounts = new List<Mount>();
        foreach (var line in File.ReadAllLines(path))
        {
            var fields = line.Split(' ');
            var separator = Array.IndexOf(fields, "-");
            if (separator < 6 || fields.Length < separator + 3)
                continue;
            var device = fields[2].Split(':');
            mounts.Add(new Mount(
                ulong.Parse(fields[0], CultureInfo.InvariantCulture),
                (uint.Parse(device[0], CultureInfo.InvariantCulture), uint.Parse(device[1], CultureInfo.InvariantCulture)),
                Unescape(fields[4]),
                fields[separator + 1],
                Unescape(fields[separator + 2]),
                fields.Length > separator + 3 ? fields[separator + 3] : ""));
        }

        return new MountTable(mounts);
    }

    public bool IsMountPoint(string canonicalPath) => _points.Contains(canonicalPath);

    /// <summary>The mount that holds the path: the one the kernel names, or else the deepest, latest mount above it.</summary>
    public Mount Holding(string canonicalPath, ulong mountId) =>
        _mounts.Find(m => m.Id == mountId && Contains(m.Point, canonicalPath))
        ?? _mounts.Where(m => Contains(m.Point, canonicalPath)).OrderBy(m => m.Point.Length).LastOrDefault()
        ?? throw new IOException($"No mount holds the path: {canonicalPath}");

    /// <summary>mountinfo and fstab write space, tab, newline and backslash as three octal digits.</summary>
    public static string Unescape(string field)
    {
        if (!field.Contains('\\', StringComparison.Ordinal))
            return field;

        var text = new StringBuilder(field.Length);
        for (var i = 0; i < field.Length; i++)
        {
            if (field[i] == '\\' && i + 3 < field.Length && field.AsSpan(i + 1, 3).IndexOfAnyExceptInRange('0', '7') < 0)
            {
                text.Append((char)Convert.ToInt32(field.Substring(i + 1, 3), 8));
                i += 3;
            }
            else
            {
                text.Append(field[i]);
            }
        }

        return text.ToString();
    }

    private static bool Contains(string point, string path) =>
        point == "/" || path == point || path.StartsWith(point + "/", StringComparison.Ordinal);
}
