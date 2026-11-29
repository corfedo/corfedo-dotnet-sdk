using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Corfedo.Client.Http;

internal static class BoundedBody
{
    internal static byte[] Serialize<T>(T value, JsonTypeInfo<T> type, int limit, string operation, CancellationToken ct)
    {
        using var stream = new LimitedWriteStream(limit, operation, ct);
        JsonSerializer.Serialize(stream, value, type);
        ct.ThrowIfCancellationRequested();
        return stream.ToArray();
    }

    internal static async Task<byte[]> ReadAsync(HttpContent content, int limit, string operation, CancellationToken ct)
    {
        if (content.Headers.ContentLength > limit) throw new CorfedoClientException(CorfedoFailure.ResponseTooLarge, operation);
        await using var body = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[Math.Min(8192, limit + 1)];
        while (true)
        {
            var count = await body.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, limit - (int)output.Length + 1)), ct).ConfigureAwait(false);
            if (count == 0) break;
            if (output.Length + count > limit) throw new CorfedoClientException(CorfedoFailure.ResponseTooLarge, operation);
            output.Write(buffer, 0, count);
        }
        if (content.Headers.ContentLength is { } declared && declared != output.Length)
            throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation);
        return output.ToArray();
    }

    private sealed class LimitedWriteStream(int limit, string operation, CancellationToken ct) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            Check(count);
            base.Write(buffer, offset, count);
        }
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Check(buffer.Length);
            var bytes = buffer.ToArray();
            base.Write(bytes, 0, bytes.Length);
        }
        private void Check(int count)
        {
            ct.ThrowIfCancellationRequested();
            if (Length + count > limit) throw new CorfedoClientException(CorfedoFailure.RequestTooLarge, operation);
        }
    }
}
