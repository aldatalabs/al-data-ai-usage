<#
.SYNOPSIS
  The agent factory of al-data-ai-usage: a worktree per task, checks, a live widget for QA, the merge.
  Agents only vote; this script alone merges, and only into the open release branch, only locally.

.EXAMPLE
  tools/factory/factory.ps1 start fix-tooltip      # branch factory/fix-tooltip + worktree .claude/worktrees/fix-tooltip
  tools/factory/factory.ps1 check fix-tooltip      # build, locales, config keys, English, secrets, risky paths -> JSON
  tools/factory/factory.ps1 run fix-tooltip -Exec "powershell -NoProfile -ExecutionPolicy Bypass -File qa.ps1"
                                                   # stop the installed widget, run the worktree's Debug build on a
                                                   # throwaway profile, run the command, put the installed widget back;
                                                   # -Before: the same with the code before the change, to compare
  tools/factory/factory.ps1 restore                # put the installed widget back after an interrupted run
  tools/factory/factory.ps1 merge fix-tooltip [-Head <sha>] [-Bump patch|minor|major] [-Approved]
                                                   # rebase in the worktree, check, --no-ff into release/X.Y.Z;
                                                   # no open release: one is made from main, numbered by -Bump;
                                                   # risky paths need -Approved; -Head: the sha the gate approved
  tools/factory/factory.ps1 status                 # all runs
  tools/factory/factory.ps1 clean fix-tooltip      # drop the worktree and the branch

  It never pushes, tags or bumps a version: that is the release skill, with the owner.
  Stdout is one line of JSON. Exit 0 = ok, 1 = not ok, 2 = bad call.
#>
param(
    [Parameter(Position = 0, Mandatory = $true)]
    [ValidateSet('start', 'check', 'run', 'restore', 'merge', 'status', 'clean')]
    [string]$Cmd,
    [Parameter(Position = 1)][string]$Slug,
    [string]$Head,
    [ValidateSet('patch', 'minor', 'major')][string]$Bump = 'patch',
    [switch]$Approved,
    [string]$Exec,
    [switch]$Before
)

$ErrorActionPreference = 'Stop'
$Utf8 = New-Object Text.UTF8Encoding $false
[Console]::OutputEncoding = $Utf8

# ---------- helpers ----------

function ConvertTo-ArgString([string]$a) {
    if ($a -eq '') { return '""' }
    if ($a -notmatch '[\s"]') { return $a }
    $q = $a -replace '(\\*)"', '$1$1\"'
    $q = $q -replace '(\\+)$', '$1$1'
    return '"' + $q + '"'
}

function Invoke-Exe([string]$File, [string[]]$ArgList, [string]$Cwd, [int]$TimeoutSec = 600, [string]$RawArgs) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $File
    $psi.Arguments = if ($RawArgs) { $RawArgs } else { (@($ArgList) | ForEach-Object { ConvertTo-ArgString $_ }) -join ' ' }
    $psi.WorkingDirectory = $Cwd
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = $Utf8
    $psi.StandardErrorEncoding = $Utf8
    $p = [System.Diagnostics.Process]::Start($psi)
    $o = $p.StandardOutput.ReadToEndAsync()
    $e = $p.StandardError.ReadToEndAsync()
    $late = -not $p.WaitForExit($TimeoutSec * 1000)
    if ($late) {
        # the whole tree: a command started through cmd.exe leaves children behind
        $k = Start-Process taskkill.exe -ArgumentList "/PID $($p.Id) /T /F" -WindowStyle Hidden -PassThru -Wait
        $k.Dispose()
    }
    # a grandchild may keep the pipe open: do not wait for it forever
    [void]$o.Wait(10000); [void]$e.Wait(10000)
    $out = if ($o.IsCompleted) { $o.Result } else { '' }
    $err = if ($e.IsCompleted) { $e.Result } else { '' }
    if ($late) { return [pscustomobject]@{ Code = 124; Out = $out; Err = "$err`ntimeout ${TimeoutSec}s" } }
    return [pscustomobject]@{ Code = $p.ExitCode; Out = $out; Err = $err }
}

function Git([string[]]$a, [string]$Cwd = $script:Repo) { Invoke-Exe 'git' (@('-c', 'core.quotepath=false') + $a) $Cwd 300 }

function Get-Lines([string]$s) { @($s -split "`r?`n" | Where-Object { $_ -ne '' }) }

function Get-Tail([string]$s, [int]$n = 25) { return ((Get-Lines $s | Select-Object -Last $n) -join "`n") }

function Read-Json([string]$path) { [IO.File]::ReadAllText($path, $Utf8) | ConvertFrom-Json }

function Save-Json($obj, [string]$path) {
    $dir = Split-Path $path -Parent
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force $dir | Out-Null }
    [IO.File]::WriteAllText($path, ($obj | ConvertTo-Json -Depth 8), $Utf8)
}

function Write-Result($obj, [string]$File, [bool]$Ok) {
    if ($File) { Save-Json $obj $File }
    Write-Output ($obj | ConvertTo-Json -Depth 8 -Compress)
    if ($Ok) { exit 0 } else { exit 1 }
}

function Fail([string]$msg) {
    Write-Output ([ordered]@{ ok = $false; error = $msg } | ConvertTo-Json -Compress)
    exit 2
}

function Add-Journal([string]$text) {
    $line = '{0} | {1} | {2}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm'), $(if ($Slug) { $Slug } else { '-' }), $text
    [IO.File]::AppendAllText((Join-Path $script:RunsRoot 'journal.md'), $line + "`n", $Utf8)
}

