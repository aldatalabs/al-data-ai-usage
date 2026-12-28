using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AlData.AiUsage.Core;

/// <summary>Usage analytics from local Claude Code logs.
///
/// Reads %USERPROFILE%\.claude\projects\*\*.jsonl and the subagents' logs in the folders of the
/// sessions, read-only, and writes a single self-contained HTML report: the data is embedded in the
/// page; periods, the table, sessions and tips are computed in the browser.</summary>
public static partial class Report
{
    /// <summary>Whole calendar days, today included.</summary>
    const int Days = 90;
    /// <summary>How long Claude Code keeps its logs unless its settings say otherwise.</summary>
    const int Retention = 30;
    static readonly string Claude = System.IO.Path.Combine(
        Environment.GetEnvironmentVariable("USERPROFILE") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".claude");
    internal static readonly string Logs = System.IO.Path.Combine(Claude, "projects");
    /// <summary>What <see cref="Tokens"/> counts, as the page names it. A cache write is two kinds, for
    /// 5 minutes and for 1 hour: they are priced differently.</summary>
    internal static readonly string[] Kinds = ["in", "out", "cw5m", "cw1h", "cr"];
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

    sealed class Cell(string day, string model, Dictionary<string, Prices.Price[]> found)
    {
        public int Count;
        public long Last;
        public readonly long[] Tokens = new long[Kinds.Length];
        /// <summary>By kind, as <see cref="Prices.Cost"/> has them; null without a price for the model.</summary>
        public double[]? Dollars;

        /// <summary>Each reply by itself: its price may depend on its size, speed and region.</summary>
        public double[]? Price(long[] tokens, JsonObject usage) => Prices.Cost(model, day, tokens, usage, found);
    }

    /// <summary>How the page opens until a choice is made on it. Shown: with the dollars. Plan picks the words
    /// under the choice: "enterprise", "flat", or "" when it is not known. Budget is the plan's own, ready to show.</summary>
    public sealed record CostView(bool Shown = false, string Plan = "", string? Budget = null, DateTimeOffset? Updated = null);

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
    /// in it; <paramref name="costs"/> says whether the page opens with them, null is without.
    ///
    /// Days older than the logs come from <see cref="History"/>. <paramref name="keep"/>: the days just read are
    /// saved into it too, and the first save reads logs of any age; without it the history is only read.
    ///
    /// A model without a price is looked up in the price list, and the logs are read again only when that brought
    /// one: the dollars are counted reply by reply.</summary>
    public static string Build(string dir, CostView? costs, bool keep)
    {
        var window = DateTime.Today.AddDays(1 - Days);
        // only whether there is a file: reading it before the logs would slow down their reading
        var first = keep && !File.Exists(History.PathName);
        var found = PriceList.Read();
        var (rows, titles, prices) = Collect(first ? null : window, found);
        if (PriceList.Find(rows.OfType<JsonObject>(), found, daily: false) is { } more)
        {
            found = more;
            (rows, titles, prices) = Collect(first ? null : window, found);
        }
        var store = keep ? History.Save(rows, first ? null : window) : History.Read();
        var (data, older, complete) = History.Join(rows, store, window, Since());
        var sessions = new HashSet<string>();
        // a day from the history brings sessions and models of its own
        foreach (var row in data.OfType<JsonObject>())
        {
            sessions.Add(Json.AsString(row["s"]) ?? "");
            if (row["c"] is not null && Json.AsString(row["m"]) is { } model && !prices.ContainsKey(model) && Prices.History(model, found) is { } price)
                prices[model] = price;
        }
        var named = new JsonObject();
        foreach (var (sid, text) in titles)
            if (sessions.Contains(sid))
                named[sid] = Json.AsString(text);
        var kept = Kept();
        kept["complete"] = complete;
        kept["history"] = older;
        Directory.CreateDirectory(dir);
        var path = System.IO.Path.Combine(dir, FileName);
        File.WriteAllText(path, Render(data, named, costs ?? new CostView(), prices, kept));
        return path;
    }

