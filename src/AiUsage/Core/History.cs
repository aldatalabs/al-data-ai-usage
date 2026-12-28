using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace AlData.AiUsage.Core;

/// <summary>The usage report's own record of past days, history.json beside the config: Claude Code deletes its
/// logs, the widget keeps what they said. A day holds the rows of the report without the titles of the sessions, and
/// whether it is complete: saved while all of its logs were still there. Today is never saved, it is not over.
///
/// The background save and the report write it in turn, under one lock, through a temp file. A file that cannot be
/// read is moved aside and a new one begins; one of a newer version is read for what is understood and never written.</summary>
public static class History
{
    /// <summary>Row and Keep drop the fields they do not know: a new field, even an optional one, needs a new version.</summary>
    const int Version = 1;
    static readonly object Gate = new();

    public static string PathName => Path.Combine(AppPaths.UserDir, "history.json");
    static string BadPath => Path.Combine(AppPaths.UserDir, "history.bad.json");

    internal sealed record Day(bool Complete, List<JsonObject> Rows)
    {
        public long Sum => Total(Rows);
    }

    /// <summary>Found: a file was there and understood; without one the next save reads logs of any age.
    /// ReadOnly: never written: a newer version's file, or one that cannot be read or moved aside now.</summary>
    internal sealed class Store
    {
        public readonly SortedDictionary<string, Day> Days = new(StringComparer.Ordinal);
        public bool Found, ReadOnly;
    }

    /// <summary>The background save, once a day: reads only the logs changed from the day after the last saved one
    /// on, so after days away every missed day is saved, and none twice. The first save reads logs of any age.
    /// Without the logs of Claude Code it writes nothing. The lock is not held while the logs are read. Then a model
    /// without a price is looked up, and the days that can have their dollars now are read again.</summary>
    public static void Update()
    {
        var prices = PriceList.Read();
        if (Update(prices) is { } rows && PriceList.Find(rows, prices, daily: true) is { } more)
            Update(more);
    }

    /// <summary>One save. The rows of the days still in the logs, or null when nothing may be written.</summary>
    static List<JsonObject>? Update(Dictionary<string, Prices.Price[]> prices)
    {
        var since = Text(Report.Since());
        DateTime? from;
        Store store;
        JsonArray rows = [];
        lock (Gate)
        {
            store = Load(repair: true);
            if (store.ReadOnly || !Directory.Exists(Report.Logs))
                return null;
            from = store.Found && store.Days.Count > 0 ? Parse(store.Days.Keys.Last()).AddDays(1) : null;
            var (stale, _) = store.Days.FirstOrDefault(day => string.CompareOrdinal(day.Key, since) >= 0 && Lacks(day.Value.Rows, prices));
            if (stale is not null && from > Parse(stale))
                from = Parse(stale);
        }
        if (from is null || from < DateTime.Today)
        {
            rows = Report.Collect(from, prices).Rows;
            store = Save(rows, from, prices);
        }
        return [.. rows.OfType<JsonObject>(),
                .. store.Days.Where(day => string.CompareOrdinal(day.Key, since) >= 0).SelectMany(day => day.Value.Rows)];
    }

    /// <summary>The days saved so far, for a report that saves nothing: a file that cannot be read stays as it is.</summary>
    internal static Store Read()
    {
        lock (Gate)
            return Load(repair: false);
    }

    /// <summary>The report saves what it has read, from <paramref name="from"/> on, null for any age, and gets back
    /// the days as they are now. <paramref name="refill"/>, for the background save: a saved day changes only when
    /// these prices give it dollars it lacks.</summary>
    internal static Store Save(JsonArray rows, DateTime? from, Dictionary<string, Prices.Price[]>? refill = null)
    {
        lock (Gate)
        {
            var store = Load(repair: true);
            if (!store.ReadOnly && Directory.Exists(Report.Logs))
                Keep(store, rows, from, refill);
            return store;
        }
    }