# A lock file with the pid of its script. A dead script leaves the lock behind: it does not count.
function Enter-Lock([string]$path, [int]$StaleMin) {
    if (Test-Path $path) {
        $holder = 0
        try { $holder = [int][IO.File]::ReadAllText($path) } catch { }
        $alive = $holder -and (Get-Process -Id $holder -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match '^(powershell|pwsh)' })
        if (-not $alive -or (Get-Item $path).LastWriteTime -lt (Get-Date).AddMinutes(-$StaleMin)) { Remove-Item $path -Force -ErrorAction SilentlyContinue }
    }
    try {
        $fs = [IO.File]::Open($path, 'CreateNew', 'Write')
        $b = $Utf8.GetBytes("$PID"); $fs.Write($b, 0, $b.Length); $fs.Close()
        return $true
    }
    catch { return $false }
}

# ---------- paths ----------

$common = (Invoke-Exe 'git' @('rev-parse', '--path-format=absolute', '--git-common-dir') $PSScriptRoot 30).Out.Trim()
if (-not $common) { Fail 'not a git repository' }
$Repo = (Split-Path $common -Parent) -replace '/', '\'
$WtRoot = Join-Path $Repo '.claude\worktrees'
$RunsRoot = Join-Path $Repo '.local\factory'
if (-not (Test-Path $RunsRoot)) { New-Item -ItemType Directory -Force $RunsRoot | Out-Null }
# what "run" stopped and has to start again; survives a killed script
$PausedFile = Join-Path $RunsRoot 'paused-widget.json'
$WidgetLock = Join-Path $RunsRoot 'widget.lock'

if ($Cmd -notin 'status', 'restore') {
    if ($Slug -cnotmatch '^[a-z0-9][a-z0-9-]{1,39}$') { Fail "slug: a-z, 0-9, '-', 2-40 characters; got '$Slug'" }
    $Branch = "factory/$Slug"
    $Wt = Join-Path $WtRoot $Slug
    $Run = Join-Path $RunsRoot $Slug
}

# AGENTS.md: a per-user SDK needs DOTNET_ROOT
$Dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (Test-Path $Dotnet) { $env:DOTNET_ROOT = Split-Path $Dotnet -Parent } else { $Dotnet = 'dotnet' }
$env:DOTNET_CLI_UI_LANGUAGE = 'en'
$env:DOTNET_NOLOGO = '1'
$env:MSBUILDDISABLENODEREUSE = '1'   # no build server left holding the worktree
$env:UseSharedCompilation = 'false'
$ExeRel = 'src\AiUsage\bin\Debug\net10.0-windows10.0.19041.0\al-data-ai-usage.exe'
$ProcName = 'al-data-ai-usage'

# ---------- release branch ----------

# The open release: the highest release/X.Y.Z above every tag vX.Y.Z. $null: none is open.
# Above, not merely untagged: a branch may be released under another number than it was opened with.
function Get-OpenRelease {
    $last = [version]'0.0.0'
    foreach ($t in (Get-Lines (Git @('tag', '--list', 'v*')).Out)) {
        if ($t -match '^v(\d+\.\d+\.\d+)$' -and [version]$Matches[1] -gt $last) { $last = [version]$Matches[1] }
    }
    $open = @(Get-Lines (Git @('for-each-ref', '--format=%(refname:short)', 'refs/heads/release/')).Out |
        Where-Object { $_ -match '^release/(\d+\.\d+\.\d+)$' -and [version]$Matches[1] -gt $last } |
        Sort-Object { [version]($_ -replace '^release/', '') })
    if ($open.Count) { return $open[-1] }
    return $null
}

function Get-BaseRef { $r = Get-OpenRelease; if ($r) { return $r } else { return 'main' } }

# The version on main plus the bump, by the rule in development_guides/dev_guide.md.
function Get-NextVersion([string]$kind) {
    $text = (Git @('show', 'main:src/AiUsage/AiUsage.csproj')).Out
    if ($text -notmatch '<VersionPrefix>(\d+)\.(\d+)\.(\d+)</VersionPrefix>') { Fail 'no VersionPrefix in AiUsage.csproj on main' }
    $a = [int]$Matches[1]; $b = [int]$Matches[2]; $c = [int]$Matches[3]
    switch ($kind) {
        'major' { return "$($a + 1).0.0" }
        'minor' { return "$a.$($b + 1).0" }
        default { return "$a.$b.$($c + 1)" }
    }
}

# ---------- policy ----------

