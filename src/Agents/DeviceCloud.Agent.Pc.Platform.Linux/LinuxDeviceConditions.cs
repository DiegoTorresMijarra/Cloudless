using System.ComponentModel;
using System.Diagnostics;
using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary>Where the adapter reads power and network from; tests point these elsewhere.</summary>
public sealed class LinuxDeviceConditionsOptions
{
    public string PowerSupplyPath { get; init; } = "/sys/class/power_supply";

    /// <summary>Read for <c>PATH</c>, where <c>nmcli</c> is looked up.</summary>
    public Func<string, string?> Variable { get; init; } = Environment.GetEnvironmentVariable;

    public TimeSpan NmcliTimeout { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>Power and network conditions of Linux (agente-pc.md 2.4).</summary>
public sealed class LinuxDeviceConditions(LinuxDeviceConditionsOptions? options = null) : IDeviceConditions
{
    private readonly LinuxDeviceConditionsOptions _options = options ?? new();

    /// <summary>
    /// The metered mark of the only connection with a gateway. No <c>nmcli</c>, any failure or several such connections are
    /// <see cref="ConditionState.Unknown"/>.
    /// </summary>
    public async Task<ConditionState> IsOnUnmeteredNetworkAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var output = await NmcliAsync(["-t", "-f", "GENERAL.METERED,IP4.GATEWAY,IP6.GATEWAY", "dev", "show"], ct)
            .ConfigureAwait(false);
        return output is null ? ConditionState.Unknown : Metered(output);
    }

    public Task<ConditionState> IsOnExternalPowerAsync(CancellationToken ct) =>
        ct.IsCancellationRequested ? Task.FromCanceled<ConditionState>(ct) : Task.FromResult(Power());

    // One block of "FIELD:value" lines per device, separated by blank lines.
    private static ConditionState Metered(string output)
    {
        var connections = output.ReplaceLineEndings("\n")
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(block => block.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split(':', 2))
                .Where(field => field.Length == 2)
                .ToLookup(field => field[0], field => field[1].Trim()))
            .Where(device => device
                .Where(field => field.Key.EndsWith(".GATEWAY", StringComparison.Ordinal))
                .SelectMany(field => field)
                .Any(gateway => gateway is not ("" or "--")))
            .ToList();
        return connections.Count != 1 ? ConditionState.Unknown : connections[0]["GENERAL.METERED"].FirstOrDefault() switch
        {
            "yes" or "yes (guessed)" => ConditionState.NotMet,
            "no" or "no (guessed)" => ConditionState.Met,
            _ => ConditionState.Unknown,
        };
    }

    /// <summary>Null if there is no <c>nmcli</c>, it fails or it takes too long.</summary>
    private async Task<string?> NmcliAsync(string[] arguments, CancellationToken ct)
    {
        var program = (_options.Variable("PATH") ?? "")
            .Split(':')
            .Where(Path.IsPathFullyQualified)
            .Select(folder => Path.Combine(folder, "nmcli"))
            .FirstOrDefault(File.Exists);
        if (program is null)
            return null;

        var start = new ProcessStartInfo(program, arguments)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["LC_ALL"] = "C";

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_options.NmcliTimeout);
        Process? process = null;
        try
        {
            process = Process.Start(start)!;
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var error = process.StandardError.ReadToEndAsync(limit.Token);
            await Task.WhenAll(output, error, process.WaitForExitAsync(limit.Token)).ConfigureAwait(false);
            return process.ExitCode == 0 ? await output.ConfigureAwait(false) : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception e) when (e is Win32Exception or IOException)
        {
            return null;
        }
        finally
        {
            if (process is { HasExited: false })
                process.Kill(entireProcessTree: true);
            process?.Dispose();
        }
    }

    // Plugged in: a charger is online, or there is no system battery to run on (a desktop).
    private ConditionState Power()
    {
        bool charger = false, unreadable = false;
        var batteries = new List<string?>();
        try
        {
            foreach (var supply in Directory.GetFileSystemEntries(_options.PowerSupplyPath))
            {
                // Peripherals (mouse, keyboard, phone) report their own battery.
                if (Value(supply, "scope") == "Device")
                    continue;
                switch (Value(supply, "type"))
                {
                    case null:
                        unreadable = true;
                        break;
                    case "Battery" or "UPS":
                        batteries.Add(Value(supply, "status"));
                        break;
                    default:
                        charger = true;
                        var online = Value(supply, "online");
                        if (online is "1" or "2")
                            return ConditionState.Met;
                        unreadable |= online != "0";
                        break;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ConditionState.Unknown;
        }

        if (unreadable)
            return ConditionState.Unknown;
        if (batteries.Count == 0)
            return ConditionState.Met;
        if (charger || batteries.Contains("Discharging"))
            return ConditionState.NotMet;
        return batteries.TrueForAll(status => status is "Charging" or "Full") ? ConditionState.Met : ConditionState.Unknown;
    }

    private static string? Value(string supply, string name)
    {
        try
        {
            return File.ReadAllText(Path.Combine(supply, name)).Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
