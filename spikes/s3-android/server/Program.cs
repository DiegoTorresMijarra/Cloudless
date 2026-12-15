// Skeleton (red): tus, hash verification and real /verify are implemented in the next commit.
var app = WebApplication.CreateBuilder(args).Build();
app.MapGet("/health", () => "ok");
app.MapPost("/reset", () => Results.NoContent());
app.MapGet("/stats", () => new { patchRequests = 0, bytesReceived = 0, completed = 0, rejected = 0, hashMilliseconds = 0 });
app.MapPost("/verify", () => new { expected = 0, ok = 0, different = 0, missing = 0, extra = 0, differentPaths = Array.Empty<string>() });
app.Run();
