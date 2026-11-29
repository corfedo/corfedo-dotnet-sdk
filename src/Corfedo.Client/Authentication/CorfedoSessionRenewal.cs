namespace Corfedo.Client.Authentication;

/// <summary>
/// Replaces a human session's credentials shortly before its access token expires. The consumer owns the session: it refreshes with
/// <see cref="CorfedoAuthentication.RefreshAsync"/> under its own lock, persists the replacement and returns it, or returns a replacement
/// another process already persisted. A refresh rotates the refresh token, so an interrupted one must not be repeated blindly.
/// </summary>
/// <param name="current">The credentials the client uses now.</param>
/// <param name="cancellationToken">Cancelled when the call that needs the credentials is cancelled.</param>
/// <returns>Credentials of the same connection binding.</returns>
/// <remarks>The client invokes it once at a time. If it throws, the client fails this and every later call with
/// <see cref="CorfedoFailure.ReauthorizationRequired"/> carrying the exception as <see cref="Exception.InnerException"/>.</remarks>
public delegate ValueTask<CorfedoCredentials> CorfedoSessionRenewal(CorfedoCredentials current, CancellationToken cancellationToken);