# Merged only with -Approved, the owner's decision.
$RiskyRules = @(
    @{ re = '^\.github/'; why = 'CI and the Store submission' }
    @{ re = '^tools/(build_msix\.cs$|msix/|bump_version\.cs$)'; why = 'Store package, its identity, the release bump' }
    @{ re = '^(AGENTS\.md|CLAUDE\.md)$|^\.claude/|^tools/factory/'; why = 'agent rules, the factory itself' }
    @{ re = '^(PRIVACY|SECURITY)\.md$|^LICENSE$'; why = 'promises to users' }
    @{ re = '^src/AiUsage/Providers/ClaudeUsage\.cs$'; why = 'the access token and the rate-limited endpoint' }
    @{ re = '^src/AiUsage/Ui/(Startup|Updates)\.cs$'; why = 'runs only in the installed package, QA cannot see it' }
    @{ re = '^src/AiUsage/(AiUsage\.csproj|app\.manifest)$'; why = 'target framework, supported Windows, build' }
)
# Never in git.
$ForbiddenRe = '(^|/)(bin|obj|build|dist|\.local|\.vs)/|\.(pfx|p12|snk|cer|msix|appx|msixbundle|exe|dll|pdb|log)$|(^|/)\.env($|\.)|(^|/)CLAUDE\.local\.md$|(^|/)settings\.local\.json$|(^|/)\.credentials\.json$|(^|/)id_(rsa|ed25519)'
$SecretRes = @(
    '-----BEGIN [A-Z ]*PRIVATE KEY-----'
    'sk-ant-[A-Za-z0-9_-]{16,}'
    'sk-(proj-)?[A-Za-z0-9_-]{32,}'
    'gh[pousr]_[A-Za-z0-9]{30,}'
    'AKIA[0-9A-Z]{16}'
    'eyJ[A-Za-z0-9_-]{20,}\.[A-Za-z0-9_-]{20,}'
    '[A-Za-z0-9_~.-]{3}8Q~[A-Za-z0-9_~.-]{30,}'
)
# The repository is public: no folder of a real user. Placeholders (<you>, %NAME%, $env:...) are fine.
$UserPathRe = '(?i)(?:[a-z]:|/[a-z])[\\/]+Users[\\/]+(?!(?:[<%$\{]|you\b|me\b|name\b|user\b|username\b|public\b))\w'
# Nor a private address or the private board. The project's own contact and example domains are fine.
$EmailRe = '(?i)\b[a-z0-9._%+-]+@(?!(?:aldatalabs|example|anthropic|github|users\.noreply\.github)\.(?:com|org)\b)[a-z0-9-]+(?:\.[a-z0-9-]+)*\.[a-z]{2,}\b'
$BoardRe = '(?i)trello\.com/[bc]/|ari:cloud:[t]rello'   # [t]: or this line is a hit itself
# Everything in the repository is English; these two kinds of file are the exceptions.
$NotEnglishOk = '^locales/|^\.claude/skills/[^/]+/SKILL\.md$'
$UserVisibleRe = '^(src/|locales/|palettes/|config\.default\.json$)'
$BigDiff = 400

function Get-BranchFiles([string]$BaseRef) {
    $r = Git @('diff', '--name-only', '--no-renames', "$BaseRef...$Branch")
    if ($r.Code -ne 0) { Fail "git diff: $($r.Err.Trim())" }
    return Get-Lines $r.Out
}

# Every key path of a JSON object, "providers.claude_usage.enabled".
function Get-KeyPaths($node, [string]$prefix = '') {
    if ($node -isnot [System.Management.Automation.PSCustomObject]) { return }
    foreach ($p in $node.PSObject.Properties) {
        "$prefix$($p.Name)"
        Get-KeyPaths $p.Value "$prefix$($p.Name)."
    }
}

function Get-Placeholders([string]$s) { (@([regex]::Matches($s, '\{[A-Za-z0-9_]+\}') | ForEach-Object { $_.Value } | Sort-Object -Unique)) -join ' ' }

# Every locale has the keys and the placeholders of en.json.
function Test-Locales([string]$root) {
    $bad = @()
    $dir = Join-Path $root 'locales'
    try { $en = Read-Json (Join-Path $dir 'en.json') } catch { return @("locales/en.json: $($_.Exception.Message)") }
    $keys = @($en.PSObject.Properties | ForEach-Object { $_.Name })
    foreach ($f in (Get-ChildItem $dir -Filter *.json)) {
        try { $loc = Read-Json $f.FullName } catch { $bad += "locales/$($f.Name): not valid JSON"; continue }
        $have = @($loc.PSObject.Properties | ForEach-Object { $_.Name })
        $missing = @($keys | Where-Object { $have -cnotcontains $_ })
        $extra = @($have | Where-Object { $keys -cnotcontains $_ })
        if ($missing.Count) { $bad += "locales/$($f.Name): missing $($missing -join ', ')" }
        if ($extra.Count) { $bad += "locales/$($f.Name): not in en.json: $($extra -join ', ')" }
        foreach ($k in $keys) {
            if ($have -ccontains $k -and (Get-Placeholders $en.$k) -cne (Get-Placeholders $loc.$k)) { $bad += "locales/$($f.Name): placeholders of $k differ from en.json" }
        }
    }
    return $bad
}

function Test-Palettes([string]$root) {
    $bad = @()
    $need = @('palette.name', 'bg', 'track', 'text', 'dim', 'levels', 'pace_levels')
    foreach ($f in (Get-ChildItem (Join-Path $root 'palettes') -Filter *.json)) {
        try { $p = Read-Json $f.FullName } catch { $bad += "palettes/$($f.Name): not valid JSON"; continue }
        $have = @($p.PSObject.Properties | ForEach-Object { $_.Name })
        $missing = @($need | Where-Object { $have -notcontains $_ })
        if ($missing.Count) { $bad += "palettes/$($f.Name): missing $($missing -join ', ')" }
    }
    return $bad
}