    /// <summary>Days from <see cref="Report.Since"/> to yesterday are complete, also those without activity: the
    /// page then knows that their zero is real. An older day can be too low and is saved only with activity; it
    /// replaces a saved one only when that is incomplete too and smaller. A complete day stays. A saved day gives way
    /// to a reading from since on only when that has no fewer tokens: when cleanupPeriodDays goes up, or
    /// settings.json is being rewritten, since moves back over days whose logs are already deleted. Nor does it give way to a reading that has lost the
    /// dollars of a model: prices.json may be gone.</summary>
    static void Keep(Store store, JsonArray rows, DateTime? from, Dictionary<string, Prices.Price[]>? refill)
    {
        var since = Report.Since();
        var read = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal);
        foreach (var node in rows)
            if (node is JsonObject row && Json.AsString(row["d"]) is { } day)
                (read.TryGetValue(day, out var list) ? list : read[day] = []).Add((JsonObject)row.DeepClone());
        for (var day = from > since ? from.Value : since; day < DateTime.Today; day = day.AddDays(1))
        {
            var list = read.GetValueOrDefault(Text(day)) ?? [];
            if (!store.Days.TryGetValue(Text(day), out var saved)
                || saved.Sum <= Total(list) && !Loses(saved.Rows, list) && (refill is null || Lacks(saved.Rows, refill)))
                store.Days[Text(day)] = new Day(true, list);
        }
        foreach (var (day, list) in read)
            if (string.CompareOrdinal(day, Text(since)) < 0
                && (!store.Days.TryGetValue(day, out var saved) || !saved.Complete && Total(list) > saved.Sum && !Loses(saved.Rows, list)))
                store.Days[day] = new Day(false, list);
        var days = new JsonObject();
        foreach (var (day, (complete, list)) in store.Days)
        {
            var saved = new JsonArray();
            foreach (var row in list)
            {
                var copy = (JsonObject)row.DeepClone();
                copy.Remove("d");
                saved.Add(copy);
            }
            days[day] = new JsonObject { ["complete"] = complete, ["rows"] = saved };
        }
        try
        {
            Json.WriteAtomic(PathName, new JsonObject { ["version"] = Version, ["days"] = days }, indented: false);
        }
        catch (Exception)
        {
            // a read-only profile must not take the widget down; the next save tries again
        }
    }

    static Store Load(bool repair)
    {
        var store = new Store();
        string text;
        try
        {
            if (!File.Exists(PathName))
                return store;
            text = File.ReadAllText(PathName);
        }
        catch (Exception)
        {
            // there, but not readable now: neither shown nor overwritten this time
            store.ReadOnly = true;
            return store;
        }
        // the version first: a newer one may have any shape, and is never moved aside
        if (Json.Parse(text) is not JsonObject root || Json.AsInt(root["version"]) is not { } version || version < 1
            || version <= Version && root["days"] is not JsonObject)
        {
            if (repair)
            {
                try
                {
                    File.Move(PathName, BadPath, overwrite: true);
                }
                catch (Exception)
                {
                    store.ReadOnly = true;   // still in the way: leave it alone
                }
            }
            return store;
        }
        store.Found = true;
        store.ReadOnly = version > Version;
        if (root["days"] is not JsonObject days)
            return store;
        foreach (var (day, node) in days)
        {
            if (!DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                || node is not JsonObject entry || entry["rows"] is not JsonArray list)
                continue;
            store.Days[day] = new Day(Json.Truthy(entry["complete"]), list.Select(row => Row(day, row)).OfType<JsonObject>().ToList());
        }
        return store;
    }

    /// <summary>A saved row as the report has it, in the same order of fields; one without a session, a project or a
    /// model is left out. Only what the page reads is taken over.</summary>
    static JsonObject? Row(string day, JsonNode? node)
    {
        if (node is not JsonObject row || Json.AsString(row["s"]) is not { } session
            || Json.AsString(row["p"]) is not { } project || Json.AsString(row["m"]) is not { } model)
            return null;
        var clean = new JsonObject { ["d"] = day, ["s"] = session, ["p"] = project, ["m"] = model, ["n"] = Count(row["n"]), ["t"] = Count(row["t"]) };
        if (Json.AsString(row["a"]) is { Length: > 0 } agent)
            clean["a"] = agent;
        foreach (var kind in Report.Kinds)
            clean[kind] = Count(row[kind]);
        if (row["c"] is JsonArray { Count: 6 } dollars && dollars.All(sum => Json.AsDouble(sum) is not null))
            clean["c"] = new JsonArray(dollars.Select(sum => (JsonNode?)Json.AsDouble(sum)).ToArray());
        return clean;
    }

    /// <summary>The rows of the report, each day whole from one source, never both. From <paramref name="since"/> on
    /// the logs are complete. An older day the history has as complete comes from it; as incomplete, from whichever
    /// has more tokens that day; one it does not have, from the logs. The logs count from <paramref name="window"/>,
    /// the first day the report reads. Older: some day with activity came from the history. Complete: the complete
    /// days of the history, as [from, to] runs.</summary>
    internal static (JsonArray Rows, bool Older, JsonArray Complete) Join(JsonArray logs, Store store, DateTime window, DateTime since)
    {
        var (first, kept) = (Text(window), Text(since));
        var read = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal);
        foreach (var node in logs)
            if (node is JsonObject row && Json.AsString(row["d"]) is { } day && string.CompareOrdinal(day, first) >= 0)
                (read.TryGetValue(day, out var list) ? list : read[day] = []).Add(row);
        var rows = new JsonArray();
        var older = false;
        foreach (var day in read.Keys.Union(store.Days.Keys).Order(StringComparer.Ordinal))
        {
            var fresh = read.GetValueOrDefault(day) ?? [];
            var saved = string.CompareOrdinal(day, kept) < 0 && store.Days.TryGetValue(day, out var known)
                        && (known.Complete || known.Sum > Total(fresh)) ? known.Rows : null;
            older |= saved is { Count: > 0 };
            foreach (var row in saved ?? fresh)
                rows.Add(row.DeepClone());
        }
        var runs = new JsonArray();
        string? start = null, end = null;
        foreach (var (day, saved) in store.Days)
        {
            if (!saved.Complete)
                continue;
            if (end is not null && day == Text(Parse(end).AddDays(1)))
            {
                end = day;
                continue;
            }
            if (start is not null)
                runs.Add(new JsonArray(start, end));
            start = end = day;
        }
        if (start is not null)
            runs.Add(new JsonArray(start, end));
        return (rows, older, runs);
    }

    /// <summary>A row with tokens and no dollars: its model had no price when it was read.</summary>
    internal static bool Unpriced(JsonObject row) => row["c"] is null && Total([row]) > 0;

    /// <summary>Whether these prices would give dollars to a row that has none.</summary>
    static bool Lacks(List<JsonObject> rows, Dictionary<string, Prices.Price[]> prices) =>
        rows.Any(row => Unpriced(row) && Prices.Has(Json.AsString(row["m"]) ?? "", prices));

    static bool Loses(List<JsonObject> saved, List<JsonObject> read) =>
        read.Where(Unpriced).Select(row => Json.AsString(row["m"]))
            .Intersect(saved.Where(row => row["c"] is not null).Select(row => Json.AsString(row["m"]))).Any();

    static long Total(IEnumerable<JsonObject> rows) => rows.Sum(row => Report.Kinds.Sum(kind => Count(row[kind])));

    static long Count(JsonNode? node) => Json.AsDouble(node) is { } value && double.IsFinite(value) ? (long)value : 0;

    internal static string Text(DateTime day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    static DateTime Parse(string day) => DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);
}
