# Release Guide

Same flow as `al-data-utils` and `al-data-time-tracker-pro`. A release is a git tag `vX.Y.Z` on
`main`. The tag builds the MSIX in GitHub Actions and, once the Partner Center secrets are set,
submits it to the Store, which certifies it and updates users. The version number is what the
widget shows beside Exit in its menu, so a user can say which build they are looking at.

The version lives in one place, `VersionPrefix` in `src/AiUsage/AiUsage.csproj`, and is bumped
**only at release time**. Local builds carry `VersionSuffix` `dev` (`vX.Y.Z-dev` in the menu);
the Store build clears it.

## 0. Preflight

```bash
dotnet build src/AiUsage                                   # 0 warnings
src/AiUsage/bin/Debug/net10.0-windows10.0.19041.0/al-data-ai-usage.exe   # walk through the menu, build the report
dotnet run tools/build_msix.cs -- --sign build/dev.pfx --password dev    # sideload, see store_guide.md
```

- No new dependencies: the BCL and WPF only.
- A change to `config.default.json` must survive an existing user config: new keys get
  defaults, nothing is renamed without a fallback.

## 1. Release branch from main

```bash
git checkout main && git pull
git checkout -b release/X.Y.Z
git push -u origin release/X.Y.Z
git merge --no-ff <feature-branch>      # each finished feature lands here, not on main
```

The agent factory (`factory_guide.md`) does the same on its own: it merges into the open release branch, the highest
`release/X.Y.Z` above the last tag, or makes one from `main`. Locally: nothing is pushed until you do it. So look first,
`git branch --list "release/*"`, and go on with that branch instead of a new one. When the number no longer fits what
was collected (a fix became a feature), rename it before the first push and the bump:

```bash
git branch -m release/1.0.4 release/1.1.0
```

A release branch stays open as long as it takes to collect what is going out; the bump is
the last thing that happens on it. Until then `CHANGELOG.md` collects entries under
`[Unreleased]`, written as the features merge, not reconstructed at the end.

## 2. Bump version + changelog

First the prices of the usage report: the app looks up a model it has no price for
itself (`src/AiUsage/Core/PriceList.cs`), but the table still has to be kept up to date. It goes before a
found price, has the day a price began, and is the only way to correct a price that changed. Compare the [price list](https://platform.claude.com/docs/en/about-claude/pricing)
with the table in `src/AiUsage/Core/Prices.cs`:

- a new model: a new entry, with the day it came out;
- a price that changed: a new line in the entry of the model, with the day it changed. The old
  line stays, the days before are counted by it;
- the rest: cache writes, fast mode, US-only inference, the long input, web search. All of them
  are also written out in `Report.html`, under "Prices used";
- the header of the price table on the [page](https://platform.claude.com/docs/en/about-claude/pricing.md):
  still the names in `Columns` of `PriceList.cs`, and the cells still `$4 / MTok`. Otherwise the app
  finds no prices, silently;
- then `AsOf`, also when nothing changed: the report shows this date.

Commit it as a change of its own, with a line in the changelog if a price changed. Then:

```bash
dotnet run tools/bump_version.cs -- X.Y.Z
```

That writes `VersionPrefix` in `src/AiUsage/AiUsage.csproj` and turns `[Unreleased]` in
`CHANGELOG.md` into `[X.Y.Z] - YYYY-MM-DD` with a fresh empty `[Unreleased]` above it. Don't edit
either by hand: the two are the only places the number appears, and the tool keeps them in step.

Read the new section once more; this is the text a user sees on GitHub.

```bash
git add src/AiUsage/AiUsage.csproj CHANGELOG.md
git commit -m "bump version to X.Y.Z"
git push
```

## 3. Tag and merge back

```bash
git tag vX.Y.Z
git push origin vX.Y.Z

git checkout main && git pull
git merge --no-ff release/X.Y.Z
git push
```

The tag push runs `.github/workflows/msix.yml`: it builds `al-data-ai-usage-X.Y.Z-x64.msix`,
keeps it as a workflow artifact and, with the secrets set, submits it (`store_guide.md`,
section 4). The Store rejects a version that is not above the published one. No GitHub Release,
no assets: the changelog section is the notes.

## Version numbers

SemVer, read from the user's side:

- **Patch** (`1.0.x`): a fix. Nothing in the menu or config changes.
- **Minor** (`1.x.0`): a new menu item, skin, provider or config key. Old configs keep working.
- **Major** (`x.0.0`): a config key renamed or removed, a provider dropped, the minimum Windows
  version raised.