function Invoke-Checks([string]$BaseRef) {
    $files = @(Get-BranchFiles $BaseRef)
    $checks = New-Object System.Collections.ArrayList
    $failures = @(); $warnings = @(); $risky = @()
    $mbase = (Git @('merge-base', $BaseRef, $Branch)).Out.Trim()

    $dirty = @(Get-Lines (Git @('status', '--porcelain') $Wt).Out)
    if ($dirty.Count) { $failures += "worktree: uncommitted changes ($($dirty.Count))" }
    # an interrupted rebase leaves HEAD between commits: the build would not be of the branch
    if ((Git @('symbolic-ref', '--short', '-q', 'HEAD') $Wt).Out.Trim() -ne $Branch) { $failures += "worktree: not on $Branch, finish or abort the rebase" }
    if (-not $files.Count) { $failures += "empty branch: no commits on top of $BaseRef" }

    $added = 0; $deleted = 0
    foreach ($l in (Get-Lines (Git @('diff', '--numstat', "$BaseRef...$Branch")).Out)) {
        $p = $l -split "`t"
        if ($p[0] -match '^\d+$') { $added += [int]$p[0] }
        if ($p[1] -match '^\d+$') { $deleted += [int]$p[1] }
    }
    if (($added + $deleted) -gt $BigDiff) { $warnings += "large diff: +$added -$deleted (> $BigDiff)" }

    $bad = @($files | Where-Object { $_ -match $ForbiddenRe })
    if ($bad.Count) { $failures += "forbidden files: $($bad -join ', ')" }
    foreach ($f in $files) { foreach ($rule in $RiskyRules) { if ($f -match $rule.re) { $risky += "${f}: $($rule.why)"; break } } }

    # the hosts the source already talks about, to notice a new one
    $hostRe = 'https?://([A-Za-z0-9.-]*[A-Za-z0-9])'
    $known = @([regex]::Matches((Git @('grep', '-hIoE', 'https?://[A-Za-z0-9.-]*[A-Za-z0-9]', $mbase, '--', 'src')).Out, $hostRe) | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)

    # added lines
    $hits = New-Object System.Collections.Generic.HashSet[string]
    $cur = ''
    foreach ($l in ((Git @('diff', '-U0', '--no-renames', "$BaseRef...$Branch")).Out -split "`n")) {
        if ($l.StartsWith('+++ b/')) { $cur = $l.Substring(6).Trim(); continue }
        if (-not $l.StartsWith('+') -or $l.StartsWith('+++ ')) { continue }
        $t = $l.Substring(1)
        foreach ($re in $SecretRes) { if ($t -cmatch $re) { [void]$hits.Add("F|looks like a secret: $cur"); break } }
        if ($t -match $UserPathRe) { [void]$hits.Add("F|path of a real user: $cur") }
        if ($t -match $EmailRe) { [void]$hits.Add("F|private e-mail address: $cur") }
        if ($t -match $BoardRe) { [void]$hits.Add("F|link to the private board: $cur") }
        if ($cur -notmatch $NotEnglishOk -and $t -match '\p{IsCyrillic}') { [void]$hits.Add("F|not English: $cur") }
        if ($cur -match '\.(csproj|props|targets)$' -and $t -match '<PackageReference') { [void]$hits.Add("F|new dependency: $cur") }
        if ($cur -match '\.cs$' -and $t -match '^\s*#:package') { [void]$hits.Add("F|new dependency: $cur") }
        if ($cur -match '\.csproj$' -and $t -match '<VersionPrefix>') { [void]$hits.Add('F|version bump: only tools/bump_version.cs, at release') }
        if ($cur -eq 'CHANGELOG.md' -and $t -match '^## \[\d') { [void]$hits.Add('F|changelog: entries go under [Unreleased], the release closes it') }
        if ($cur -like 'src/*') {
            foreach ($m in [regex]::Matches($t, $hostRe)) {
                if ($known -notcontains $m.Groups[1].Value) { [void]$hits.Add("R|${cur}: new address $($m.Groups[1].Value), see PRIVACY.md") }
            }
        }
    }
    foreach ($h in $hits) { if ($h.StartsWith('F|')) { $failures += $h.Substring(2) } else { $risky += $h.Substring(2) } }
    if ((Git @('log', '--format=%B', "$BaseRef..$Branch")).Out -match '\p{IsCyrillic}') { $failures += 'commit message is not English' }

    $visible = @($files | Where-Object { $_ -match $UserVisibleRe }).Count -gt 0
    if ($visible -and $files -notcontains 'CHANGELOG.md') {
        $warnings += 'CHANGELOG.md untouched: anything the user sees needs an entry under [Unreleased]'
    }

    # JSON the user picks from
    if (@($files | Where-Object { $_ -like 'locales/*' }).Count) {
        $b = @(Test-Locales $Wt)
        [void]$checks.Add([ordered]@{ name = 'locales'; ok = ($b.Count -eq 0); tail = (($b | Select-Object -First 12) -join "`n") })
        if ($b.Count) { $failures += "locales: $($b.Count) problems" }
    }
    if (@($files | Where-Object { $_ -like 'palettes/*' }).Count) {
        $b = @(Test-Palettes $Wt)
        [void]$checks.Add([ordered]@{ name = 'palettes'; ok = ($b.Count -eq 0); tail = ($b -join "`n") })
        if ($b.Count) { $failures += "palettes: $($b.Count) problems" }
    }
    if ($files -contains 'config.default.json') {
        try {
            $new = @(Get-KeyPaths (Read-Json (Join-Path $Wt 'config.default.json')))
            $old = @(Get-KeyPaths ((Git @('show', "${mbase}:config.default.json")).Out | ConvertFrom-Json))
            foreach ($k in @($old | Where-Object { $new -cnotcontains $_ })) { $risky += "config.default.json: key $k removed, that is a major version" }
            [void]$checks.Add([ordered]@{ name = 'config keys'; ok = $true; tail = '' })
        }
        catch { $failures += 'config.default.json: not valid JSON' }
    }

    # syntax of scripts
    foreach ($f in @($files | Where-Object { $_ -match '\.ps1$' -and (Test-Path (Join-Path $Wt $_)) })) {
        $errs = $null
        [void][System.Management.Automation.Language.Parser]::ParseFile((Join-Path $Wt $f), [ref]$null, [ref]$errs)
        [void]$checks.Add([ordered]@{ name = "parse $f"; ok = ($errs.Count -eq 0); tail = (($errs | Select-Object -First 3 | ForEach-Object { $_.ToString() }) -join "`n") })
        if ($errs.Count) { $failures += "syntax: $f" }
    }

    # build: 0 warnings, every time from scratch, or old warnings stay hidden
    $targets = @()
    if ($visible) { $targets += 'src/AiUsage' }
    $targets += @($files | Where-Object { $_ -match '^tools/[^/]+\.cs$' -and (Test-Path (Join-Path $Wt $_)) })
    foreach ($t in $targets) {
        # the property, not -warnaserror: with that switch the SDK takes a file-based tool for a project file
        $r = Invoke-Exe $Dotnet @('build', $t, '-p:TreatWarningsAsErrors=true', '-p:MSBuildTreatWarningsAsErrors=true', '--no-incremental') $Wt 480
        [void]$checks.Add([ordered]@{ name = "build $t"; ok = ($r.Code -eq 0); tail = $(if ($r.Code -eq 0) { '' } else { Get-Tail ($r.Out + $r.Err) 15 }) })
        if ($r.Code -ne 0) { $failures += "build $t" }
    }

    return [ordered]@{
        ok = ($failures.Count -eq 0); slug = $Slug; head = (Git @('rev-parse', 'HEAD') $Wt).Out.Trim(); base = $BaseRef; baseSha = $mbase
        files = $files; visible = $visible; added = $added; deleted = $deleted; risky = @($risky); failures = @($failures); warnings = @($warnings); checks = $checks
    }
}

