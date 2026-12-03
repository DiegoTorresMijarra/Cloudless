using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0066: the queueing of new Blobs and the retry schedule (the rest is covered with PostgreSQL in the integration layer).</summary>
public sealed class ThumbnailHandlerTests
{
    private sealed class Queue : IThumbnailRepository
    {
        public List<BlobHash> Enqueued { get; } = [];
        public Task<bool> EnqueueAsync(BlobHash source, DateTimeOffset now, CancellationToken ct) { Enqueued.Add(source); return Task.FromResult(true); }
        public Task<ThumbnailTask?> ClaimNextAsync(DateTimeOffset now, TimeSpan lease, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> CompleteAsync(BlobHash source, DateTimeOffset lease, IReadOnlyList<Thumbnail> thumbnails, DateTimeOffset now, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> ReleaseAsync(BlobHash source, DateTimeOffset lease, ThumbnailStatus status, DateTimeOffset? nextAttemptAt, string? error, DateTimeOffset now, CancellationToken ct) => throw new NotSupportedException();
        public Task<ThumbnailTask?> GetTaskAsync(BlobHash source, CancellationToken ct) => throw new NotSupportedException();
        public Task<Thumbnail?> GetAsync(BlobHash source, ThumbnailSize size, CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_new_Version_queues_its_Blob_and_a_malformed_hash_is_ignored()
    {
        var queue = new Queue();
        var handler = new FileVersionCreatedThumbnailHandler(queue, TimeProvider.System);
        var hash = new string('a', 64);

        await handler.HandleAsync(new FileVersionCreated(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), hash, 10, true, Guid.NewGuid()), default);
        await handler.HandleAsync(new FileVersionCreated(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "nope", 10, true, Guid.NewGuid()), default);

        Assert.Equal(hash, Assert.Single(queue.Enqueued).Value);
    }

    [Theory]
    [InlineData(1, 30)]
    [InlineData(2, 120)]
    [InlineData(3, 480)]
    public void The_wait_before_a_retry_grows_by_four_with_every_attempt(int attempts, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), ProcessThumbnails.Backoff(attempts));
}
