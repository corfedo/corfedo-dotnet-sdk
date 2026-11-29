# API keys

An API-key file contains the trusted HTTPS workspace URL, client and connection
binding, and a private P-256 key. Operators generate it with `api-key create` or
`api-key set-keys`, supplying `KeyFile`; the target must not exist and Unix files
are 0600. Only public keys reach the platform. Failed provisioning removes the file.

The unversioned file is a strict JSON object:

```json
{
  "type": "corfedo_api_key",
  "apiBaseUri": "https://corfedo.example.com/",
  "clientId": "ck_example",
  "clientConnectionId": "33333333-3333-3333-3333-333333333333",
  "tenantId": "22222222-2222-2222-2222-222222222222",
  "actorId": "11111111-1111-1111-1111-111111111111",
  "key": {
    "kty": "EC", "crv": "P-256", "kid": "<RFC 7638 thumbprint>",
    "x": "<base64url>", "y": "<base64url>", "d": "<base64url>"
  }
}
```

`kid` must match the public coordinates' RFC 7638 thumbprint. The private scalar
must produce those coordinates. Unknown, missing and duplicate members are rejected;
all coordinates use canonical unpadded base64url. Files are bounded to 64 KiB and
strict UTF-8. The API URL and all connection IDs must be valid.

```csharp
using var client = await CorfedoClient.FromApiKeyFileAsync(keyPath);
await client.Connection.GetAsync(); // Optional fail-fast verification.
```

Construction performs no network I/O. The first operation discovers issuer/resource,
signs an ES256 client assertion and requests the key's capabilities without a scope
parameter. It verifies `/api/v1/connection` against every key-file binding ID.
Concurrent operations share one connection attempt. Failed or cancelled initial
attempts cache nothing. Renewal starts with fewer than 30 seconds remaining,
retains the issuer/resource and verifies the fixed connection again. A changed
renewal binding quarantines the client.

Each client owns an in-memory P-256 proof key distinct from the assertion key.
Token requests carry DPoP proofs and require `token_type=DPoP`. API requests use
`Authorization: DPoP` and fresh proofs binding method, URL without query and token
hash. A copied access token without the proof key cannot access the API.

One immutable `CorfedoApiKey` can be shared by clients; each owns and disposes its
signing/proof keys. Protect the file as a credential. Losing it requires rotation:
the platform cannot retrieve private keys. `api-key set-keys` retains registered
keys by ID and adds public keys, with a final set of one or two. Retiring a key
blocks new assertions; existing access tokens retain their expiry. Revocation
invalidates the connection and every token issued under it.
