using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AlData.AiUsage.Core;

namespace AlData.AiUsage.Providers;

/// <summary>Codex limits, asked of Codex itself (CodexServer). When it does not answer, the snapshot
/// it left in its session log (%USERPROFILE%\.codex\sessions\YYYY\MM\DD\rollout-*.jsonl), a line like
/// "rate_limits":{"primary":{"used_percent":5.0,"window_minutes":300,"resets_at":1790451451}, ...}.
/// The log knows only what Codex saw at its last reply on this PC: what was spent since on another
/// one or in the cloud is not there.</summary>
public sealed class CodexUsage : IProvider
{
    public string Name => "codex_usage";
    public string Title => "Codex";

    static readonly string Home = Environment.GetEnvironmentVariable("USERPROFILE") is { Length: > 0 } home
        ? home
        : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static readonly string Sessions = Path.Combine(Home, ".codex", "sessions");

    /// <summary>The snapshot sits at the end of the file, no need to read all of it.</summary>
    const int TailBytes = 256 * 1024;
    const string Marker = "\"rate_limits\"";
    static readonly Regex Stamp = new("\\G\\{\"timestamp\":\"([^\"]+)\"", RegexOptions.CultureInvariant);
    static readonly string[] Slots = ["primary", "secondary"];

    /// <summary>A reset this close to a whole window away belongs to a window that has not begun.</summary>
    static readonly TimeSpan NotStarted = TimeSpan.FromMinutes(2);

    /// <summary>window_minutes to gauge key; other windows are shown as they are.</summary>
    static readonly Dictionary<int, (string Key, string Label)> Windows = new()
    {
        [300] = ("codex_primary", "5h"),
        [10080] = ("codex_secondary", "7d"),
    };

    /// <summary>The last answer of Codex, in the shape of the log, and when it came.</summary>
    (JsonObject Snapshot, DateTimeOffset At)? live;

    static ProviderError Missing() => new("no Codex sessions - run codex once", "codex_missing");
    static ProviderError NoData() => new("no rate limits in the Codex log yet", "codex_no_data");

    static string NewestLog()
    {
        if (!Directory.Exists(Sessions))
            throw Missing();
        string? newest = null;
        var newestTime = DateTime.MinValue;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var path in Directory.EnumerateFiles(Sessions, "*.jsonl", options))
        {
            DateTime time;
            try
            {
                time = File.GetLastWriteTimeUtc(path);
            }
            catch (Exception)
            {
                continue;
            }
            if (time > newestTime)
            {
                newest = path;
                newestTime = time;
            }
        }
        return newest ?? throw Missing();
    }

    static string Tail(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var start = Math.Max(0, stream.Length - TailBytes);
        stream.Seek(start, SeekOrigin.Begin);
        var buffer = new byte[stream.Length - start];
        stream.ReadExactly(buffer);
        return Encoding.UTF8.GetString(buffer);
    }

    /// <summary>The last rate_limits object in the text, cut out by brace balance, and the time of
    /// its line ({"timestamp":"2026-12-15T09:30:48.557Z", ...); null when the line is cut.</summary>
    static (JsonObject Snapshot, DateTimeOffset? At) LastSnapshot(string text)
    {
        var start = text.LastIndexOf(Marker, StringComparison.Ordinal);
        if (start < 0)
            throw NoData();
        var brace = text.IndexOf('{', start + Marker.Length);
        if (brace < 0)
            throw NoData();
        int depth = 0, end = -1;
        for (var index = brace; index < text.Length; index++)
        {
            if (text[index] == '{')
            {
                depth++;
            }
            else if (text[index] == '}' && --depth == 0)
            {
                end = index + 1;
                break;
            }
        }
        if (end < 0)
            throw NoData();
        var snapshot = Json.Parse(text[brace..end]) as JsonObject
                       ?? throw new ProviderError("Codex log is not readable", "codex_broken");
        var stamp = Stamp.Match(text, text.LastIndexOf('\n', start) + 1);
        return (snapshot, stamp.Success ? Model.ParseIso(JsonValue.Create(stamp.Groups[1].Value)) : null);
    }

    /// <summary>The answer of Codex in the shape of its log.</summary>
    static JsonObject FromServer(JsonObject limits)
    {
        var snapshot = new JsonObject();
        foreach (var slot in Slots)
        {
            if (limits[slot] is JsonObject block)
                snapshot[slot] = new JsonObject
                {
                    ["used_percent"] = block["usedPercent"]?.DeepClone(),
                    ["window_minutes"] = block["windowDurationMins"]?.DeepClone(),
                    ["resets_at"] = block["resetsAt"]?.DeepClone(),
                };
        }
        return snapshot;
    }

    /// <summary>What Codex says now; else the newer of its last answer and the log.</summary>
    async Task<JsonObject> SnapshotAsync(CancellationToken ct)
    {
        if (await CodexServer.LimitsAsync(Home, ct).ConfigureAwait(false) is { } limits
            && FromServer(limits) is { Count: > 0 } fresh)
        {
            live = (fresh, DateTimeOffset.UtcNow);
            return fresh;
        }
        try
        {
            var (logged, at) = LastSnapshot(Tail(NewestLog()));
            return live is { } last && !(at > last.At) ? last.Snapshot : logged;
        }
        catch (Exception) when (live is not null)
        {
            return live.Value.Snapshot;
        }
    }

    static Gauge MakeGauge(string key, string label, JsonObject block, DateTimeOffset now)
    {
        var minutes = Json.AsInt(block["window_minutes"]);
        var moment = block["resets_at"] is JsonValue raw && raw.GetValueKind() == System.Text.Json.JsonValueKind.Number
            ? Model.ParseIso(raw)
            : null;
        double? value = Model.Clamp01((Json.AsDouble(block["used_percent"]) ?? 0) / 100.0);
        if (moment is { } at && at <= now)
        {
            // the window has already rolled over since Codex's last reply
            value = 0.0;
            moment = null;
        }
        else if (value == 0 && minutes is > 0 && moment >= now.AddMinutes(minutes.Value) - NotStarted)
        {
            // nothing spent yet: Codex counts a full window from the moment it was asked
            moment = null;
        }
        return new Gauge
        {
            Key = key,
            Label = label,
            Value = value,
            ResetsAt = moment,
            Hint = "Codex",
            WindowSeconds = minutes is > 0 ? minutes * 60 : null,
        };
    }

    public async Task<List<Gauge>> FetchAsync(JsonObject settings, CancellationToken ct)
    {
        var snapshot = await SnapshotAsync(ct).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var gauges = new List<Gauge>();
        foreach (var slot in Slots)
        {
            if (snapshot[slot] is not JsonObject block)
                continue;
            var (key, label) = Json.AsInt(block["window_minutes"]) is { } m && Windows.TryGetValue(m, out var known)
                ? known
                : ($"codex_{slot}", "cx");
            gauges.Add(MakeGauge(key, label, block, now));
        }
        if (gauges.Count == 0)
            throw NoData();
        return gauges;
    }
}
