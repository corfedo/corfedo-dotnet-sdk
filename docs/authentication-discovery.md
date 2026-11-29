# Authentication discovery

Both flows use the trusted HTTPS workspace URL (for example
`https://corfedo.example.com/`) to discover issuer and resource. Human sign-in needs `HumanAuthenticationOptions.ApiBaseUri`.
API-key clients need the API URL and `CorfedoApiKey`; their client ID comes from the key file.

The SDK performs one unauthenticated GET to `api/v1/authentication`, relative to
that workspace URL. The endpoint returns HTTP 200 with `application/json`:

```json
{
  "issuer": "https://corfedo.example.com/",
  "resource": "https://corfedo.example.com/api",
  "dpop": { "algs": ["ES256"] }
}
```

This is a Corfedo API bootstrap contract, not an OAuth token endpoint or a claim
that the API URL equals its audience. The issuer is the workspace's
current URL and the resource is its API.
OpenIddict retrieves issuer discovery metadata and executes OAuth/PKCE.

Discovery never sends credentials, follows redirects or accepts compressed bodies.
Metadata is bounded to 16 KiB and an SDK request deadline. Unknown additive fields
are accepted. Missing/malformed metadata is protocol-incompatible; unavailable
metadata does not trigger guessed defaults or a fallback issuer. Discovery is
always used when signing in or connecting a new API-key client. Renewals retain
the pinned issuer and resource without rediscovery.

A workspace whose address changed names its new URL as the issuer while the
previous URL keeps serving the API. Discovery then writes a
`Trace.TraceWarning` asking to update the configured URL; signing in and API
calls continue to work.

At first human login, `/api/v1/connection` verifies the acquired token and supplies
the browser-selected workspace. An optional expected tenant/actor must match.
All subsequent verification and refreshes retain that exact connection binding.
The SDK owns no persistence or profile naming.

The platform serves this anonymous endpoint from configured OAuth values. It accepts no query parameters or body
and does not process credentials. The exported read API contract is unchanged.

## Client ID

Human sign-in identifies the SDK with a
[Client ID Metadata Document](https://datatracker.ietf.org/doc/draft-ietf-oauth-client-id-metadata-document/)
URL. The default, `HumanAuthenticationOptions.DefaultClientId`, is
`https://clients.corfedo.ai/sdk.json`: a public client with the
`http://localhost/corfedo/callback` redirect (any port), authorization-code and
refresh grants, and DPoP-bound tokens. The workspace issuer fetches that document
when a sign-in starts, so it needs outbound HTTPS to `clients.corfedo.ai`.

Applications may set `HumanAuthenticationOptions.ClientId` to their own document
URL. That document must allow the same redirect, grants and DPoP binding. The
issuer refuses client IDs it cannot resolve.
