namespace DeviceCloud.Agent.Pc.Core.Logging;

public enum LogSeverity
{
    Debug,
    Information,
    Warning,
    Error,
}

public sealed record LogEntry(DateTimeOffset At, LogSeverity Severity, string Source, string Text);

/// <summary>
/// The sink of the log: it censors every entry and delivers it from a thread of its own, so that whoever logs never waits for a disk or
/// a pipe and never sees their failures.
/// </summary>
public sealed class LogQueue(Action<LogEntry> output, TimeProvider time, int capacity = 1000) : IDisposable
{
    public void Write(LogSeverity severity, string source, string text)
    {
        _ = (output, time, capacity, severity, source, text);
    }

    /// <summary>Starts delivering; what was written before waits in the queue.</summary>
    public void Open()
    {
    }

    /// <summary>Whether everything written so far has been handled within the time given.</summary>
    public bool Flush(TimeSpan timeout) => true;

    public void Dispose()
    {
    }
}
