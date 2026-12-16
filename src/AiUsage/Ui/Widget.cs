using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using AlData.AiUsage.Core;
using AlData.AiUsage.Providers;
using AlData.AiUsage.Ui.Layouts;

namespace AlData.AiUsage.Ui;

/// <summary>The widget: owns the config, the gauges and the window, tray and refresh loop around them.</summary>
public sealed partial class Widget
{
    const int MinRefresh = 60;
    const int StaleFactor = 3;
    /// <summary>The widget's bottom padding may hide past the screen edge: otherwise the position the
    /// user set shifts up as soon as the widget grows.</summary>
    const int BottomOverhang = 12;
    static readonly TimeSpan TickEvery = TimeSpan.FromSeconds(30);
    static readonly TimeSpan TopEvery = TimeSpan.FromMilliseconds(800);
    /// <summary>The history of the usage report is saved this long after the start, not in the rush of it.</summary>
    const long HistoryAfter = 60_000;

    readonly JsonObject cfg;
    I18n i18n;
    List<LoadedProvider> providers;
    readonly List<string> localErrors = [];
    WidgetWindow window;
    readonly Refresher refresher;
    readonly Toasts toasts;
    readonly Tooltip tooltip;
    /// <summary>By provider, every built-in one, switched on or not.</summary>
    readonly Dictionary<string, SourceState> states;
    Theme theme;
    Layout layout;
    Tray? tray;
    bool hidden;
    string? systemSnapshot;
    readonly long startedAt = Environment.TickCount64;
    DateTime historyDay;

    public Widget()
    {
        cfg = Config.Load();
        window = new WidgetWindow(cfg.Flag("transparent", false));
        i18n = new I18n(cfg.Str("language", I18n.SystemCode));
        providers = ProviderRegistry.LoadAll(cfg);
        states = Cache.Load(ProviderRegistry.Names);
        AdoptLegacyHidden();
        DropForeignCache();
        theme = MakeTheme();
        layout = MakeLayout();
        systemSnapshot = SystemSnapshot();
        toasts = new Toasts(() => window.Handle);
        tooltip = new Tooltip(() => window, TooltipText, () => theme);
        refresher = new Refresher(providers, Interval,
                                  results => window.Dispatcher.InvokeAsync(() => OnFetched(results)));
    }

    public void Start()
    {
        Wire();
        Redraw();
        window.Show();
        StartTray();
        UpdateTray();
        Every(TickEvery, Tick);
        Every(TopEvery, KeepOnTop);
        Every(ShuffleEvery, ShuffleTick);
        refresher.Start(states.Values);
    }

