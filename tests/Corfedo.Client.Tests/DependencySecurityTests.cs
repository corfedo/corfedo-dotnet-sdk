using System.Net;
using System.Text;
using Corfedo.Client.Models;
using Xunit;

namespace Corfedo.Client.Tests;

public class DependencySecurityTests
{
    private sealed record Request(HttpMethod Method, string Path, string Accept, string Body);

    private const string Finding = """{"findingId":"193","repository":"github.com/acme/api","advisory":{"advisoryId":"GHSA-6q48-6c7w-9gw2","severity":"critical","classification":"vulnerability"},"ecosystem":"pypi","package":"certifi","origin":"installed","version":"2026.10.18","manifestPath":"uv.lock","severity":"critical","fixedVersions":["2026.10.19"],"state":"open","firstDetectedAt":"2026-10-20T10:00:00Z"}""";
    private const string Detail = $$"""{"finding":{{Finding}},"matchKind":"listedVersion","lastSeenAt":"2026-10-30T10:00:00Z","coverageState":"scanned","matches":[],"instances":[],"declarations":[],"relatedFindings":[]}""";
    private const string Advisory = """{"heading":{"advisoryId":"GHSA-6q48-6c7w-9gw2","severity":"critical","classification":"vulnerability"},"aliases":["PYSEC-2026-4320"],"records":[],"affectedPackages":[],"affectedInWorkspace":[],"affectedTruncated":false,"weaknesses":[]}""";

