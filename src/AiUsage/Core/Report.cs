using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AlData.AiUsage.Core;

/// <summary>Usage analytics from local Claude Code logs.
///
/// Reads %USERPROFILE%\.claude\projects\*\*.jsonl and the subagents' logs in the folders of the
/// sessions, read-only, and writes a single self-contained HTML report: the data is embedded in the
/// page; date filters, sessions and recommendations are computed in the browser.</summary>
public static class Report
{
    const int Days = 90;
    static readonly string Logs = System.IO.Path.Combine(
        Environment.GetEnvironmentVariable("USERPROFILE") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".claude", "projects");
    /// <summary>What <see cref="Tokens"/> counts, as the page names it. A cache write is two kinds, for
    /// 5 minutes and for 1 hour: they are priced differently.</summary>
    static readonly string[] Kinds = ["in", "out", "cw5m", "cw1h", "cr"];
    const int Output = 1;
    static readonly Dictionary<string, (int Rank, string Field)> TitleRank = new()
    {
        ["last-prompt"] = (1, "lastPrompt"), ["ai-title"] = (2, "aiTitle"), ["custom-title"] = (3, "customTitle"),
    };

    /// <summary>Most lines of a log are the conversation itself, and long: only one with a name from
    /// here in it, a title or a reply with its usage, is worth parsing.</summary>
    static readonly SearchValues<string> Names = SearchValues.Create(
        [.. TitleRank.Keys.Append("usage").Select(name => $"\"{name}\"")], StringComparison.Ordinal);

    const string FileName = "analytics.html";

    sealed class Cell(string day, string model)
    {
        public int Count;
        public long Last;
        public readonly long[] Tokens = new long[Kinds.Length];
        /// <summary>By kind, as <see cref="Prices.Cost"/> has them; null without a price for the model.</summary>
        public double[]? Dollars;

        /// <summary>Each reply by itself: its price may depend on its size, speed and region.</summary>
        public double[]? Price(long[] tokens, JsonObject usage) => Prices.Cost(model, day, tokens, usage);
    }

    /// <summary>How the page opens. Setting is the setting itself, "auto", "on" or "off": a choice made on
    /// the page holds until it changes. Shown is what it means now. Plan picks the words beside the check
    /// box: "enterprise", "flat", or "" when it is not known. Budget is the plan's own, ready to show.</summary>
    public sealed record CostView(string Setting = "auto", bool Shown = false, string Plan = "",
                                  string? Budget = null, DateTimeOffset? Updated = null);

    sealed class KeyOrder : IComparer<(string, string, string, string, string)>
    {
        public int Compare((string, string, string, string, string) a, (string, string, string, string, string) b)
        {
            var order = string.CompareOrdinal(a.Item1, b.Item1);
            if (order == 0)
                order = string.CompareOrdinal(a.Item2, b.Item2);
            if (order == 0)
                order = string.CompareOrdinal(a.Item3, b.Item3);
            if (order == 0)
                order = string.CompareOrdinal(a.Item4, b.Item4);
            return order != 0 ? order : string.CompareOrdinal(a.Item5, b.Item5);
        }
    }

    /// <summary>Writes the report into <paramref name="dir"/> and returns its path. The dollars are always
    /// in it; <paramref name="costs"/> says whether the page opens with them, null is without.</summary>
    public static string Build(string dir, CostView? costs = null)
    {
        var (rows, titles, prices) = Collect();
        Directory.CreateDirectory(dir);
        var path = System.IO.Path.Combine(dir, FileName);
        File.WriteAllText(path, Render(rows, titles, costs ?? new CostView(), prices));
        return path;
    }

