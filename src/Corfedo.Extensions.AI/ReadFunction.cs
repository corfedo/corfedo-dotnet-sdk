using System.Text.Json;
using System.Text;
using Corfedo.Client;
using Microsoft.Extensions.AI;

namespace Corfedo.Extensions.AI;

// Upstream owns schemas, argument binding and serialization. This decorator enforces safe failures and output size.
internal sealed class ReadFunction(AIFunction inner, int maximumBytes) : DelegatingAIFunction(inner)
{
    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var result = await base.InvokeCoreAsync(arguments, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (result is JsonElement json && Encoding.UTF8.GetByteCount(json.GetRawText()) > maximumBytes)
                throw new CorfedoAIToolException("OutputTooLarge", "Narrow the query or lower limit/maxBytes. No page entries or continuation were delivered.");
            return result;
        }
        catch (CorfedoClientException error) { throw CorfedoAIToolException.From(error); }
        catch (JsonException) { throw new CorfedoAIToolException("InvalidArguments", "Supply all required arguments with the declared types and bounds."); }
        catch (ArgumentException) { throw new CorfedoAIToolException("InvalidArguments", "Use only declared arguments with the documented types."); }
    }

}
