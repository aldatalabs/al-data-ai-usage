using System;
using System.Collections.Generic;
using System.Linq;
using AlData.AiUsage.Providers;

namespace AlData.AiUsage.Core;

/// <summary>What the widget knows about one source: its last numbers, and what went wrong since. A failure leaves
/// the numbers where they are; the sources do not touch each other.</summary>
public sealed class SourceState(string provider)
{
    /// <summary>Provider key, e.g. claude_usage.</summary>
    public string Provider { get; } = provider;
    public List<Gauge> Gauges { get; private set; } = [];
    /// <summary>When the numbers were true; null when nobody knows.</summary>
    public DateTimeOffset? FetchedAt { get; private set; }
    /// <summary>The pause: the source must not be asked before this time.</summary>
    public DateTimeOffset? NextAllowedAt { get; private set; }
    /// <summary>Why the last request failed; null after a good one.</summary>
    public Failure? Failure { get; private set; }

    /// <summary>The state as the cache kept it.</summary>
    public void Restore(List<Gauge> gauges, DateTimeOffset? fetchedAt, DateTimeOffset? nextAllowedAt, Failure? failure)
    {
        (Gauges, FetchedAt, NextAllowedAt, Failure) = (gauges, fetchedAt, nextAllowedAt, failure);
        MarkOld();
    }

    /// <summary>Takes an answer in; true when it brought numbers.</summary>
    public bool Take(FetchResult result)
    {
        var now = DateTimeOffset.UtcNow;
        Failure = result.Failure;
        NextAllowedAt = result.RetryAfter is > 0 ? now.AddSeconds(result.RetryAfter.Value) : null;
        if (Failure is null)
        {
            Gauges = result.Gauges;
            FetchedAt = now;
            return true;
        }
        if (result.Account is { } account)
            KeepAccount(account);
        // what the provider found elsewhere counts unless the numbers here are newer
        var found = result.Gauges.Count > 0 && (Gauges.Count == 0 || FetchedAt is null || result.At >= FetchedAt);
        if (found)
        {
            Gauges = result.Gauges;
            FetchedAt = result.At;
        }
        MarkOld();
        return found;
    }

    /// <summary>Numbers of another account must not be shown; true when they were. An empty id is an account nobody
    /// could read, not another one.</summary>
    public bool KeepAccount(string account)
    {
        if (account == "" || Gauges.All(g => g.Account == account))
            return false;
        Gauges = [];
        FetchedAt = null;
        return true;
    }

    /// <summary>Old numbers are judged by the time they were true: by the clock on the wall the same percentage
    /// looks better and better.</summary>
    void MarkOld()
    {
        if (Failure is null)
            return;
        foreach (var gauge in Gauges)
            gauge.AsOf = FetchedAt ?? DateTimeOffset.UtcNow;
    }
}
