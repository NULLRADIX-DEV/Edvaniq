using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;

using Microsoft.Extensions.Options;

namespace Edvaniq.Services.Identity.Infrastructure.Mail;

// Hands mails to a mail service over SMTP, one connection per mail
public sealed class SmtpMailSender(IOptions<MailOptions> options) : IMailSender
{
    public async Task SendAsync(MailMessage message, CancellationToken cancellationToken)
    {
        var smtp = options.Value.Smtp;
        using var mail = new System.Net.Mail.MailMessage(
            new MailAddress(smtp.Sender!, smtp.FromName, Encoding.UTF8), new MailAddress(message.To))
        {
            Subject = message.Subject,
            SubjectEncoding = Encoding.UTF8,
            Body = message.Body,
            BodyEncoding = Encoding.UTF8,
            BodyTransferEncoding = TransferEncoding.QuotedPrintable,
        };

        // Keeps out-of-office replies away
        mail.Headers.Add("Auto-Submitted", "auto-generated");

        using var client = new SmtpClient(smtp.Host, smtp.Port)
        {
            EnableSsl = smtp.RequireTls,
            UseDefaultCredentials = false,
            Credentials = new NetworkCredential(smtp.UserName, smtp.Password),
        };

        // SmtpClient.Timeout does nothing for async sends
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(smtp.Timeout);
        try
        {
            await client.SendMailAsync(mail, limit.Token).WaitAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The mail service did not answer in time.");
        }
    }
}