    /// <summary>Rows (day, session, agent, project, model) with token counts and dollars, plus session
    /// titles and the prices of the models in the rows. A model without a price has no dollars.
    ///
    /// A reply is logged several times while it streams, so it is counted by id, with the tokens of
    /// the row that has the most output: the early ones are unfinished. The agent is the type of the
    /// subagent; the main conversation has none. Title: a custom one (customTitle) beats a generated
    /// one (aiTitle); otherwise the start of the last prompt.</summary>
    public static (JsonArray Rows, JsonObject Titles, JsonObject Prices) Collect(int days = Days)
    {
        var seen = new Dictionary<(string?, string?), (Cell Cell, long[] Tokens, double[]? Dollars)>();
        var titles = new Dictionary<string, (int Rank, string Text)>();
        var cells = new SortedDictionary<(string Day, string Session, string Agent, string Project, string Model), Cell>(new KeyOrder());
        var cutoff = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - days * 86400L;
        foreach (var (path, owner, isAgent) in Files())
        {
            foreach (var line in Lines(path, cutoff))
            {
                if (!line.AsSpan().ContainsAny(Names) || Json.Parse(line) is not JsonObject row)
                    continue;
                if (TitleRank.TryGetValue(Json.AsString(row["type"]) ?? "", out var rank))
                {
                    var text = (Json.AsString(row[rank.Field]) ?? "").Trim();
                    var sid = Json.AsString(row["sessionId"]);
                    if (text != "" && !string.IsNullOrEmpty(sid) && rank.Rank >= titles.GetValueOrDefault(sid).Rank)
                        titles[sid] = (rank.Rank, string.Concat(text.EnumerateRunes().Take(80)));
                    continue;
                }
                if (row["message"] is not JsonObject message || message["usage"] is not JsonObject { Count: > 0 } usage)
                    continue;
                var tokens = Tokens(usage);
                var key = (Json.AsString(message["id"]), Json.AsString(row["requestId"]));
                if (key != (null, null) && seen.TryGetValue(key, out var known))
                {
                    if (tokens[Output] <= known.Tokens[Output])
                        continue;
                    for (var i = 0; i < Kinds.Length; i++)
                        known.Cell.Tokens[i] += tokens[i] - known.Tokens[i];
                    var final = known.Cell.Price(tokens, usage);
                    for (var i = 0; i < final?.Length; i++)
                        known.Cell.Dollars![i] += final[i] - known.Dollars![i];
                    seen[key] = (known.Cell, tokens, final);
                    continue;
                }
                if (!DateTimeOffset.TryParse(Json.AsString(row["timestamp"]), CultureInfo.InvariantCulture,
                                             DateTimeStyles.AssumeLocal, out var when))
                    continue;
                var stamp = when.ToUnixTimeSeconds();
                if (stamp < cutoff)
                    continue;
                var session = Json.AsString(row["sessionId"]) is { Length: > 0 } id ? id : owner;
                var model = Json.AsString(message["model"]) is { Length: > 0 } name ? name : "?";
                var day = when.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var agent = !isAgent ? "" : Json.AsString(row["attributionAgent"]) is { Length: > 0 } type ? type : "unknown";
                var cellKey = (day, session, agent, Project(Json.AsString(row["cwd"])), model);
                if (!cells.TryGetValue(cellKey, out var cell))
                    cells[cellKey] = cell = new Cell(day, model);
                cell.Count++;
                cell.Last = Math.Max(cell.Last, stamp);
                for (var i = 0; i < Kinds.Length; i++)
                    cell.Tokens[i] += tokens[i];
                var dollars = cell.Price(tokens, usage);
                for (var i = 0; i < dollars?.Length; i++)
                    (cell.Dollars ??= new double[dollars.Length])[i] += dollars[i];
                if (key != (null, null))
                    seen[key] = (cell, tokens, dollars);
            }
        }
        var rows = new JsonArray();
        var prices = new JsonObject();
        var used = new HashSet<string>();
        foreach (var ((day, session, agent, project, model), cell) in cells)
        {
            var row = new JsonObject { ["d"] = day, ["s"] = session, ["p"] = project, ["m"] = model, ["n"] = cell.Count, ["t"] = cell.Last };
            if (agent != "")
                row["a"] = agent;
            for (var i = 0; i < Kinds.Length; i++)
                row[Kinds[i]] = cell.Tokens[i];
            if (cell.Dollars is { } dollars)
            {
                // Rounded: taking back an unfinished reply leaves a tail like 1e-17, not a real sum.
                row["c"] = new JsonArray(dollars.Select(sum => (JsonNode?)Math.Round(sum, 9)).ToArray());
                prices[model] ??= Prices.History(model);
            }
            rows.Add(row);
            used.Add(session);
        }
        var named = new JsonObject();
        foreach (var (sid, (_, text)) in titles)
            if (used.Contains(sid))
                named[sid] = text;
        return (rows, named, prices);
    }

