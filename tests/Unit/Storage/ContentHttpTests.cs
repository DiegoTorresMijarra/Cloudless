using DeviceCloud.Api.Storage;
using DeviceCloud.Storage.Application.Nodes;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0057: the HTTP syntax of the content download (single <c>Range</c>, RFC 9110) and of <c>Content-Disposition</c> (RFC 6266 / 8187).</summary>
public class ContentHttpTests
{
    [Theory]
    [InlineData("bytes=1048576-2097151", 1048576L, 2097151L, null)]
    [InlineData("bytes=20000000-", 20000000L, null, null)]
    [InlineData("bytes=0-0", 0L, 0L, null)]
    [InlineData("bytes=-500", null, null, 500L)]
    [InlineData(" bytes=5-9 ", 5L, 9L, null)]
    [InlineData("BYTES=5-9", 5L, 9L, null)]
    public void A_single_range_is_parsed(string header, long? first, long? last, long? suffix) =>
        Assert.Equal(new ContentRangeRequest(first, last, suffix), ContentHttp.ParseRange(header));

    // RFC 9110 14.2: a Range the server does not understand, or does not support, is ignored and the whole content is served.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("items=0-5")]
    [InlineData("bytes=")]
    [InlineData("bytes=-")]
    [InlineData("bytes=a-b")]
    [InlineData("bytes=9-5")]
    [InlineData("bytes=0-5,10-15")]
    [InlineData("bytes=99999999999999999999-")]
    public void A_range_that_is_not_a_single_valid_one_is_ignored(string? header) => Assert.Null(ContentHttp.ParseRange(header));

    [Fact]
    public void An_ASCII_name_has_a_quoted_filename_and_an_encoded_filename_star()
    {
        Assert.Equal("attachment; filename=\"a.jpg\"; filename*=UTF-8''a.jpg", ContentHttp.ContentDisposition("a.jpg"));
    }

    [Fact]
    public void A_name_with_non_ASCII_characters_and_quotes_cannot_break_the_header_and_keeps_the_original_in_filename_star()
    {
        var header = ContentHttp.ContentDisposition("Lucía \"final\"; v2 🎉.jpg");

        Assert.Equal("attachment; filename=\"Luc_a _final__ v2 _.jpg\"; filename*=UTF-8''Luc%C3%ADa%20%22final%22%3B%20v2%20%F0%9F%8E%89.jpg", header);
    }

    [Fact]
    public void Control_characters_slashes_and_backslashes_are_replaced_in_the_fallback_and_encoded_in_the_star_form()
    {
        var header = ContentHttp.ContentDisposition("a\r\nSet-Cookie: x\\b/c%.txt");

        Assert.DoesNotContain('\r', header);
        Assert.DoesNotContain('\n', header);
        Assert.StartsWith("attachment; filename=\"a__Set-Cookie: x_b_c%.txt\"; filename*=UTF-8''a%0D%0ASet-Cookie%3A%20x%5Cb%2Fc%25.txt", header);
    }

    private sealed class TrackedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class ThrowingBody : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("The client went away.");
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException("The client went away.");
    }

    private static (ContentDownload Download, TrackedStream Blob) Open(byte[] bytes)
    {
        var blob = new TrackedStream(bytes);
        return (new ContentDownload(blob, Guid.NewGuid(), new string('a', 64), "a.bin", bytes.Length, 0, bytes.Length, false), blob);
    }

    [Fact]
    public async Task The_Blob_stream_is_closed_when_the_client_has_aborted()
    {
        var (download, blob) = Open(new byte[1000]);
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();
        var http = new DefaultHttpContext { RequestAborted = aborted.Token };
        http.Response.Body = new MemoryStream();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ContentStreamResult(download).ExecuteAsync(http));

        Assert.True(blob.Disposed);
    }

    [Fact]
    public async Task The_Blob_stream_is_closed_when_writing_to_the_response_fails()
    {
        var (download, blob) = Open(new byte[1000]);
        var http = new DefaultHttpContext();
        http.Response.Body = new ThrowingBody();

        await Assert.ThrowsAsync<IOException>(() => new ContentStreamResult(download).ExecuteAsync(http));

        Assert.True(blob.Disposed);
    }

    [Fact]
    public async Task The_Blob_stream_is_closed_after_a_complete_download()
    {
        var (download, blob) = Open([1, 2, 3]);
        var http = new DefaultHttpContext();
        var body = new MemoryStream();
        http.Response.Body = body;

        await new ContentStreamResult(download).ExecuteAsync(http);

        Assert.Equal([1, 2, 3], body.ToArray());
        Assert.True(blob.Disposed);
    }
}
