using System.Text;

namespace DeviceCloud.Agent.Pc.Cli;

internal static class SecretInput
{
    /// <summary>Without echo at a terminal; a plain line when the input is redirected (installers).</summary>
    public static async Task<string?> ReadAsync(CancellationToken ct)
    {
        if (Console.IsInputRedirected)
            return await Console.In.ReadLineAsync(ct);

        // Keys are intercepted one at a time: the terminal is never left with its echo off.
        var typed = new StringBuilder();
        while (true)
        {
            while (!Console.KeyAvailable)
                await Task.Delay(50, ct);
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
                return typed.ToString();
            if (key.Key == ConsoleKey.Backspace)
                typed.Length = Math.Max(0, typed.Length - 1);
            else if (!char.IsControl(key.KeyChar))
                typed.Append(key.KeyChar);
        }
    }
}
