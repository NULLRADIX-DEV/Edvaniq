using System.Net;
using System.Net.Mail;

using Microsoft.Extensions.Options;

namespace Edvaniq.Services.Identity.Infrastructure.Mail;

// How Identity sends its mails (#248), section Mail.
public sealed class MailOptions
{
    public const string Section = "Mail";

    public MailProvider Provider { get; set; } = MailProvider.None;

    // The address of the web app the links in a mail lead to, like https://app.example.org/. Always required, so the
    // links are right from the first mail on. HTTPS, only a loopback address may use HTTP for local runs.
    public string? PublicBaseUrl { get; set; }

    // Whether the worker sends the mails in the background. Tests switch it off and send by hand.
    public bool Dispatch { get; set; } = true;

    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(10);

    // Only read with MailProvider.Smtp
    public SmtpOptions Smtp { get; set; } = new();

    public Uri BaseAddress => new(PublicBaseUrl!.EndsWith('/') ? PublicBaseUrl : PublicBaseUrl + "/");
}

public enum MailProvider
{
    // No mail service set up, mails wait in the outbox until they expire
    None,

    // Keeps the mails in memory and sends nothing, for tests and local runs.
    Recording,

    // Any mail service that takes mails over SMTP with STARTTLS.
    Smtp,
}

public sealed class SmtpOptions
{
    public string? Host { get; set; }

    // 587 speaks STARTTLS, port 465 with TLS from the first byte does not work here
    public int Port { get; set; } = 587;

    public string? UserName { get; set; }

    public string? Password { get; set; }

    // The user name if empty, most free services only take their own address
    public string? FromAddress { get; set; }

    public string FromName { get; set; } = "Edvaniq";

    // Off only for a test server on a loopback IP
    public bool RequireTls { get; set; } = true;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    public string? Sender => string.IsNullOrWhiteSpace(FromAddress) ? UserName : FromAddress;
}

public sealed class MailOptionsValidation : IValidateOptions<MailOptions>
{
    public ValidateOptionsResult Validate(string? name, MailOptions options) =>
        !IsWebAddress(options)
            ? ValidateOptionsResult.Fail($"{MailOptions.Section}:PublicBaseUrl must be the absolute HTTPS address of the web app, without query or fragment.")
            : options.Provider == MailProvider.Smtp && SmtpProblem(options.Smtp) is { } problem
                ? ValidateOptionsResult.Fail($"{MailOptions.Section}:{nameof(MailOptions.Smtp)}:{problem}")
                : ValidateOptionsResult.Success;

    // Names the setting only, never its value
    private static string? SmtpProblem(SmtpOptions smtp) => smtp switch
    {
        _ when string.IsNullOrWhiteSpace(smtp.Host) => "Host is missing.",
        { Port: < 1 or > 65535 } => "Port must be between 1 and 65535.",
        { Port: 465 } => "Port must speak STARTTLS, usually 587.",
        _ when string.IsNullOrWhiteSpace(smtp.UserName) => "UserName is missing.",
        _ when string.IsNullOrWhiteSpace(smtp.Password) => "Password is missing.",
        _ when !MailAddress.TryCreate(smtp.Sender, out _) => "FromAddress must be a mail address.",
        _ when smtp.Timeout <= TimeSpan.Zero => "Timeout must be positive.",
        _ when !smtp.RequireTls && !IsLoopback(smtp.Host) => "RequireTls may only be off for a server on this machine.",
        _ => null,
    };

    private static bool IsLoopback(string host) => IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);

    private static bool IsWebAddress(MailOptions options) =>
        Uri.TryCreate(options.PublicBaseUrl, UriKind.Absolute, out var address)
        && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp && address.IsLoopback)
        && string.IsNullOrEmpty(address.Query) && string.IsNullOrEmpty(address.Fragment) && string.IsNullOrEmpty(address.UserInfo);
}