using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AlData.AiUsage.Core;
using AlData.AiUsage.Ui;

namespace AlData.AiUsage.Providers;

/// <summary>Asks Codex itself for the limits: starts the installed `codex app-server`, the JSON-RPC
/// over stdio that the Codex IDE extension uses, reads account/rateLimits/read and lets it exit.
/// Codex makes the network call with its own sign-in; the widget never sees the token.</summary>
internal static class CodexServer
{
    /// <summary>For all copies of Codex together: a hung one must never hold up the refresh.</summary>
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    /// <summary>How long Codex may take to exit by itself once its input is closed.</summary>
    static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(2);

    /// <summary>The Codex app from the Store; its folder carries the version, so Windows is asked for it.</summary>
    const string AppFamily = "OpenAI.Codex_2p2nqsd0c76g0";

    static readonly string[] Editors = [".vscode", ".vscode-insiders", ".cursor", ".windsurf"];

    /// <summary>The CLI on PATH: the installer's name, the ones winget keeps, the npm wrapper.</summary>
    static readonly string[] CliNames =
        ["codex.exe", "codex-x86_64-pc-windows-msvc.exe", "codex-aarch64-pc-windows-msvc.exe", "codex.cmd"];

    /// <summary>JSON-RPC "invalid request": a Codex too old to know the method, or not signed in.</summary>
    const int InvalidRequest = -32600;

    /// <summary>The rateLimits object of the answer, or null when no copy of Codex gave one.</summary>
    public static async Task<JsonObject?> LimitsAsync(string home, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        foreach (var path in Installed(home))
        {
            try
            {
                var answer = await AskAsync(path, home, timeout.Token).ConfigureAwait(false);
                if (answer?["result"] is JsonObject result)
                    return result["rateLimits"] as JsonObject;
                if (answer?["error"] is JsonObject error && Json.AsInt(error["code"]) != InvalidRequest)
                    return null;   // Codex could not reach its server: another copy would not either
            }
            catch (OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                return null;   // our timeout
            }
            catch (Exception e)
            {
                Trace.TraceWarning($"codex app-server, {path}: {e.Message}");
            }
        }
        return null;
    }

    /// <summary>Every copy of Codex there is. The app and the extension update themselves, so they
    /// come before a CLI that may be old.</summary>
    static IEnumerable<string> Installed(string home)
    {
        if (PackageFolder(AppFamily) is { } app)
        {
            var path = Path.Combine(app, "app", "resources", "codex.exe");
            if (File.Exists(path))
                yield return path;
        }

        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "windows-aarch64" : "windows-x86_64";
        foreach (var editor in Editors)
        {
            var extensions = new DirectoryInfo(Path.Combine(home, editor, "extensions"));
            if (!extensions.Exists)
                continue;
            var newest = extensions.GetDirectories("openai.chatgpt-*")
                .OrderByDescending(d => d.LastWriteTimeUtc)
                .Select(d => Path.Combine(d.FullName, "bin", arch, "codex.exe"))
                .FirstOrDefault(File.Exists);
            if (newest is not null)
                yield return newest;
        }

        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            var dir = folder.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(dir))
                continue;
            foreach (var name in CliNames)
            {
                var path = Path.Combine(dir, name);
                if (File.Exists(path))
                    yield return path;
            }
        }
    }

    /// <summary>Where Windows keeps the installed package of a family, or null.</summary>
    static string? PackageFolder(string family)
    {
        try
        {
            uint count = 0, length = 0;
            // the first call only measures; with no such package it succeeds with nothing to read
            if (Native.GetPackagesByPackageFamily(family, ref count, null, ref length, null) != Native.ErrorInsufficientBuffer)
                return null;
            var names = new char[length];
            if (Native.GetPackagesByPackageFamily(family, ref count, new IntPtr[count], ref length, names) != 0)
                return null;
            var name = new string(names).Split('\0')[0];

            length = 0;
            if (Native.GetPackagePathByFullName(name, ref length, null) != Native.ErrorInsufficientBuffer)
                return null;
            var path = new char[length];
            return Native.GetPackagePathByFullName(name, ref length, path) == 0 ? new string(path).TrimEnd('\0') : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>One conversation: initialize, the question, its answer. Null when Codex hung up.</summary>
    static async Task<JsonObject?> AskAsync(string path, string home, CancellationToken ct)
    {
        var utf8 = new UTF8Encoding(false);
        var info = new ProcessStartInfo(path)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = home,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = utf8,
            StandardOutputEncoding = utf8,
        };
        info.ArgumentList.Add("app-server");

        using var process = Process.Start(info) ?? throw new InvalidOperationException("did not start");
        try
        {
            process.BeginErrorReadLine();   // nobody reads it, but a full pipe would stop Codex

            async Task Send(JsonObject message)
            {
                await process.StandardInput.WriteLineAsync(Json.Serialize(message).AsMemory(), ct).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            }

            async Task<JsonObject?> Answer(int id)
            {
                // notifications come in between
                while (await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                {
                    if (Json.Parse(line) is JsonObject message && Json.AsInt(message["id"]) == id)
                        return message;
                }
                return null;
            }

            await Send(new JsonObject
            {
                ["id"] = 1,
                ["method"] = "initialize",
                ["params"] = new JsonObject
                {
                    ["clientInfo"] = new JsonObject
                    {
                        ["name"] = "al-data-ai-usage",
                        ["title"] = "AI Usage Limits",
                        ["version"] = AppInfo.Version,
                    },
                },
            }).ConfigureAwait(false);
            if ((await Answer(1).ConfigureAwait(false))?["result"] is null)
                return null;
            await Send(new JsonObject { ["method"] = "initialized" }).ConfigureAwait(false);
            await Send(new JsonObject { ["id"] = 2, ["method"] = "account/rateLimits/read" }).ConfigureAwait(false);
            return await Answer(2).ConfigureAwait(false);
        }
        finally
        {
            await EndAsync(process).ConfigureAwait(false);
        }
    }

    /// <summary>Codex exits when its input closes; one that does not is killed.</summary>
    static async Task EndAsync(Process process)
    {
        try
        {
            process.StandardInput.Close();
        }
        catch (Exception)
        {
            // it has already gone, and the pipe with it
        }
        try
        {
            using var wait = new CancellationTokenSource(ExitTimeout);
            await process.WaitForExitAsync(wait.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
                // already gone, or no rights to kill it: nothing else to do
            }
        }
    }
}
