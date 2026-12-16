using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AlData.AiUsage.Core;

namespace AlData.AiUsage.Providers;

/// <summary>Antigravity CLI quota. No network of our own: the widget spawns the local
/// `agy usage --json` and parses what it prints; `agy` owns the OAuth token and makes the Google
/// call. The command prints command.data.groups[].buckets[], each bucket a limit window like
/// {"window":"weekly","remaining_fraction":1,"reset_time":"2026-12-19T18:50:16Z"}. The number is a
/// last-known snapshot (it refreshes when `agy` restarts).</summary>
public sealed class GeminiUsage : IProvider
{
    public string Name => "gemini_usage";
    public string Title => "Gemini";
    public string Short => "Ge";

    /// <summary>A cold CLI needs a moment; a hung one must never hold up the refresh.</summary>
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>Known windows to (seconds, short label). An unknown window still makes a gauge,
    /// just without a pace projection and shown by its raw name.</summary>
    static readonly Dictionary<string, (int Seconds, string Label)> Windows = new(StringComparer.OrdinalIgnoreCase)
    {
        ["daily"] = (86400, "1d"),
        ["weekly"] = (604800, "7d"),
        ["monthly"] = (2592000, "30d"),
    };

    static ProviderError Missing() => new("Antigravity CLI not found — install agy and sign in", "gemini_missing");
    static ProviderError SignIn() => new("not signed in — run agy and sign in", "gemini_signin");
    static ProviderError Broken() => new("agy usage did not return readable JSON", "gemini_broken");
    static ProviderError NoData() => new("no quota buckets from agy usage", "gemini_no_data");

    public async Task<List<Gauge>> FetchAsync(JsonObject settings, CancellationToken ct)
    {
        var (stdout, stderr) = await RunAgy(ct).ConfigureAwait(false);

        // A clear "please sign in" beats the generic broken message.
        if (Contains(stderr, "sign in") || Contains(stdout, "sign in"))
            throw SignIn();

        if (Json.Parse(stdout) is not JsonObject root
            || root["command"] is not JsonObject command
            || command["data"] is not JsonObject data)
            throw Broken();

        var now = DateTimeOffset.UtcNow;
        var gauges = new List<Gauge>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (data["groups"] is JsonArray groups)
        {
            foreach (var groupNode in groups)
            {
                if (groupNode is not JsonObject group)
                    continue;
                var hint = Json.AsString(group["name"]) ?? Title;
                if (group["buckets"] is not JsonArray buckets)
                    continue;
                foreach (var bucketNode in buckets)
                {
                    if (bucketNode is JsonObject bucket)
                        gauges.Add(MakeGauge(bucket, hint, now, keys));
                }
            }
        }

        if (gauges.Count == 0)
            throw NoData();
        return gauges;
    }

    static Gauge MakeGauge(JsonObject bucket, string hint, DateTimeOffset now, HashSet<string> keys)
    {
        var window = Json.AsString(bucket["window"]) ?? "";
        var known = Windows.TryGetValue(window, out var map);
        var label = known ? map.Label : (window.Length > 0 ? window : "gm");

        // A missing fraction is unknown, not full: a known upstream bug leaves full buckets without it.
        var remaining = Json.AsDouble(bucket["remaining_fraction"]);
        double? value = remaining is null ? null : Model.Clamp01(1 - remaining.Value);
        var moment = Model.ParseIso(bucket["reset_time"]);
        if (moment is { } at && at <= now)
        {
            // the window has already rolled over since agy last refreshed its snapshot
            value = 0.0;
            moment = null;
        }

        return new Gauge
        {
            Key = UniqueKey(window, bucket, keys),
            Label = label,
            Value = value,
            ResetsAt = moment,
            Hint = hint,
            WindowSeconds = known ? map.Seconds : null,
        };
    }

    /// <summary>"gemini_&lt;window>", sanitized to [a-z0-9_]; a clash within one fetch takes the
    /// bucket id (or a running index) so each gauge keeps its own key and its own hide state.</summary>
    static string UniqueKey(string window, JsonObject bucket, HashSet<string> keys)
    {
        var baseKey = "gemini_" + Sanitize(window);
        var key = baseKey;
        if (keys.Contains(key))
        {
            var suffix = Sanitize(Json.AsString(bucket["id"]) ?? "");
            key = suffix.Length > 0 ? $"{baseKey}_{suffix}" : baseKey;
            for (var index = 2; keys.Contains(key); index++)
                key = $"{baseKey}_{index}";
        }
        keys.Add(key);
        return key;
    }

    static string Sanitize(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (ch is >= 'a' and <= 'z' or >= '0' and <= '9' or '_')
                sb.Append(ch);
            else if (ch is >= 'A' and <= 'Z')
                sb.Append((char)(ch + 32));
            else
                sb.Append('_');
        }
        return sb.ToString();
    }

    static bool Contains(string text, string needle) =>
        text.Contains(needle, StringComparison.OrdinalIgnoreCase);

    /// <summary>Spawn `agy usage --json`, resolved on PATH (no hard-coded path, so a winget upgrade
    /// that moves the exe still works). Reads both streams, kills a hung process on timeout.</summary>
    static async Task<(string Out, string Err)> RunAgy(CancellationToken ct)
    {
        var info = new ProcessStartInfo("agy")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        info.ArgumentList.Add("usage");
        info.ArgumentList.Add("--json");

        Process process;
        try
        {
            process = Process.Start(info) ?? throw Missing();
        }
        catch (Win32Exception)
        {
            // agy is not on PATH, or Windows cannot start it
            throw Missing();
        }

        using (process)
        {
            var outTask = process.StandardOutput.ReadToEndAsync(ct);
            var errTask = process.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Kill(process);
                if (ct.IsCancellationRequested)
                    throw;        // the user cancelled the refresh; let it propagate
                throw Broken();   // our timeout: a hung CLI
            }

            string stdout = "", stderr = "";
            try
            {
                stdout = await outTask.ConfigureAwait(false);
                stderr = await errTask.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // a stream that closed mid-read is just empty for us
            }

            if (process.ExitCode != 0 && !Contains(stderr, "sign in") && !Contains(stdout, "sign in"))
                throw Broken();
            return (stdout, stderr);
        }
    }

    static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // already gone, or no rights to kill it: nothing else to do
        }
    }
}