    /// <summary>What the widget asks of its window; again for each window that replaces it.</summary>
    void Wire()
    {
        window.Topmost = cfg.Flag("topmost", true);
        window.Locked = () => cfg.Flag("locked", false);
        window.DoubleClicked += RefreshNow;
        window.MenuRequested += PopupMenu;
        window.MouseEnter += (_, _) =>
        {
            if (!arranging)
                tooltip.Schedule();
        };
        window.MouseLeave += (_, _) => tooltip.Leave();
        window.PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (!arranging)
                tooltip.Hide();
        };
        WireArrange();
        window.Moved += (x, y) =>
        {
            cfg["position"] = new JsonObject { ["x"] = x, ["y"] = y };
            Config.Save(cfg);
        };
        window.DpiChanged += (_, _) =>
        {
            layout = MakeLayout();
            Redraw();
        };
    }

    /// <summary>Transparency is a property of the window itself, so a new window takes the place
    /// of the old one. The new one is up before the old one goes: no flicker.</summary>
    void SetTransparent(bool value)
    {
        cfg["transparent"] = value;
        Config.Save(cfg);
        tooltip.Hide();
        var old = window;
        window = new WidgetWindow(value);
        Wire();
        layout = MakeLayout();
        Redraw();
        if (!hidden)
            window.Show();
        old.Close();
    }

    public void Quit()
    {
        refresher.Stop();
        tray?.Dispose();
        tray = null;
        Application.Current.Shutdown();
    }

    static void Every(TimeSpan period, Action action)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = period };
        timer.Tick += (_, _) => action();
        timer.Start();
    }

    // --- data ------------------------------------------------------------
    /// <summary>Palette colors override the theme from the config.</summary>
    Theme MakeTheme() =>
        Theme.From(Json.Merge(cfg.Obj("theme") ?? new JsonObject(), Palettes.Colors(cfg.Str("palette", Palettes.Default))));

    Layout MakeLayout() => Skins.Make(cfg.Str("layout", "rows"), new LayoutOptions(
        theme, cfg.Num("scale", 1.0), cfg.Flag("show_reset", true), i18n, cfg.Flag("show_pace", true),
        cfg.Str("color_mode", "pace"), cfg.Int("icons", 8), cfg["lines"], window.PixelsPerDip, window.Transparent,
        cfg.Str("arrange", "stack"),
        ShortNames ? ProviderRegistry.Catalog(cfg).ToDictionary(p => p.Title, p => p.Short) : null));

    /// <summary>Badges on the widget instead of the sources' names; the tooltip, the menu and the alerts keep the names.</summary>
    bool ShortNames => cfg.Str("source_names", "full") == "short";

    int Interval => Math.Max(MinRefresh, cfg.Int("refresh_seconds", 600));

    /// <summary>Check marks are kept per account: a company account has other gauges than a personal
    /// one. Gauges without an account use the plain "hidden" list.</summary>
    HashSet<string> HiddenKeys(string provider, string account)
    {
        var settings = cfg.Obj("providers").Obj(provider);
        var list = account != "" ? settings.Obj("hidden_by_account")?[account] : settings?["hidden"];
        return list is JsonArray items ? items.Select(Json.AsString).OfType<string>().ToHashSet() : [];
    }

    /// <summary>The sources that are switched on, in the order of the config.</summary>
    IEnumerable<SourceState> Sources => providers.Select(p => StateOf(p.Name));

    /// <summary>A provider the config names but the widget does not have gets a state too, for its error.</summary>
    SourceState StateOf(string provider)
    {
        if (!states.TryGetValue(provider, out var state))
            states[provider] = state = new SourceState(provider);
        return state;
    }

    List<Gauge> Gauges => Sources.SelectMany(s => s.Gauges).ToList();

    /// <summary>Gauges in the order the user dragged them into. The data and the cache keep the order of
    /// the fetch: without the lists, and after Reset order, that is the order.</summary>
    List<Gauge> Ordered =>
        Order.Apply(Gauges, cfg.Strings("source_order"), provider => cfg.Obj("providers").Obj(provider).Strings("order"));

    /// <summary>Gauges minus the ones hidden via check marks in the sources menu.</summary>
    List<Gauge> Visible => Ordered.Where(g => !HiddenKeys(g.Provider, g.Account).Contains(g.Key)).ToList();

    List<string> Errors => Sources.Select(s => Error(s)).OfType<string>().Concat(localErrors).ToList();

    /// <summary>What is wrong with a source, null when nothing is. In a pause the minutes are the ones left.</summary>
    string? Error(SourceState state, bool named = true)
    {
        if (state.Failure is not { } failure)
            return null;
        if (!named)
            failure = failure with { Source = null };
        if (state.NextAllowedAt is { } until)
            failure = failure with
            {
                Params = new Dictionary<string, object?>(failure.Params ?? new Dictionary<string, object?>())
                {
                    ["minutes"] = Math.Max(1, (int)Math.Ceiling((until - DateTimeOffset.UtcNow).TotalMinutes)),
                },
            };
        return i18n.Error(failure);
    }

    /// <summary>Check marks made before gauges carried an account belong to the account that was
    /// cached with them. One-time move into hidden_by_account; the old list stays for gauges
    /// without an account.</summary>
    void AdoptLegacyHidden()
    {
        var changed = false;
        var current = ProviderRegistry.Accounts(providers);
        foreach (var (provider, node) in cfg.Obj("providers") ?? new JsonObject())
        {
            if (node is not JsonObject settings || !Json.Truthy(settings["hidden"]) || settings.ContainsKey("hidden_by_account"))
                continue;
            var accounts = StateOf(provider).Gauges.Where(g => g.Account != "").Select(g => g.Account).ToHashSet();
            if (accounts.Count == 0 && current.TryGetValue(provider, out var signedIn) && signedIn != "")
                accounts = [signedIn];   // an old cache: the marks were made under the signed-in account
            if (accounts.Count != 1)
                continue;
            settings["hidden_by_account"] = new JsonObject { [accounts.First()] = settings["hidden"]!.DeepClone() };
            changed = true;
        }
        if (changed)
            Config.Save(cfg);
    }

    /// <summary>Cached numbers of another account must not be shown: the user switched accounts while
    /// the widget was down. Without them the first fetch happens right away.</summary>
    void DropForeignCache()
    {
        foreach (var (provider, account) in ProviderRegistry.Accounts(providers))
            if (StateOf(provider).KeepAccount(account))
                states[provider] = new SourceState(provider);   // a new token too, and a fresh rate-limit window
    }

    void OnFetched(List<FetchResult> results)
    {
        // one switched off while it was being asked stays off
        var arrived = results.Where(r => providers.Any(p => p.Name == r.Provider) && StateOf(r.Provider).Take(r))
                             .Select(r => r.Provider).ToHashSet();
        Cache.Save(states.Values);
        CheckToasts(arrived);
        Redraw();
        UpdateTray();
    }

    public void RefreshNow() => refresher.Wake();

    /// <summary>For the sources that have just brought numbers: the ones a source left behind tell nothing new.</summary>
    void CheckToasts(HashSet<string> arrived)
    {
        var settings = cfg.Obj("toasts");
        if (!settings.Flag("enabled", true))
            return;
        var thresholds = (settings?["thresholds"] as JsonArray ?? []).Select(Json.AsDouble).OfType<double>().ToList();
        // not in the defaults: a config saved by an earlier version has its own copy of the list, without it
        if (thresholds.Count > 0)
            thresholds.Add(100);
        toasts.Check(Visible.Where(g => arrived.Contains(g.Provider)), thresholds.Order().ToList(), theme, i18n,
                     cfg.Str("color_mode", "pace") == "pace");
    }

    /// <summary>Reset timers keep ticking between requests.</summary>
    void Tick()
    {
        FollowSystemTheme();
        if (Gauges.Count > 0)
            Redraw();
        SaveHistory();
    }

    /// <summary>Once a calendar day the days the logs of Claude Code still hold in full go into the history of the
    /// usage report, off the UI thread. report_history is read here, on it.</summary>
    void SaveHistory()
    {
        if (historyDay == DateTime.Today || Environment.TickCount64 - startedAt < HistoryAfter || !cfg.Flag("report_history", true))
            return;
        historyDay = DateTime.Today;
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                History.Update();
            }
            catch (Exception e)
            {
                System.Diagnostics.Trace.WriteLine(e);
            }
            // the logs read leave tens of megabytes of garbage, which an idle widget would hold for hours; a plain
            // collection frees it but keeps the regions committed, an aggressive one gives them back to Windows
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        });
    }

    string? SystemSnapshot() =>
        cfg.Str("palette", Palettes.Default) == Palettes.SystemCode ? Json.Serialize(Palettes.SystemColors()) : null;

    /// <summary>The user may have switched Windows from the light theme to the dark one.</summary>
    void FollowSystemTheme()
    {
        var snapshot = SystemSnapshot();
        if (snapshot is null || snapshot == systemSnapshot)
        {
            systemSnapshot = snapshot;
            return;
        }
        systemSnapshot = snapshot;
        theme = MakeTheme();
        layout = MakeLayout();
        Redraw();
        UpdateTray();
    }

    /// <summary>The taskbar is topmost too, and a click on it puts the widget beneath it: the place in
    /// the topmost band has to be reasserted. Left alone while a menu or the tooltip is open, or it
    /// would cover them.</summary>
    void KeepOnTop()
    {
        if (cfg.Flag("topmost", true) && !hidden && !MenuOpen && !tooltip.IsOpen)
            window.KeepOnTop();
    }

    // --- drawing ---------------------------------------------------------
    void Redraw()
    {
        var shown = Dropped(Visible);
        Size size;
        if (shown.Count > 0)
        {
            var current = layout;
            var mode = ArrangeMode();
            size = current.Size(shown);
            window.Paint(theme.Bg, dc =>
            {
                current.Mode = mode;
                current.Draw(dc, shown);
            });
        }
        else
        {
            var errors = Errors;
            size = window.PaintStatus(errors.Count > 0 ? errors[0] : i18n.T("status.loading"), theme.Bg, theme.Dim);
        }
        Place(size);
    }

    /// <summary>Size in DIPs; the position in the config is in physical pixels.</summary>
    void Place(Size size)
    {
        var ppd = window.PixelsPerDip;
        var width = (int)Math.Round(size.Width * ppd);
        var height = (int)Math.Round(size.Height * ppd);
        var screenW = Native.GetSystemMetrics(Native.SmCxScreen);
        var screenH = Native.GetSystemMetrics(Native.SmCyScreen);
        var position = cfg.Obj("position");
        int x, y;
        if (Json.AsInt(position?["x"]) is { } px && Json.AsInt(position?["y"]) is { } py)
            (x, y) = (px, py);
        else
            (x, y) = (screenW - width - 320, screenH - height - 4);
        x = Math.Max(0, Math.Min(x, screenW - width));
        y = Math.Max(0, Math.Min(y, screenH - height + BottomOverhang));
        window.Place(x, y, width, height);
    }

    // --- tooltip ---------------------------------------------------------
    /// <summary>The full data: exact percent, reset time, plan, refresh status.</summary>
    string TooltipText()
    {
        var lines = new List<string>();
        if (Plan() is { } plan)
            lines.Add($"Claude · {i18n.T("tip.plan")} {plan}");
        var shown = Visible;
        var labels = shown.Select(g => $"{g.Source} {i18n.GaugeLabel(g)}".Trim()).ToList();
        var width = labels.Select(l => l.Length).DefaultIfEmpty(0).Max();
        var unknown = i18n.T("time.unknown");
        foreach (var (gauge, label) in shown.Zip(labels))
        {
            var tail = $"{i18n.T("tip.resets")} {Model.ResetFull(gauge.ResetsAt, unknown)}";
            if (Model.Countdown(gauge.ResetsAt, i18n.Units) is { Length: > 0 } left)
                tail += $" ({left})";
            if (Model.Pace(gauge) is { } forecast)
            {
                tail += $"  {i18n.T("pace.projected", ("n", (int)Math.Round(forecast.Projected * 100)))}";
                if (forecast.ExhaustAt is { } exhaustAt)
                    tail += $" ⚠ {i18n.T("pace.out", ("time", Clock(exhaustAt, "HH:mm")))}";
            }
            var value = Model.Percent(gauge) is { } pct ? $"{pct}%" : "—";
            if (gauge.Detail.Length > 0)
                value += $" ({gauge.Detail})";
            lines.Add($"{label.PadRight(width)}  {value,4}  {tail}");
        }
        if (Sources.Where(s => s.Failure is null).Max(s => s.FetchedAt) is { } at)
        {
            var line = $"{i18n.T("tip.updated")} {Clock(at, "HH:mm:ss")}";
            if ((DateTimeOffset.UtcNow - at).TotalSeconds > Interval * StaleFactor)
                line += $" · {i18n.T("tip.stale")}";
            lines.Add(line);
        }
        foreach (var state in Sources)
        {
            if (state.Gauges.Count > 0 && state.FetchedAt is { } then && Error(state, named: false) is { } reason)
            {
                var since = Clock(then, then.ToLocalTime().Date == DateTime.Today ? "HH:mm" : "dd.MM HH:mm");
                lines.Add($"⚠ {state.Failure?.Source}: {i18n.T("tip.last", ("time", since))} · {reason}");
            }
            else if (Error(state) is { } error)
            {
                lines.Add(error);
            }
        }
        lines.AddRange(localErrors);
        if (lines.Count == 0)
            lines.Add(i18n.T("status.no_data"));
        return string.Join("\n", lines);
    }

    static string Clock(DateTimeOffset at, string format) => at.ToLocalTime().ToString(format, CultureInfo.InvariantCulture);

    // --- tray ------------------------------------------------------------
    void StartTray()
    {
        if (!cfg.Obj("tray").Flag("enabled", true))
            return;
        try
        {
            tray = new Tray();
            tray.LeftClick += ToggleHidden;
            tray.RightClick += PopupMenu;
        }
        catch (Exception e)
        {
            localErrors.Add(i18n.T("err.tray", ("detail", e.Message)));
        }
    }

    void UpdateTray()
    {
        if (tray is null)
            return;
        var known = Visible.Where(g => g.Value is not null).ToList();
        var worst = known.OrderByDescending(g => g.Value).FirstOrDefault();
        var color = Model.LevelColor(worst?.Value, theme.Levels, theme.Dim);
        var failed = new HashSet<string>();   // one sign per source: the text has 127 characters at most
        var tip = string.Join(" · ", known.Select(g =>
            $"{(g.AsOf is not null && failed.Add(g.Provider) ? "⚠ " : "")}{g.Source} {i18n.GaugeLabel(g)} {Model.Percent(g)}%".Trim()));
        tray.Update(worst?.Value, color, tip.Length > 0 ? tip : "al-data-ai-usage");
    }

    void ToggleHidden()
    {
        EndArrange();
        hidden = !hidden;
        tooltip.Hide();
        if (hidden)
        {
            window.Hide();
            return;
        }
        window.Show();
        window.Topmost = cfg.Flag("topmost", true);
        Redraw();
    }
}
