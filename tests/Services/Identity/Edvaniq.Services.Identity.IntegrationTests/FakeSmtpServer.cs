using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Edvaniq.Services.Identity.IntegrationTests;

// Speaks just enough SMTP on loopback to take a mail, without TLS
public sealed class FakeSmtpServer : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly Task running;

    public FakeSmtpServer()
    {
        listener.Start();
        running = RunAsync();
    }

    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    // Answers nothing at all, like a service that hangs
    public bool Silent { get; init; }

    // Takes the mail, then hangs
    public bool SilentAfterMail { get; init; }

    // Turns the login down, like a wrong app password
    public bool RefuseLogin { get; init; }

    // Knows no mailbox at all
    public bool RefuseRecipient { get; init; }

    public ConcurrentQueue<string> Commands { get; } = new();

    public ConcurrentQueue<string> Mails { get; } = new();

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        listener.Stop();
        await running;
        stop.Dispose();
    }

    private async Task RunAsync()
    {
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(stop.Token);
                try
                {
                    await TalkAsync(client.GetStream());
                }
                catch (IOException)
                {
                }
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task TalkAsync(NetworkStream stream)
    {
        if (Silent)
        {
            await Task.Delay(Timeout.Infinite, stop.Token);
        }

        using var reader = new StreamReader(stream, Encoding.ASCII);
        await using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
        await writer.WriteLineAsync("220 fake");
        while (await reader.ReadLineAsync(stop.Token) is { } line)
        {
            Commands.Enqueue(line);
            switch (line.Split(' ')[0].ToUpperInvariant())
            {
                case "EHLO":
                    await writer.WriteLineAsync("250-fake");
                    await writer.WriteLineAsync("250 AUTH LOGIN");
                    break;
                case "AUTH":
                    // The user name comes along, the password follows on its own line
                    await writer.WriteLineAsync("334 UGFzc3dvcmQ6");
                    Commands.Enqueue(await reader.ReadLineAsync(stop.Token) ?? "");
                    await writer.WriteLineAsync(RefuseLogin ? "535 5.7.8 not accepted" : "235 ok");
                    break;
                case "MAIL" when RefuseLogin:
                    await writer.WriteLineAsync("530 5.7.0 login first");
                    break;
                case "RCPT" when RefuseRecipient:
                    await writer.WriteLineAsync("550 5.1.1 no such user here");
                    break;
                case "DATA":
                    await writer.WriteLineAsync("354 go");
                    var mail = new StringBuilder();
                    while (await reader.ReadLineAsync(stop.Token) is { } text && text != ".")
                    {
                        mail.Append(text.StartsWith("..", StringComparison.Ordinal) ? text[1..] : text).Append("\r\n");
                    }

                    Mails.Enqueue(mail.ToString());
                    if (SilentAfterMail)
                    {
                        await Task.Delay(Timeout.Infinite, stop.Token);
                    }

                    await writer.WriteLineAsync("250 taken");
                    break;
                case "QUIT":
                    await writer.WriteLineAsync("221 bye");
                    return;
                default:
                    await writer.WriteLineAsync("250 ok");
                    break;
            }
        }
    }
}