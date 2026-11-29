using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Corfedo.Client.Authentication;

/// <summary>
/// Holds the state token entries of one browser sign-in in memory, so the authorization request carries a short random
/// reference instead of the encrypted flow context. It lives in the sign-in's service provider and is cleared when that is disposed.
/// OpenIddict's client stores only state tokens; members its client does not call are not supported.
/// </summary>
internal sealed class SignInStateStore : IOpenIddictTokenManager, IDisposable
{
    private readonly ConcurrentDictionary<string, Entry> entries = new(StringComparer.Ordinal);

    internal int Count => entries.Count;

    public void Dispose() => entries.Clear();

    private sealed class Entry
    {
        public required string Id { get; init; }
        public string? AuthorizationId { get; set; }
        public DateTimeOffset? CreationDate { get; set; }
        public DateTimeOffset? ExpirationDate { get; set; }
        public string? Payload { get; set; }
        public ImmutableDictionary<string, JsonElement> Properties { get; set; } = ImmutableDictionary<string, JsonElement>.Empty;
        public DateTimeOffset? RedemptionDate { get; set; }
        public string? ReferenceId { get; set; }
        public string? Status { get; set; }
        public string? Type { get; set; }
    }

    private static Entry Of(object token) => token as Entry ?? throw new ArgumentException("Unknown token entry.", nameof(token));

    public ValueTask<object> CreateAsync(OpenIddictTokenDescriptor descriptor, CancellationToken cancellationToken = default)
    {
        var entry = new Entry { Id = Guid.NewGuid().ToString("N") };
        Apply(entry, descriptor);
        entries[entry.Id] = entry;
        return ValueTask.FromResult<object>(entry);
    }

    public ValueTask UpdateAsync(object token, OpenIddictTokenDescriptor descriptor, CancellationToken cancellationToken = default)
    {
        Apply(Of(token), descriptor);
        return ValueTask.CompletedTask;
    }

    public ValueTask PopulateAsync(OpenIddictTokenDescriptor descriptor, object token, CancellationToken cancellationToken = default)
    {
        var entry = Of(token);
        descriptor.AuthorizationId = entry.AuthorizationId;
        descriptor.CreationDate = entry.CreationDate;
        descriptor.ExpirationDate = entry.ExpirationDate;
        descriptor.Payload = entry.Payload;
        descriptor.RedemptionDate = entry.RedemptionDate;
        descriptor.ReferenceId = entry.ReferenceId;
        descriptor.Status = entry.Status;
        descriptor.Type = entry.Type;
        descriptor.Properties.Clear();
        foreach (var property in entry.Properties) descriptor.Properties.Add(property.Key, property.Value);
        return ValueTask.CompletedTask;
    }

    private static void Apply(Entry entry, OpenIddictTokenDescriptor descriptor)
    {
        if (descriptor.ApplicationId is not null || descriptor.Subject is not null)
            throw new NotSupportedException("Sign-in state entries have no application or subject.");
        entry.AuthorizationId = descriptor.AuthorizationId;
        entry.CreationDate = descriptor.CreationDate;
        entry.ExpirationDate = descriptor.ExpirationDate;
        entry.Payload = descriptor.Payload;
        entry.Properties = descriptor.Properties.ToImmutableDictionary(StringComparer.Ordinal);
        entry.RedemptionDate = descriptor.RedemptionDate;
        entry.ReferenceId = descriptor.ReferenceId;
        entry.Status = descriptor.Status;
        entry.Type = descriptor.Type;
    }

    public ValueTask<object?> FindByIdAsync(string identifier, CancellationToken cancellationToken = default)
        => ValueTask.FromResult<object?>(entries.GetValueOrDefault(identifier));

    public ValueTask<object?> FindByReferenceIdAsync(string identifier, CancellationToken cancellationToken = default)
        => ValueTask.FromResult<object?>(entries.Values.FirstOrDefault(entry => string.Equals(entry.ReferenceId, identifier, StringComparison.Ordinal)));