    /// <summary>The logs of the sessions, then those of their subagents, at any depth below
    /// &lt;session&gt;\subagents, each with the session it belongs to. Claude Code deletes old folders
    /// itself: one that is gone by the time it is listed takes only itself out of the report.</summary>
    static IEnumerable<(string Path, string Session, bool IsAgent)> Files()
    {
        var deep = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var projects = Listing(() => Directory.EnumerateDirectories(Logs));
        foreach (var project in projects)
            foreach (var path in Listing(() => Directory.EnumerateFiles(project, "*.jsonl")))
                yield return (path, System.IO.Path.GetFileNameWithoutExtension(path), false);
        foreach (var project in projects)
            foreach (var session in Listing(() => Directory.EnumerateDirectories(project)))
            {
                var folder = System.IO.Path.Combine(session, "subagents");
                if (!Directory.Exists(folder))
                    continue;
                foreach (var path in Listing(() => Directory.EnumerateFiles(folder, "*.jsonl", deep)))
                    yield return (path, System.IO.Path.GetFileName(session), true);
            }
    }

    static List<string> Listing(Func<IEnumerable<string>> entries)
    {
        try
        {
            return entries().ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>The lines of a log, one at a time: a log may be hundreds of megabytes. None if it was
    /// last written before the cutoff, or is gone. Claude Code may be writing it at the moment.</summary>
    static IEnumerable<string> Lines(string path, long cutoff)
    {
        StreamReader reader;
        try
        {
            if (new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeSeconds() < cutoff)
                yield break;
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            reader = new StreamReader(stream, bufferSize: 64 * 1024);
        }
        catch (Exception)
        {
            yield break;
        }
        using (reader)
        {
            while (true)
            {
                string? line;
                try
                {
                    line = reader.ReadLine();
                }
                catch (Exception)
                {
                    yield break;
                }
                if (line is null)
                    yield break;
                yield return line;
            }
        }
    }

    /// <summary>The tokens of one reply, in the order of <see cref="Kinds"/>. A cache write without a
    /// breakdown counts as a 5-minute one, the default of the API.</summary>
    static long[] Tokens(JsonObject usage)
    {
        long Count(JsonNode? node) => (long)(Json.AsDouble(node) ?? 0);
        var hour = Count((usage["cache_creation"] as JsonObject)?["ephemeral_1h_input_tokens"]);
        return [Count(usage["input_tokens"]), Count(usage["output_tokens"]),
                Math.Max(0, Count(usage["cache_creation_input_tokens"]) - hour), hour, Count(usage["cache_read_input_tokens"])];
    }

    /// <summary>The last folder of the working directory, as the report groups by it.</summary>
    static string Project(string? cwd)
    {
        if (string.IsNullOrEmpty(cwd))
            return "?";
        var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(cwd));
        return name.Length > 0 ? name : "?";
    }

    /// <summary>The page with the data in it. The default encoder escapes &lt; and non-ASCII, so no
    /// value can close the script element. Filled in one pass, by a function: a title may itself hold
    /// "__TITLES__" or "$1".</summary>
    public static string Render(JsonArray rows, JsonObject titles, CostView costs, JsonObject prices)
    {
        var cost = new JsonObject
        {
            ["set"] = costs.Setting, ["on"] = costs.Shown, ["plan"] = costs.Plan, ["asOf"] = Prices.AsOf,
            ["budget"] = costs.Budget, ["updated"] = costs.Updated?.ToUnixTimeSeconds(),
        };
        var slots = new Dictionary<string, JsonNode>
        {
            ["__DATA__"] = rows, ["__TITLES__"] = titles, ["__COST__"] = cost, ["__PRICES__"] = prices,
        };
        using var stream = typeof(Report).Assembly.GetManifestResourceStream("Report.html")!;
        using var reader = new StreamReader(stream);
        return Regex.Replace(reader.ReadToEnd(), string.Join('|', slots.Keys), slot => slots[slot.Value].ToJsonString());
    }
}