    /// <summary>Rows (day, session, agent, project, model) with token counts and dollars, from the first second
    /// of <paramref name="from"/>, local time, or of any age when null; plus the titles of the sessions in the
    /// logs read and the prices of the models in the rows. A model without a price, its own or a
    /// <paramref name="found"/> one, has no dollars.
    ///
    /// A reply is logged several times while it streams, so it is counted by id, with the tokens of
    /// the row that has the most output: the early ones are unfinished. The agent is the type of the
    /// subagent; the main conversation has none. Title: a custom one (customTitle) beats a generated
    /// one (aiTitle); otherwise the start of the last prompt. The project is the one the session was
    /// started in, see <see cref="Project"/>, wherever it went later, and a subagent's is its session's.</summary>
    internal static (JsonArray Rows, JsonObject Titles, JsonObject Prices) Collect(DateTime? from, Dictionary<string, Prices.Price[]> found)
    {
        var seen = new Dictionary<(string?, string?), (Cell Cell, long[] Tokens, double[]? Dollars)>();
        // a reply begun before the cutoff belongs to that earlier day, also with the lines it streams after it
        var dropped = new HashSet<(string?, string?)>();
        var titles = new Dictionary<string, (int Rank, string Text)>();
        var cells = new SortedDictionary<(string Day, string Session, string Agent, string Project, string Model), Cell>(new KeyOrder());
        var cutoff = from is { } first ? new DateTimeOffset(first.Date).ToUnixTimeSeconds() : long.MinValue;
        var started = new Dictionary<string, string?>();
        string? Start(string log)
        {
            if (!started.TryGetValue(log, out var cwd))
                started[log] = cwd = FirstCwd(log);
            return cwd;
        }
        foreach (var (path, owner, log) in Files())
        {
            var isAgent = path != log;
            string? project = null;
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
                if (dropped.Contains(key)
                    || !DateTimeOffset.TryParse(Json.AsString(row["timestamp"]), CultureInfo.InvariantCulture,
                                                DateTimeStyles.AssumeLocal, out var when))
                    continue;
                var stamp = when.ToUnixTimeSeconds();
                if (stamp < cutoff)
                {
                    if (key != (null, null))
                        dropped.Add(key);
                    continue;
                }
                var session = Json.AsString(row["sessionId"]) is { Length: > 0 } id ? id : owner;
                var model = Json.AsString(message["model"]) is { Length: > 0 } name ? name : "?";
                var day = when.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var agent = !isAgent ? "" : Json.AsString(row["attributionAgent"]) is { Length: > 0 } type ? type : "unknown";
                // A subagent without the log of its session goes where it was started itself.
                project ??= Project(Start(log) ?? (isAgent ? FirstCwd(path) : null));
                var cellKey = (day, session, agent, project, model);
                if (!cells.TryGetValue(cellKey, out var cell))
                    cells[cellKey] = cell = new Cell(day, model, found);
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
                prices[model] ??= Prices.History(model, found);
            }
            rows.Add(row);
        }
        var named = new JsonObject();
        foreach (var (sid, (_, text)) in titles)
            named[sid] = text;
        return (rows, named, prices);
    }

    /// <summary>The logs of the sessions, then those of their subagents, at any depth below
    /// &lt;session&gt;\subagents, each with the session it belongs to and that session's own log, which
    /// may be gone. Claude Code deletes old folders itself: one that is gone by the time it is listed
    /// takes only itself out of the report.</summary>
    static IEnumerable<(string Path, string Session, string Log)> Files()
    {
        var deep = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var projects = Listing(() => Directory.EnumerateDirectories(Logs));
        foreach (var project in projects)
            foreach (var path in Listing(() => Directory.EnumerateFiles(project, "*.jsonl")))
                yield return (path, System.IO.Path.GetFileNameWithoutExtension(path), path);
        foreach (var project in projects)
            foreach (var session in Listing(() => Directory.EnumerateDirectories(project)))
            {
                var folder = System.IO.Path.Combine(session, "subagents");
                if (!Directory.Exists(folder))
                    continue;
                foreach (var path in Listing(() => Directory.EnumerateFiles(folder, "*.jsonl", deep)))
                    yield return (path, System.IO.Path.GetFileName(session), session + ".jsonl");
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

    /// <summary>The working directory of the first line of a log that has one, at any age: where its
    /// session was started. Null without one, or without the log; "" when it is there but unreadable.</summary>
    static string? FirstCwd(string path)
    {
        foreach (var line in Lines(path, long.MinValue))
            if (line.Contains("\"cwd\"", StringComparison.Ordinal) && Json.Parse(line) is JsonObject row && row.ContainsKey("cwd"))
                return Json.AsString(row["cwd"]) ?? "";
        return null;
    }

    /// <summary>The last folder of the directory a session was started in, as the report groups by it. A
    /// worktree of Claude Code, &lt;repo&gt;\.claude\worktrees\&lt;name&gt;, counts as its repository.</summary>
    static string Project(string? cwd)
    {
        if (string.IsNullOrEmpty(cwd))
            return "?";
        var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Worktree().Replace(cwd, "")));
        return name.Length > 0 ? name : "?";
    }

    [GeneratedRegex(@"[\\/]\.claude[\\/]worktrees[\\/].*\z", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Worktree();

    /// <summary>From which day the logs are complete, for the page to say so. Claude Code deletes a session's
    /// logs after cleanupPeriodDays in its settings, 30 by default, but keeps those of Claude Desktop: the
    /// days before are too low, not empty. A longer setting keeps nothing that was deleted before it was
    /// set, and when that was nobody knows, so the boundary never goes back further than the default.
    /// Only that number is read from the file.</summary>
    public static JsonObject Kept()
    {
        var days = Retained();
        return new JsonObject { ["since"] = History.Text(Since(days)), ["days"] = days, ["raised"] = days > Retention };
    }

    /// <summary>cleanupPeriodDays, the default without a number of at least 1.</summary>
    static int Retained()
    {
        var node = Json.ReadObject(System.IO.Path.Combine(Claude, "settings.json"))?["cleanupPeriodDays"];
        return node is JsonValue value && value.GetValueKind() == JsonValueKind.Number && Json.AsDouble(value) is >= 1.0 and var set
            ? (int)Math.Min(Math.Floor(set), int.MaxValue) : Retention;
    }

    /// <summary>The first day the logs are complete, as <see cref="Kept"/> says.</summary>
    internal static DateTime Since(int? days = null) => DateTime.Today.AddDays(1 - Math.Min(days ?? Retained(), Retention));

    /// <summary>The page with the data in it. The default encoder escapes &lt; and non-ASCII, so no
    /// value can close the script element. Filled in one pass, by a function: a title may itself hold
    /// "__TITLES__" or "$1". <paramref name="kept"/> is <see cref="Kept"/>, the boundary of complete days.</summary>
    public static string Render(JsonArray rows, JsonObject titles, CostView costs, JsonObject prices, JsonObject kept)
    {
        var cost = new JsonObject
        {
            ["on"] = costs.Shown, ["plan"] = costs.Plan, ["asOf"] = Prices.AsOf,
            ["budget"] = costs.Budget, ["updated"] = costs.Updated?.ToUnixTimeSeconds(),
        };
        var slots = new Dictionary<string, JsonNode>
        {
            ["__DATA__"] = rows, ["__TITLES__"] = titles, ["__COST__"] = cost, ["__PRICES__"] = prices, ["__LOGS__"] = kept,
        };
        using var stream = typeof(Report).Assembly.GetManifestResourceStream("Report.html")!;
        using var reader = new StreamReader(stream);
        return Regex.Replace(reader.ReadToEnd(), string.Join('|', slots.Keys), slot => slots[slot.Value].ToJsonString());
    }
}
