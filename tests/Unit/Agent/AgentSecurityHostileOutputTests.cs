using DeviceCloud.Agent.Pc.Cli;
using DeviceCloud.Agent.Pc.Core.Restore;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

/// <summary>Issue 0215: what a hostile server sends neither fills the disk nor drives the terminal.</summary>
public sealed class AgentSecurityHostileOutputTests
{
    [Fact]
    public async Task An_endless_content_stops_at_the_announced_size()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var target = new MemoryStream();
        var download = new RestoreDownload(new EndlessClient(), TimeProvider.System, TimeSpan.Zero, () => { });

        var reason = await download.RunAsync(Guid.NewGuid(), 1000, new string('0', 64), target, deadline.Token);

        Assert.Equal(RestoreReasons.HashMismatch, reason);
        Assert.True(target.Length <= 1000);
    }

    [Theory]
    [InlineData("a\u001b[2Jb", "a?[2Jb")]
    [InlineData("a\nFallido: b", "a?Fallido: b")]
    [InlineData("a\rb\u009bc", "a?b?c")]
    [InlineData("gpj.\u202eexe", "gpj.?exe")]
    public void A_server_name_cannot_drive_the_terminal(string name, string printed) =>
        Assert.Equal(printed, Text.Clean(name));

    private sealed class EndlessClient : IRestoreClient
    {
        public Task<Stream> OpenContentAsync(Guid versionId, long offset, CancellationToken ct) =>
            Task.FromResult<Stream>(new Endless());

        public Task<IReadOnlyList<DeviceRootDto>> ListRootsAsync(CancellationToken ct) => throw new NotSupportedException();

        public IAsyncEnumerable<RestoreEntryDto> ListAsync(RestoreListingRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RestoreVersionDto>> ListVersionsAsync(Guid fileNodeId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RestoreVersionDto>> ListVersionsAsync(Guid fileNodeId, bool includeTrash, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    // Gives up after 64 MiB, so that a client without a limit fails the test instead of exhausting the memory.
    private sealed class Endless : Stream
    {
        private long _given;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _given; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_given >= 64L << 20)
                return 0;
            Array.Clear(buffer, offset, count);
            _given += count;
            return count;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
