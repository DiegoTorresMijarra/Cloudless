using DeviceCloud.Agent.Pc.Core.Logging;

namespace DeviceCloud.Agent.Pc;

/// <summary>
/// The only logger of the agent: whatever the host or the core says goes to the sinks, which clean it
/// (agente-pc.md 15). The sinks belong to whoever created them.
/// </summary>
public sealed class AgentLoggerProvider(params LogQueue[] sinks) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, sinks);

    public void Dispose()
    {
    }

    private sealed class Logger(string category, LogQueue[] sinks) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;

            var text = exception is null ? formatter(state, exception) : $"{formatter(state, exception)}\n{exception}";
            var severity = logLevel switch
            {
                LogLevel.Trace or LogLevel.Debug => LogSeverity.Debug,
                LogLevel.Information => LogSeverity.Information,
                LogLevel.Warning => LogSeverity.Warning,
                _ => LogSeverity.Error,
            };
            foreach (var sink in sinks)
                sink.Write(severity, category, text);
        }
    }
}
