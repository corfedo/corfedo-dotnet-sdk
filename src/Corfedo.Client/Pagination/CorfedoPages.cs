using System.Runtime.CompilerServices;
using Corfedo.Client.Models;
using Corfedo.Client.Serialization;

namespace Corfedo.Client.Pagination;

public sealed record PageTraversalOptions
{
    public int MaximumPages { get; init; } = 100;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);
    internal void Validate()
    {
        if (MaximumPages is < 1 or > 10000 || Timeout <= TimeSpan.Zero || Timeout > TimeSpan.FromMinutes(30))
            throw new ArgumentOutOfRangeException(nameof(MaximumPages), "Specify a bounded page count and traversal timeout.");
    }
}

/// <summary>Bounded, single-use page traversal. Each page retains its status, coverage and partial-result metadata.</summary>
public sealed class CorfedoPages
{
    private readonly CorfedoClient client;
    internal CorfedoPages(CorfedoClient client) => this.client = client;

    public IAsyncEnumerable<CodeSearchPage> SearchAsync(SearchCode request, PageTraversalOptions? options = null)
    {
        var snapshot = CorfedoWire.ParseSearchCode(CorfedoWire.Serialize(request));
        return Traverse(ct => client.Search.SearchAsync(snapshot, ct), page => page.Continuation,
            cursor => snapshot.Continuation = cursor, snapshot.Continuation, options);
    }

    public IAsyncEnumerable<CodeTreePage> TreeAsync(ListCodeTree request, PageTraversalOptions? options = null)
    {
        var snapshot = CorfedoWire.ParseListCodeTree(CorfedoWire.Serialize(request));
        return Traverse(ct => client.Code.ListTreeAsync(snapshot, ct), page => page.Continuation,
            cursor => snapshot.Continuation = cursor, snapshot.Continuation, options);
    }

    public IAsyncEnumerable<CodeSymbolPage> FileSymbolsAsync(ListCodeSymbols request, PageTraversalOptions? options = null)
    {
        var snapshot = CorfedoWire.ParseListCodeSymbols(CorfedoWire.Serialize(request));
        return Traverse(ct => client.Code.ListSymbolsAsync(snapshot, ct), page => page.Continuation,
            cursor => snapshot.Continuation = cursor, snapshot.Continuation, options);
    }

    public IAsyncEnumerable<DependencyPage> DependenciesAsync(ListDependencies request, PageTraversalOptions? options = null)
    {
        var snapshot = CorfedoWire.ParseListDependencies(CorfedoWire.Serialize(request));
        return Traverse(ct => client.Dependencies.ListAsync(snapshot, ct), page => page.NextCursor,
            cursor => snapshot.Cursor = cursor, snapshot.Cursor, options);
    }

    /// <summary>Later pages keep to the usage revision of the first; a changed revision fails with the server code <c>conflict</c>.</summary>
    public IAsyncEnumerable<PackageUsePage> PackageUsesAsync(ListPackageUses request, PageTraversalOptions? options = null)
    {
        var snapshot = CorfedoWire.ParseListPackageUses(CorfedoWire.Serialize(request));
        return Traverse(ct => client.Packages.ListUsesAsync(snapshot, ct), page =>
        {
            snapshot.Revision ??= page.Revision;
            return page.NextCursor;
        }, cursor => snapshot.Cursor = cursor, snapshot.Cursor, options);
    }

    public IAsyncEnumerable<SecurityFindingPage> SecurityFindingsAsync(ListSecurityFindings request, PageTraversalOptions? options = null)
    {
        var snapshot = CorfedoWire.ParseListSecurityFindings(CorfedoWire.Serialize(request));
        return Traverse(ct => client.Security.ListFindingsAsync(snapshot, ct), page => page.NextCursor,
            cursor => snapshot.Cursor = cursor, snapshot.Cursor, options);
    }

    public IAsyncEnumerable<AdvisoryPage> AdvisoriesAsync(ListAdvisories request, PageTraversalOptions? options = null)
    {
        var snapshot = CorfedoWire.ParseListAdvisories(CorfedoWire.Serialize(request));
        return Traverse(ct => client.Security.ListAdvisoriesAsync(snapshot, ct), page => page.NextCursor,
            cursor => snapshot.Cursor = cursor, snapshot.Cursor, options);
    }

    /// <summary>Repository pages, from <paramref name="cursor"/> when given.</summary>
    public IAsyncEnumerable<RepositoryPage> RepositoriesAsync(int limit = 25, string? cursor = null, PageTraversalOptions? options = null)
    {
        if (limit is < 1 or > 100 || cursor is { Length: 0 })
            throw new CorfedoClientException(CorfedoFailure.InvalidRequest, "listRepositories");
        var position = cursor;
        return Traverse(ct => client.Repositories.ListAsync(limit, position, ct), page => page.NextCursor, next => position = next, position, options);
    }

    private static IAsyncEnumerable<T> Traverse<T>(Func<CancellationToken, Task<T>> fetch,
        Func<T, string?> next, Action<string?> advance, string? initial, PageTraversalOptions? options)
    {
        var bounds = options ?? new();
        bounds.Validate();
        var started = 0;
        return Iterate();

        async IAsyncEnumerable<T> Iterate([EnumeratorCancellation] CancellationToken ct = default)
        {
            if (Interlocked.Exchange(ref started, 1) != 0)
                throw new InvalidOperationException("Create a new traversal for each enumeration.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(bounds.Timeout);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (initial is not null) seen.Add(initial);
            for (var count = 0; ; count++)
            {
                T page;
                try { page = await fetch(deadline.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                { throw new CorfedoClientException(CorfedoFailure.DeadlineExceeded, "pageTraversal"); }
                // Capture continuation before yielding: consumer changes to a page cannot retarget the traversal.
                var cursor = next(page);
                yield return page;
                if (cursor is null) yield break;
                if (!seen.Add(cursor)) throw new CorfedoClientException(CorfedoFailure.ContinuationInvalid, "pageTraversal");
                if (count + 1 >= bounds.MaximumPages)
                    throw new CorfedoClientException(CorfedoFailure.PaginationLimitReached, "pageTraversal");
                advance(cursor);
            }
        }
    }
}