# ---------- the live widget ----------

# A process on its way out has no path any more: it must not pass for the installed widget.
function Get-Widgets { @(Get-Process -Name $ProcName -ErrorAction SilentlyContinue | Where-Object { $_.Path }) }

function Wait-Until([scriptblock]$test, [int]$sec) {
    $until = (Get-Date).AddSeconds($sec)
    while ((Get-Date) -lt $until) { if (& $test) { return $true }; Start-Sleep -Milliseconds 300 }
    return [bool](& $test)
}

# Starts again what "run" stopped. Nothing recorded: nothing to do.
function Restore-Widget {
    if (-not (Test-Path $PausedFile)) { return $null }
    $s = Read-Json $PausedFile
    foreach ($w in (Get-Widgets)) { if ($s.testExe -and $w.Path -eq $s.testExe) { $w | Stop-Process -Force -Confirm:$false -ErrorAction SilentlyContinue } }
    [void](Wait-Until { -not (Get-Widgets | Where-Object { $_.Path -eq $s.testExe }) } 10)
    $up = $true
    if ($s.family -or $s.exe) {
        $back = { @(Get-Widgets | Where-Object { $_.Path -ne $s.testExe }).Count -gt 0 }
        $up = & $back
        for ($try = 0; $try -lt 3 -and -not $up; $try++) {
            if ($s.family) { Start-Process explorer.exe "shell:AppsFolder\$($s.family)!Widget" }
            elseif (Test-Path $s.exe) { Start-Process $s.exe }
            $up = Wait-Until $back 15
        }
    }
    if ($up) { Remove-Item $PausedFile -Force }
    return $up
}

# ---------- commands ----------

