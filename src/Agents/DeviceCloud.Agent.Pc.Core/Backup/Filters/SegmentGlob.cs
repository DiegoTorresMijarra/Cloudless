namespace DeviceCloud.Agent.Pc.Core.Backup.Filters;

/// <summary>
/// The comparison of the patterns the library cannot express, those with '?' (agente-pc.md 4.3). '*' and '**' mean the
/// same as in the library, so a pattern reads alike whichever of the two compares it.
/// </summary>
public sealed class SegmentGlob
{
    private const string AnyDepth = "**";

    private readonly string[] _segments;
    private readonly bool _ignoreCase;

    private SegmentGlob(string[] segments, bool ignoreCase)
    {
        _segments = segments;
        _ignoreCase = ignoreCase;
    }

    public static SegmentGlob Parse(string pattern, bool ignoreCase)
    {
        var parts = pattern.Split('/');
        var segments = new List<string>();
        for (var i = 0; i < parts.Length; i++)
        {
            var segment = parts[i];
            if (segments.Count == 0 && segment is "" or ".")
                continue;

            // An empty segment in the middle stands for any one, and at the end for the slash handled below.
            if (segment.Length == 0)
            {
                if (i < parts.Length - 1)
                    segments.Add("*");
            }
            else if (segment == "*.*")
            {
                segments.Add("*");
            }
            else if (segment.Length > 2 && segment.StartsWith(AnyDepth, StringComparison.Ordinal))
            {
                segments.Add(AnyDepth);
                segments.Add(segment[1..]);
            }
            else
            {
                segments.Add(segment);
            }
        }

        // "a/" is the content of a: at least one segment below it.
        if (pattern.EndsWith('/'))
            segments.Add(AnyDepth);
        return new SegmentGlob([.. segments], ignoreCase);
    }

    public bool IsMatch(string relativePath)
    {
        var path = relativePath.Split('/');
        // reached[i]: the pattern read so far can cover exactly the first i segments of the path.
        var reached = new bool[path.Length + 1];
        reached[0] = true;
        for (var p = 0; p < _segments.Length; p++)
        {
            var next = new bool[path.Length + 1];
            if (_segments[p] == AnyDepth)
            {
                // At the end it stands for one segment or more; elsewhere also for none.
                var least = p == _segments.Length - 1 && p > 0 ? 1 : 0;
                var open = false;
                for (var i = 0; i <= path.Length; i++)
                {
                    open |= i >= least && reached[i - least];
                    next[i] = open;
                }
            }
            else
            {
                for (var i = 0; i < path.Length; i++)
                    next[i + 1] = reached[i] && SegmentMatches(_segments[p], path[i]);
            }

            reached = next;
        }

        return reached[path.Length];
    }

    private bool SegmentMatches(string pattern, string name)
    {
        int p = 0, n = 0, star = -1, resume = 0;
        while (n < name.Length)
        {
            if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                resume = n;
            }
            else if (p < pattern.Length && (pattern[p] == '?' || Same(pattern[p], name[n])))
            {
                p++;
                n++;
            }
            else if (star >= 0)
            {
                p = star + 1;
                n = ++resume;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
            p++;
        return p == pattern.Length;
    }

    private bool Same(char a, char b) => a == b || (_ignoreCase && char.ToUpperInvariant(a) == char.ToUpperInvariant(b));
}
