using Edvaniq.BuildingBlocks.Application;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Edvaniq.BuildingBlocks.Web;

// Identity asks here for a deleted account (docs/decisions/deletion.md#bestätigung).
public static class DeletedUserEndpoints
{
    private const string IdentityClient = "identity";

    // Only the hash is in the address, the id would end up in logs and traces.
    public static IEndpointConventionBuilder MapDeletedUserStatus(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/internal/deleted-users/{hash:length(64)}", (string hash, IDeletedUsers users) =>
            {
                var state = users.Find(hash);
                return new DeletedUserResponse(state?.DeletedAt, state?.Swept ?? false);
            })
            .RequireInternalClient(IdentityClient);
}

internal sealed record DeletedUserResponse(DateTime? DeletedAt, bool Swept);