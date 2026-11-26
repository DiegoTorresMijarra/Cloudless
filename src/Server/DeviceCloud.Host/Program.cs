using DeviceCloud.Host.Audit;
using DeviceCloud.Host.Identity;
using DeviceCloud.Host.Network;
using DeviceCloud.Host.Observability;

var builder = WebApplication.CreateBuilder(args);
builder.AddDeviceCloudObservability();
builder.AddIdentityModule();
builder.AddAuditModule();

var app = builder.Build();
app.UseDeviceCloudForwardedHeaders(); // first: everything after sees the real client address
app.UseRouting(); // explicit, so routing runs after the forwarded scheme/address are applied
app.UseDeviceCloudObservability();
app.MapIdentityApi();

app.Run();

/// <summary>Exposed so integration tests can use WebApplicationFactory.</summary>
public partial class Program;
