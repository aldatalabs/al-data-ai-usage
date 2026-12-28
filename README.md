# al-data-ai-usage

A desktop widget for Windows 11: fill bars for your AI usage limits, always on
top, sitting in the free space of the taskbar. Supports Claude Code, Codex CLI
and the Antigravity CLI (Gemini).

Installed from the Microsoft Store, which also keeps it up to date, or built
from source with the .NET 10 SDK. No admin rights either way.

> **Unofficial.** This project is not affiliated with, endorsed by, or supported
> by Anthropic or OpenAI. It relies on an undocumented Claude endpoint, on an
> experimental Codex command and on local log formats that may change or stop working at any time. Use at your own
> risk.

## Requirements

- Windows 10 (2004 or later) or Windows 11
- Claude Code, already signed in (the widget reads its token); Codex (the app, the
  VS Code extension or the CLI, signed in) and the Antigravity CLI (`agy`, for
  Gemini, signed in) are optional
- To build from source: the [.NET 10 SDK](https://dotnet.microsoft.com/download)

## Installing

From the Microsoft Store:
[AI Usage Limits](https://apps.microsoft.com/detail/9N5VRJ8TLQ46).

Or with winget, by name or by the Store ID, which stays the same if the app is
ever renamed:

```
winget install --name "AI Usage Limits" --exact -s msstore
winget install 9N5VRJ8TLQ46 -s msstore
```

## Building from source

```
dotnet build src/AiUsage -c Release
src\AiUsage\bin\Release\net10.0-windows10.0.19041.0\al-data-ai-usage.exe
```

Autostart is toggled with "Start with Windows" in the right-click menu. A build
from source creates a shortcut in `shell:startup`; the Store app has a startup
task, and the menu item opens Settings > Apps > Startup to switch it.

## Controls

| Action | Result |
|---|---|
| Drag with the left button | move the widget; the position is saved |
| Hover | tooltip: exact %, reset time, plan, last refresh time |
| Double-click | refresh now |
| Right-click | menu: sources, appearance (skin, arrangement, lines, source names, palette, color, shuffle), interval, language, toggles, analytics, autostart, feedback, exit |
| Click the tray icon | hide/show the widget |
| Drag after "Arrange gauges…" | reorder the gauges and the sources; Esc or a click elsewhere ends it |

The widget keeps itself on top: the taskbar is topmost too, and a click on it
pushes the widget underneath. So every 0.8 s the widget reasserts its place
(`SetWindowPos` with `NOACTIVATE`, it never takes focus) — in the worst case it
is back on top in under a second. While a menu or tooltip is open the widget is
not raised, so it does not cover them. Disable with the `topmost` key.

Windows 11 hides new tray icons under "^" — to pin it, drag the icon from the
overflow onto the taskbar.

The menu is custom-drawn in the Windows 11 style: rounded corners, side
flyouts, arrow-key navigation. Everything about the look lives under a single
"Appearance" item: skin, arrangement, lines, source names, palette, color mode
and shuffle.

## Refresh interval

10 minutes by default; change it in the menu (1 min – 1 hour) or with the
`refresh_seconds` key. Less than 60 s is not allowed.

The `/usage` limit is counted **per access token**: a few requests are enough
to get a 429 that then holds for hours. Therefore:

- `Retry-After` is honored when the server sends a meaningful one; otherwise
  the backoff is 15 / 30 / 60 min;
- the pause is for that source alone: the others are refreshed on time, and
  "Refresh now" does not touch a source in a pause;
- the pause and the last data are stored in `cache.json`, so a restart does not
  cost a request;
- the widget shows the last known numbers instead of an error, with a warning
  sign by the source, see [When a source fails](#when-a-source-fails);
- when Claude Code refreshes the token, the limit starts from a clean slate —
  the widget notices and does not sit out the rest of the pause.

## Skins (shape)

The shape of the gauges. Switched in the menu ("Skin"), stored in the config
under the `layout` key.

| Key | Name | Size (3 gauges) | Reset time |
|---|---|---|---|
| `rows` | Rows | 249×49 | on every row |
| `cells` | Cells | 228×46 | under the bar |
| `strip` | Strip | 399×26 | inline |
| `bars` | Bars | 105×48 | tooltip only |
| `rings` | Rings | 132×52 | tooltip only |
| `hearts` | Hearts | 249×70 | on every row |
| `candies` | Lollipops | 249×70 | on every row |
| `smokes` | Cigarettes | 249×70 | on every row |
| `coffee` | Coffee | 249×70 | on every row |
| `cocktails` | Cocktails | 249×70 | on every row |
| `flowers` | Sunflowers | 249×70 | on every row |
| `rainbow` | Rainbow | 249×70 | on every row |
| `unicorns` | Unicorns | 249×70 | on every row |

The icons are rasterized the way Pillow's ImageDraw does it
(`src/AiUsage/Ui/Layouts/Raster.cs` is a port): the one on the boundary is
filled **partially** — exactly by the fraction spent, without jumping a whole
shape at a time. Each is drawn twice (gray and colored) and stitched along a
vertical line, at triple scale for anti-aliasing.

The last eight have **identical dimensions** under the same settings, so
switching between them does not move the widget. `rows` matches them in width.
It is the same gauge, only made of icons: colored ones are what has been spent,
gray ones are what is left. The color and the pace marker work the same way as
on a bar. The exception is `rainbow`: its arcs take their color from their own
gradient (green → red, stretched over any number of icons), so the last arcs
are red by themselves; the limit signal stays on the % and the pace tick.

## Status dot

After the percentage there is a dot colored **by the projection**: green — it
will last until reset, yellow — just barely, red — it will run out earlier.
Hollow while there is no projection yet: the window has just started and the
pace is noise. A limit at 100 % is always red.

It does not depend on the color mode, so even with `color_mode: usage` you can
see how things will end.

## Bar color

Two modes, switched in the menu ("Bar color") or with the `color_mode` key.

| Mode | Colored by | Thresholds |
|---|---|---|
| `pace` (default) | projection at reset time | <90 % green, 90–100 yellow, 100–115 orange, >115 red |
| `usage` | how much is already spent | <50 % green, 50–75 yellow, 75–90 orange, ≥90 red |

`pace` answers the question "will it last": green — it will, yellow — just
barely, red — it runs out before the reset. If there is no projection yet (the
window has just started), the color falls back to `usage`. A limit at 100 % is
red until it resets, whatever the projection.

## Pace marker

A thin tick on the bar — where the fill would be if the limit were spent
evenly over the whole window (5 hours or 7 days).

- fill **left** of the tick — it will last until reset;
- fill **right** of the tick — you are spending faster than the limit resets.

The tooltip says the same in numbers: `~155% by reset ⚠ runs out ~19:19` — how
much it will add up to by reset time and when it hits the ceiling.

The pace is measured from the start of the window (`resets_at` minus its
length), because the widget polls the source rarely and keeps no history of
samples. Disable in the menu ("Pace marker") or with the `show_pace` key.

## Palettes (colors)

`palettes/<code>.json`, one file per palette: `dark` (default), `light`,
`candy`, `neon`, `matrix`, `mono`, `rainbow`, `unicorn`. Switched in the menu
("Palette").

There is also `system` — not a file but the current Windows colors: light or
dark theme is read from the same registry branch as the taskbar color
(`Themes\Personalize\SystemUsesLightTheme`), and the accent color from
`DWM\AccentColor` goes to the pace tick. The widget picks up a Windows theme
switch by itself, within half a minute.

A palette defines `bg`, `track`, `text`, `dim`, `levels`, `pace_levels` and is
applied on top of `theme` from the config. A new palette = a new file.

## Arrangement

Menu "Arrangement": how the sources stand when there are several. The config
key is `arrange`.

| Key | Name | Layout |
|---|---|---|
| `stack` (default) | Stacked | sources one under another, the name above each |
| `side` | Side by side | sources as columns, the name above each |
| `table` | Table | a row per source, the name on the left; the columns line up |
| `line` | One line | everything in a single row, each name on the left of its gauges |

Lines works inside each source. In Table and One line, Lines "Auto" means 1.
One line is wide: with Rows and the reset timer, two sources take about
1,100 px; Strip, Bars or Rings keep it short. With a single source there are
no names: Side by side is Stacked, Table and One line put every gauge in one
row.

"Arrange gauges…" in the same menu lets you drag the gauges into another order
within their source and, with several sources, the sources by their names.
Dashed frames show what can be taken; Esc, a click elsewhere or the menu ends
it. The order is saved as lists of keys: `providers.<id>.order` for the gauges
of a source, `source_order` for the sources. What a list does not name follows
in the usual order, so a new gauge goes to the end of its source. The tooltip
and the tray icon's tooltip use the same order. "Reset order" empties the
lists.

## Lines

Menu "Lines": `Auto`, 1, 2 or 3. How many lines the gauges take — the widget
computes the rest.

| Lines | rows (3 gauges) |
|---|---|
| 3 | 249×49 — a column |
| 2 | 498×36 |
| 1 | 747×23 — a single row |

`Auto` takes the skin's natural layout: `rows` and the icon skins — a column;
`cells`, `strip`, `bars`, `rings` — a single row. In the Table and One line
arrangements `Auto` is 1. The config key is `lines`.

## Source names

Menu "Source names": how the sources are written on the widget when there are
several. The config key is `source_names`.

| Key | On the widget |
|---|---|
| `full` (default) | the names: Claude, Codex, Gemini |
| `short` | small badges: `Cl`, `Cx`, `Ge` |

In Table and One line a badge is two lines high where a source has two lines,
so the source is easier to spot and the widget gets a little narrower. The
tooltip, the menu and the alerts always use the full names. The badges are the
widget's own marks, not the logos of the services.

## Icon count

Menu "Icons": 5, 8 or 10 (default 5). Fewer icons — a narrower widget and a
coarser step.

| Icons | Width (3 gauges) |
|---|---|
| 5 | 201 px |
| 8 | 249 px |
| 10 | 281 px |

The fill step does not depend on the count: the icon on the boundary is filled
partially, so the gauge moves smoothly with any number.

The width of `rows` is computed from the same number, so the bar and the icons
line up.

## Shuffle

Menu "Shuffle": off, 10 min, 1 hour, 1 day. Changes the skin and the palette
together, never keeping the current ones. The config key is `shuffle_minutes`
(0 = off).

## Config

Defaults are in `config.default.json` in the repo; on first run they are
copied to `%LOCALAPPDATA%\al-data-ai-usage\config.json`. Edit it by hand or
through the menu.

Useful keys: `language` (`system` by default: the Windows display language, or a code such as
`uk`), `scale` (1.25 for large screens),
`refresh_seconds` (minimum 60), `theme.levels` (color thresholds),
`toasts.thresholds` (the percentages that bring up an alert, each once until the limit resets; 100 is
always among them unless the list is empty), `report_cost` (whether the usage report opens with dollars until you pick on
the page: `auto`, `on` or `off`, see [Estimated costs](#estimated-costs)), `report_history`
(`false`: the widget no longer saves the daily totals of the report, see
[Complete days](#complete-days)).

The language can also be switched from the menu. Translations are in
`locales/<code>.json`, one file per language: en, de, es, fr, it, nl, pl,
pt-BR, tr, uk. A new language = a new file, no code changes; a missing key
falls back to English.

The order of the sources and gauges (`source_order`, `providers.<id>.order`)
is set by dragging, see [Arrangement](#arrangement).

## Data source

`src/AiUsage/Providers/ClaudeUsage.cs` reads the Claude Code OAuth token from
`%USERPROFILE%\.claude\.credentials.json` **read-only** and calls
`GET https://api.anthropic.com/api/oauth/usage`.

The widget does not store the token, does not copy it and does not update the
file — Claude Code does that itself. No session key or cookies are used.

Which gauges you get depends on the plan:

| Gauge | When it appears | Window |
|---|---|---|
| `5h` / `7d` | present in the `/usage` response | 5 hours / 7 days |
| model (`Sonnet`, `Fable`…) | present in `limits[]` | 7 days |
| `Included` | Enterprise: the plan's money budget | the 1st of the month — the end date |
| `Extra` | a spend limit beyond the plan is enabled | calendar month (UTC) |

`Included` and `Extra` also show money in the tooltip (`$57 / $2000`) — the
gauge's `Detail` field. The start of the `Included` window can be set by hand
with the `providers.claude_usage.included_start` key (`YYYY-MM-DD`) if it is
not the 1st.

Failure behavior:
- **429** — not an expired token but frequent polling. Pause of 15 / 30 / 60
  min, or `Retry-After` if it is longer.
- **401/403** — the token on disk has expired. Fixed by running `claude` in a
  terminal.
- Network down — tried again at the next refresh.

## When a source fails

Whatever the reason, and whichever the source, its last numbers stay on the
widget, with a yellow warning sign by its name; with a single source, which has
no name on the widget, at the end of the first line. The tooltip says what time
the numbers are from, what happened and how long a pause still lasts; the menu
shows the error too. The sign goes with the next good answer.

The numbers stay as they were even when the window resets in the meantime; the
timer then says "now". Their color and forecast are those of the time they were
true, and they bring up no new alerts. Numbers of another account are never
kept. A source that has not given any numbers yet has nothing to show: its error
is in the tooltip and the menu only.

## Codex

`src/AiUsage/Providers/CodexUsage.cs` asks Codex itself. At every refresh
`CodexServer.cs` starts the installed `codex app-server`, the same local server
the Codex extension uses, sends `account/rateLimits/read` and lets it exit; it
takes about a second. The widget makes no network request of its own: `codex`
holds the sign-in and makes the OpenAI call, so usage from another PC or the
cloud counts too. It looks for the Codex app from the Store, then the extension
in VS Code, Cursor or Windsurf, then the CLI on the `PATH`.

When Codex does not answer (no network, signed out, none found), that is a
[failure](#when-a-source-fails): the widget puts the warning sign by Codex and keeps
its last answer, or reads the snapshot Codex left in the session log
`%USERPROFILE%\.codex\sessions\YYYY\MM\DD\rollout-*.jsonl`, whichever is newer:

```json
"rate_limits": {
  "primary":   {"used_percent": 5.0,  "window_minutes": 300,   "resets_at": 1790451451},
  "secondary": {"used_percent": 16.0, "window_minutes": 10080, "resets_at": 1790934450}
}
```

The last snapshot from the newest file is used, so those numbers are what Codex
saw at the time of its last reply on this PC. If the window has already rolled
over since then (`resets_at` in the past), 0 % is shown. A window that has not
begun yet shows 0 % without a reset time.

Disable with the check mark in the "Sources" menu or in the config:
`providers.codex_usage.enabled = false`.

## Gemini

`src/AiUsage/Providers/GeminiUsage.cs` reads Antigravity CLI quota. The widget
spawns the local command `agy usage --json` and parses what it prints; it makes
no network request of its own — `agy` holds the OAuth token and makes the Google
call. The output lists limit windows, each one becoming a gauge:

```json
{"command":{"data":{"groups":[{"name":"Gemini Models","buckets":[
  {"window":"weekly","remaining_fraction":1,"reset_time":"2026-12-19T18:50:16Z"}
]}]}}}
```

The number is a last-known snapshot (it refreshes when `agy` restarts), and `agy` does
not say how old it is, so the warning sign comes only when `agy` itself fails; if a
window has already rolled over (`reset_time` in the past), 0 % is shown. Every
bucket becomes a gauge, so a paid tier with more windows shows them all.

This source is **off by default**: the Antigravity CLI is niche, and on without it
would read as "not found" for most people. Turn it on with the check mark in the
"Sources" menu, or in the config: `providers.gemini_usage.enabled = true`. It needs
`agy` on the `PATH` (installed from [antigravity.google](https://antigravity.google))
and signed in with OAuth, not a Gemini API key.

## Usage analytics

Two menu items:

- **Show spending analytics** — opens the usage page on claude.ai.
- **Build usage analytics** — builds a report from **local** Claude Code logs
  (`%USERPROFILE%\.claude\projects\*\*.jsonl` and the subagents' logs in
  `<session>\subagents\` beside them, read-only) and opens it in the browser.

The report is a single self-contained HTML file, `analytics.html`: the data is embedded in the
page, and it needs no network. A build from source writes it to
`%LOCALAPPDATA%\al-data-ai-usage\`, the Store app to its package's
`LocalCache` folder. It is built in the background because the logs can be
large; it reads the last 90 whole days of logs, today included (`Days` in `src/AiUsage/Core/Report.cs`),
and adds the older days the widget saved itself, see [Complete days](#complete-days).

The page is a dashboard. At the top, the total for the period with a chart by day in the colors
of the models, and the change against the period before; then tiles for output, cache reads, the
average active day and the sessions; Tips; Models; Projects; Subagents; Your table; Sessions. On
the side:

- **Show** — Tokens, Tokens + estimated costs, or Estimated costs; see
  [Estimated costs](#estimated-costs).
- **Period** — Today, 7 days, 30 days, This month, Last month, 90 days, or any dates From and To;
  All time too, once the report has days older than 90 days. The arrows go to the period before
  and after: a whole month moves by months, anything else by its own length. "Today" is the last
  day with activity. A period longer than 92 days is charted by week, from Monday.
- **Project** and **Sessions** (all, active now, finished) narrow the whole page. A click on a row
  of the sessions shows that session alone, "Show all again" goes back.
- **Colors** — Green, Blue or Warm. Light or dark follows Windows.

**Your table** is a table of your own: rows and columns by month, week, day, project, model, agent
or session (rows only), and the values of all tokens, of output or of cache reads. Click a header
to sort by it. It shows the first 12 rows; its total counts all of them.

The browser remembers what you pick on the page: Show, Colors, and the rows, columns and values of
Your table. Only what you pick yourself: until then the page opens as the widget says. The period,
the project and the session start afresh each time.

A project is the folder its session was started in, wherever the session went later. A worktree
of Claude Code, `<repo>\.claude\worktrees\<name>`, counts as its repository, and a subagent
belongs to the project of its session. Two folders with the same name in different places are one
project.

Subagents are included: their tokens count toward the session that started them. The Subagents
block splits the tokens between the main conversations and the subagents and lists the types of
subagent that used the most; it is hidden when the selection has no subagents. The Messages column
counts the main conversation only.

### Complete days

Claude Code deletes its logs after `cleanupPeriodDays` days, set in
`%USERPROFILE%\.claude\settings.json`, 30 by default; it keeps those of Claude Desktop. So older
days in the report are too low rather than empty. The report reads that one number and says under
the chart from which day the numbers can be too low, and it compares with the period before only
when that period is complete. To keep more, raise `cleanupPeriodDays`. What was deleted before
does not come back, so the logs never count for more than the last 30 days as complete.

The widget keeps the days itself: once a day, and each time you build the report, it saves the
daily totals of the report into `history.json` beside its settings, without session titles,
prompts or replies. A day saved while all of its logs were still there stays complete in the
report after Claude Code deletes them. The first save takes everything the logs still have, and
marks the days older than the last `cleanupPeriodDays` (30 at most) as possibly too low. After
the widget has been off for a while, the next save fills in every day it missed; only the days
older than `cleanupPeriodDays` (30 at most) by then stay possibly too low, and the note under the
chart names them. `report_history: false` stops the saving, and the report still shows what was
saved before; to forget it, delete `history.json`, and `history.bad.json` if there is one.

### Estimated costs

What the same tokens would cost at Anthropic's
[API list prices](https://platform.claude.com/docs/en/about-claude/pricing). It is an estimate,
not a bill: Pro, Max and Team are a flat fee, an Enterprise contract may have its own prices, and
the logs are those of this computer only.

Show, on the side of the page, has three choices. Tokens: no dollars at all. Tokens + estimated
costs: dollars beside the tokens. Estimated costs: the blocks, the table and the sessions in
dollars only, the bars and the order by dollars. Until you pick one there, the `report_cost` key
decides how the page opens: `auto` (the default) opens with dollars on Enterprise and without on
the other plans, `on` and `off` do not look at the plan. Once you pick, the browser remembers your
choice, and the key no longer matters.

With dollars, there is more on the page:

- **Cost by type** — output, cache reads, cache writes for 5 minutes and for 1 hour,
  input and web searches, each with its share.
- **Included budget** — Enterprise only, beside the estimated cost at the top: Claude's own figure
  for the whole account, as of the last refresh of the widget. The filters do not change it.
- **Prices used** — the price history behind the sums: each model, the day its price began (or the
  day it was found in the price list), and the price of input, output and cache reads.

Every day is counted at the price of that day, so a price change does not touch the days before
it. The prices are part of the app (`src/AiUsage/Core/Prices.cs`) and are updated with it.

A Claude model newer than the app is looked up in Anthropic's price list, each time you build the
report and at most once a day after the background save of its history, whether it worked or not, and
only while a price is missing. What it finds stays in `prices.json` beside the settings and
counts for all days of that model, because the page does not say when a price began. The app's own
price always goes first.

A model still without a price shows "–" instead of dollars, is left out of the sums and is named under
Cost by type, with its tokens. That happens when there is no network, when the model is not on the
page, or when anything about its price there is in doubt; the next try is the next report or
the next daily save. Once there is a price, the days whose logs are still complete get their dollars.
Older days stay without: only the logs say how large and how fast each reply was.

## Sources

The "Sources" menu lists the built-in providers, Claude, Codex and Gemini, and
lets you turn each off with a check mark. A disabled source disappears from the
gauges right away; an enabled one appears after the next request. Gemini is off
until you turn it on.

The gauge label shows whose it is: `Claude 5h`, `Codex 7d`, `Gemini 7d`. The name
comes from the provider's `Title`.

A source may serve more than one account — Claude Code can be signed in to a
personal or a company account, with a different set of limits each. The widget
notices a switch (`/login` in Claude Code) within a minute and fetches the new
account's numbers instead of waiting for the next refresh; numbers cached from
another account are not shown after a restart. The per-gauge check marks are
kept per account, so hiding `Included` on one account does not hide it on the
other. The flyout header and the tooltip say which account is on screen.

## Writing a provider

A class in `src/AiUsage/Providers/` that implements `IProvider`:

```csharp
public sealed class MySource : IProvider
{
    public string Name => "my_source";    // the key under "providers" in the config
    public string Title => "My source";   // caption in gauge labels and in the "Sources" menu
    public string Short => "My";          // optional: its badge, see "Source names"

    public Task<List<Gauge>> FetchAsync(JsonObject settings, CancellationToken ct) => ...;
}
```

Throw `ProviderError` for anything the user should read about: the widget keeps the last
numbers and puts the warning sign by them; `retryAfter` leaves the source alone for that
long, and `found` carries numbers known from elsewhere. Then add an
instance to `ProviderRegistry` in `Providers.cs` and a line to `providers` in
`config.default.json`. The core knows nothing about specific sources.

## Versioning

The running version is shown in small text beside **Exit** in the right-click
menu. Releases are git tags `vX.Y.Z`; what changed in each is in
[CHANGELOG.md](CHANGELOG.md), and the release steps are in
[development_guides/dev_guide.md](development_guides/dev_guide.md).

The Store app updates itself in the background; "Check for updates" in the
menu asks the Store right away. A build from source updates with a `git pull`
and a rebuild. How the Store package is built and published is in
[development_guides/store_guide.md](development_guides/store_guide.md).

## Security

See [SECURITY.md](SECURITY.md) for what the widget reads and how to report a
vulnerability, and [PRIVACY.md](PRIVACY.md) for the short version: nothing leaves your machine.

## License

[MIT](LICENSE)
