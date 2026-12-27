using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Answers only on demand and remembers the calls under way together
internal sealed class SlowHost(Func<string, string> answer) : HttpMessageHandler
{
    private readonly Lock gate = new();
    private readonly List<(string Path, TaskCompletionSource Release)> open = [];
    private readonly List<string> asked = [];
    private Func<string, bool> answers = _ => false;
    private string[] most = [];

    public string[] Asked => Read(() => asked.ToArray());

    public string[] Open => Read(() => open.Select(call => call.Path).ToArray());

    // The largest number of calls at once
    public string[] Most => Read(() => most);

    public HttpClient Client(CallLimit limit, TimeSpan? timeout = null) =>
        new(new CallLimitHandler(limit, timeout) { InnerHandler = this }, disposeHandler: false)
        {
            BaseAddress = new Uri("https://edvaniq.test/"),
            Timeout = Timeout.InfiniteTimeSpan,
        };

    // Those under way and all that still come
    public void Answer(Func<string, bool> paths)
    {
        TaskCompletionSource[] ready;
        lock (gate)
        {
            answers = paths;
            ready = [.. open.Where(call => paths(call.Path)).Select(call => call.Release)];
        }

        foreach (var release in ready)
        {
            release.TrySetResult();
        }
    }

    public void AnswerFirst()
    {
        TaskCompletionSource first;
        lock (gate)
        {
            first = open[0].Release;
        }

        first.TrySetResult();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            asked.Add(path);
            open.Add((path, release));
            most = open.Count > most.Length ? [.. open.Select(call => call.Path)] : most;
            if (answers(path))
            {
                release.SetResult();
            }
        }

        try
        {
            await release.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer(path), Encoding.UTF8, "application/json") };
        }
        finally
        {
            lock (gate)
            {
                open.RemoveAll(call => call.Release == release);
            }
        }
    }

    private T Read<T>(Func<T> value)
    {
        lock (gate)
        {
            return value();
        }
    }
}