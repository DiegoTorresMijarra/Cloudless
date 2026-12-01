using DeviceCloud.Adapters.Identity.OpenIddict.Certificates;
using DeviceCloud.Host.Audit;
using DeviceCloud.Host.CommandLine;
using DeviceCloud.Host.Identity;
using DeviceCloud.Host.Network;
using DeviceCloud.Host.Observability;

// Command-line mode (issue 0040): `dotnet DeviceCloud.Host.dll identity recover --user <nombre>` runs one command and exits;
// the server below never starts.
if (HostCommandLine.IsCommand(args))
    return await HostCommandLine.RunAsync(args);

var builder = WebApplication.CreateBuilder(args);
builder.AddDeviceCloudObservability();
try
{
    builder.AddIdentityModule();
}
catch (DataProtectionCertificateException e)
{
    // ADR-0046: without a usable installation certificate the Host does not start, in any environment. The message
    // carries certificate_missing or certificate_invalid and the path; nothing has been written to the ring yet.
    Console.Error.WriteLine($"Device Cloud cannot start: {e.Message}");
    return 1;
}

builder.AddAuditModule();

var app = builder.Build();
app.UseDeviceCloudForwardedHeaders(); // first: everything after sees the real client address
app.UseRouting(); // explicit, so routing runs after the forwarded scheme/address are applied
app.UseDeviceCloudObservability();
app.MapIdentityApi();

app.Run();
return 0;

/// <summary>Exposed so integration tests can use WebApplicationFactory.</summary>
public partial class Program;