    private static (CorfedoClient Client, List<Request> Requests) Client(params Func<HttpResponseMessage>[] responses)
    {
        var requests = new List<Request>();
        var handler = new ScriptedHandler(async (request, ct) =>
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            requests.Add(new(request.Method, request.RequestUri!.PathAndQuery, request.Headers.Accept.ToString(), body));
            return responses[requests.Count - 1]();
        });
        return (new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler), requests);
    }

    private static Func<HttpResponseMessage> Json(string text, HttpStatusCode status = HttpStatusCode.OK) => () => Fixtures.Response(text, status);

    private static Func<HttpResponseMessage> Text(byte[] body, string? coverage = null, string mediaType = "text/plain; charset=utf-8") => () =>
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        response.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(mediaType);
        if (coverage is not null) response.Headers.Add("X-Corfedo-Coverage", coverage);
        return response;
    };

    private static Func<HttpResponseMessage> Text(string body, string? coverage = null) => Text(Encoding.UTF8.GetBytes(body), coverage);

    [Fact]
    public async Task Reads_post_their_requests_with_the_server_defaults_and_read_json()
    {
        var (client, requests) = Client(
            Json("""{"repository":"github.com/acme/api","state":"partial","gaps":[],"dependencies":[],"nextCursor":"c1"}"""),
            Json("""{"packages":[],"hasMore":false,"coverage":{"analysed":3,"notAnalysed":[{"state":"failed","repositories":1}],"gaps":[{"ecosystem":"pypi","kind":"manifestsWithoutLockfile","files":2,"repositories":1}],"transitiveNotRecorded":[]}}"""),
            Json("""{"canonicalName":"certifi","versions":[],"usingRepositories":1,"declaredOnlyRepositories":0,"coverage":{"analysed":3,"notAnalysed":[{"state":"failed","repositories":1}],"gaps":[{"ecosystem":"pypi","kind":"manifestsWithoutLockfile","files":2,"repositories":1}],"transitiveNotRecorded":[]},"advisoriesSupported":true,"revision":"r1"}"""),
            Json("""{"uses":[],"total":0,"revision":"r1"}"""),
            Json($$"""{"findings":[{{Finding}}],"total":1,"totalCapped":false}"""),
            Json(Detail),
            Json("""{"versions":[]}"""),
            Json("""{"advisories":[],"total":0,"totalCapped":false}"""),
            Json(Advisory));
        using (client)
        {
            var dependencies = await client.Dependencies.ListAsync(new() { Repository = "acme/api", Directness = DependencyDirectness.Transitive });
            Assert.Equal((DependencyCoverageState.Partial, "c1"), (dependencies.State, dependencies.NextCursor));
            await client.Packages.CompleteAsync(new() { Prefix = "cert" });
            var usage = await client.Packages.GetUsageAsync(new() { Ecosystem = DependencyEcosystem.Pypi, Name = "certifi" });
            Assert.Equal((3, DependencyCoverageState.Failed), (usage.Coverage.Analysed, Assert.Single(usage.Coverage.NotAnalysed).State));
            Assert.Equal((DependencyCoverageGap.ManifestsWithoutLockfile, 2), (Assert.Single(usage.Coverage.Gaps).Kind, usage.Coverage.Gaps[0].Files));
            await client.Packages.ListUsesAsync(new() { Ecosystem = DependencyEcosystem.Pypi, Name = "certifi", Origin = PackageOrigin.Installed, Version = "2026.10.18" });
            var finding = Assert.Single((await client.Security.ListFindingsAsync(new() { States = [SecurityFindingState.Open] })).Findings);
            Assert.Equal(("193", SecuritySeverity.Critical), (finding.FindingId, finding.Severity));
            Assert.Equal(RepositorySecurityState.Scanned, (await client.Security.GetFindingAsync(new() { Repository = "acme/api", FindingId = "193" })).CoverageState);
            await client.Security.ListPackageFindingsAsync(new() { Ecosystem = DependencyEcosystem.Pypi, Name = "certifi" });
            await client.Security.ListAdvisoriesAsync(new() { Query = "GHSA", AffectedOnly = true });
            Assert.Equal(["PYSEC-2026-4320"], (await client.Security.GetAdvisoryAsync("GHSA-6q48-6c7w-9gw2")).Aliases);
        }
        Assert.Equal([
            "POST /api/v1/dependencies", "POST /api/v1/packages/complete", "POST /api/v1/packages/usage", "POST /api/v1/packages/uses",
            "POST /api/v1/security/findings", "POST /api/v1/security/finding", "POST /api/v1/security/package-findings", "POST /api/v1/security/advisories",
            "GET /api/v1/security/advisories/GHSA-6q48-6c7w-9gw2"], requests.Select(x => $"{x.Method} {x.Path}"));
        Assert.All(requests, x => Assert.Equal("application/json", x.Accept));
        Assert.Equal("""{"repository":"acme/api","directness":"transitive","vulnerable":false,"limit":50}""", requests[0].Body);
        Assert.Equal("""{"prefix":"cert","limit":10}""", requests[1].Body);
        Assert.Equal("""{"ecosystem":"pypi","name":"certifi","origin":"installed","version":"2026.10.18","limit":50}""", requests[3].Body);
        Assert.Equal("""{"repository":"acme/api","findingId":"193"}""", requests[5].Body);
    }

    [Fact]
    public async Task Text_forms_ask_for_text_and_return_it_with_the_coverage_state()
    {
        var (client, requests) = Client(
            Text("## github.com/acme/api revision 0123456789ab\n", "partial"),
            Text("GHSA-6q48-6c7w-9gw2 critical open\n", "noDependencyFiles"),
            Text("packages\n"), Text("rows: 1\n"), Text("findings\n"), Text("advisories\n"), Text("GHSA-6q48-6c7w-9gw2 critical\n"));
        using (client)
        {
            var dependencies = await client.Dependencies.ListTextAsync(new() { Repository = "acme/api" });
            Assert.Equal(("## github.com/acme/api revision 0123456789ab\n", DependencyCoverageState.Partial), (dependencies.Text, dependencies.State));
            Assert.Equal(RepositorySecurityState.NoDependencyFiles, (await client.Security.GetFindingTextAsync(new() { Repository = "acme/api", FindingId = "193" })).CoverageState);
            Assert.Equal("packages\n", await client.Packages.CompleteTextAsync(new() { Prefix = "cert" }));
            Assert.Equal("rows: 1\n", await client.Packages.ListUsesTextAsync(new() { Ecosystem = DependencyEcosystem.Npm, Name = "react" }));
            Assert.Equal("findings\n", await client.Security.ListFindingsTextAsync(new()));
            Assert.Equal("advisories\n", await client.Security.ListAdvisoriesTextAsync(new()));
            Assert.Equal("GHSA-6q48-6c7w-9gw2 critical\n", await client.Security.GetAdvisoryTextAsync("GHSA-6q48-6c7w-9gw2"));
        }
        Assert.All(requests, x => Assert.Equal("text/plain", x.Accept));
        Assert.Equal("GET /api/v1/security/advisories/GHSA-6q48-6c7w-9gw2", $"{requests[^1].Method} {requests[^1].Path}");
    }

    [Fact]
    public async Task Text_answers_without_a_coverage_label_in_another_media_type_or_invalid_utf8_are_incompatible_and_failures_stay_typed()
    {
        var (client, _) = Client(
            Text("text"), Text("text", "some day"), Json("""{"repository":"github.com/acme/api","state":"scanned","gaps":[],"dependencies":[]}"""),
            Text("text", "someday"), Text([0x66, 0xff]),
            Json($$"""{"code":"missing_scope","message":"m","correlationId":"{{Guid.NewGuid()}}","scope":"corfedo:repositories:security:read"}""", HttpStatusCode.Forbidden));
        using (client)
        {
            var request = new ListDependencies { Repository = "acme/api" };
            for (var i = 0; i < 3; i++)
                Assert.Equal(CorfedoFailure.ProtocolIncompatible, (await Assert.ThrowsAsync<CorfedoClientException>(() => client.Dependencies.ListTextAsync(request))).Failure);
            // A coverage label this version does not know is kept as received.
            var later = (await client.Dependencies.ListTextAsync(request)).State;
            Assert.Equal(("someday", (DependencyCoverageState?)null), (later.Label, later.Known));
            Assert.Equal(CorfedoFailure.ProtocolIncompatible, (await Assert.ThrowsAsync<CorfedoClientException>(() => client.Security.ListFindingsTextAsync(new()))).Failure);
            var denied = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Security.ListAdvisoriesTextAsync(new()));
            Assert.Equal((CorfedoFailure.AccessDenied, "missing_scope", "corfedo:repositories:security:read"), (denied.Failure, denied.ServerCode, denied.Scope));
        }
    }

    [Fact]
    public async Task Invalid_requests_fail_before_sending_and_advisory_ids_are_one_path_segment()
    {
        var (client, requests) = Client(Json(Advisory));
        using (client)
        {
            foreach (var invalid in new Func<Task>[]
            {
                () => client.Security.GetFindingAsync(new() { Repository = "acme/api", FindingId = "finding" }),
                () => client.Security.GetFindingAsync(new() { Repository = " ", FindingId = "1" }),
                () => client.Dependencies.ListAsync(new() { Repository = "acme/api", Limit = 101 }),
                () => client.Packages.CompleteAsync(new() { Prefix = "a", Limit = 21 }),
                () => client.Packages.ListUsesAsync(new() { Ecosystem = DependencyEcosystem.Npm, Name = "react", Version = "18.2.0" }),
                () => client.Security.ListAdvisoriesAsync(new() { Cursor = "" }),
                () => client.Security.GetAdvisoryAsync(" ")
            })
                Assert.Equal(CorfedoFailure.InvalidRequest, (await Assert.ThrowsAsync<CorfedoClientException>(invalid)).Failure);
            Assert.Empty(requests);
            await client.Security.GetAdvisoryAsync("GHSA x/y");
        }
        Assert.Equal("/api/v1/security/advisories/GHSA%20x%2Fy", Assert.Single(requests).Path);
    }

    [Fact]
    public async Task A_dependency_row_holds_its_uses_by_file_and_pages_count_rows()
    {
        static string Page(string files, string next = "") =>
            $$"""{"repository":"github.com/acme/api","state":"scanned","gaps":[],"dependencies":[{"ecosystem":"pypi","name":"certifi","canonicalName":"certifi","origin":"installed","version":"2026.10.18","directness":"transitive","files":{{files}}}]{{next}}}""";
        const string Lockfile = """{"path":"uv.lock","kind":"lockfile","uses":[{"contexts":[]}]}""";
        var (client, requests) = Client(
            Json(Page($$"""[{"path":"src/Api/packages.lock.json","kind":"lockfile","uses":[{"location":"L12","contexts":["net10.0"]},{"location":"L40","contexts":[]}]},{{Lockfile}}]""", ",\"nextCursor\":\"d1\"")),
            Json(Page($"[{Lockfile}]")),
            Json(Page("[null]")));
        using (client)
        {
            var pages = await client.Pages.DependenciesAsync(new() { Repository = "acme/api", Limit = 1 }).ToListAsync();
            Assert.Equal([1, 1], pages.Select(x => x.Dependencies.Count));
            var files = Assert.Single(pages[0].Dependencies).Files;
            Assert.Equal(
                [("src/Api/packages.lock.json", DependencyFileKind.Lockfile, "L12:net10.0 L40:"), ("uv.lock", DependencyFileKind.Lockfile, ":")],
                files.Select(f => (f.Path, f.Kind, string.Join(' ', f.Uses.Select(u => $"{u.Location}:{string.Join(',', u.Contexts)}")))));
            var invalid = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Dependencies.ListAsync(new() { Repository = "acme/api" }));
            Assert.Equal(CorfedoFailure.ProtocolIncompatible, invalid.Failure);
        }
        Assert.Equal(["""{"repository":"acme/api","vulnerable":false,"limit":1}""", """{"repository":"acme/api","vulnerable":false,"cursor":"d1","limit":1}"""],
            requests.Take(2).Select(x => x.Body));
    }

    [Fact]
    public async Task A_dependency_row_says_whether_advisories_are_checked_for_it_or_why_not()
    {
        static string Page(string security) =>
            $$"""{"repository":"github.com/acme/api","state":"scanned","securityState":"scanned","gaps":[],"dependencies":[{"ecosystem":"githubActions","name":"actions/checkout","canonicalName":"actions/checkout","origin":"action","version":"de0fac2e4500dabe0009e67214ff5f5447ce83dd","directness":"direct","security":{{security}},"files":[{"path":".github/workflows/ci.yml","kind":"manifest","uses":[{"contexts":["build"]}]}]}]}""";
        var (client, _) = Client(
            Json(Page("""{"check":"commitOrDigestPin","openFindings":0,"uncertainFindings":0,"severity":null,"partialOverlaps":0}""")),
            Json(Page("""{"checked":false,"openFindings":0,"uncertainFindings":0,"severity":null}""")));
        using (client)
        {
            var page = await client.Dependencies.ListAsync(new() { Repository = "acme/api" });
            Assert.Equal(AdvisoryCheck.CommitOrDigestPin, Assert.Single(page.Dependencies).Security?.Check);
            var missing = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Dependencies.ListAsync(new() { Repository = "acme/api" }));
            Assert.Equal(CorfedoFailure.ProtocolIncompatible, missing.Failure);
        }
    }

    [Fact]
    public async Task A_declared_dependency_file_says_why_its_uses_have_no_installed_version()
    {
        var (client, _) = Client(
            Json("""{"repository":"github.com/acme/api","state":"scanned","gaps":[],"dependencies":[{"ecosystem":"npm","name":"react","canonicalName":"react","origin":"declared","version":"^18.2.0","directness":"direct","files":[{"path":"packages/template/package.json","kind":"manifest","declaredReason":"notMatchedToLockfile","uses":[{"contexts":[]}]},{"path":"site/package.json","kind":"manifest","declaredReason":"someday","uses":[{"contexts":[]}]}]}]}"""),
            Json("""{"uses":[{"repository":"github.com/acme/api","version":"v0.3.8","origin":"declared","directness":"direct","files":[{"path":"go.mod","kind":"manifest","declaredReason":"noLockfileFormat","uses":[{"contexts":[]}]}]}],"total":1,"revision":"r1"}"""));
        using (client)
        {
            var files = Assert.Single((await client.Dependencies.ListAsync(new() { Repository = "acme/api" })).Dependencies).Files;
            Assert.Equal([("notMatchedToLockfile", (DeclaredReason?)DeclaredReason.NotMatchedToLockfile), ("someday", null)],
                files.Select(x => (x.DeclaredReason!.Value.Label, x.DeclaredReason.Value.Known)));
            var uses = await client.Packages.ListUsesAsync(new() { Ecosystem = DependencyEcosystem.Go, Name = "golang.org/x/text" });
            Assert.Equal(DeclaredReason.NoLockfileFormat, Assert.Single(Assert.Single(uses.Uses).Files).DeclaredReason?.Known);
        }
    }

    [Fact]
    public async Task A_declared_range_counts_the_advisories_that_affect_only_some_of_its_versions()
    {
        var finding = Finding.Replace("\"origin\":\"installed\"", "\"origin\":\"declaredRange\"");
        var (client, _) = Client(
            Json("""{"repository":"github.com/acme/api","state":"scanned","gaps":[],"dependencies":[{"ecosystem":"npm","name":"debug","canonicalName":"debug","origin":"declared","version":"^4.3.4","directness":"direct","security":{"check":"checked","openFindings":1,"uncertainFindings":0,"severity":"low","partialOverlaps":2},"files":[{"path":"package.json","kind":"manifest","uses":[{"contexts":[]}]}]}]}"""),
            Json("""{"uses":[{"repository":"github.com/acme/api","version":"^4.3.4","origin":"declared","directness":"direct","files":[{"path":"package.json","kind":"manifest","uses":[{"contexts":[]}],"partialOverlaps":2}]}],"total":1,"revision":"r1"}"""),
            Json($$"""{"finding":{{finding}},"matchKind":"declaredRange","uncertainReason":"conditionalRange","lastSeenAt":"2026-10-30T10:00:00Z","coverageState":"scanned","matches":[],"instances":[],"declarations":[],"relatedFindings":[]}"""));
        using (client)
        {
            var dependency = Assert.Single((await client.Dependencies.ListAsync(new() { Repository = "acme/api" })).Dependencies);
            Assert.Equal(2, dependency.Security?.PartialOverlaps);
            var uses = await client.Packages.ListUsesAsync(new() { Ecosystem = DependencyEcosystem.Npm, Name = "debug" });
            Assert.Equal(2, Assert.Single(Assert.Single(uses.Uses).Files).PartialOverlaps);
            var detail = await client.Security.GetFindingAsync(new() { Repository = "acme/api", FindingId = "193" });
            Assert.Equal((SecurityFindingOrigin.DeclaredRange, SecurityMatchKind.DeclaredRange, (SecurityUncertainReason?)SecurityUncertainReason.ConditionalRange),
                (detail.Finding.Origin.Known, detail.MatchKind.Known, detail.UncertainReason?.Known));
        }
    }

    [Fact]
    public async Task A_package_use_holds_its_files_with_their_uses_contexts_and_findings()
    {
        var (client, _) = Client(Json("""
            {"uses":[{"repository":"github.com/acme/api","commit":"0123456789abcdef0123456789abcdef01234567","version":"v4","origin":"action","directness":"direct",
            "files":[{"path":".github/workflows/ci.yml","kind":"manifest","uses":[{"contexts":["build"]},{"contexts":["test"]}]},
            {"path":".github/workflows/release.yml","kind":"manifest","uses":[{"contexts":["publish"]}],
            "findings":[{"findingId":"12","state":"open","advisoryId":"GHSA-6q48-6c7w-9gw2"}]}]}],"total":1,"revision":"r1"}
            """));
        using (client)
        {
            var page = await client.Packages.ListUsesAsync(new() { Ecosystem = DependencyEcosystem.GithubActions, Name = "actions/checkout" });
            var use = Assert.Single(page.Uses);
            Assert.Equal(("github.com/acme/api", "v4", PackageOrigin.Action, DependencyDirectness.Direct), (use.Repository, use.Version, use.Origin, use.Directness));
            Assert.Equal([(".github/workflows/ci.yml", "build|test", ""), (".github/workflows/release.yml", "publish", "12")],
                use.Files.Select(f => (f.Path, string.Join('|', f.Uses.Select(u => string.Join(',', u.Contexts))), string.Join(',', f.Findings.Select(x => x.FindingId)))));
        }
    }

    [Fact]
    public async Task Package_use_pages_keep_the_first_revision_and_follow_cursors()
    {
        var (client, requests) = Client(
            Json("""{"uses":[],"total":3,"revision":"r1","nextCursor":"c1"}"""),
            Json("""{"uses":[],"total":3,"revision":"r1","nextCursor":"c2"}"""),
            Json("""{"uses":[],"total":3,"revision":"r1"}"""),
            Json($$"""{"findings":[{{Finding}}],"nextCursor":"f1","total":1,"totalCapped":false}"""),
            Json("""{"findings":[],"total":1,"totalCapped":false}"""));
        using (client)
        {
            var pages = await client.Pages.PackageUsesAsync(new() { Ecosystem = DependencyEcosystem.Npm, Name = "react" }).ToListAsync();
            Assert.Equal(3, pages.Count);
            Assert.Equal(2, (await client.Pages.SecurityFindingsAsync(new()).ToListAsync()).Count);
        }
        Assert.Equal([
            """{"ecosystem":"npm","name":"react","limit":50}""",
            """{"ecosystem":"npm","name":"react","revision":"r1","cursor":"c1","limit":50}""",
            """{"ecosystem":"npm","name":"react","revision":"r1","cursor":"c2","limit":50}"""], requests.Take(3).Select(x => x.Body));
        Assert.Contains("\"cursor\":\"f1\"", requests[4].Body);
    }
}
