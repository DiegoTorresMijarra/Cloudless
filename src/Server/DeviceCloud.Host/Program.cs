using DeviceCloud.Host.Observability;

var builder = WebApplication.CreateBuilder(args);
builder.AddDeviceCloudObservability();

var app = builder.Build();
app.UseDeviceCloudObservability();

app.Run();

/// <summary>Exposed so integration tests can use WebApplicationFactory.</summary>
public partial class Program;
