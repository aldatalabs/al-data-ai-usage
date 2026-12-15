using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace AlData.AiUsage.Core;

/// <summary>Cache of the last known data. Lets the widget show numbers right after a restart
/// instead of an error: /usage returns 429 after a few requests and keeps it up for hours.
/// Up to 1.2.2 the times were one pair for all sources, at the top of the file; such a file still
/// keeps the numbers and the pause.</summary>
public static class Cache
{
    public static string PathName => Path.Combine(AppPaths.UserDir, "cache.json");

    /// <summary>The state of every provider named, empty for one the cache does not know.</summary>
    public static Dictionary<string, SourceState> Load(IEnumerable<string> providers)
    {
        var states = providers.ToDictionary(name => name, name => new SourceState(name));
        if (Json.ReadObject(PathName) is not { } data)
            return states;
        var gauges = new List<Gauge>();
        if (data["gauges"] is JsonArray items)
        {
            foreach (var node in items)
            {
                if (node is not JsonObject item || Json.AsString(item["key"]) is not { } key
                    || Json.AsString(item["label"]) is not { } label)
                    continue;
                gauges.Add(new Gauge
                {
                    Key = key,
                    Label = label,
                    Value = Json.AsDouble(item["value"]),
                    ResetsAt = Model.ParseIso(item["resets_at"]),
                    Hint = item.Str("hint", ""),
                    WindowSeconds = Json.AsInt(item["window_seconds"]),
                    Source = item.Str("source", ""),
                    Provider = item.Str("provider", ""),
                    Detail = item.Str("detail", ""),
                    Account = item.Str("account", ""),
                });
            }
        }
        foreach (var (name, state) in states)
        {
            var times = data.Obj("sources").Obj(name) ?? data;
            var own = gauges.Where(g => g.Provider == name).ToList();
            state.Restore(own, own.Count > 0 ? Model.ParseIso(times["fetched_at"]) : null,
                          Model.ParseIso(times["next_allowed_at"]), LoadFailure(times.Obj("failure")));
        }
        return states;
    }

    static Failure? LoadFailure(JsonObject? data) =>
        data is null ? null
        : new Failure(Json.AsString(data["source"]), data.Str("message", ""), Json.AsString(data["code"]),
                      (data.Obj("params") ?? new JsonObject()).ToDictionary(p => p.Key, p => (object?)p.Value?.ToString()));

    static JsonObject? SaveFailure(Failure? failure) =>
        failure is null ? null : new JsonObject
        {
            ["source"] = failure.Source,
            ["message"] = failure.Message,
            ["code"] = failure.Code,
            ["params"] = new JsonObject((failure.Params ?? new Dictionary<string, object?>())
                .Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value?.ToString())))),
        };

    /// <summary>The pause has to survive a restart, otherwise every launch hits the rate limit again.</summary>
    public static void Save(IReadOnlyCollection<SourceState> states)
    {
        var sources = new JsonObject();
        foreach (var state in states)
        {
            sources[state.Provider] = new JsonObject
            {
                ["fetched_at"] = state.FetchedAt is { } f ? Model.ToIso(f) : null,
                ["next_allowed_at"] = state.NextAllowedAt is { } n ? Model.ToIso(n) : null,
                ["failure"] = SaveFailure(state.Failure),
            };
        }
        var list = new JsonArray();
        foreach (var g in states.SelectMany(s => s.Gauges))
        {
            list.Add(new JsonObject
            {
                ["key"] = g.Key,
                ["label"] = g.Label,
                ["value"] = g.Value,
                ["resets_at"] = g.ResetsAt is { } r ? Model.ToIso(r) : null,
                ["hint"] = g.Hint,
                ["window_seconds"] = g.WindowSeconds,
                ["source"] = g.Source,
                ["provider"] = g.Provider,
                ["detail"] = g.Detail,
                ["account"] = g.Account,
            });
        }
        var payload = new JsonObject
        {
            ["sources"] = sources,
            ["gauges"] = list,
        };
        try
        {
            Json.WriteAtomic(PathName, payload, indented: false);
        }
        catch (Exception)
        {
            // the cache is a convenience, not a critical path
        }
    }
}
