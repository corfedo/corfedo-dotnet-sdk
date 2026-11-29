using System.Net;
using Corfedo.Client.Http;
using Corfedo.Client.Serialization;
using Xunit;

namespace Corfedo.Client.Tests;

public class BodyTests
{
    [Fact]
    public async Task Success_and_error_bodies_are_bounded_without_content_length()
    {
        foreach (var errorResponse in new[] { false, true })
        {
        var handler = new ScriptedHandler((_, _) =>
        {
            var response = new HttpResponseMessage(errorResponse ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
            { Content = new StreamContent(new ChunkStream(new byte[1025])) };
            response.Content.Headers.ContentType = new("application/json");
            return Task.FromResult(response);
        });
        using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(),
            new() { MaximumResponseBytes = 1024, MaximumErrorBytes = 1024 }, handler);
        var error = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Connection.GetAsync());
        Assert.Equal(CorfedoFailure.ResponseTooLarge, error.Failure);
    }
    }

    [Fact]
    public async Task Body_bytes_are_counted_even_with_a_false_small_content_length()
    {
        using var body = new StreamContent(new ChunkStream(new byte[1025]));
        body.Headers.ContentLength = 1;
        var error = await Assert.ThrowsAsync<CorfedoClientException>(() => BoundedBody.ReadAsync(body, 1024, "test", default));
        Assert.Equal(CorfedoFailure.ResponseTooLarge, error.Failure);
    }

    [Fact]
    public async Task Truncated_declared_body_is_incompatible()
    {
        using var body = new StreamContent(new ChunkStream(new byte[5]));
        body.Headers.ContentLength = 10;
        var error = await Assert.ThrowsAsync<CorfedoClientException>(() => BoundedBody.ReadAsync(body, 1024, "test", default));
        Assert.Equal(CorfedoFailure.ProtocolIncompatible, error.Failure);
    }

    [Fact]
    public async Task Deadline_and_caller_cancellation_include_slow_body_reads()
    {
        foreach (var callerCancellation in new[] { false, true })
        {
        using var caller = new CancellationTokenSource();
        var body = new SlowStream();
        var handler = new ScriptedHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) };
            response.Content.Headers.ContentType = new("application/json");
            return Task.FromResult(response);
        });
        using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(),
            new() { RequestTimeout = callerCancellation ? TimeSpan.FromSeconds(10) : TimeSpan.FromMilliseconds(200) }, handler);
        var operation = client.Connection.GetAsync(caller.Token);
        await body.Reading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (callerCancellation)
        {
            caller.Cancel();
            var error = await Assert.ThrowsAsync<OperationCanceledException>(() => operation);
            Assert.Equal(caller.Token, error.CancellationToken);
        }
        else
        {
            var error = await Assert.ThrowsAsync<CorfedoClientException>(() => operation);
            Assert.Equal(CorfedoFailure.DeadlineExceeded, error.Failure);
        }
        Assert.True(body.Disposed);
    }
    }

    [Fact]
    public void Request_serialization_is_bounded_as_it_writes()
    {
        var error = Assert.Throws<CorfedoClientException>(() => BoundedBody.Serialize(Fixtures.Search,
            CorfedoJson.Context.SearchCode, 10, "searchCode", default));
        Assert.Equal(CorfedoFailure.RequestTooLarge, error.Failure);
    }

    private sealed class ChunkStream(byte[] bytes) : Stream
    {
        private int offset;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int start, int count)
        {
            var size = Math.Min(17, Math.Min(count, bytes.Length - offset));
            bytes.AsSpan(offset, size).CopyTo(buffer.AsSpan(start, size));
            offset += size;
            return size;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var size = Math.Min(17, Math.Min(buffer.Length, bytes.Length - offset));
            bytes.AsMemory(offset, size).CopyTo(buffer);
            offset += size;
            return ValueTask.FromResult(size);
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class SlowStream : Stream
    {
        internal TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Disposed { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            Reading.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return 0;
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
