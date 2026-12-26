using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.Application;

// The state of the AI provider as the worker last saw it, null when nobody asked lately
public interface IAiProviderStatus
{
    Task<AiProviderCheck?> CurrentAsync(CancellationToken cancellationToken);
}