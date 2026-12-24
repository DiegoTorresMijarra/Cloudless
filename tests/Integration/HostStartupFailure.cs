using System.Collections.Concurrent;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace DeviceCloud.Integration.Tests;

/// <summary>
/// Why the Host did not start. When StartAsync fails under WebApplicationFactory the entry point disposes the host while
/// the factory is still starting it, so CreateClient sometimes throws only ObjectDisposedException. The host logs the
/// real exception before that, so both are returned.
/// </summary>
internal static class HostStartupFailure
{
    /// <summary>Asserts that the Host does not start; returns the thrown and the host-logged exceptions with their inner ones.</summary>
    public static async Task<IReadOnlyList<Exception>> OfAsync(WebApplicationFactory<Program> factory)
    {
        using var logs = new HostLog();
        await using var observed = factory.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));

        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => Task.Run(() => observed.CreateClient()));

        return [.. logs.Failures.Prepend(thrown).SelectMany(Chain)];
    }

    private static IEnumerable<Exception> Chain(Exception? e)
    {
        for (; e is not null; e = e.InnerException) yield return e;
    }

    /// <summary>Keeps only the exceptions of the generic host itself, so an unrelated log line cannot satisfy a test.</summary>
    private sealed class HostLog : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<Exception> Failures { get; } = new();

        public ILogger CreateLogger(string categoryName) =>
            categoryName == "Microsoft.Extensions.Hosting.Internal.Host" ? this : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null)
                Failures.Enqueue(exception);
        }

        public void Dispose() { }
    }
}
