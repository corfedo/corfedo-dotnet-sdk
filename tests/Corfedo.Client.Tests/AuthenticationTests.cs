using Xunit;

namespace Corfedo.Client.Tests;

public sealed class AuthenticationTests
{
    [Fact] public Task Api_key_assertions_are_signed_fresh_and_bound_to_issuer_and_resource() => AuthScenarios.ApiKeyAsync();
    [Fact] public Task Human_code_flow_uses_pkce_and_dynamic_callback_without_requiring_id_token() => AuthScenarios.HumanAsync();
    [Fact] public Task Human_sign_in_without_a_browser_completes_with_the_pasted_callback_address() => AuthScenarios.HumanAsync(pasted: true);
    [Theory, InlineData(false), InlineData(true)]
    public Task Human_sign_in_holds_a_short_state_in_memory_until_it_ends(bool denied) => AuthScenarios.HumanStateAsync(denied);
    [Theory, InlineData("https://other.example/", false), InlineData(null, false), InlineData("https://other.example/", true)]
    public Task Sign_in_rejects_a_callback_without_the_issuers_iss_before_any_token_request(string? iss, bool error) => AuthScenarios.ForeignIssuerAsync(iss, error);
    [Theory, InlineData(""), InlineData(" "), InlineData("https://clients.example/app.json\n"), InlineData("https://clients.example/\u0085app.json"), InlineData(null)]
    public Task Sign_in_rejects_an_invalid_client_id_before_any_request(string? clientId) => AuthScenarios.InvalidClientIdAsync(clientId!);
    [Fact] public Task Consumer_tokens_resolve_connection_and_reject_identity_mismatches() => AuthScenarios.SuppliedAsync();
    [Fact] public Task Refresh_returns_rotated_credentials_before_separate_binding_verification() => AuthScenarios.RefreshAsync();
    [Fact] public Task Refresh_transport_failures_do_not_claim_a_safe_replay() => AuthScenarios.RefreshFailureAsync();
    [Fact] public Task Api_key_renews_with_a_fresh_assertion_and_rejects_connection_changes() => AuthScenarios.ApiKeyRenewalAsync();
}
