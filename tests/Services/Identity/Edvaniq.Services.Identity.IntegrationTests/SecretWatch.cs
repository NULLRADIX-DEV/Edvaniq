using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using Edvaniq.Services.Identity.Infrastructure.Mail;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Identity.IntegrationTests;

// #265: every secret Identity sees in a test, checked against its log when the factory goes away
public sealed partial class SecretWatch
{
    // Shorter values are no valid password, and would turn up in log lines by chance.
    public const int MinimumLength = 8;

    private static readonly HashSet<string> SecretFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "currentPassword", "newPassword", "token", "client_secret", "inviteCode", "access_token",
    };

    private readonly ConcurrentDictionary<string, byte> values = new(StringComparer.Ordinal);

    // Down to Debug, stricter than the server's log.
    public TestLogs Logs { get; } = new(LogLevel.Debug);

    public void Watch(string? value)
    {
        if (value is { Length: >= MinimumLength })
        {
            values.TryAdd(value, 0);
        }
    }

    // The link tokens in mail texts.
    public void WatchLinks(string body)
    {
        foreach (Match link in LinkToken().Matches(body))
        {
            Watch(Uri.UnescapeDataString(link.Groups[1].Value));
        }
    }

    // Each log line with a watched value, the values masked so the report itself shows none.
    public IReadOnlyList<string> Leaks()
    {
        var watched = values.Keys.OrderByDescending(value => value.Length).ToList();
        return [.. Logs.Entries
            .Select(entry => (entry, found: watched.Where(value => entry.Text.Contains(value, StringComparison.OrdinalIgnoreCase)).ToList()))
            .Where(item => item.found.Count > 0)
            .Select(item => $"{string.Join(", ", item.found.Select(Mask))} in {item.entry.Category} [{item.entry.EventName}]: {Masked(item.entry.Message, watched)}")];
    }

    public static string Mask(string value) => $"\"{value[..2]}…\" ({value.Length} chars)";

    internal IStartupFilter Recorder() => new RecordingStartup(this);

    internal IMailSender Watching(IMailSender sender) => new WatchingSender(this, sender);

    private static string Masked(string text, IEnumerable<string> watched) =>
        watched.Aggregate(text, (current, value) => current.Replace(value, Mask(value), StringComparison.OrdinalIgnoreCase));

    private async Task RecordAsync(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        if (request.Headers.Authorization.ToString() is { Length: > 7 } authorization
            && authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            Watch(authorization[7..].Trim());
        }

        if (request.HasFormContentType)
        {
            request.EnableBuffering();
            try
            {
                foreach (var (key, field) in await request.ReadFormAsync(context.RequestAborted))
                {
                    if (SecretFields.Contains(key))
                    {
                        Watch(field.ToString());
                    }
                }
            }
            catch (InvalidDataException)
            {
                // A broken form is the endpoint's to refuse, it reads it again from the start.
                request.Body.Position = 0;
                context.Features.Set<IFormFeature>(new FormFeature(request));
            }
        }
        else if (request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
        {
            request.EnableBuffering();
            WatchJson(await new StreamReader(request.Body, Encoding.UTF8, leaveOpen: true).ReadToEndAsync(context.RequestAborted));
            request.Body.Position = 0;
        }

        if (!request.Path.StartsWithSegments("/connect/token"))
        {
            await next(context);
            return;
        }

        var body = context.Response.Body;
        using var copy = new MemoryStream();
        context.Response.Body = copy;
        try
        {
            await next(context);
        }
        finally
        {
            context.Response.Body = body;
            WatchJson(Encoding.UTF8.GetString(copy.ToArray()));
            copy.Position = 0;
            await copy.CopyToAsync(body, context.RequestAborted);
        }
    }

    private void WatchJson(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            WatchFields(document.RootElement);
        }
        catch (JsonException)
        {
        }
    }

    private void WatchFields(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String && SecretFields.Contains(property.Name))
                {
                    Watch(property.Value.GetString());
                }

                WatchFields(property.Value);
            }
        }
    }

    [GeneratedRegex(@"#t=(\S+)")]
    private static partial Regex LinkToken();

    private sealed class WatchingSender(SecretWatch watch, IMailSender sender) : IMailSender
    {
        public Task SendAsync(MailMessage message, CancellationToken cancellationToken)
        {
            watch.WatchLinks(message.Body);
            return sender.SendAsync(message, cancellationToken);
        }
    }

    private sealed class RecordingStartup(SecretWatch watch) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) => watch.RecordAsync(context, following));
            next(app);
        };
    }
}