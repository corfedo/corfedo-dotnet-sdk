namespace Corfedo.Client;

public sealed record CorfedoClientOptions
{
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public int MaximumRequestBytes { get; init; } = 256 * 1024;
    public int MaximumResponseBytes { get; init; } = 16 * 1024 * 1024;
    public int MaximumErrorBytes { get; init; } = 64 * 1024;

    internal void Validate()
    {
        if (RequestTimeout <= TimeSpan.Zero || RequestTimeout > TimeSpan.FromMinutes(5)
            || MaximumRequestBytes is < 1 or > 256 * 1024
            || MaximumResponseBytes is < 1 or > 64 * 1024 * 1024
            || MaximumErrorBytes is < 1 or > 64 * 1024)
            throw new ArgumentException("Client bounds are outside the supported range.");
    }
}
