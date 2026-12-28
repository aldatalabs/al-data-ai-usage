using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AlData.AiUsage.Core;

/// <summary>Prices of the models <see cref="Prices"/> does not list yet, from Anthropic's public price list. The list
/// is asked only while the logs have a model without a price: each time the report is built, and at most once a calendar
/// day by the background save. What is found stays in prices.json beside the config. Any doubt about a price means
/// none: a dash is better than a wrong sum.</summary>
internal static partial class PriceList
{
    /// <summary>Not a constant only so that a test can point it to a server of its own.</summary>
    internal static string Address = "https://platform.claude.com/docs/en/about-claude/pricing.md";
    /// <summary>For everything: waiting for another request, the connection and the body.</summary>
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    const int MaxBytes = 1024 * 1024;

    static readonly object Gate = new();            // the file
    static readonly SemaphoreSlim Turn = new(1);    // the request
    static int _finished;                           // requests so far, failed ones too

    static string PathName => Path.Combine(AppPaths.UserDir, "prices.json");

    [GeneratedRegex(@"\Aclaude-[a-z]+-[0-9]+(-[0-9]+)?\z")]
    private static partial Regex Id();

    /// <summary>The prices found so far, by model; none when the file is missing or broken.</summary>
    internal static Dictionary<string, Prices.Price[]> Read()
    {
        try
        {
            return Load().Found;
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>Looks up the models that have tokens in <paramref name="rows"/> and no price. All the prices found so
    /// far when at least one of those models is now among them, otherwise null. <paramref name="daily"/>, for the background
    /// save: nothing is asked when the list was asked today already. Whoever waits while another request runs takes what
    /// that one brings, also nothing. Never throws.</summary>
    internal static Dictionary<string, Prices.Price[]>? Find(IEnumerable<JsonObject> rows, Dictionary<string, Prices.Price[]> known, bool daily)
    {
        var missing = rows.Where(History.Unpriced).Select(row => Prices.Bare(Json.AsString(row["m"]) ?? ""))
            .Where(model => Id().IsMatch(model) && !Prices.Has(model, known)).ToHashSet();
        if (missing.Count == 0)
            return null;
        using var limit = new CancellationTokenSource(Limit);
        var entered = false;
        var finished = Volatile.Read(ref _finished);
        try
        {
            Turn.Wait(limit.Token);
            entered = true;
            var today = History.Text(DateTime.Today);
            var (asked, found) = Load();
            if (finished == _finished && !(daily && asked == today) && !missing.All(found.ContainsKey))
                Ask(today, found, limit.Token);
            return missing.Any(found.ContainsKey) ? found : null;
        }
        catch (Exception e)
        {
            System.Diagnostics.Trace.WriteLine(e);
            return null;
        }
        finally
        {
            if (entered)
                Turn.Release();
        }
    }

    /// <summary>One request; adds what it brings to <paramref name="found"/>. The day is written down first, and
    /// without that nothing is asked: a failure must not turn into a request per background save.</summary>
    static void Ask(string today, Dictionary<string, Prices.Price[]> found, CancellationToken ct)
    {
        try
        {
            Save(today, found);
            // on a thread of its own: looking for the proxy can block before the first await
            var page = Task.Run(() => FetchAsync(ct), ct).WaitAsync(ct).GetAwaiter().GetResult();
            foreach (var (model, price) in Parse(page, today))
                if (!Prices.Has(model, found))
                    found[model] = price;
            Save(today, found);
        }
        catch (Exception e)
        {
            System.Diagnostics.Trace.WriteLine(e);
        }
        finally
        {
            Volatile.Write(ref _finished, _finished + 1);   // written only by the one that has the Turn
        }
    }

    /// <summary>The text of the price list. The client is not the one of ClaudeUsage: no token, no cookies, and a
    /// redirect is a failure like any other status.</summary>
    static async Task<string> FetchAsync(CancellationToken ct)
    {
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, Address);
        request.Headers.TryAddWithoutValidation("User-Agent", "al-data-ai-usage");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException($"price list: HTTP {(int)response.StatusCode}");
        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var body = new byte[MaxBytes + 1];
        var size = await stream.ReadAtLeastAsync(body, body.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        if (size > MaxBytes)
            throw new HttpRequestException("price list: too long");
        return Encoding.UTF8.GetString(body, 0, size);
    }

    // --- the page ---------------------------------------------------------

    static readonly string[] Columns =
        ["Model", "Base input tokens", "5m cache writes", "1h cache writes", "Cache hits and refreshes", "Output tokens"];

    [GeneratedRegex("<sup>.*?</sup>")]
    private static partial Regex Footnote();

    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"\AClaude ([A-Za-z]+) ([0-9]+)(?:\.([0-9]+))?(?![0-9.])(.*)\z")]
    private static partial Regex Name();

    /// <summary>The notes after a name that leave the price what it is.</summary>
    [GeneratedRegex(@"\A(?:\((?:limited availability|retired\b(?:[^()]|\([^()]*\))*)\))?\z")]
    private static partial Regex Harmless();

    [GeneratedRegex(@"\A\(for prompts (up to|over) 100,000 tokens\)\z")]
    private static partial Regex Size();

    [GeneratedRegex(@"\A\$([0-9]+(?:\.[0-9]+)?)(?: USD)? / MTok\z")]
    private static partial Regex Dollars();

