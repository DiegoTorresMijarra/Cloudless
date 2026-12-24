namespace DeviceCloud.Agent.Pc.Core.Logging;

public enum LogSeverity
{
    Debug,
    Information,
    Warning,
    Error,
}

/// <param name="Source">Who said it: the category of the logger.</param>
public sealed record LogEntry(DateTimeOffset At, LogSeverity Severity, string Source, string Text);

/// <summary>
/// The sink of the agent's log (agente-pc.md 15): every entry is cleaned, queued without ever blocking the caller and
/// written by a background thread. An output that fails or hangs only loses entries, which are counted and reported.
/// </summary>
public sealed class LogQueue : IDisposable
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StopBudget = TimeSpan.FromSeconds(2);

    private readonly Action<LogEntry> _output;
    private readonly TimeProvider _time;
    private readonly int _capacity;
    private readonly object _gate = new();
    private readonly LinkedList<LogEntry> _pending = new();
    private Thread? _writer;
    private long _lost;
    private DateTimeOffset _retryAt;
    private bool _writing;
    private bool _stopping;

    public LogQueue(Action<LogEntry> output, TimeProvider time, int capacity = 1000)
    {
        _output = output;
        _time = time;
        _capacity = capacity;
    }

    public void Write(LogSeverity severity, string source, string text)
    {
        var entry = new LogEntry(_time.GetUtcNow(), severity, source, LogText.Clean(text));
        lock (_gate)
        {
            if (_stopping || (_pending.Count >= _capacity && !MakeRoomFor(entry)))
                return;

            _pending.AddLast(entry);
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Starts delivering; until then entries only wait in the queue.</summary>
    public void Open()
    {
        lock (_gate)
        {
            if (_writer is not null || _stopping)
                return;

            _writer = new Thread(Run) { IsBackground = true, Name = "agent-log" };
            _writer.Start();
        }
    }

    /// <summary>True once everything queued was handed to the output, within <paramref name="timeout"/>.</summary>
    public bool Flush(TimeSpan timeout)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        lock (_gate)
        {
            while (_writing || _pending.Count > 0 || NoteDue())
            {
                var left = timeout - waited.Elapsed;
                if (left <= TimeSpan.Zero)
                    return false;
                Monitor.Wait(_gate, left);
            }

            return true;
        }
    }

    /// <summary>Delivers what is left, for a bounded time.</summary>
    public void Dispose()
    {
        if (_writer is not null)
            Flush(StopBudget);

        lock (_gate)
        {
            _stopping = true;
            Monitor.PulseAll(_gate);
        }

        _writer?.Join(TimeSpan.FromMilliseconds(100));
    }

    // Under the gate. Below Warning the newcomer is dropped; from Warning on it takes the place of an older lesser one.
    private bool MakeRoomFor(LogEntry entry)
    {
        _lost++;
        if (entry.Severity < LogSeverity.Warning)
            return false;

        for (var node = _pending.First; node is not null; node = node.Next)
        {
            if (node.Value.Severity >= LogSeverity.Warning)
                continue;

            _pending.Remove(node);
            return true;
        }

        return false;
    }

    private bool NoteDue() => _lost > 0 && _time.GetUtcNow() >= _retryAt;

    private void Run()
    {
        while (true)
        {
            LogEntry? entry = null;
            long lost = 0;
            lock (_gate)
            {
                while (!_stopping && _pending.Count == 0 && !NoteDue())
                    Monitor.Wait(_gate);
                if (_stopping)
                    return;

                // While the output is failing nothing is tried: the entry counts as lost.
                if (_time.GetUtcNow() >= _retryAt)
                {
                    (lost, _lost) = (_lost, 0);
                    entry = _pending.First?.Value;
                }
                else
                {
                    _lost++;
                }

                if (_pending.Count > 0)
                    _pending.RemoveFirst();
                _writing = true;
            }

            Deliver(lost, entry);
            lock (_gate)
            {
                _writing = false;
                Monitor.PulseAll(_gate);
            }
        }
    }

    private void Deliver(long lost, LogEntry? entry)
    {
        try
        {
            if (lost > 0)
            {
                _output(new LogEntry(_time.GetUtcNow(), LogSeverity.Warning, "log", $"Se descartaron {lost} mensajes del log."));
                lost = 0;
            }

            if (entry is not null)
                _output(entry);
        }
        catch (Exception)
        {
            // Whatever the output throws: the log never takes the agent down.
            lock (_gate)
            {
                _lost += lost + (entry is null ? 0 : 1);
                _retryAt = _time.GetUtcNow() + RetryAfter;
            }
        }
    }
}
