namespace Corfedo.Client.Http;

/// <summary>
/// The body of a server-sent event stream: a read fails when nothing arrives, heartbeats included, within the idle timeout, and when
/// one event exceeds the event size bound.
/// </summary>
internal sealed class EventStreamBody(Stream inner, int maximumEventBytes, TimeSpan idleTimeout, string operation) : Stream
{
    private int eventBytes;
    private bool lineStart = true;
    private bool afterCarriageReturn;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        idle.CancelAfter(idleTimeout);
        int count;
        try { count = await inner.ReadAsync(buffer, idle.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new CorfedoClientException(CorfedoFailure.TransportFailure, operation); }
        Count(buffer.Span[..count]);
        return count;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    // A blank line (LF, CR or CRLF line ends) ends an event; comment lines count toward the event they precede.
    private void Count(ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            if (value == '\n' && afterCarriageReturn)
            {
                afterCarriageReturn = false;
                continue;
            }
            afterCarriageReturn = value == '\r';
            if (value is (byte)'\n' or (byte)'\r')
            {
                if (lineStart) eventBytes = 0;
                lineStart = true;
                continue;
            }
            lineStart = false;
            if (++eventBytes > maximumEventBytes) throw new CorfedoClientException(CorfedoFailure.ResponseTooLarge, operation);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
