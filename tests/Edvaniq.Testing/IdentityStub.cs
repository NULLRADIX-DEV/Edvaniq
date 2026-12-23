using System.Net;
using System.Net.Http.Json;

using Microsoft.AspNetCore.WebUtilities;

namespace Edvaniq.Testing;

// Identity's token endpoint for a service's own token
public sealed class IdentityStub : HttpMessageHandler
{
    public const string ClientSecret = "internal-client-secret-of-the-tests";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
        return request.RequestUri!.AbsolutePath == "/connect/token" && form["grant_type"] == "client_credentials" && form["client_secret"] == ClientSecret
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new Dictionary<string, object>
                {
                    ["access_token"] = TestTokens.CreateForClient(form["client_id"].ToString()),
                    ["expires_in"] = 300,
                }),
            }
            : new HttpResponseMessage(HttpStatusCode.BadRequest);
    }
}