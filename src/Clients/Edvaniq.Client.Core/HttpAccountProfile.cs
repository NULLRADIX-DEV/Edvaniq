using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Edvaniq.Client.Core;

// One call per account, the name stays in memory only and a failure isn't kept
public sealed class HttpAccountProfile(HttpClient http) : IAccountProfile
{
    public const string Path = "api/identity/accounts/me";

    private (string Account, Task<string?> Name)? known;

    public async Task<string?> NameAsync(string account, CancellationToken cancellationToken = default)
    {
        var current = known;
        if (current is not { } entry || entry.Account != account)
        {
            entry = (account, LoadAsync(cancellationToken));
            known = entry;
        }

        var name = await entry.Name;
        if (name is null && known is { } stored && stored.Account == account && stored.Name == entry.Name)
        {
            known = null;
        }

        return name;
    }

    public void Forget() => known = null;

    private async Task<string?> LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(Path, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var profile = await response.Content.ReadFromJsonAsync(ProfileJson.Default.Profile, cancellationToken);
            return string.IsNullOrWhiteSpace(profile?.Name) ? null : profile.Name;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or NotSupportedException
            or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}

internal sealed record Profile(string? Name = null);

// Source-generated for the trimmed browser app.
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Profile))]
internal sealed partial class ProfileJson : JsonSerializerContext;