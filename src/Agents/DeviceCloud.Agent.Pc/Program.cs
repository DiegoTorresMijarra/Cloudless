using DeviceCloud.Agent.Pc;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "DeviceCloud Agent");
builder.Services.AddSystemd();
builder.Services.AddHostedService<AgentWorker>();

await builder.Build().RunAsync();
