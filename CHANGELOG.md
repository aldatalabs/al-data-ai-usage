# Changelog

All notable changes to this project are documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), versions follow
[SemVer](https://semver.org/). Release process: `development_guides/dev_guide.md`.

## [Unreleased]

## [1.3.2] - 2026-12-28

### Added

- **Prices of new Claude models without an update**: when the usage report meets a Claude model the
  app has no price for, it looks the price up in Anthropic's public price list, each time the
  report is built and at most once a day in the background, and marks it as found under Prices used.
  Days still in the logs get their dollars too. Nothing about you or your usage is sent. Without a
  clear price the report shows "–", as before.

## [1.3.1] - 2026-12-28

### Fixed

- **Prices of Claude Opus 5.6 and Claude Sonnet 5.6** in the usage report: both came out on
  2026-12-21 and showed "–" instead of dollars.

## [1.3.0] - 2026-12-16

### Added

- **Short source names**: Appearance → Source names puts small badges, `Cl`, `Cx` and `Ge`, on the
  widget instead of Claude, Codex and Gemini. The full names stay the default, and the tooltip, the
  menu and the alerts always use them.

## [1.2.3] - 2026-12-15

### Added

- **A warning sign by a source that fails**: a yellow sign by its name when Claude, Codex or Gemini
  gives no answer (too many requests, an expired sign-in, no network). The tooltip says what time the
  numbers are from, what happened and how long the widget still waits. Codex that does not answer has
  it too: its numbers then come from its log and can be old.

### Fixed

- **A source that fails no longer disappears**: when Claude answered "too many requests" and Codex
  was fine, the whole Claude block went away. Its last numbers now stay until the next good answer.
- **One source's pause no longer stops the others**: after "too many requests" from Claude, Codex was
  not refreshed for 15 to 60 minutes either.
- **The pause survives a restart** also when another source did answer, and "Refresh now" no longer
  makes it longer.

## [1.2.2] - 2026-12-15

### Added

- **An alert at 100 %**: Threshold alerts now also tell you when a limit is used up, not only at 50,
  75 and 90 %.

### Changed

- **Alerts name the source**: `Codex 5h: 100%` instead of `5h: 100%`, so Claude and Codex are no
  longer mixed up.

### Fixed

- **A used-up limit is red**: coloring by pace showed a limit at 100 % in orange near the end of its
  window. It is now red until the reset: the bar, the dot and the alert.
- **Alerts no longer repeat**: a Claude alert could come up again at every refresh; each threshold now
  shows once until the limit resets.

## [1.2.1] - 2026-12-15

### Fixed

- **Codex gauges are up to date**: the widget now asks Codex itself for the limits at every refresh
  (it runs the installed `codex app-server`; the Codex app, the VS Code extension or the CLI will
  do). Before, it knew only what Codex had written to its log at its last reply on this PC, so a
  limit used up elsewhere could stay at 93 %. The log is still read when Codex does not answer.

## [1.2.0] - 2026-12-13

### Added

- **Gemini source**: a third source for Antigravity CLI quota, off by default. Turn it on in the
  Sources menu; the widget runs the local `agy usage --json` and shows each limit window as a gauge
  (`Gemini 7d`). It needs `agy` installed and signed in; `agy` makes the Google call, the widget does
  not.
- **The usage report is a dashboard**: the total for the period with a chart by day in the colors
  of the models, and the change against the period before; tiles, tips, models, projects and
  subagents; and Your table, a table of your own: rows and columns by month, week, day, project,
  model, agent or session, sorted by any header. Periods: Today, 7 days, 30 days, This month,
  Last month, 90 days or any dates, with arrows to the period before and after. Colors: Green,
  Blue or Warm; light or dark follows Windows. The browser remembers what you pick.
- **Arrangement**, under Appearance: how the sources stand when there are several. Stacked, one
  under another as before; Side by side; Table, a row per source with its name on the left and the
  columns lined up; or One line, everything in a single row. Lines still sets how many lines each source takes;
  in Table and One line its "Auto" is one.
- **Arrange gauges…**, under Arrangement: drag the gauges into the order you like within their
  source, and the sources by their names. The tooltip and the tray icon's tooltip follow the same order, and
  it stays after a restart or a change of account. Reset order brings back the usual one.
- **Show, on the report page**: Tokens, Tokens + estimated costs, or Estimated costs, where the
  whole page is in dollars and goes by them. Dollars are still an estimate by API list prices,
  not a bill.
- **Complete days**: Claude Code deletes old logs, so older days in the report are too low rather
  than empty. The report says under the chart from which day, and compares with the period before
  only when that period is complete.
- **Usage history**: the widget saves the daily totals of the usage report on this PC, once a day
  and each time you build the report, so the days Claude Code deletes from its logs stay in the
  report, complete. After days with the widget off, the next save fills in every day it missed.
  The periods, Your table and the chart go back as far as the saved days, with All time among the
  periods and a chart by week for periods over 92 days. No session titles, prompts or replies are
  saved. The config key is `report_history`; delete `history.json` to forget.

### Changed

- **"API cost estimate" is gone from the menu**: what the report shows is picked on the page,
  under Show. The `report_cost` key still says how the page opens until you pick there.
- **The usage report covers 90 whole days**, today included; the oldest one is no longer cut at
  the hour the report was built.

### Fixed

- **Projects in the usage report**: a session that moved into a subfolder or another repository,
  or worked in a worktree, was split into many projects. A project is now the folder the session
  was started in, a worktree counts as its repository, and a subagent belongs to the project of
  its session.

## [1.1.0] - 2026-12-11

### Added

- **Subagents in the usage report**: two new blocks under By day. "Main and subagents" shows how
  many tokens went to the main conversations and how many to subagents, "By agent" which types of
  subagent used the most. The filters apply to both; without subagents in the selection both are
  hidden.
- **API cost estimate in the usage report**: what your tokens would cost at API list prices, in
  dollars beside the tokens: in the tiles, in every block of bars and in a new Cost column of the
  sessions. A new block shows what the money went to: output, cache reads, cache writes, input.
  It is a guide, not a bill. On Enterprise it is on from the start, next to the budget included in
  the plan; on the other plans switch it on with the new check mark "API cost estimate" in the
  menu, or on the page itself. The config key is `report_cost`.
- **Price history**: each day is counted at the price of that day, so a price change does not
  rewrite the days before it. "Prices used", at the bottom of the report, lists the prices and the
  dates they began. They come with the app, nothing is downloaded; a model without a price is
  named as such, not counted as $0.

### Changed

- **The totals in the usage report are higher than before**: it used to skip the logs of
  subagents, and now counts them, in the session that started them. It also takes the final token
  count of a reply instead of the first one logged. You did not use more: the report missed it.
  The Msgs column and the advice to run /compact are still about the main conversation only.
- **The usage report needs far less memory**: logs are read line by line, not loaded whole.

### Fixed

- **Usage report**: a log that Claude Code is writing at the moment is no longer left out, and a
  folder that Claude Code deletes while the report is being built no longer empties it.
- **Usage report**: a session title cut in the middle of an emoji no longer stops the whole report
  from being built.

## [1.0.3] - 2026-11-25

### Changed

- **Name**: the app is "AI Usage Limits" now, in the Store, in the Start menu and in the
  startup task. The Store no longer accepts a name that contains the name of another product.
  The package identity is the same, so the update installs over 1.0.1 and keeps the settings.

## [1.0.2] - 2026-11-23

### Changed

- **Feedback without an account**: Report a bug and Suggest an idea open the feedback form on
  aldatalabs.com instead of the issue form on GitHub; the version and the environment travel in
  the link and are shown before sending. New Send an email copies support@aldatalabs.com to
  the clipboard and opens the mail program. GitHub is one entry now, Issues on GitHub. The
  widget itself still sends nothing; PRIVACY.md describes the three ways.
- **README**: the app is in the Microsoft Store now; added the Store link and the winget
  commands, by name and by Store ID.

## [1.0.1] - 2026-11-20

### Added

- **The widget**: gauges for Claude Code and Codex CLI usage limits, always on top in the free
  space of the taskbar. A tooltip gives the exact percentage, the reset time, the plan and the
  last refresh; a double-click refreshes; the tray icon hides and shows the widget.
- **Sources**: Claude and Codex are built in, each switched on or off in the menu, and so is
  every gauge of a source. The Claude gauges follow the account Claude Code is signed in to.
- **Appearance**: thirteen skins, from plain rows, cells, strip, bars and rings to hearts,
  lollipops, coffee and unicorns; palettes; one to three lines; bar color by usage or by pace;
  a transparent background that shows the taskbar's own material; shuffle, which changes the
  skin and the palette on a timer.
- **Pace**: a marker for where the usage should be by now, a projection of where it will be at
  the reset, and threshold alerts as toasts.
- **Usage analytics**: a local HTML report built from the Claude Code and Codex logs on this
  machine, and a shortcut to the usage page on claude.ai.
- **Ten languages**, and System language, which follows the Windows display language and is the
  default for a new install.
- **Microsoft Store package**: "AI Usage Monitor for Claude & Codex", published by AL Data Labs.
  The Store installs updates in the background; Check for updates in the menu asks it on the
  spot. Start with Windows is a startup task in the package and a shortcut in a build from
  source.
- **Feedback** in the menu: Report a bug and Suggest an idea open the issue form on GitHub with
  the version and the environment already filled in, Rate in the Store (the Store app only) opens
  the review page, Microsoft Store page opens the product page, Source code on GitHub opens the
  repository. The widget itself sends nothing: the browser does, once you submit the form.
- **Version in the menu**: the Exit row shows the running version; every bug report starts with
  it.
