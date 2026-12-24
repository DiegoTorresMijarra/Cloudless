namespace DeviceCloud.Agent.Pc.Core.Platform;

public readonly record struct LogFile(string Name, long Size);

/// <summary>
/// The folder of the log files of the agent (agente-pc.md 15). It is private to its user, never follows links, and reports every failure
/// by throwing: whoever writes the log decides what to do with it.
/// </summary>
public interface ILogFolder
{
    /// <summary>The regular files directly in the folder; empty when it does not exist.</summary>
    IReadOnlyList<LogFile> List();

    /// <summary>Appends to a file, creating the folder and the file, private from the start, when missing.</summary>
    void Append(string name, ReadOnlySpan<byte> content);

    /// <summary>Removes a file; a missing one is not an error.</summary>
    void Delete(string name);
}
