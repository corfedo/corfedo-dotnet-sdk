# Client behavior

This page describes how `Corfedo.Client` authenticates, addresses code, pages results and handles the wire format.
The [README](../README.md) has the quick start.

## Connection

Constructors perform no I/O. The first operation discovers the issuer and resource, acquires a DPoP-bound token and
verifies the key file's tenant, actor and connection IDs against `/api/v1/connection`. It then pins the connection
for the client's lifetime. Call `Connection.GetAsync` at startup to fail fast. Clients renew their token in memory
and quarantine a changed connection. OpenIddict owns OAuth, PKCE and private-key assertions.

Credentials are supplied by the consumer, and persistence is owned by the consumer. The SDK contains no Keychain
integration, session store, process locks or refresh journal. It reads API-key files explicitly through
`CorfedoApiKey.FromFileAsync`. See [API keys](api-keys.md) for the format and rotation.

## Browser sign-in

`CorfedoAuthentication.SignInAsync` opens the system browser with PKCE and a dynamic localhost callback, then
returns verified `CorfedoCredentials`.

`BrowserSignInStarted` receives the sign-in address once it is known, together with whether the system browser
started. Show the address so people can open it themselves. Where no browser can open, for example over SSH, set
`OpenBrowser = false`. After sign-in in a browser elsewhere, the browser is sent to a localhost address that does
not load there. Pass that address to `BrowserSignIn.CompleteAsync` to finish sign-in.

Issuer and resource are discovered from the API. The client ID defaults to the Corfedo SDK metadata document
`https://clients.corfedo.ai/sdk.json`. Applications may set `HumanAuthenticationOptions.ClientId` to their own
Client ID Metadata Document URL. The browser selects the workspace, and the authenticated connection pins its
tenant, actor and connection IDs. Optional identity constraints remain available. See the
[authentication discovery contract](authentication-discovery.md).

Sign-in creates an in-memory P-256 proof key by default. Supply `HumanAuthenticationOptions.ProofKey` for a
non-exportable key of your own. Credentials keep that proof key for refresh and API calls. The consumer owns its
lifetime and persistence: keep it with the session, and dispose it when the session ends.

Native clients register `http://localhost/corfedo/callback` without a port. OpenIddict selects a dynamic callback
port, and the platform accepts that port for the registered localhost path.

## Refresh and renewal

`CorfedoAuthentication.RefreshAsync` performs one refresh and returns replacement credentials without persistence or
API inspection. The consumer must store the replacement before calling `VerifyAsync` or constructing
`new CorfedoClient(credentials)`, and must not replay an ambiguous refresh. Verification checks the same connection
and bounds credential expiry.

A client constructed from a human session alone fails with `AuthenticationRequired` once the access token expires.
Long calls, such as AI run streams, need a renewal callback. The client invokes it shortly before expiry, at most
once at a time, and continues with the credentials it returns. A refresh rotates the refresh token, so the callback
runs under the consumer's own lock. It returns a replacement another process already stored if there is one, and
otherwise refreshes and stores the replacement before returning it. If the callback throws, the client fails that
call and every later call with `ReauthorizationRequired`, with the exception as `InnerException`. It never repeats a
renewal.

```csharp
using var corfedo = new CorfedoClient(session, async (current, ct) =>
{
    await using var stored = await store.LockAsync(ct);              // the consumer's store
    if (stored.Credentials.AccessToken != current.AccessToken) return stored.Credentials;
    var replacement = await CorfedoAuthentication.RefreshAsync(current, cancellationToken: ct);
    await stored.SaveAsync(replacement, ct);
    return replacement;
});
```

## Addressing code

Code is addressed the way developers name it: repository name (canonical `github.com/owner/name` or a unique
`owner/name`), repository-relative path or directory, 1-based inclusive lines and an optional commit `Revision`
(full SHA or a unique prefix of at least 7 hexadecimal characters). Without a revision, reads use the repository's
serving build, and every result reports the commit it read as `Revision`. A requested revision that is no longer
served or retained answers status `stale` with `CurrentRevision`. The server never substitutes another commit.

## Pages

`client.Pages` supplies bounded, single-use traversals of repositories, search results, trees and file symbols.
Requests are deep-copied when the traversal is created. Pages keep status, partial and coverage metadata and
revisions. Tree and symbol continuations stay on the build they started on while it is retained. After that, the
next page is `stale` with `CurrentRevision` and ends the traversal.

## Wire format

JSON request files can use the typed `CorfedoWire.ParseSearchCode` and the corresponding operation helpers.
Requests are closed: unknown fields, enum labels and union kinds are rejected. Responses are open, because later
platform versions add values, so unknown fields are skipped. A response enum is `Open<T>`: `Known` is the member, or
null for a label this version does not know, and `Label` is the label as received. A union value of an unknown kind
is `Unknown…` (such as `UnknownCodeSearchResult`) with its `Kind` and JSON. Both are written back unchanged, also
through an application's own source-generated JSON context, because the models carry their converters. Event
streams skip events of unknown names, so `AiRunEvent` stays closed.

System.Text.Json validates required members, nullable annotations, JSON types and duplicate properties. Semantic
checks cover request bounds, positive repository identities, line and byte ranges, revision syntax and the echoed
path of file, symbol and chunk reads. Query syntax is parsed only by the server. The SDK sends the query text
unchanged.

The API encodes all 64-bit fields as canonical decimal strings. Only the affected properties carry converters, and
ordinary `long` and `ulong` values keep normal JSON number encoding.

The models are generated from the [pinned API contract](../contracts/api-v1.json) and checked in, so ordinary builds
do not run Python. `dev/generate-contract.py` regenerates them. The SDK contains no platform source or internal
assembly.

## Corfedo AI runs

`client.Ai` sends messages to Corfedo AI, which owns the loop, the conversation and the budgets. It needs the
`corfedo:ai:invoke` scope, which sign-in requests only when `HumanAuthenticationOptions.Scopes` includes it, because
it spends the workspace's AI budget. Sending a message also needs the repository read scopes.

`Stream` and `StreamToolResults` return an `AiRunStream`: typed server-sent events and the run's state (status,
answer, citation map, usage, required and pending client tool calls, provisional step text). The answer comes from
`run.completed` or a terminal `run.snapshot`, never from streamed text.

A dropped connection, a stream without data for 30 seconds (twice the 15-second heartbeat maximum) or an expired
credential is recovered inside the call. A message whose `run.started` was lost is sent again with its client
message ID; otherwise the call reattaches after its last sequence. API-key clients renew their token, and
human-session clients renew through their renewal callback. Without one, a human session's stream ends with
`AuthenticationRequired` and the caller reattaches with a new client.

`SendAsync` and `SubmitToolResultsAsync` wait without streaming for at most the credential's remaining lifetime. A
message or tool-result call owns the client tool calls its run turn requires (`RequiredCalls`). `Reattach` and
`GetRunAsync` only report pending calls. The SDK does not deduplicate tool execution; see
[client-owned tools](integrations/client-owned-tools.md).
