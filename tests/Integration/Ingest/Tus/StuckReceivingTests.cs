using System.Net;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Tests.Tus;
using Xunit;

namespace DeviceCloud.Integration.Tests.Ingest.Tus;

/// <summary>
/// An upload whose last PATCH wrote the whole file to the staging but could not record it (database error or a crash between the two) must not stay
/// in Receiving until it expires: HEAD and <c>POST /api/uploads/{id}/finalize</c> register the progress the staging proves and go on.
/// </summary>
public sealed class StuckReceivingTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const long Size = 4096;

    private static async Task<(TusWorld W, TusTestClient Client, Uri Location, TusWorld.Registered Upload)> StuckAsync(IdentityDatabaseFixture fixture)
    {
        var w = await TusWorld.StartAsync(fixture);
        var client = w.Client(w.MovilToken);
        var upload = await w.RegisterAsync(w.Movil, Size, name: "stuck", fileName: "stuck.jpg");
        using var created = await client.CreateAsync("/uploads", Size, TusWorld.Metadata(upload));
        var location = new Uri(client.Http.BaseAddress!, created.Headers.Location!);
        w.Repository.FailCompletingProgress = true;
        using var failed = await client.PatchAsync(location, 0, upload.Data.OpenAt(0), Size);
        w.Repository.FailCompletingProgress = false;
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal("Receiving", await w.StateAsync(upload.UploadId));
        return (w, client, location, upload);
    }

    [Fact]
    public async Task POST_finalize_on_a_Receiving_upload_whose_staging_is_complete_registers_the_progress_and_creates_the_Version()
    {
        var (w, client, _, upload) = await StuckAsync(fixture);
        await using var _w = w;

        using var response = await client.Http.PostAsync($"/api/uploads/{upload.UploadId}/finalize", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Committed", await w.StateAsync(upload.UploadId));
        Assert.Equal("1", (await w.ScalarAsync("SELECT count(*) FROM storage.file_versions v JOIN storage.nodes n ON n.\"Id\" = v.\"NodeId\" WHERE n.\"Name\" = 'stuck.jpg'"))?.ToString());
    }

    [Fact]
    public async Task HEAD_on_a_Receiving_upload_whose_staging_is_complete_registers_the_progress_and_leaves_it_Received()
    {
        var (w, client, location, upload) = await StuckAsync(fixture);
        await using var _w = w;

        using var head = await client.HeadAsync(location);

        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal(Size.ToString(), head.Headers.GetValues("Upload-Offset").Single());
        Assert.Equal("Received", await w.StateAsync(upload.UploadId));
        Assert.Equal(Size, await w.OffsetOfAsync(upload.UploadId));
    }
}
