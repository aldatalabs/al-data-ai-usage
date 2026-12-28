using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AlData.AiUsage.Core;

/// <summary>API list prices, for the estimate in the usage report. A price holds from its day on: one
/// that changes gets a new line with the date and keeps the old one, so the days before it stay as they
/// were counted. How to check the table before a release: development_guides/dev_guide.md. For a model that is not
/// in the table the callers pass the prices <see cref="PriceList"/> has found; the table always wins.</summary>
public static partial class Prices
{
    /// <summary>When the table was last checked against the price list.</summary>
    public const string AsOf = "2026-12-28";

    /// <summary>Dollars per million tokens. Cache writes follow from the input price.</summary>
    internal readonly record struct Rate(double Input, double Output, double CacheRead);

    /// <summary>Long: the rate of a request with more than <see cref="LongInput"/> tokens of input,
    /// for a model that has one. Since is the day of the lookup for a price found in the price list: it has no
    /// other date, and holds for all days.</summary>
    internal sealed record Price(string Since, Rate Rate, Rate? Long = null);

    internal const double Write5m = 1.25, Write1h = 2;
    const double Fast = 2, UsOnly = 1.1, WebSearch = 0.01;
    const long LongInput = 100_000;

    /// <summary>By model, the oldest price first.</summary>
    static readonly Dictionary<string, Price[]> Table = new()
    {
        ["claude-fable-5-2"] = [new("2026-11-09", new(8, 40, 0.20))],
        ["claude-mythos-5-2"] = [new("2026-11-09", new(8, 40, 0.20))],
        ["claude-fable-5-1"] = [new("2026-09-01", new(10, 50, 0.25))],
        ["claude-mythos-5-1"] = [new("2026-09-01", new(10, 50, 0.25))],
        ["claude-fable-5"] = [new("2026-06-09", new(10, 50, 1))],
        ["claude-mythos-5"] = [new("2026-06-09", new(10, 50, 1))],
        ["claude-opus-5-6"] = [new("2026-12-21", new(4, 20, 0.20))],
        ["claude-opus-5-5"] = [new("2026-09-22", new(4, 20, 0.20))],
        ["claude-opus-5"] = [new("2026-07-24", new(5, 25, 0.50))],
        ["claude-opus-4-8"] = [new("2026-05-28", new(5, 25, 0.50))],
        ["claude-opus-4-7"] = [new("2026-04-16", new(5, 25, 0.50))],
        ["claude-opus-4-6"] = [new("2026-02-05", new(5, 25, 0.50))],
        ["claude-opus-4-5"] = [new("2025-11-24", new(5, 25, 0.50))],
        ["claude-sonnet-5-6"] = [new("2026-12-21", new(2, 10, 0.10))],
        ["claude-sonnet-5-5"] = [new("2026-09-28", new(2, 10, 0.20)), new("2026-10-07", new(2, 10, 0.10))],
        ["claude-sonnet-5"] = [new("2026-06-30", new(2, 10, 0.20))],
        ["claude-sonnet-4-6"] = [new("2026-02-17", new(3, 15, 0.30))],
        ["claude-sonnet-4-5"] = [new("2025-09-29", new(3, 15, 0.30))],
        ["claude-haiku-5-5"] = [new("2026-10-07", new(0.10, 0.50, 0.01), new(0.50, 2.50, 0.05))],
        ["claude-haiku-4-5"] = [new("2025-10-15", new(1, 5, 0.10))],
    };

    /// <summary>The logs may name a model with the date of its snapshot, claude-haiku-4-5-20251001. The
    /// rest has to match in full: a newer model must not pass for an older one.</summary>
    [GeneratedRegex(@"-[0-9]{8}\z")]
    private static partial Regex Snapshot();

    internal static string Bare(string model) => Snapshot().Replace(model, "");

    static Price[]? Of(string model, Dictionary<string, Price[]> found) =>
        Table.GetValueOrDefault(Bare(model)) ?? found.GetValueOrDefault(Bare(model));

    internal static bool Has(string model, Dictionary<string, Price[]> found) => Of(model, found) is not null;

    /// <summary>What one reply would cost, by kind: output, cache reads, cache writes for 5 minutes and
    /// for 1 hour, input, web searches. Null when the model has no price. The tokens come in the order of
    /// the report: input, output, the two cache writes, cache reads.</summary>
    internal static double[]? Cost(string model, string day, long[] tokens, JsonObject usage, Dictionary<string, Price[]> found)
    {
        if (Of(model, found) is not { } prices)
            return null;
        var price = prices.LastOrDefault(p => string.CompareOrdinal(p.Since, day) <= 0) ?? prices[0];
        var (input, output, write5m, write1h, read) = (tokens[0], tokens[1], tokens[2], tokens[3], tokens[4]);
        var rate = price.Long is { } longer && input + write5m + write1h + read > LongInput ? longer : price.Rate;
        var factor = (Json.AsString(usage["speed"]) == "fast" ? Fast : 1)
                     * (Json.AsString(usage["inference_geo"]) == "us" ? UsOnly : 1) / 1_000_000;
        var searches = Json.AsInt((usage["server_tool_use"] as JsonObject)?["web_search_requests"]) ?? 0;
        return [output * rate.Output * factor, read * rate.CacheRead * factor, write5m * rate.Input * Write5m * factor,
                write1h * rate.Input * Write1h * factor, input * rate.Input * factor, searches * WebSearch];
    }

    /// <summary>The prices of a model for the page, the oldest first: [since, input, output, cache read],
    /// and the last three once more for a long input. A found price has {found: day} for since. Null when the model has none.</summary>
    internal static JsonArray? History(string model, Dictionary<string, Price[]> found)
    {
        if (Of(model, found) is not { } prices)
            return null;
        var own = Table.ContainsKey(Bare(model));
        var history = new JsonArray();
        foreach (var (since, rate, longer) in prices)
        {
            var line = new JsonArray(own ? since : new JsonObject { ["found"] = since }, rate.Input, rate.Output, rate.CacheRead);
            if (longer is { } more)
                foreach (var dollars in new[] { more.Input, more.Output, more.CacheRead })
                    line.Add(dollars);
            history.Add(line);
        }
        return history;
    }
}
