namespace Corfedo.Client.Http;

internal static class EndpointPolicy
{
    internal static void ValidateBase(Uri value)
    {
        if (!value.IsAbsoluteUri || value.Scheme != Uri.UriSchemeHttps || value.Host.Length == 0
            || value.UserInfo.Length != 0 || value.Query.Length != 0 || value.Fragment.Length != 0
            || !value.AbsolutePath.EndsWith('/') || value.OriginalString.Contains('\\')
            || value.OriginalString.Contains('%') || value.OriginalString.Split('/').Any(part => part is "." or ".."))
            throw new ArgumentException("API base must be an HTTPS deployment prefix ending in slash.");
    }

    internal static void ValidateIdentity(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || value.Contains('\\') || value.Any(char.IsControl))
            throw new ArgumentException("Issuer and resource must be explicit HTTPS identifiers.");
    }

    internal static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        MaxResponseHeadersLength = 32
    };
}
