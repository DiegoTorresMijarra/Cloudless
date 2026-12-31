using Microsoft.AspNetCore.HttpOverrides;
using S2.McpServer;
using S2.McpServer.Mcp;
using S2.McpServer.OAuth;

var builder = WebApplication.CreateBuilder(args);
var settings = SpikeSettings.From(builder.Configuration);
ClientObservation.Quieten(builder.Logging);
builder.Services.AddSingleton(settings);
builder.Services.AddSpikeAuthorizationServer(settings);
builder.Services.AddSpikeResourceServer(settings);
builder.Services.AddSpikeMcp();

var app = builder.Build();
await app.Services.CreateSpikeDatabaseAsync();

// Behind a local HTTPS tunnel or reverse proxy (needed to try real clients).
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost,
});
app.UseClientObservation();
app.UseAuthentication();
app.UseAuthorization();
app.MapAuthorizationServerEndpoints();
app.MapClientRegistrationEndpoint();
app.MapSpikeApprovalEndpoints();
app.MapMcp("/mcp").RequireAuthorization(ResourceServerSetup.McpPolicy);

if (settings.PasswordWasGenerated)
{
    app.Logger.LogWarning("Generated consent password for this run: {Password}", settings.ConsentPassword);
}

await app.RunAsync();

public partial class Program;
