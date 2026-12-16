using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AlData.AiUsage.Core;

namespace AlData.AiUsage.Providers;

/// <summary>A source of gauges. Name is the key under "providers" in the config.</summary>
public interface IProvider
{
    string Name { get; }
    string Title { get; }

    /// <summary>Two letters that stand for the Title on the widget when the user picks short names.</summary>
    string Short => Title.Length > 2 ? Title[..2] : Title;

    /// <summary>Throws ProviderError for anything the user should read about.</summary>
    Task<List<Gauge>> FetchAsync(JsonObject settings, CancellationToken ct);

    /// <summary>Id of the account a fetch would be for right now; "" when there is no such notion.</summary>
    string? Account(JsonObject settings) => null;

    /// <summary>Whether the pause no longer makes sense, e.g. the token was refreshed.</summary>
    bool WantsEarlyRetry(JsonObject settings) => false;
}

public sealed record LoadedProvider(string Name, IProvider? Provider, JsonObject Settings, Failure? Failure);

/// <summary>The answer of one source. With a Failure, Gauges are what the provider found elsewhere, if anything, At
/// the time they were true, and Account whose numbers may stay on screen; null: no such notion.</summary>
public sealed record FetchResult(string Provider, List<Gauge> Gauges, Failure? Failure = null, int? RetryAfter = null,
                                 DateTimeOffset? At = null, string? Account = null);

/// <summary>The built-in providers and the ones the config turns on. The core sees only Gauges.</summary>
public static class ProviderRegistry
{
    /// <summary>One instance per provider for the life of the process: they keep backoff state.</summary>
    static readonly Dictionary<string, IProvider> Known = new IProvider[]
    {
        new ClaudeUsage(),
        new CodexUsage(),
        new GeminiUsage(),
    }.ToDictionary(p => p.Name);

    public static IEnumerable<string> Names => Known.Keys.Order(StringComparer.Ordinal);

    /// <summary>(key, title, short name, enabled) for every provider, for the menu and the badges.</summary>
    public static List<(string Key, string Title, string Short, bool Enabled)> Catalog(JsonObject cfg)
    {
        var configured = cfg.Obj("providers");
        return Names.Select(name =>
        {
            var enabled = configured is not null && configured.ContainsKey(name)
                          && configured.Obj(name).Flag("enabled", true);
            return (name, Known[name].Title, Known[name].Short, enabled);
        }).ToList();
    }

    /// <summary>Settings are copied: the worker reads them while the menu may change the config.</summary>
    public static List<LoadedProvider> LoadAll(JsonObject cfg)
    {
        var loaded = new List<LoadedProvider>();
        foreach (var (name, node) in cfg.Obj("providers") ?? new JsonObject())
        {
            var settings = node is JsonObject o ? (JsonObject)o.DeepClone() : new JsonObject();
            if (!settings.Flag("enabled", true))
                continue;
            if (Known.TryGetValue(name, out var provider))
                loaded.Add(new LoadedProvider(name, provider, settings, null));
            else
                loaded.Add(new LoadedProvider(name, null, settings,
                    new Failure(name, $"provider {name} not found", "provider_missing",
                                new Dictionary<string, object?> { ["name"] = name })));
        }
        return loaded;
    }

    public static bool WantsEarlyRetry(LoadedProvider item)
    {
        try
        {
            return item.Provider?.WantsEarlyRetry(item.Settings) == true;
        }
        catch (Exception)
        {
            return false;   // a broken check never blocks the others
        }
    }

    /// <summary>Provider to the id of the account it would fetch for now.</summary>
    public static Dictionary<string, string> Accounts(IEnumerable<LoadedProvider> loaded)
    {
        var found = new Dictionary<string, string>();
        foreach (var item in loaded)
            if (Account(item) is { } account)
                found[item.Name] = account;
        return found;
    }

    static string? Account(LoadedProvider item)
    {
        try
        {
            return item.Provider?.Account(item.Settings);
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>One source's gauges, or its failure for i18n.</summary>
    public static async Task<FetchResult> FetchAsync(LoadedProvider item, CancellationToken ct)
    {
        if (item.Provider is not { } provider)
            return new FetchResult(item.Name, [], item.Failure ?? new Failure(item.Name, "provider broken", "provider_broken"));
        try
        {
            return new FetchResult(item.Name, Signed(await provider.FetchAsync(item.Settings, ct).ConfigureAwait(false), provider));
        }
        catch (ProviderError e)
        {
            return new FetchResult(item.Name, Signed(e.Found, provider), e.ToFailure(provider.Title), e.RetryAfter, e.FoundAt, Account(item));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            return new FetchResult(item.Name, [], new Failure(provider.Title, $"{e.GetType().Name}: {e.Message}"), Account: Account(item));
        }
    }

    /// <summary>The gauges with whose they are.</summary>
    static List<Gauge> Signed(List<Gauge> gauges, IProvider provider)
    {
        foreach (var gauge in gauges)
        {
            if (gauge.Source == "")
                gauge.Source = provider.Title;
            gauge.Provider = provider.Name;
        }
        return gauges;
    }
}
