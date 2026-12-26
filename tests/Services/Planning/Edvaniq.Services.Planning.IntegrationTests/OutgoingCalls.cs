using System.Collections.Concurrent;

namespace Edvaniq.Services.Planning.IntegrationTests;

// counts the service's calls to other services per token, and how many were open at once
public sealed class OutgoingCalls
{
    private static readonly TimeSpan Moment = TimeSpan.FromMilliseconds(150);

    private readonly ConcurrentDictionary<string, Gauge> gauges = new();
    private readonly ConcurrentDictionary<string, bool> lingering = new();
    private readonly ConcurrentDictionary<(string Token, string Path), bool> refused = new();
    private readonly ConcurrentDictionary<(string Token, string Path), bool> hanging = new();

    // every call stays open for a moment, long enough for all that run side by side to meet
    public void Linger(string token) => lingering[token] = true;

    // one query can't connect, the others of that service still can
    public void Refuse(string token, string path) => refused[(token, path)] = true;

    public void Allow(string token, string path) => refused.TryRemove((token, path), out _);

    public void Hang(string token, string path) => hanging[(token, path)] = true;

    public int Total(string token) => gauges.TryGetValue(token, out var gauge) ? gauge.Total : 0;

    public int MostAtOnce(string token) => gauges.TryGetValue(token, out var gauge) ? gauge.MostAtOnce : 0;

    public async Task<IDisposable> EnterAsync(string? token, string path, CancellationToken cancellationToken)
    {
        if (token is null)
        {
            return new Leave(null);
        }

        var gauge = gauges.GetOrAdd(token, _ => new Gauge());
        gauge.Enter();
        var leave = new Leave(gauge);
        try
        {
            if (hanging.ContainsKey((token, path)))
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            if (refused.ContainsKey((token, path)))
            {
                throw new HttpRequestException("Connection refused");
            }

            if (lingering.ContainsKey(token))
            {
                await Task.Delay(Moment, cancellationToken);
            }

            return leave;
        }
        catch
        {
            leave.Dispose();
            throw;
        }
    }

    private sealed class Gauge
    {
        private int open;
        private int total;
        private int mostAtOnce;

        public int Total => Volatile.Read(ref total);

        public int MostAtOnce => Volatile.Read(ref mostAtOnce);

        public void Enter()
        {
            Interlocked.Increment(ref total);
            var now = Interlocked.Increment(ref open);
            int seen;
            while (now > (seen = Volatile.Read(ref mostAtOnce)) && Interlocked.CompareExchange(ref mostAtOnce, now, seen) != seen)
            {
            }
        }

        public void Exit() => Interlocked.Decrement(ref open);
    }

    private sealed class Leave(Gauge? gauge) : IDisposable
    {
        public void Dispose() => gauge?.Exit();
    }
}