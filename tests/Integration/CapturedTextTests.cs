using Xunit;

namespace DeviceCloud.Integration.Tests;

/// <summary>Regression of a flake of <c>ContentTicketRedactionTests</c>: the console capture was read while the Host was still logging.</summary>
public sealed class CapturedTextTests
{
    [Fact]
    public async Task It_can_be_read_while_other_threads_write()
    {
        var captured = new CapturedText();
        using var stop = new CancellationTokenSource();
        var line = new string('x', 500);
        var writers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 5_000 && !stop.IsCancellationRequested; i++) captured.WriteLine(line);
        })).ToList();

        var failure = Record.Exception(() =>
        {
            while (!writers.TrueForAll(w => w.IsCompleted)) _ = captured.ToString().Length;
        });
        await stop.CancelAsync();
        await Task.WhenAll(writers);

        Assert.Null(failure);
    }
}