    public ValueTask<bool> TryRedeemAsync(object token, CancellationToken cancellationToken = default)
    {
        var entry = Of(token);
        lock (entry)
        {
            if (entry.Status != Statuses.Valid) return ValueTask.FromResult(false);
            entry.Status = Statuses.Redeemed;
            entry.RedemptionDate = DateTimeOffset.UtcNow;
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<DateTimeOffset?> GetCreationDateAsync(object token, CancellationToken cancellationToken = default) => new(Of(token).CreationDate);
    public ValueTask<DateTimeOffset?> GetExpirationDateAsync(object token, CancellationToken cancellationToken = default) => new(Of(token).ExpirationDate);
    public ValueTask<string?> GetIdAsync(object token, CancellationToken cancellationToken = default) => new(Of(token).Id);
    public ValueTask<string?> GetPayloadAsync(object token, CancellationToken cancellationToken = default) => new(Of(token).Payload);
    public ValueTask<string?> GetReferenceIdAsync(object token, CancellationToken cancellationToken = default) => new(Of(token).ReferenceId);
    public ValueTask<string?> GetTypeAsync(object token, CancellationToken cancellationToken = default) => new(Of(token).Type);
    public ValueTask<string?> GetStatusAsync(object token, CancellationToken cancellationToken = default) => new(Of(token).Status);
    public ValueTask<bool> HasStatusAsync(object token, string status, CancellationToken cancellationToken = default)
        => new(string.Equals(Of(token).Status, status, StringComparison.Ordinal));
    public ValueTask<bool> HasTypeAsync(object token, string type, CancellationToken cancellationToken = default)
        => new(string.Equals(Of(token).Type, type, StringComparison.Ordinal));
    public ValueTask<bool> HasTypeAsync(object token, ImmutableArray<string> types, CancellationToken cancellationToken = default)
        => new(types.Contains(Of(token).Type!, StringComparer.Ordinal));

    private static NotSupportedException Unsupported() => new("Sign-in state entries support only OpenIddict's state token operations.");

    public ValueTask<long> CountAsync(CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask<long> CountAsync<TResult>(Func<IQueryable<object>, IQueryable<TResult>> query, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask CreateAsync(object token, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask DeleteAsync(object token, CancellationToken cancellationToken = default) => throw Unsupported();
    public IAsyncEnumerable<object> FindAsync(string? subject, string? client, string? status, string? type, CancellationToken cancellationToken = default) => throw Unsupported();
    public IAsyncEnumerable<object> FindByApplicationIdAsync(string identifier, CancellationToken cancellationToken = default) => throw Unsupported();
    public IAsyncEnumerable<object> FindByAuthorizationIdAsync(string identifier, CancellationToken cancellationToken = default) => throw Unsupported();
    public IAsyncEnumerable<object> FindBySubjectAsync(string subject, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask<string?> GetApplicationIdAsync(object token, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask<TResult?> GetAsync<TResult>(Func<IQueryable<object>, IQueryable<TResult>> query, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask<TResult?> GetAsync<TState, TResult>(Func<IQueryable<object>, TState, IQueryable<TResult>> query, TState state, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask<string?> GetAuthorizationIdAsync(object token, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask<ImmutableDictionary<string, JsonElement>> GetPropertiesAsync(object token, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask<DateTimeOffset?> GetRedemptionDateAsync(object token, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask<string?> GetSubjectAsync(object token, CancellationToken cancellationToken = default) => throw Unsupported();
    public IAsyncEnumerable<object> ListAsync(int? count = null, int? offset = null, CancellationToken cancellationToken = default) => throw Unsupported();
    public IAsyncEnumerable<TResult> ListAsync<TResult>(Func<IQueryable<object>, IQueryable<TResult>> query, CancellationToken cancellationToken = default) => throw Unsupported();
    public IAsyncEnumerable<TResult> ListAsync<TState, TResult>(Func<IQueryable<object>, TState, IQueryable<TResult>> query, TState state, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask PopulateAsync(object token, OpenIddictTokenDescriptor descriptor, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask<long> PruneAsync(DateTimeOffset threshold, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask<long> RevokeAsync(string? subject, string? client, string? status, string? type, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask<long> RevokeByApplicationIdAsync(string identifier, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask<long> RevokeByAuthorizationIdAsync(string identifier, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask<long> RevokeBySubjectAsync(string subject, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask<bool> TryRejectAsync(object token, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask<bool> TryRevokeAsync(object token, CancellationToken cancellationToken = default) => throw Unsupported();
    public ValueTask UpdateAsync(object token, CancellationToken cancellationToken = default) => throw Unsupported();
    public IAsyncEnumerable<ValidationResult> ValidateAsync(object token, CancellationToken cancellationToken = default) => throw Unsupported();
}
