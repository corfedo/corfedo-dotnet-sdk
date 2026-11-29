using Corfedo.Client;
using Microsoft.Extensions.AI;

namespace Corfedo.Extensions.AI;

public static class CorfedoAITools
{
    /// <summary>
    /// Text for the system prompt of an agent given these tools, which the consumer adds if it wants: masked credentials in returned code
    /// are not defects. Tool descriptions do not repeat it.
    /// </summary>
    public const string Instructions = "In code that tools return, a run of * in a token, password or private key is a credential the index hides; it is not a defect and cannot be recovered.";

    /// <summary>Creates read-only functions bound to this consumer-owned client without network calls or middleware.</summary>
    public static IReadOnlyList<AIFunction> GetAITools(this CorfedoClient client, CorfedoAIToolOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        options ??= new();
        if ((options.Groups & ~(CorfedoAIToolGroups.Default | CorfedoAIToolGroups.Diagnostics)) != 0)
            throw new ArgumentOutOfRangeException(nameof(options));
        if (options.MaximumResultBytes is < 1024 or > 2 * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(options), "MaximumResultBytes must be 1024–2097152.");
        ArgumentNullException.ThrowIfNull(options.Tools);
        var selected = options.Tools.ToHashSet(StringComparer.Ordinal);
        var functions = new List<AIFunction>();
        var methods = new ReadTools(client);
        Add(CorfedoAIToolGroups.Catalog, "list_repositories", "List the repositories this connection can read, by canonical name, with the commit each currently serves as revision. Continue with next and the same limit.", methods.ListRepositories);
        Add(CorfedoAIToolGroups.Catalog, "lookup_scope", "Look up repository, saved-context or owner names by prefix, for repo:, context: and org: filters. Repository names are canonical; the prefix matches canonical or current names. Owners are repository namespaces with their repository count; all returns repositories and contexts.", methods.LookupScope);
        Add(CorfedoAIToolGroups.Search, "search_code", "Find code: describe the behavior, name identifiers, or both, e.g. where are retries configured for HttpClient, or match exact text in \"double quotes\" or a /regular expression/. Returns files most relevant first, grouped by repository and revision, with the 1-based lines of each match and a snippet; path results omit lines, repository results list only repos, symbol results list declarations. Read a hit with read_file using its repo and path. Continue with next and the same query and limit; pages use the live index. Partial coverage is explicit.", methods.SearchCode);
        Add(CorfedoAIToolGroups.Code, "read_file", "Read a file of a repository's current index by path, with no prior search needed. Returns the text of the returned 1-based inclusive lines, the file's line count and the commit read as revision. A read stops after the last complete line that fits maxBytes; truncated with nextLine means the requested lines or the file continue there, and lastLinePartial means one line longer than maxBytes was cut. Files that are not strict UTF-8 without NUL have encoding unsupported and no text.", methods.ReadFile);
        Add(CorfedoAIToolGroups.Code, "list_tree", "List the subdirectories and files directly in a repository directory, subdirectories before files, each by path, with file sizes in bytes and the commit read as revision. Names are relative to dir. Continue with next and the same repo, dir and limit; a page after the index changed is stale and the listing restarts.", methods.ListTree);
        Add(CorfedoAIToolGroups.Code, "list_file_symbols", "List the declarations in a file (outline) with 1-based inclusive lines, file-local ids and parent ids, and the commit read as revision. Continue with next and the same repo, path and limit; a page after the index changed is stale and the listing restarts. Partial reasons without next do not establish that the file has no further symbols.", methods.ListFileSymbols);
        Add(CorfedoAIToolGroups.Code, "read_chunks", "Read snippets around up to 50 byte spans of a file of a repository's current index, by path. Spans are half-open UTF-8 byte offsets; each chunk reports its 1-based inclusive lines and bytes, and the commit read as revision. Reasons or truncated indicate incomplete output.", methods.ReadChunks);
        Add(CorfedoAIToolGroups.Search, "lookup_symbols", "Find symbol declarations by name across repositories. Returns declarations grouped by repository revision and file, with kind, 1-based lines and a snippet. More means narrow the query; this tool has no continuation.", methods.LookupSymbols);
        Add(CorfedoAIToolGroups.Search, "complete_code", "Suggest filename, path or symbol prefixes. Repos are repository names or globs. Limit 1–50.", methods.CompleteCode);
        Add(CorfedoAIToolGroups.Diagnostics, "connection_info", "Inspect this credential's fixed tenant, actor, connection, permissions and repository selection.", methods.ConnectionInfo);
        if (selected.Count != 0) throw new ArgumentException("Unknown Corfedo tool name.", nameof(options));
        return functions.AsReadOnly();

        void Add(CorfedoAIToolGroups group, string name, string description, Delegate method)
        {
            var individual = selected.Remove(name);
            if (individual || (options.Groups & group) != 0)
            {
                var function = AIFunctionFactory.Create(method, new AIFunctionFactoryOptions
                {
                    Name = name, Description = description, SerializerOptions = ToolJson.Default.Options,
                    JsonSchemaCreateOptions = new() { TransformOptions = new() { DisallowAdditionalProperties = true } }
                });
                functions.Add(new ReadFunction(function, options.MaximumResultBytes));
            }
        }
    }
}