    /// <summary>The prices on the page, by model, as found on <paramref name="day"/>. Only from the one table that has
    /// all the <see cref="Columns"/>; a model with anything unexpected in its rows is left out.</summary>
    internal static Dictionary<string, Prices.Price[]> Parse(string page, string day)
    {
        var prices = new Dictionary<string, Prices.Price[]>();
        var lines = page.Split('\n').Select(line => line.Trim()).ToArray();
        var heads = Enumerable.Range(0, lines.Length)
            .Where(i => lines[i].StartsWith('|') && Columns.All(Cells(lines[i]).Contains)).ToList();
        if (heads.Count != 1)
            return prices;
        var head = Cells(lines[heads[0]]);
        if (Columns.Any(column => head.Count(cell => cell == column) != 1))
            return prices;
        var at = Columns.Select(column => Array.IndexOf(head, column)).ToArray();
        var models = new Dictionary<string, List<(string Size, Prices.Rate? Rate)>>();
        foreach (var line in lines.Skip(heads[0] + 1).TakeWhile(line => line.StartsWith('|')))
        {
            var cells = Cells(line);
            if (cells.Length <= at[0] || Name().Match(cells[at[0]]) is not { Success: true } name)
                continue;
            var model = $"claude-{name.Groups[1].Value.ToLowerInvariant()}-{name.Groups[2].Value}"
                        + (name.Groups[3].Success ? "-" + name.Groups[3].Value : "");
            var note = name.Groups[4].Value.Trim();
            var size = Size().Match(note);
            var known = cells.Length == head.Length && (size.Success || Harmless().IsMatch(note));
            if (!models.TryGetValue(model, out var rows))
                models[model] = rows = [];
            rows.Add((size.Groups[1].Value, known ? Rate([.. at.Skip(1).Select(i => Amount(cells[i]))]) : null));
        }
        foreach (var (model, rows) in models)
        {
            if (rows is [("", { } only)])
                prices[model] = [new(day, only)];
            else if (rows.Count == 2 && rows.Find(row => row.Size == "up to").Rate is { } rate
                     && rows.Find(row => row.Size == "over").Rate is { } longer)
                prices[model] = [new(day, rate, longer)];
        }
        return prices;
    }

    /// <summary>A footnote leaves a space: "$1" and "0" around one must not read as $10.</summary>
    static string[] Cells(string line) =>
        [.. line.Trim('|').Split('|').Select(cell => Link().Replace(Footnote().Replace(cell, " "), "$1").Trim())];

    static double? Amount(string cell) => Dollars().Match(cell) is { Success: true } match
        ? double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;

    /// <summary>From a row: input, the two cache writes, cache reads, output. The report counts the writes from the
    /// input price, so a model with other writes has no price here.</summary>
    static Prices.Rate? Rate(double?[] row)
    {
        static bool Near(double? value, double expected) => Math.Abs((value ?? 0) - expected) <= expected * 0.01;
        return Plausible(row[0], row[4], row[3]) is { } rate && Near(row[1], rate.Input * Prices.Write5m)
               && Near(row[2], rate.Input * Prices.Write1h) ? rate : null;
    }

    static Prices.Rate? Plausible(double? input, double? output, double? read) =>
        read > 0 && read < input && input < output && input <= 100 && output <= 500
            ? new Prices.Rate(input.Value, output.Value, read.Value) : null;

    // --- prices.json ------------------------------------------------------

    /// <summary>The day of the last request and the prices found. Throws only when the file is there and cannot be
    /// read now; one that makes no sense is an empty one.</summary>
    static (string? Asked, Dictionary<string, Prices.Price[]> Found) Load()
    {
        string text;
        lock (Gate)
        {
            if (!File.Exists(PathName))
                return (null, []);
            text = File.ReadAllText(PathName);
        }
        var found = new Dictionary<string, Prices.Price[]>();
        try
        {
            var root = Json.Parse(text) as JsonObject;
            foreach (var (model, node) in root?["models"] as JsonObject ?? [])
                if (Id().IsMatch(model) && Entry(node) is { } price)
                    found[model] = [price];
            return (Json.AsString(root?["asked"]), found);
        }
        catch (Exception)
        {
            return (null, []);   // a key written twice
        }
    }

    static Prices.Price? Entry(JsonNode? node)
    {
        static Prices.Rate? Rate(JsonObject row) =>
            Plausible(Json.AsDouble(row["input"]), Json.AsDouble(row["output"]), Json.AsDouble(row["read"]));
        if (node is not JsonObject entry || Rate(entry) is not { } rate || Json.AsString(entry["found"]) is not { } day
            || !DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return null;
        if (!entry.ContainsKey("long"))
            return new(day, rate);
        return entry["long"] is JsonObject more && Rate(more) is { } longer ? new(day, rate, longer) : null;
    }

    static void Save(string asked, Dictionary<string, Prices.Price[]> found)
    {
        static JsonObject Row(Prices.Rate rate) => new() { ["input"] = rate.Input, ["output"] = rate.Output, ["read"] = rate.CacheRead };
        var models = new JsonObject();
        foreach (var (model, prices) in found)
        {
            var row = Row(prices[0].Rate);
            row["found"] = prices[0].Since;
            if (prices[0].Long is { } longer)
                row["long"] = Row(longer);
            models[model] = row;
        }
        lock (Gate)
            Json.WriteAtomic(PathName, new JsonObject { ["asked"] = asked, ["models"] = models }, indented: true);
    }
}
