using System.Net;
using System.Text;
using Corfedo.Client.Authentication;
using Corfedo.Client.Models;
using Corfedo.Client.Serialization;

namespace Corfedo.Client.Tests;

internal static class Fixtures
{
    internal static readonly ConnectionBinding Binding = new()
    {
        ApiBaseUri = new("https://acme.corfedo.example/"), Issuer = "https://acme.corfedo.example/",
        Resource = "https://acme.corfedo.example/api", ClientId = "sdk-test",
        ActorId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        TenantId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
        ClientConnectionId = Guid.Parse("33333333-3333-3333-3333-333333333333")
    };
    internal const string Repository = "github.com/corfedo/corfedo-platform";
    internal const string Path = "src/Search.cs";
    internal const string Revision = "0123456789abcdef0123456789abcdef01234567";
    internal static readonly SearchCode Search = new() { Query = "code that searches repositories" };
    internal static byte[] Connection(ConnectionBinding? binding = null, bool dpopBound = false, string kind = "interactive")
    {
        var b = binding ?? Binding;
        return CorfedoWire.Serialize(new ConnectionInfo
        {
            TenantId = b.TenantId, ActorId = b.ActorId, ClientConnectionId = b.ClientConnectionId,
            Kind = kind, ActorKind = "user", DpopBound = dpopBound,
            ClientId = b.ClientId, Resource = b.Resource, ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
            Permissions = new() { Repository = ["codeRead"], Tenant = [] },
            RepositorySelection = new() { Mode = ConnectionSelectionMode.All, Count = 0 }
        });
    }
    internal static HttpResponseMessage Response(byte[] bytes, HttpStatusCode status = HttpStatusCode.OK)
    {
        var response = new HttpResponseMessage(status) { Content = new ByteArrayContent(bytes) };
        response.Content.Headers.ContentType = new("application/json");
        return response;
    }
    internal static HttpResponseMessage Response(string text, HttpStatusCode status = HttpStatusCode.OK) => Response(Encoding.UTF8.GetBytes(text), status);
    // A server-sent event stream that ends, drops as a failed connection, or stops sending after its text.
    internal static HttpResponseMessage Events(string text, bool drop = false, bool hang = false)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new ScriptedBody(Encoding.UTF8.GetBytes(text), drop, hang)) };
        response.Content.Headers.ContentType = new("text/event-stream");
        return response;
    }
}

internal sealed class Credential(ConnectionBinding? binding = null) : ICorfedoCredential
{
    public ValueTask<AccessTokenLease> AcquireAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(new AccessTokenLease("opaque-test-credential", binding ?? Fixtures.Binding, DateTimeOffset.UtcNow.AddHours(1)));
}

internal sealed class ScriptedHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
{
    internal int Calls { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Calls++;
        return reply(request, ct);
    }
}

// A response body that returns its bytes, then ends, fails as a dropped connection, or never sends anything more.
internal sealed class ScriptedBody(byte[] bytes, bool drop, bool hang) : Stream
{
    private int position;
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (position < bytes.Length)
        {
            var count = Math.Min(buffer.Length, bytes.Length - position);
            bytes.AsMemory(position, count).CopyTo(buffer);
            position += count;
            return count;
        }
        if (hang) await Task.Delay(Timeout.Infinite, cancellationToken);
        if (drop) throw new IOException("The connection dropped.");
        return 0;
    }
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
