using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Edvaniq.Client.Core;

public sealed class HttpRegistration(HttpClient http) : IRegistration
{
    public const string Path = "api/identity/accounts";
    public const string LegalVersionsPath = "api/identity/legal-versions";

    // Identity's codes, each with its field and our own sentence as fallback.
    private static readonly Dictionary<string, (string Field, string Fallback)> Refusals = new()
    {
        ["email_invalid"] = (RegistrationFields.Email, "Diese E-Mail-Adresse stimmt so nicht."),
        ["password_rules"] = (RegistrationFields.Password, "Dieses Passwort passt nicht zu den Regeln."),
        ["invite_missing"] = (RegistrationFields.InviteCode, "Gib deinen Einladungscode ein."),
        ["invite_invalid"] = (RegistrationFields.InviteCode, "Diesen Einladungscode gibt es nicht."),
        ["invite_redeemed"] = (RegistrationFields.InviteCode, "Dieser Einladungscode wurde schon benutzt."),
        ["invite_revoked"] = (RegistrationFields.InviteCode, "Dieser Einladungscode gilt nicht mehr."),
        ["pseudonym_invalid"] = (RegistrationFields.Pseudonym, "Dieser Spitzname geht so nicht."),
        ["birth_year_invalid"] = (RegistrationFields.BirthYear, "Dieses Geburtsjahr stimmt so nicht."),
        ["consent_missing"] = (RegistrationFields.Consent, "Stimm den Nutzungsbedingungen und dem Datenschutzhinweis zu."),
        ["consent_outdated"] = (RegistrationFields.Consent, "Die Texte haben sich gerade geändert. Lies sie und stimm noch einmal zu."),
    };

    public Task<CallOutcome<LegalVersions>> LegalVersionsAsync(CancellationToken cancellationToken = default) =>
        HostCall.GuardAsync(
            async () =>
            {
                using var response = await http.GetAsync(LegalVersionsPath, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    return CallOutcome<LegalVersions>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken));
                }

                var versions = await response.Content.ReadFromJsonAsync(RegistrationJson.Default.LegalVersions, cancellationToken);
                return versions is { TermsVersion.Length: > 0, PrivacyVersion.Length: > 0 }
                    ? CallOutcome<LegalVersions>.Ok(versions)
                    : CallOutcome<LegalVersions>.Failed();
            },
            cancellationToken);

    public Task<CallOutcome<MailSent>> RegisterAsync(NewAccount account, LegalVersions accepted, CancellationToken cancellationToken = default) =>
        HostCall.GuardAsync(
            async () =>
            {
                var body = new RegistrationBody(
                    account.Email, account.Password, account.InviteCode, account.Pseudonym, account.BirthYear,
                    accepted.TermsVersion, accepted.PrivacyVersion);
                using var response = await http.PostAsJsonAsync(Path, body, RegistrationJson.Default.RegistrationBody, cancellationToken);
                switch (response.StatusCode)
                {
                    case HttpStatusCode.Accepted:
                        var answer = await MailAnswer.ReadAsync(response, cancellationToken);
                        return CallOutcome<MailSent>.Ok(new MailSent(answer.MailDelayed, answer.Note));
                    case HttpStatusCode.TooManyRequests:
                        return new CallOutcome<MailSent>(
                            CallResult.Limited, Messages: await MailAnswer.DetailAsync(response, cancellationToken) is { } detail ? [detail] : []);
                    case HttpStatusCode.BadRequest:
                        var problem = await ReadAsync(response, cancellationToken);
                        if (problem?.Code is not { } code || !Refusals.TryGetValue(code, out var known))
                        {
                            return CallOutcome<MailSent>.Failed(ProblemTrace.Check(problem?.TraceId));
                        }

                        var sentence = ProblemTitle.Sentence(problem.Title) ?? known.Fallback;
                        return new CallOutcome<MailSent>(
                            CallResult.Rejected, Messages: [sentence], FieldErrors: new Dictionary<string, string> { [known.Field] = sentence });
                    default:
                        return CallOutcome<MailSent>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken));
                }
            },
            cancellationToken);

    // Nothing for a non-problem body, an HTML page from a proxy for instance.
    private static async Task<RegistrationProblem?> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/problem+json", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            return await response.Content.ReadFromJsonAsync(RegistrationJson.Default.RegistrationProblem, cancellationToken);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

internal sealed record RegistrationBody(
    string Email, string Password, string InviteCode, string Pseudonym, int BirthYear, string AcceptedTermsVersion, string AcceptedPrivacyVersion);

internal sealed record RegistrationProblem(string? Code = null, string? Title = null, string? TraceId = null);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(LegalVersions))]
[JsonSerializable(typeof(RegistrationBody))]
[JsonSerializable(typeof(RegistrationProblem))]
internal sealed partial class RegistrationJson : JsonSerializerContext;