switch ($Cmd) {

    'start' {
        $base = Get-BaseRef
        $warn = @()
        $f = Git @('fetch', '-q', 'origin')
        if ($f.Code -ne 0) { $warn += 'offline: not compared with origin' }
        else {
            foreach ($b in @(@('main', $base) | Select-Object -Unique)) {
                $n = (Git @('rev-list', '--count', "$b..origin/$b")).Out.Trim()
                if ($n -match '^\d+$' -and [int]$n -gt 0) { Fail "$b is $n commits behind origin/${b}: pull first" }
            }
        }
        $exists = (Git @('rev-parse', '--verify', '--quiet', "refs/heads/$Branch")).Code -eq 0
        if (-not (Test-Path $Wt)) {
            [void](Git @('worktree', 'prune'))
            $a = if ($exists) { @('worktree', 'add', $Wt, $Branch) } else { @('worktree', 'add', '--no-track', '-b', $Branch, $Wt, $base) }
            $r = Git $a
            if ($r.Code -ne 0) { Fail "worktree add: $($r.Err.Trim())" }
        }
        # a new branch under an old name: the old run, its answers and its approval are not for it
        if (-not $exists -and (Test-Path (Join-Path $Run 'run.json'))) {
            $old = Join-Path $RunsRoot 'old'
            if (-not (Test-Path $old)) { New-Item -ItemType Directory -Force $old | Out-Null }
            Move-Item $Run (Join-Path $old "$Slug-$(Get-Date -Format 'yyyyMMdd-HHmmss')")
        }
        Add-Journal $(if ($exists) { 'start: resumed' } else { "start: from $base" })
        Write-Result ([ordered]@{
                ok = $true; slug = $Slug; resumed = $exists; branch = $Branch; base = $base
                repo = $Repo; wt = $Wt; run = $Run; warnings = $warn
            }) (Join-Path $Run 'run.json') $true
    }

    'check' {
        if (-not (Test-Path $Wt)) { Fail "no worktree $Wt, call start first" }
        $res = Invoke-Checks (Get-BaseRef)
        Add-Journal ('check: ' + $(if ($res.ok) { 'ok' } else { 'fail: ' + ($res.failures -join '; ') }))
        Write-Result $res (Join-Path $Run 'check.json') $res.ok
    }

    'run' {
        if (-not (Test-Path $Wt)) { Fail "no worktree $Wt, call start first" }
        if (-not $Exec) { Fail 'run needs -Exec "<command>": the widget runs only as long as the command' }
        # one widget per session, so one QA at a time
        if (-not (Enter-Lock $WidgetLock 15)) {
            Write-Result ([ordered]@{ ok = $false; blockedBy = 'lock'; error = 'another run holds the widget, retry in a few minutes' }) $null $false
        }
        $state = [ordered]@{ ok = $false; side = $(if ($Before) { 'before' } else { 'after' }) }
        $test = $null
        $tree = $Wt
        try {
            if ($Before) {
                # a dot cannot be in a slug, so the folder is nobody's
                $tree = Join-Path $WtRoot "$Slug.before"
                if (Test-Path $tree) { [void](Git @('worktree', 'remove', '--force', $tree)) }
                [void](Git @('worktree', 'prune'))
                $old = (Git @('merge-base', (Get-BaseRef), $Branch)).Out.Trim()
                $w = Git @('worktree', 'add', '--detach', $tree, $old)
                if ($w.Code -ne 0) { throw "worktree add: $($w.Err.Trim())" }
            }
            $b = Invoke-Exe $Dotnet @('build', 'src/AiUsage') $tree 240
            if ($b.Code -ne 0) { $state['error'] = 'build'; $state['output'] = Get-Tail ($b.Out + $b.Err) 15 }
            else {
                [void](Restore-Widget)
                # A throwaway profile, new for every run: the owner's settings and cache are copied, never written.
                $testExe = Join-Path $tree $ExeRel
                $prof = Join-Path $Run 'profile'
                $data = Join-Path $prof 'al-data-ai-usage'
                $tmp = Join-Path $Run 'tmp'
                foreach ($d in $prof, $tmp) { if (Test-Path $d) { Remove-Item $d -Recurse -Force } }
                foreach ($d in $data, $tmp) { New-Item -ItemType Directory -Force $d | Out-Null }
                $own = Join-Path $env:LOCALAPPDATA 'al-data-ai-usage'
                foreach ($n in 'config.json', 'cache.json') {
                    $src = Join-Path $own $n
                    if (Test-Path $src) { Copy-Item $src (Join-Path $data $n) }
                }
                # A home without the access token: no click and no cache edit can reach the rate-limited /usage.
                # The signed-in account and the last Codex snapshot come along, or the cached gauges would be dropped.
                $homeDir = Join-Path $prof 'home'
                New-Item -ItemType Directory -Force (Join-Path $homeDir '.codex\sessions') | Out-Null
                try {
                    # not ConvertFrom-Json: it refuses a file with keys that differ only in case
                    Add-Type -AssemblyName System.Web.Extensions
                    $ser = New-Object System.Web.Script.Serialization.JavaScriptSerializer
                    $ser.MaxJsonLength = [int]::MaxValue
                    $acc = $ser.DeserializeObject([IO.File]::ReadAllText((Join-Path $env:USERPROFILE '.claude.json'), $Utf8))['oauthAccount']
                    if ($acc) { [IO.File]::WriteAllText((Join-Path $homeDir '.claude.json'), '{"oauthAccount":' + $ser.Serialize($acc) + '}', $Utf8) }
                }
                catch { $state['note'] = "no account in the test profile, the cached gauges are dropped: $($_.Exception.Message)" }
                $roll = Get-ChildItem (Join-Path $env:USERPROFILE '.codex\sessions') -Recurse -Filter *.jsonl -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
                if ($roll) {
                    # not Get-Content -Tail: on lines of millions of characters it takes minutes. Codex may be writing the file
                    $snap = $null
                    $fs = New-Object IO.FileStream($roll.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]'ReadWrite, Delete')
                    $reader = New-Object IO.StreamReader($fs, $Utf8)
                    try { while ($null -ne ($line = $reader.ReadLine())) { if ($line.Contains('"rate_limits"')) { $snap = $line } } }
                    finally { $reader.Dispose() }
                    if ($snap) { [IO.File]::WriteAllText((Join-Path $homeDir '.codex\sessions\rollout-test.jsonl'), $snap + "`n", $Utf8) }
                }
                # and a pause in the cache, so the copied numbers stay on the screen
                $cache = Join-Path $data 'cache.json'
                $pause = [DateTimeOffset]::UtcNow.AddHours(6).ToString('yyyy-MM-ddTHH:mm:ss+00:00')
                $text = if (Test-Path $cache) { [IO.File]::ReadAllText($cache, $Utf8) } else { '{"fetched_at":null,"next_allowed_at":null,"gauges":[]}' }
                $text = [regex]::Replace($text, '("next_allowed_at"\s*:\s*)(null|"[^"]*")', "`$1`"$pause`"")
                [IO.File]::WriteAllText($cache, $text, $Utf8)

                # stop what runs now, after writing down how to start it again
                $now = Get-Widgets | Select-Object -First 1
                $paused = [ordered]@{ slug = $Slug; testExe = $testExe; family = $null; exe = $null }
                if ($now) {
                    if ($now.Path -like '*\WindowsApps\*') { $paused.family = (Get-AppxPackage *AIUsage* | Select-Object -First 1).PackageFamilyName }
                    else { $paused.exe = $now.Path }
                }
                Save-Json $paused $PausedFile
                Get-Widgets | Stop-Process -Force -Confirm:$false
                [void](Wait-Until { -not (Get-Widgets) } 10)

                $psi = New-Object System.Diagnostics.ProcessStartInfo $testExe
                $psi.UseShellExecute = $false
                $psi.WorkingDirectory = Split-Path $testExe -Parent
                $psi.EnvironmentVariables['LOCALAPPDATA'] = $prof
                $psi.EnvironmentVariables['USERPROFILE'] = $homeDir
                $psi.EnvironmentVariables['TEMP'] = $tmp; $psi.EnvironmentVariables['TMP'] = $tmp
                $test = [System.Diagnostics.Process]::Start($psi)
                Start-Sleep -Seconds 3
                $log = Join-Path $tmp 'al-data-ai-usage.log'
                if ($test.HasExited) { $state['error'] = "the widget exited with code $($test.ExitCode)" }
                else {
                    $env:FACTORY_EXE = $testExe; $env:FACTORY_PROFILE = $data; $env:FACTORY_LOG = $log
                    $env:FACTORY_WIDGET = Join-Path $PSScriptRoot 'widget.ps1'
                    $env:FACTORY_SIDE = $state.side
                    # 4 minutes: with the build and the waits it stays under the 10 an agent's shell call may take
                    $r = Invoke-Exe 'cmd.exe' @() $Run 240 "/d /s /c `"$Exec`""
                    $state['code'] = $r.Code; $state['output'] = Get-Tail ($r.Out + $r.Err) 60
                    # by path: widget.ps1 restart replaces the process
                    $state['alive'] = @(Get-Widgets | Where-Object { $_.Path -eq $testExe }).Count -gt 0
                    $state['ok'] = ($r.Code -eq 0 -and $state['alive'])
                    if (-not $state['alive']) { $state['error'] = 'the widget died during the run' }
                }
                if (Test-Path $log) { $state['log'] = Get-Tail ([string](Get-Content $log -Raw)) 15 }
            }
        }
        catch { $state['ok'] = $false; $state['error'] = $_.Exception.Message }
        finally {
            if ($test -and -not $test.HasExited) { $test.Kill(); [void]$test.WaitForExit(5000) }
            $state['restored'] = Restore-Widget
            if ($Before -and (Test-Path $tree)) { [void](Git @('worktree', 'remove', '--force', $tree)) }
            Remove-Item $WidgetLock -Force -ErrorAction SilentlyContinue
        }
        Add-Journal "run $($state.side): $(if ($state.ok) { 'ok' } else { "fail $($state.error)" })$(if ($state.restored -eq $false) { '; installed widget NOT restored' })"
        Write-Result $state (Join-Path $Run 'widget-run.json') $state.ok
    }

    'restore' {
        # a live lock: another run has the widget and puts it back itself
        if (-not (Enter-Lock $WidgetLock 15)) {
            Write-Result ([ordered]@{ ok = $false; restored = $false; blockedBy = 'lock'; detail = 'a run is using the widget and will put the installed one back' }) $null $false
        }
        try { $r = Restore-Widget } finally { Remove-Item $WidgetLock -Force -ErrorAction SilentlyContinue }
        if ($null -eq $r) { Write-Result ([ordered]@{ ok = $true; restored = $false; detail = 'nothing to restore' }) $null $true }
        Write-Result ([ordered]@{ ok = $r; restored = $r }) $null $r
    }

    'merge' {
        if (-not (Test-Path $Wt)) { Fail "no worktree $Wt" }
        $lock = Join-Path $RunsRoot 'merge.lock'
        if (-not (Enter-Lock $lock 30)) {
            Write-Result ([ordered]@{ ok = $false; merged = $false; blockedBy = 'lock'; detail = 'another merge is running, retry in a minute' }) $null $false
        }
        $blocked = {
            param($by, $detail, $extra)
            # head: the script's own rebase moves the branch, the next try has to name the new sha
            $o = [ordered]@{ ok = $false; merged = $false; blockedBy = $by; detail = $detail; head = (Git @('rev-parse', $Branch)).Out.Trim() }
            if ($extra) { foreach ($k in $extra.Keys) { $o[$k] = $extra[$k] } }
            Add-Journal "merge: blocked ${by}: $detail"
            Remove-Item $lock -Force -ErrorAction SilentlyContinue
            Write-Result $o (Join-Path $Run 'merge.json') $false
        }
        try {
            # 1. the verdict belongs to a sha
            if ($Head) {
                $cur = (Git @('rev-parse', $Branch)).Out.Trim()
                if (-not $cur.StartsWith($Head)) { & $blocked 'head' "the branch is at $cur, the gate approved $Head" $null }
            }

            $left = @(Get-Lines (Git @('status', '--porcelain') $Wt).Out)
            if ($left.Count) { & $blocked 'checks' "worktree: uncommitted changes ($($left.Count))" $null }

            # 2. the release checked out somewhere, the main tree as a rule: merge there, without touching work in progress.
            #    Looked at before anything moves.
            $release = Get-OpenRelease
            $base = if ($release) { $release } else { 'main' }
            $holder = $null; $path = $null
            if ($release) {
                foreach ($l in (Get-Lines (Git @('worktree', 'list', '--porcelain')).Out)) {
                    if ($l.StartsWith('worktree ')) { $path = $l.Substring(9) }
                    elseif ($l -eq "branch refs/heads/$release") { $holder = $path }
                }
            }
            if ($holder) {
                $st = @(Get-Lines (Git @('status', '--porcelain', '--untracked-files=all') $holder).Out)
                if (@($st | Where-Object { $_ -match '^[^ ?]' }).Count) { & $blocked 'index' "$release is checked out and has staged changes" $null }
                $dirty = @($st | ForEach-Object { $_.Substring(3).Trim('"') })
                $overlap = @(Get-BranchFiles $base | Where-Object { $dirty -contains $_ })
                if ($overlap.Count) { & $blocked 'dirty' 'the same files have uncommitted changes in the main tree' @{ overlap = $overlap } }
            }

            # 3. bring the base into the branch, in the worktree only
            $baseSha = (Git @('rev-parse', $base)).Out.Trim()
            if ((Git @('merge-base', $base, $Branch)).Out.Trim() -ne $baseSha) {
                $r = Git @('rebase', $base) $Wt
                if ($r.Code -ne 0) {
                    $files = @(Get-Lines (Git @('diff', '--name-only', '--diff-filter=U') $Wt).Out)
                    [void](Git @('rebase', '--abort') $Wt)
                    & $blocked 'conflict' "rebase on ${base}: $(if ($files.Count) { $files -join ', ' } else { Get-Tail ($r.Out + $r.Err) 4 })" @{ overlap = $files; base = $base }
                }
            }

            # 4. check exactly what goes in
            $chk = Invoke-Checks $base
            Save-Json $chk (Join-Path $Run 'check.json')
            if (-not $chk.ok) { & $blocked 'checks' ($chk.failures -join '; ') $null }
            if ($chk.risky.Count -and -not $Approved) { & $blocked 'owner' 'risky: needs the decision of the owner (-Approved)' @{ risky = $chk.risky } }

            # 5. the release branch
            $next = Get-NextVersion $Bump
            $note = $null
            $created = $false
            if (-not $release) {
                $release = "release/$next"
                $r = Git @('branch', '--no-track', $release, $baseSha)
                if ($r.Code -ne 0) { & $blocked 'release' "cannot create ${release}: $($r.Err.Trim())" $null }
                $created = $true
            }
            elseif ([version]($release -replace '^release/', '') -lt [version]$next) { $note = "$release now carries a $Bump change: rename it to release/$next before the release" }

            # 6. --no-ff, as the release guide says; git itself refuses to overwrite uncommitted files
            $msg = "Merge branch '$Branch' into $release"
            if ($holder) {
                $r = Git @('merge', '--no-ff', '-m', $msg, $Branch) $holder
                if ($r.Code -ne 0) {
                    [void](Git @('merge', '--abort') $holder)
                    & $blocked 'merge' (Get-Tail ($r.Out + $r.Err) 6) $null
                }
            }
            else {
                # nobody has it checked out: the branch sits on the release tip, so its tree is the merge result
                $tree = (Git @('rev-parse', "$Branch^{tree}")).Out.Trim()
                $r = Git @('commit-tree', $tree, '-p', $baseSha, '-p', $Branch, '-m', $msg)
                if ($r.Code -eq 0) { $r = Git @('update-ref', '-m', $msg, "refs/heads/$release", $r.Out.Trim(), $baseSha) }
                if ($r.Code -ne 0) { & $blocked 'merge' (Get-Tail ($r.Out + $r.Err) 6) $null }
            }
            $sha = (Git @('rev-parse', '--short', $release)).Out.Trim()

            # 7. the branch is in the release: the worktree can go
            if ((Git @('merge-base', '--is-ancestor', $Branch, $release)).Code -eq 0) {
                [void](Git @('worktree', 'remove', '--force', $Wt))
                [void](Git @('branch', '-D', $Branch))
            }
            $out = [ordered]@{ ok = $true; merged = $true; sha = $sha; release = $release; created = $created; files = $chk.files; risky = $chk.risky }
            if ($note) { $out['note'] = $note }
            Add-Journal "merge: $sha into $release ($($chk.files.Count) files)"
            Remove-Item $lock -Force -ErrorAction SilentlyContinue
            Write-Result $out (Join-Path $Run 'merge.json') $true
        }
        finally { Remove-Item $lock -Force -ErrorAction SilentlyContinue }
    }

    'status' {
        $items = @()
        foreach ($d in (Get-ChildItem $RunsRoot -Directory -ErrorAction SilentlyContinue)) {
            # the newest file tells the state: run.json (start), merge.json (the script), result.json (the dispatcher)
            $last = Get-ChildItem $d.FullName -File | Where-Object { $_.Name -in 'run.json', 'merge.json', 'result.json' } | Sort-Object LastWriteTime | Select-Object -Last 1
            if (-not $last) { continue }
            # result.json is written by an agent: one broken file must not hide the other runs
            try { $o = Read-Json $last.FullName }
            catch { $items += [ordered]@{ slug = $d.Name; state = 'unreadable'; updated = $last.LastWriteTime.ToString('yyyy-MM-dd HH:mm'); detail = $last.Name }; continue }
            $state = 'active'
            if ($last.Name -eq 'merge.json') { $state = if ($o.merged) { 'merged' } else { 'blocked' } }
            elseif ($last.Name -eq 'result.json' -and $o.status) { $state = [string]$o.status }
            if ($state -ne 'merged' -and -not (Test-Path (Join-Path $WtRoot $d.Name))) { $state = 'closed' }
            $item = [ordered]@{ slug = $d.Name; state = $state; updated = $last.LastWriteTime.ToString('yyyy-MM-dd HH:mm') }
            foreach ($k in 'release', 'sha', 'blockedBy', 'head') { if ($last.Name -ne 'run.json' -and $o.$k) { $item[$k] = $o.$k } }
            # the rest the script does not know: from the dispatcher, however old
            $rf = Join-Path $d.FullName 'result.json'
            if ((Test-Path $rf) -and $state -ne 'merged') {
                try { $o = Read-Json $rf; foreach ($k in 'card', 'bump', 'built', 'approved') { if ($o.$k) { $item[$k] = $o.$k } } }
                catch { $item['detail'] = 'result.json is unreadable' }
                # started again after it was written: the session may have died on the way
                if ($last.Name -eq 'run.json') { $item['stale'] = $true }
            }
            $items += $item
        }
        Write-Result ([ordered]@{ ok = $true; release = (Get-OpenRelease); widgetPaused = (Test-Path $PausedFile); runs = $items }) $null $true
    }

    'clean' {
        if (Test-Path $Wt) {
            $r = Git @('worktree', 'remove', '--force', $Wt)
            if ($r.Code -ne 0) { Fail "worktree remove: $($r.Err.Trim())" }
        }
        [void](Git @('worktree', 'prune'))
        $r = Git @('branch', '-D', $Branch)
        Add-Journal 'clean'
        Write-Result ([ordered]@{ ok = $true; slug = $Slug; branchDeleted = ($r.Code -eq 0) }) $null $true
    }
}
