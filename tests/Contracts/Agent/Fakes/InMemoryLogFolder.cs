using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Fakes;

public sealed class InMemoryLogFolder : ILogFolder
{
    private readonly Dictionary<string, List<byte>> _files = new(StringComparer.Ordinal);
    private readonly HashSet<string> _links = new(StringComparer.Ordinal);

    /// <summary>Every write and creation fails, as on a full disk.</summary>
    public bool Full { get; set; }

    /// <summary>Runs before each append, to block it.</summary>
    public Action? Appending { get; set; }

    public IReadOnlyList<LogFile> List()
    {
        lock (_files)
            return [.. _files.Where(f => !_links.Contains(f.Key)).Select(f => new LogFile(f.Key, f.Value.Count))];
    }

    public void Append(string name, ReadOnlySpan<byte> content)
    {
        Appending?.Invoke();
        lock (_files)
        {
            if (Full)
                throw new IOException("No space left on device.");
            if (_links.Contains(name))
                throw new IOException($"A link is in the way: {name}");
            if (!_files.TryGetValue(name, out var file))
                _files[name] = file = [];
            file.AddRange(content);
        }
    }

    public void Delete(string name)
    {
        lock (_files)
        {
            _files.Remove(name);
            _links.Remove(name);
        }
    }

    public string? Read(string name)
    {
        lock (_files)
            return _files.TryGetValue(name, out var file) && !_links.Contains(name) ? System.Text.Encoding.UTF8.GetString([.. file]) : null;
    }

    public void Clear()
    {
        lock (_files)
        {
            _files.Clear();
            _links.Clear();
        }
    }

    public void PlantLink(string name)
    {
        lock (_files)
            _links.Add(name);
    }
}
