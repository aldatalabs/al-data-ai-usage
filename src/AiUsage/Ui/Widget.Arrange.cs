using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Input;
using AlData.AiUsage.Core;
using AlData.AiUsage.Ui.Layouts;

namespace AlData.AiUsage.Ui;

/// <summary>The arrange mode: gauges are dragged within their source, sources among each other, on the
/// widget itself. The window takes the foreground for it, so Esc reaches it and a click elsewhere ends
/// it. The order is written once, on the release.</summary>
public sealed partial class Widget
{
    /// <summary>What a press took: a gauge by its key, or a source by its caption (Key null); and where in
    /// the cell the press was, so that point stays under the pointer.</summary>
    sealed record Grab(string Provider, string? Key, string? Caption, Point Press, Vector Offset);

    bool arranging, arrangeSeen, dragging;
    Grab? grab;
    Point pointer;

    bool CanArrange => !hidden && Visible.Count >= 2;

    bool HasOrder => cfg.Strings("source_order").Count > 0
        || (cfg.Obj("providers") ?? new JsonObject()).Any(p => (p.Value as JsonObject).Strings("order").Count > 0);

    void WireArrange()
    {
        window.Arranging = () => arranging;
        window.ArrangePress += ArrangePress;
        window.ArrangeMove += ArrangeMove;
        window.ArrangeRelease += ArrangeRelease;
        window.Escaped += EndArrange;
        window.Activated += (_, _) => arrangeSeen = true;
        // a deactivation before the window was ever active is the menu closing, not a click elsewhere
        window.Deactivated += (_, _) =>
        {
            if (arrangeSeen)
                EndArrange();
        };
    }

    void EnterArrange()
    {
        if (arranging || !CanArrange)
            return;
        arranging = true;
        tooltip.Pin(i18n.T("arrange.hint"));
        Redraw();
        window.Activate();
        arrangeSeen = window.IsActive;
    }

    void EndArrange()
    {
        if (!arranging)
            return;
        arranging = false;
        grab = null;
        dragging = false;
        tooltip.Hide();
        window.ReleaseMouseCapture();
        window.Cursor = null;
        Redraw();
    }

    /// <summary>A gauge without a provider (an old cache) has nowhere to write its order: it stays put.</summary>
    void ArrangePress(Point p)
    {
        var shown = Visible;
        grab = shown.Count > 0 && layout.HitTest(shown, p) is { Gauge.Provider.Length: > 0 } hit
            ? new Grab(hit.Gauge.Provider, hit.Caption is null ? hit.Gauge.Key : null, hit.Caption, p, p - hit.Cell.TopLeft)
            : null;
        dragging = false;
    }

    /// <summary>Nothing moves until the pointer leaves the system's drag threshold.</summary>
    void ArrangeMove(Point p)
    {
        if (grab is not { } g)
        {
            var shown = Visible;
            window.Cursor = shown.Count > 0 && layout.HitTest(shown, p) is not null ? Cursors.SizeAll : null;
            return;
        }
        pointer = p;
        dragging = dragging || Math.Abs(p.X - g.Press.X) > SystemParameters.MinimumHorizontalDragDistance
                            || Math.Abs(p.Y - g.Press.Y) > SystemParameters.MinimumVerticalDragDistance;
        if (dragging)
            Redraw();
    }

    void ArrangeRelease(Point p)
    {
        if (grab is { } g && dragging)
        {
            pointer = p;
            var before = Visible;
            var after = Dropped(before);
            if (grab is not null && !after.SequenceEqual(before))
                SaveOrder(g, after);
        }
        grab = null;
        dragging = false;
        Redraw();
        ArrangeMove(p);
    }

    /// <summary>The gauges as they would stand if the drag ended at the pointer. A refresh may take the
    /// dragged gauge or source out of the data: then the drag is let go, nothing written.</summary>
    List<Gauge> Dropped(List<Gauge> shown)
    {
        if (grab is not { } g || !dragging)
            return shown;
        var start = shown.FindIndex(x => x.Provider == g.Provider);
        var from = shown.FindIndex(x => x.Provider == g.Provider && (g.Key is null || x.Key == g.Key));
        if (from < 0)
        {
            grab = null;
            dragging = false;
            return shown;
        }
        if (g.Key is not null)
        {
            var result = shown.ToList();
            result.RemoveAt(from);
            result.Insert(start + layout.SlotOf(shown, g.Provider, pointer), shown[from]);
            return result;
        }
        var sources = shown.Select(x => x.Provider).Distinct().Where(x => x != g.Provider).ToList();
        sources.Insert(Math.Min(sources.Count, layout.SourceSlot(shown, g.Caption ?? "", pointer)), g.Provider);
        return sources.SelectMany(source => shown.Where(x => x.Provider == source)).ToList();
    }

    Layout.Arranging? ArrangeMode() =>
        !arranging ? null
        : grab is { } g && dragging ? new(g.Provider, g.Key, g.Caption, g.Key is null ? null : pointer - g.Offset)
        : new(null, null, null, null);

    /// <summary>The whole list is written: what is not on screen now (another account's gauge, a hidden
    /// one, a disabled source) keeps its place among the rest.</summary>
    void SaveOrder(Grab g, List<Gauge> after)
    {
        if (g.Key is { } key)
        {
            var settings = cfg.Child("providers").Child(g.Provider);
            var keys = Order.Insert(settings.Strings("order"), gauges.Where(x => x.Provider == g.Provider).Select(x => x.Key),
                                    after.Where(x => x.Provider == g.Provider).Select(x => x.Key).ToList(), key);
            settings["order"] = new JsonArray(keys.Select(k => (JsonNode?)k).ToArray());
        }
        else
        {
            var sources = Order.Insert(cfg.Strings("source_order"), gauges.Select(x => x.Provider).Where(x => x != ""),
                                       after.Select(x => x.Provider).Where(x => x != "").Distinct().ToList(), g.Provider);
            cfg["source_order"] = new JsonArray(sources.Select(k => (JsonNode?)k).ToArray());
        }
        Config.Save(cfg);
        UpdateTray();
    }
}
