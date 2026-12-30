using DeviceCloud.Api.Backup;
using DeviceCloud.Api.Settings;
using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Adapters.Identity.OpenIddict.Certificates;
using DeviceCloud.Host.Audit;
using DeviceCloud.Host.CommandLine;
using DeviceCloud.Host.Identity;
using DeviceCloud.Host.Mcp;
using DeviceCloud.Host.Network;
using DeviceCloud.Host.Observability;
using DeviceCloud.Host.Pwa;
using DeviceCloud.Host.Settings;
using DeviceCloud.Settings.Application;
using DeviceCloud.Host.Approvals;
using DeviceCloud.Host.Backup;
using DeviceCloud.Host.Ingest;
using DeviceCloud.Host.Storage;
using DeviceCloud.Upload;

// Command-line mode (issue 0040): `dotnet DeviceCloud.Host.dll identity recover --user <nombre>` runs one command and exits;
// the server below never starts.
if (HostCommandLine.IsCommand(args))
    return await HostCommandLine.RunAsync(args);

var builder = WebApplication.CreateBuilder(args);
builder.AddDeviceCloudObservability();
builder.Services.AddCors();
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
builder.AddClientGrantMigration();
builder.AddSettingsModule();
builder.AddStorageModule();
builder.AddBackupModule();
builder.AddApprovalsModule();
builder.AddIngestModule();
builder.AddBlobStore();
builder.AddAuthorizationModule();
builder.AddDeviceCloudMcp();

try
{
    AppCorsSettings.Read(builder.Configuration); // issue 0223: an invalid origin is reported like the other settings
}
catch (InvalidOperationException e)
{
    Console.Error.WriteLine($"Device Cloud cannot start: {e.Message}");
    return 1;
}

var app = builder.Build();
app.UseDeviceCloudForwardedHeaders(); // first: everything after sees the real client address
app.UseRouting(); // explicit, so routing runs after the forwarded scheme/address are applied
app.UseDeviceCloudObservability();
app.UseDeviceCloudCors(); // before authentication, rate limits and tus: preflights pass through none, errors stay readable
app.UseStorageBusyMapping();
app.UseDeviceCloudMcp(); // before authentication: a disabled /mcp is a 404 for anyone
// After routing (a matched endpoint never falls back to the SPA) and before authentication (the PWA files are public).
app.UseDeviceCloudPwa();
app.MapIdentityApi();
app.UseBackupProtocolVersion(); // after authentication (installed by MapIdentityApi): it looks at the Session kind
app.UseBackupRequestLimits(); // after the version filter (a 426 consumes no quota) and before tus
app.UseTusUploads(); // after the version filter: the Device Session is checked and /uploads is served by tusdotnet
app.MapStorageApi();
app.MapBackupApi();
app.MapUploadsApi();
app.MapAuthorizationApi();
app.MapSettingsApi();
app.MapApprovalsApi();
app.MapDeviceCloudMcp();

try
{
    app.Run();
}
catch (DataProtectionKeyRingException e)
{
    // ADR-0046 point 5 (issue 0448): the ring cannot be opened with the mounted certificates. The check runs before any
    // hosted service, so nothing has been written: no key was created and the OpenIddict keys were not regenerated.
    Console.Error.WriteLine($"Device Cloud cannot start: {e.Message}");
    return 1;
}
catch (SettingsStartupException e)
{
    // Issue 0136: the configuration of a business setting cannot be used. The message names the keys.
    Console.Error.WriteLine($"Device Cloud cannot start: {e.Message}");
    return 1;
}
catch (BlobStoreRootException e)
{
    // Issue 0046: the Blob directory cannot be used (not a directory, not writable). The message names the path.
    Console.Error.WriteLine($"Device Cloud cannot start: {e.Message}");
    return 1;
}
return 0;

/// <summary>Exposed so integration tests can use WebApplicationFactory.</summary>
public partial class Program;
