using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlData.AiUsage.Providers;

namespace AlData.AiUsage.Core;

/// <summary>The background fetch loop. Each provider has its own time to be asked, so a pause of one does not hold up
/// the others. Sleeps in slices: a provider may ask to retry earlier, a menu change of the interval is
/// picked up on the fly, and Wake() serves "refresh now".</summary>
public sealed class Refresher
{
    /// <summary>How often during a pause to ask providers whether to retry early.</summary>
    const int EarlyCheckSeconds = 60;

    /// <summary>When a provider was last asked, and the end of its pause; in Environment.TickCount64.</summary>
    sealed class Turn
    {
        public long? Asked, PausedUntil;
    }

    /// <summary>By provider; only the loop touches it once it runs.</summary>
    readonly Dictionary<string, Turn> turns = [];
    readonly SemaphoreSlim wake = new(0, 1);
    readonly CancellationTokenSource stop = new();
    readonly Action<List<FetchResult>> deliver;
    volatile List<LoadedProvider> providers;
    volatile int interval;

    /// <summary>deliver runs on the worker thread; marshal to the UI there.</summary>
    public Refresher(List<LoadedProvider> providers, int interval, Action<List<FetchResult>> deliver)
    {
        this.providers = providers;
        this.interval = interval;
        this.deliver = deliver;
    }

    public List<LoadedProvider> Providers
    {
        get => providers;
        set => providers = value;
    }

    public int Interval
    {
        get => interval;
        set => interval = value;
    }

    /// <summary>A restart must not cost a request: what the cache knows counts as asked then, and a pause goes on.</summary>
    public void Start(IEnumerable<SourceState> known)
    {
        long ticks = Environment.TickCount64;
        var now = DateTimeOffset.UtcNow;
        foreach (var state in known)
        {
            var turn = TurnOf(state.Provider);
            if (state.FetchedAt is { } at && at <= now)
                turn.Asked = ticks - (long)(now - at).TotalMilliseconds;
            if (state.NextAllowedAt is { } until && until > now)
                turn.PausedUntil = ticks + (long)(until - now).TotalMilliseconds;
        }
        Task.Run(LoopAsync);
    }

    /// <summary>Asks every provider now, except the ones in a pause: a request would only make it longer.</summary>
    public void Wake()
    {
        try
        {
            wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // already woken
        }
    }

    public void Stop() => stop.Cancel();

    Turn TurnOf(string provider)
    {
        if (!turns.TryGetValue(provider, out var turn))
            turns[provider] = turn = new Turn();
        return turn;
    }

    /// <summary>Milliseconds until a provider is to be asked; not above zero: now.</summary>
    long Left(LoadedProvider item)
    {
        var turn = TurnOf(item.Name);
        var now = Environment.TickCount64;
        return (turn.PausedUntil ?? (turn.Asked is { } asked ? asked + interval * 1000L : now)) - now;
    }

    async Task LoopAsync()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await SleepAsync().ConfigureAwait(false);
                // one time for the whole round, or the providers would drift apart into rounds of their own
                var round = Environment.TickCount64;
                var results = new List<FetchResult>();
                foreach (var item in providers.Where(p => Left(p) <= 0).ToList())
                {
                    var result = await ProviderRegistry.FetchAsync(item, stop.Token).ConfigureAwait(false);
                    var turn = TurnOf(item.Name);
                    turn.Asked = round;
                    turn.PausedUntil = result.RetryAfter is > 0 ? Environment.TickCount64 + result.RetryAfter * 1000L : null;
                    results.Add(result);
                }
                if (results.Count > 0)
                    deliver(results);
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
        catch (Exception e)
        {
            Trace.TraceError($"refresh loop died: {e}");
        }
    }

    /// <summary>Until some provider is to be asked.</summary>
    async Task SleepAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            var left = providers.Select(Left).DefaultIfEmpty(long.MaxValue).Min();
            if (await wake.WaitAsync(TimeSpan.FromMilliseconds(Math.Clamp(left, 0, EarlyCheckSeconds * 1000)), stop.Token).ConfigureAwait(false))
            {
                foreach (var turn in turns.Values)
                    turn.Asked = null;
                return;
            }
            if (left <= 0)
                return;
            foreach (var item in providers.Where(ProviderRegistry.WantsEarlyRetry))
                turns[item.Name] = new Turn();
        }
    }
}
