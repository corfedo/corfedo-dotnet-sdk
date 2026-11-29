using System.Net;
using Corfedo.Client.Authentication;
using Corfedo.Client.Models;
using Xunit;

namespace Corfedo.Client.Tests;

public class ContextTests
{
    private sealed record Request(HttpMethod Method, string Path, string Body);
    private static readonly Guid Id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly string Context = $$"""{"contextId":"{{Id}}","name":"payments","description":null,"owner":"workspace","revision":"18446744073709551615","createdAt":"2026-10-30T10:00:00Z","changedAt":"2026-10-30T11:00:00Z","repositoryCount":2,"inaccessibleCount":1,"manageable":true}""";

    private static (CorfedoClient Client, List<Request> Requests) Client(params Func<HttpResponseMessage>[] responses)
    {
        var requests = new List<Request>();
        var handler = new ScriptedHandler(async (request, ct) =>
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            requests.Add(new(request.Method, request.RequestUri!.PathAndQuery, body));
            return responses[requests.Count - 1]();
        });
        return (new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler), requests);
    }

    private static Func<HttpResponseMessage> Json(string text, HttpStatusCode status = HttpStatusCode.OK) => () => Fixtures.Response(text, status);

    [Fact]
    public async Task Context_operations_use_their_routes_statuses_and_decimal_revisions()
    {
        var (client, requests) = Client(
            Json($$"""{"contexts":[{{Context}}]}"""),
            Json($$"""{"context":{{Context}},"repositories":[{"repositoryId":"42","name":"acme/api","provider":"github","forgeHost":"github.com","status":"unavailable"}]}"""),
            Json(Context, HttpStatusCode.Created),
            Json(Context),
            () => new HttpResponseMessage(HttpStatusCode.NoContent));
        using (client)
        {
            var listed = Assert.Single((await client.Contexts.ListAsync()).Contexts);
            Assert.Equal((ContextOwner.Workspace, ulong.MaxValue, 1, true), (listed.Owner, listed.Revision, listed.InaccessibleCount, listed.Manageable));
            var detail = await client.Contexts.GetAsync(Id);
            Assert.Equal((42L, ContextRepositoryStatus.Unavailable), (detail.Repositories[0].RepositoryId, detail.Repositories[0].Status));
            await client.Contexts.CreateAsync(new()
            {
                Name = "payments", Owner = ContextOwner.Workspace,
                Repositories = [new RepositoryIdSelector { RepositoryId = 42 }, new RepositoryNameSelector { Name = "acme/billing" }]
            });
            await client.Contexts.ChangeAsync(Id, new() { Revision = 7, Description = "", Remove = [new RepositoryIdSelector { RepositoryId = 42 }], RemoveInaccessible = true });
            await client.Contexts.DeleteAsync(Id, ulong.MaxValue);

            Assert.Equal([
                (HttpMethod.Get, "/api/v1/contexts"), (HttpMethod.Get, $"/api/v1/contexts/{Id}"), (HttpMethod.Post, "/api/v1/contexts"),
                (HttpMethod.Patch, $"/api/v1/contexts/{Id}"), (HttpMethod.Delete, $"/api/v1/contexts/{Id}?revision=18446744073709551615")],
                requests.Select(x => (x.Method, x.Path)));
            Assert.Equal("""{"name":"payments","owner":"workspace","repositories":[{"kind":"id","repositoryId":"42"},{"kind":"name","name":"acme/billing"}]}""",
                requests[2].Body);
            Assert.Equal("""{"revision":"7","description":"","remove":[{"kind":"id","repositoryId":"42"}],"removeInaccessible":true}""", requests[3].Body);
        }
    }

    [Theory]
    [InlineData("revision_changed")]
    [InlineData("already_exists")]
    public async Task A_stale_revision_or_a_taken_name_is_an_invalid_request_with_its_code(string code)
    {
        var (client, _) = Client(Json($$"""{"code":"{{code}}","message":"m","correlationId":"{{Guid.NewGuid()}}"}""", HttpStatusCode.Conflict));
        using (client)
        {
            var error = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Contexts.ChangeAsync(Id, new() { Revision = 3, Name = "renamed" }));
            Assert.Equal((CorfedoFailure.InvalidRequest, code), (error.Failure, error.ServerCode));
        }
    }

    [Fact]
    public async Task Create_requires_201_and_conflict_and_name_failures_keep_their_codes()
    {
        var (client, requests) = Client(
            Json(Context),
            Json($$"""{"code":"conflict","message":"m","correlationId":"{{Guid.NewGuid()}}"}""", HttpStatusCode.Conflict),
            Json($$"""{"code":"ambiguous_repository","message":"m","correlationId":"{{Guid.NewGuid()}}","candidates":["github.com/a/x","gitlab.com/a/x"]}""",
                HttpStatusCode.BadRequest));
        using (client)
        {
            var create = new CreateSavedContext { Name = "payments", Owner = ContextOwner.Personal, Repositories = [new RepositoryNameSelector { Name = "a/x" }] };
            Assert.Equal(CorfedoFailure.ProtocolIncompatible, (await Assert.ThrowsAsync<CorfedoClientException>(() => client.Contexts.CreateAsync(create))).Failure);
            var conflict = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Contexts.ChangeAsync(Id, new() { Revision = 3, Name = "renamed" }));
            Assert.Equal("conflict", conflict.ServerCode);
            var ambiguous = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Contexts.CreateAsync(create));
            Assert.Equal((CorfedoFailure.InvalidRequest, "ambiguous_repository"), (ambiguous.Failure, ambiguous.ServerCode));
            Assert.Equal(["github.com/a/x", "gitlab.com/a/x"], ambiguous.Candidates!);
            Assert.Equal(3, requests.Count);
        }
    }

    [Fact]
    public async Task Invalid_context_requests_are_rejected_before_sending()
    {
        var (client, requests) = Client();
        using (client)
        {
            await Assert.ThrowsAsync<CorfedoClientException>(() => client.Contexts.GetAsync(Guid.Empty));
            await Assert.ThrowsAsync<CorfedoClientException>(() => client.Contexts.DeleteAsync(Id, 0));
            await Assert.ThrowsAsync<CorfedoClientException>(() => client.Contexts.ChangeAsync(Id, new() { Revision = 0 }));
            await Assert.ThrowsAsync<CorfedoClientException>(() => client.Contexts.CreateAsync(new() { Name = " ", Owner = ContextOwner.Personal }));
            await Assert.ThrowsAsync<CorfedoClientException>(() => client.Contexts.CreateAsync(new()
            {
                Name = "payments", Owner = ContextOwner.Personal, Repositories = [new RepositoryGlobSelector { Pattern = "acme/*" }]
            }));
            Assert.Empty(requests);
        }
    }

    [Fact]
    public void Sign_in_accepts_the_context_scopes_without_requesting_them_by_default()
    {
        var options = new HumanAuthenticationOptions { ApiBaseUri = Fixtures.Binding.ApiBaseUri };
        Assert.DoesNotContain(options.Scopes, scope => scope.StartsWith("corfedo:tenant:", StringComparison.Ordinal));
        (options with { Scopes = [.. options.Scopes, "corfedo:tenant:contexts:read", "corfedo:tenant:contexts:write", "corfedo:tenant:workspace-contexts:write"] })
            .Validate();
    }
}
