using DeviceCloud.Agent.Pc;
using DeviceCloud.Agent.Pc.Core.Logging;
using DeviceCloud.Contract.Tests.Agent.Fakes;
using Microsoft.Extensions.Logging;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

/// <summary>Issue 0219: rotated log files and their sink.</summary>
public sealed class AgentLogTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private readonly InMemoryLogFolder _folder = new();
    private readonly Clock _clock = new();

    private static LogEntry Entry(DateTimeOffset at, string text) => new(at, LogSeverity.Information, "test", text);

    private string[] Names() => [.. _folder.List().Select(f => f.Name).Order(StringComparer.Ordinal)];

    [Fact]
    public void A_full_file_opens_another_and_there_are_never_more_than_seven()
    {
        var log = new RotatingLog(_folder, maxFileBytes: 100);

        for (var i = 0; i < 30; i++)
        {
            log.Write(Entry(_clock.GetUtcNow(), $"line {i:00} {new string('x', 40)}"));
            Assert.InRange(_folder.List().Count, 1, RotatingLog.MaxFiles);
            Assert.All(_folder.List(), file => Assert.InRange(file.Size, 1, 100));
        }

        Assert.Equal(RotatingLog.MaxFiles, _folder.List().Count);
        Assert.Contains("agent-20260301.29.log", Names());
        Assert.Contains("line 29", _folder.Read("agent-20260301.29.log"), StringComparison.Ordinal);
        Assert.DoesNotContain("agent-20260301.log", Names());
    }

    [Fact]
    public void Each_day_has_its_file_and_the_oldest_day_goes_first()
    {
        var log = new RotatingLog(_folder);

        for (var day = 0; day < 9; day++)
            log.Write(Entry(_clock.GetUtcNow().AddDays(day), "hello"));

        Assert.Equal(
            ["agent-20260303.log", "agent-20260304.log", "agent-20260305.log", "agent-20260306.log", "agent-20260307.log",
             "agent-20260308.log", "agent-20260309.log"],
            Names());
        Assert.Equal("2026-03-03T12:00:00.000Z INF test: hello\n", _folder.Read("agent-20260303.log"));
    }

    [Fact]
    public void Only_files_with_the_exact_names_of_the_log_are_deleted()
    {
        string[] others = ["agent-2026030.log", "agent-20260101.log.bak", "Agent-20260101.log", "notes.txt", "agent-20260101.x.log"];
        foreach (var name in others)
            _folder.Append(name, "keep"u8);
        var log = new RotatingLog(_folder);

        for (var day = 0; day < 9; day++)
            log.Write(Entry(_clock.GetUtcNow().AddDays(day), "hello"));

        Assert.All(others, name => Assert.Equal("keep", _folder.Read(name)));
        Assert.Equal(others.Length + RotatingLog.MaxFiles, _folder.List().Count);
    }

    [Fact]
    public void Nothing_is_delivered_until_the_sink_is_opened()
    {
        var delivered = new List<string>();
        using var queue = new LogQueue(e => Add(delivered, e.Text), _clock);

        queue.Write(LogSeverity.Information, "test", "early");
        Assert.False(queue.Flush(TimeSpan.FromMilliseconds(100)));
        Assert.Empty(delivered);
        queue.Open();

        Assert.True(queue.Flush(Patience));
        Assert.Equal(["early"], delivered);
    }

    [Fact]
    public void The_sink_removes_secrets_and_a_line_break_cannot_forge_an_entry()
    {
        var delivered = new List<string>();
        using var queue = new LogQueue(e => Add(delivered, e.Text), _clock);
        queue.Open();

        queue.Write(LogSeverity.Information, "test",
            "file «a\r\n2026-03-01T12:00:00.000Z ERR agent: forged\u2028more\u001b[2J» link_code=ABCD-1234");

        Assert.True(queue.Flush(Patience));
        var text = Assert.Single(delivered);
        Assert.DoesNotContain("ABCD-1234", text, StringComparison.Ordinal);
        Assert.All(text.Split('\n').Skip(1), line => Assert.StartsWith("    ", line, StringComparison.Ordinal));
        Assert.DoesNotContain(text, c => c != '\n' && (char.IsControl(c) || c is '\u2028' or '\u2029'));
        Assert.Contains("forged", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_huge_entry_is_cut()
    {
        var delivered = new List<string>();
        using var queue = new LogQueue(e => Add(delivered, e.Text), _clock);
        queue.Open();

        queue.Write(LogSeverity.Information, "test", new string('x', 1_000_000));

        Assert.True(queue.Flush(Patience));
        Assert.InRange(Assert.Single(delivered).Length, 1000, 20_000);
    }

    [Fact]
    public void A_full_queue_drops_what_is_below_warning_and_says_how_many()
    {
        var delivered = new List<LogEntry>();
        using var queue = new LogQueue(e => Add(delivered, e), _clock, capacity: 3);

        for (var i = 0; i < 5; i++)
            queue.Write(LogSeverity.Information, "test", $"info {i}");
        queue.Write(LogSeverity.Error, "test", "boom");
        queue.Open();

        Assert.True(queue.Flush(Patience));
        Assert.Equal(["info 1", "info 2", "boom"], delivered.Where(e => e.Source == "test").Select(e => e.Text));
        var note = Assert.Single(delivered, e => e.Source != "test");
        Assert.Equal(LogSeverity.Warning, note.Severity);
        Assert.Contains("3", note.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_full_disk_never_reaches_the_caller_and_writing_resumes_when_there_is_space()
    {
        var log = new RotatingLog(_folder);
        using var queue = new LogQueue(log.Write, _clock);
        queue.Open();
        _folder.Full = true;

        queue.Write(LogSeverity.Information, "test", "lost 1");
        queue.Write(LogSeverity.Error, "test", "lost 2");
        Assert.True(queue.Flush(Patience));
        _folder.Full = false;
        _clock.Advance(TimeSpan.FromMinutes(1));
        queue.Write(LogSeverity.Information, "test", "back");

        Assert.True(queue.Flush(Patience));
        var text = _folder.Read("agent-20260301.log")!;
        Assert.Contains("back", text, StringComparison.Ordinal);
        Assert.DoesNotContain("lost 1", text, StringComparison.Ordinal);
        Assert.Contains("2 mensajes", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_disk_that_hangs_blocks_neither_the_caller_nor_the_stop()
    {
        using var release = new ManualResetEventSlim();
        _folder.Appending = () => release.Wait(Patience * 3);
        var queue = new LogQueue(new RotatingLog(_folder).Write, _clock);
        queue.Open();
        var started = System.Diagnostics.Stopwatch.StartNew();

        for (var i = 0; i < 10_000; i++)
            queue.Write(LogSeverity.Error, "test", "x");
        Assert.False(queue.Flush(TimeSpan.FromMilliseconds(50)));
        queue.Dispose();

        Assert.True(started.Elapsed < Patience, $"{started.Elapsed}");
        release.Set();
    }

    [Fact]
    public void Messages_and_exceptions_of_the_logger_reach_every_sink_censored()
    {
        var first = new List<LogEntry>();
        var second = new List<LogEntry>();
        using var console = new LogQueue(e => Add(first, e), _clock);
        using var files = new LogQueue(e => Add(second, e), _clock);
        console.Open();
        files.Open();
        using var provider = new AgentLoggerProvider(console, files);
        var logger = provider.CreateLogger("DeviceCloud.Agent");

        logger.LogWarning(new InvalidOperationException("Upload-Metadata: sha256 c2VjcmV0"), "refresh_token={Token}", "s3cr3t");

        Assert.True(console.Flush(Patience) && files.Flush(Patience));
        foreach (var entry in (LogEntry[])[Assert.Single(first), Assert.Single(second)])
        {
            Assert.Equal((LogSeverity.Warning, "DeviceCloud.Agent"), (entry.Severity, entry.Source));
            Assert.Contains("InvalidOperationException", entry.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("s3cr3t", entry.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("c2VjcmV0", entry.Text, StringComparison.Ordinal);
        }
    }

    private static void Add<T>(List<T> list, T item)
    {
        lock (list)
            list.Add(item);
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
