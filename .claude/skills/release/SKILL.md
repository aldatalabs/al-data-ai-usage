---
name: release
description: Cut a release of the widget - release branch, version bump via tools/bump_version.cs, changelog, tag vX.Y.Z, merge to main. Use for "зроби реліз", "release 1.0.1", "bump version", "tag a release".
---

# Release

Follow [development_guides/dev_guide.md](../../../development_guides/dev_guide.md); this skill
is the checklist. A release is a tag on `main`: the tag builds the MSIX for the Store, and the
number is what the widget shows beside Exit.

## Before anything

1. `git status` is clean.
2. `git branch --list "release/*"` and `git tag`: a release branch above the last tag is **open**, as a rule made by the
   agent factory, and holds the merged work. Check it out; do not start another one from `main`. It may exist only
   on this machine: the factory never pushes.
3. On that branch (none is open: on `main`) `CHANGELOG.md` has content under `[Unreleased]`. If it is empty, stop and ask
   what is going out: entries are written with the change, not invented at release time.
4. Pick the number by the rule in the guide: patch for a fix, minor for anything the user can see
   or set, major when an old config stops working. The open branch has another number: rename it before the
   first push and the bump, `git branch -m release/OLD release/X.Y.Z`.
5. `/aium-factory status`: a task that is not merged yet is not in this release. Say so.

## Steps

```bash
git checkout main && git pull
git checkout release/X.Y.Z                # the open one; none: git checkout -b release/X.Y.Z
git push -u origin release/X.Y.Z
```

Check the prices of the usage report, `src/AiUsage/Core/Prices.cs`, against the price list, as section 2 of the
guide says, and commit them on their own; `AsOf` changes even when no price did. The app
looks up only models missing from the table; a changed price needs a release. Then:

```bash
dotnet run tools/bump_version.cs -- X.Y.Z # never edit VersionPrefix or the changelog header by hand
dotnet build src/AiUsage
```

Read the new `[X.Y.Z]` section once; it is the public text. Then:

```bash
git add src/AiUsage/AiUsage.csproj CHANGELOG.md
git commit -m "bump version to X.Y.Z"
git tag vX.Y.Z
git checkout main && git merge --no-ff release/X.Y.Z
```

Pushing the release branch, `main` and the tag changes things outside the machine: show the
user the commands and run them only when told to. The tag push runs the msix workflow, which
submits to the Store once its secrets are set. There is no GitHub Release step.

## After

- Rebuild and reinstall the package (the `restart-widget` skill) and confirm the menu says
  `vX.Y.Z`.
- Report: tag, commit, and the changelog section, in a few lines.
