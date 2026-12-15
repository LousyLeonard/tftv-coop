# Two players on one PC, through a local bare repo, using the mod's own sync code (coop-cli).
# The game's side (exports, tickets, results) is simulated with files. Run from anywhere:
#   powershell -ExecutionPolicy Bypass -File coop-cli\test-two-players.ps1
$ErrorActionPreference = 'Continue' # git writes to stderr; checks below say what failed
$cli = Join-Path $PSScriptRoot 'CoopCli\bin\Debug\net472\coop-cli.exe'
if (-not (Test-Path $cli)) { throw "build coop-cli first: dotnet build $PSScriptRoot\CoopCli" }
$root = Join-Path ([IO.Path]::GetTempPath()) ('tftv-coop-test-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$repo = Join-Path $root 'campaign.git'
New-Item -ItemType Directory $root | Out-Null
git init -q --bare $repo
$failed = 0

function Home($p) { Join-Path $root $p }
function CoopOf($p) { Join-Path (Home $p) 'coop' }
function Invoke-Cli($p) {
    $env:TFTVCOOP_HOME = Home $p
    $out = & $cli @args 2>&1 | Out-String
    $script:last = $out.Trim()
    return $LASTEXITCODE
}
function Check($what, $ok) {
    if ($ok) { Write-Host "PASS  $what" } else { Write-Host "FAIL  $what   [$script:last]" -ForegroundColor Red; $script:failed++ }
}
function Lock() {
    $env:GIT_DIR = $repo
    $l = git show main:campaign/lock.json 2>$null
    Remove-Item Env:GIT_DIR
    if ($l) { ($l | Out-String | ConvertFrom-Json).Holder } else { $null }
}
function RepoFile($path) {
    $env:GIT_DIR = $repo
    $f = git show "main:$path" 2>$null | Out-String
    Remove-Item Env:GIT_DIR
    $f
}
# what the mod writes when the holder saves (CoopCampaign.Export)
function Export($p, $content, [switch]$share) {
    $out = Join-Path (CoopOf $p) 'outbox\campaign'
    New-Item -ItemType Directory -Force $out | Out-Null
    Set-Content (Join-Path $out 'campaign.zsav') $content -NoNewline
    Start-Sleep -Milliseconds 20
    $info = @{ GameId = 'game-1'; SaveName = 'coop_shared'; UserSetName = $content; IngameTime = '2047-01-01 00:00'; SavedUtc = [DateTime]::UtcNow.ToString('o') }
    $info | ConvertTo-Json | Set-Content (Join-Path $out 'campaign.json')
    if ($share) { Set-Content (Join-Path $out 'share') 'x' }
}
function Pair($folder, $name, $content) {
    New-Item -ItemType Directory -Force $folder | Out-Null
    Set-Content (Join-Path $folder "$name.zsav") $content -NoNewline
    '{"TicketSave":"' + $name + '"}' | Set-Content (Join-Path $folder "$name.json")
}

foreach ($p in 'a', 'b') { Invoke-Cli $p setup $repo $p (CoopOf $p) | Out-Null }

# --- campaign lock
Check 'take with no campaign is refused' ((Invoke-Cli a take) -ne 0 -and $last -match 'no campaign')
Export a 'save-1' -share
Check 'share' ((Invoke-Cli a sync) -eq 0 -and (Lock) -eq 'a' -and (RepoFile 'campaign/campaign.zsav') -match 'save-1')
Check 'take while a holds it is refused' ((Invoke-Cli b take) -ne 0 -and $last -match 'a holds')
Start-Sleep -Milliseconds 50; Export a 'save-2'
Invoke-Cli a sync | Out-Null
Check 'holder save is pushed' ((RepoFile 'campaign/campaign.zsav') -match 'save-2')
Invoke-Cli b sync | Out-Null
Check 'other player gets the latest save' ((Get-Content (Join-Path (CoopOf b) 'campaign\campaign.zsav') -Raw) -match 'save-2')
Check 'state.json: b sees a as holder' (((Get-Content (Join-Path (CoopOf b) 'campaign\state.json') -Raw | ConvertFrom-Json).Holder) -eq 'a')
Start-Sleep -Milliseconds 50; Export a 'save-3'
Check 'hand back sends the last save and frees' ((Invoke-Cli a handback) -eq 0 -and (Lock) -eq $null -and (RepoFile 'campaign/campaign.zsav') -match 'save-3')
Check 'b takes and gets save-3' ((Invoke-Cli b take) -eq 0 -and (Lock) -eq 'b' -and (Get-Content (Join-Path (CoopOf b) 'campaign\campaign.zsav') -Raw) -match 'save-3')
Start-Sleep -Milliseconds 50; Export b 'save-4'
Invoke-Cli b sync | Out-Null
Check 'a takes over and gets b''s save-4' ((Invoke-Cli a takeover) -eq 0 -and (Lock) -eq 'a' -and (Get-Content (Join-Path (CoopOf a) 'campaign\campaign.zsav') -Raw) -match 'save-4')
Check 'a''s export from before the take-over is not re-sent' ((RepoFile 'campaign/campaign.zsav') -match 'save-4')
Start-Sleep -Milliseconds 50; Export b 'save-5-stale'
Invoke-Cli b sync | Out-Null
Check 'b no longer holds: its save is not sent' ((RepoFile 'campaign/campaign.zsav') -match 'save-4')
Check 'break frees the lock' ((Invoke-Cli b break) -eq 0 -and (Lock) -eq $null)

# --- tickets and results
Pair (Join-Path (CoopOf a) 'outbox\tickets') 'coop_ticket_t1' 'ticket-1'
Invoke-Cli a sync | Out-Null
Check 'ticket pushed and moved to sent' ((RepoFile 'tickets/coop_ticket_t1.zsav') -match 'ticket-1' -and (Test-Path (Join-Path (CoopOf a) 'outbox\sent\coop_ticket_t1.zsav')))
Invoke-Cli b sync | Out-Null
Check 'b receives the ticket' (Test-Path (Join-Path (CoopOf b) 'inbox\tickets\coop_ticket_t1.zsav'))
# b plays it: the mod moves the ticket to inbox\done and writes the result to the outbox
$done = Join-Path (CoopOf b) 'inbox\done'; New-Item -ItemType Directory -Force $done | Out-Null
Move-Item (Join-Path (CoopOf b) 'inbox\tickets\coop_ticket_t1.*') $done
Pair (Join-Path (CoopOf b) 'outbox\results') 'result_t1' 'result-1'
Invoke-Cli b sync | Out-Null
Check 'played ticket leaves the repo, result arrives' ((RepoFile 'tickets/coop_ticket_t1.zsav') -eq '' -and (RepoFile 'results/result_t1.zsav') -match 'result-1')
Invoke-Cli a sync | Out-Null
Check 'a gets the result; the played ticket leaves a''s inbox' ((Test-Path (Join-Path (CoopOf a) 'inbox\results\result_t1.zsav')) -and -not (Test-Path (Join-Path (CoopOf a) 'inbox\tickets\coop_ticket_t1.zsav')))

# --- character pool: what the mod writes on SAVE / DELETE (Net\CoopPool), one file per soldier
function PoolSoldier($p, $id, $name) {
    $out = Join-Path (CoopOf $p) 'outbox\pool'
    New-Item -ItemType Directory -Force $out | Out-Null
    @{ Format = 1; Id = $id; Name = $name; Sex = 'Female'; CreatedBy = $p } | ConvertTo-Json | Set-Content (Join-Path $out "soldier_$id.json")
}
function PoolNames($p) {
    $folder = Join-Path (CoopOf $p) 'pool'
    if (-not (Test-Path $folder)) { return '' }
    (Get-ChildItem $folder -Filter 'soldier_*.json' | ForEach-Object { (Get-Content $_.FullName -Raw | ConvertFrom-Json).Name } | Sort-Object) -join ','
}
PoolSoldier a 's1' 'Ana'
Invoke-Cli a sync | Out-Null
Check 'pool soldier pushed, outbox emptied, mirrored locally' ((RepoFile 'pool/soldier_s1.json') -match 'Ana' -and -not (Test-Path (Join-Path (CoopOf a) 'outbox\pool\soldier_s1.json')) -and (PoolNames a) -eq 'Ana')
Invoke-Cli b sync | Out-Null
Check 'other player gets the pool' ((PoolNames b) -eq 'Ana')
# both edit at once: different soldiers both land; the same soldier keeps the last one sent
PoolSoldier a 's2' 'Bea'
PoolSoldier b 's3' 'Cat'
PoolSoldier b 's1' 'Ana Renamed'
Invoke-Cli a sync | Out-Null
Invoke-Cli b sync | Out-Null
Invoke-Cli a sync | Out-Null
Check 'edits by two players merge' ((PoolNames a) -eq 'Ana Renamed,Bea,Cat' -and (PoolNames b) -eq 'Ana Renamed,Bea,Cat')
$out = Join-Path (CoopOf b) 'outbox\pool'; Set-Content (Join-Path $out 'soldier_s2.delete') 'x'
Invoke-Cli b sync | Out-Null
Invoke-Cli a sync | Out-Null
Check 'a deletion leaves the repo and everyone''s pool' ((RepoFile 'pool/soldier_s2.json') -eq '' -and (PoolNames a) -eq 'Ana Renamed,Cat' -and -not (Test-Path (Join-Path $out 'soldier_s2.delete')))
'{"Format":1,"RecruitChance":100}' | Set-Content (Join-Path (CoopOf a) 'outbox\pool\pool.json')
Invoke-Cli a sync | Out-Null
Invoke-Cli b sync | Out-Null
Check 'pool settings are shared' ((Get-Content (Join-Path (CoopOf b) 'pool\pool.json') -Raw) -match '100')

# --- two players taking at once: one winner, three rounds
foreach ($round in 1..3) {
    $jobs = foreach ($p in 'a', 'b') {
        Start-Job -ArgumentList $cli, (Home $p) -ScriptBlock { param($cli, $home_) $env:TFTVCOOP_HOME = $home_; & $cli take | Out-Null; $LASTEXITCODE }
    }
    $codes = $jobs | Wait-Job | Receive-Job
    $jobs | Remove-Job
    $winners = @($codes | Where-Object { $_ -eq 0 }).Count
    Check "round ${round}: one winner of two takes ($(Lock))" ($winners -eq 1 -and (Lock) -ne $null)
    $env:TFTVCOOP_HOME = Home a; & $cli break | Out-Null
}

# --- a crash: a still holds the lock when the game starts again; the service hands it back after its first sync
Invoke-Cli a take | Out-Null
Start-Sleep -Milliseconds 50; Export a 'save-6-before-crash'
$env:TFTVCOOP_HOME = Home a
$run = Start-Process $cli -ArgumentList 'run', '--handback-if-held' -PassThru -WindowStyle Hidden
$freed = $false
foreach ($i in 1..60) { Start-Sleep -Milliseconds 500; if ((Lock) -eq $null) { $freed = $true; break } }
Stop-Process $run -Force
Check 'after a crash, next start sends the last save and hands back' ($freed -and (RepoFile 'campaign/campaign.zsav') -match 'save-6')

Remove-Item Env:TFTVCOOP_HOME -ErrorAction SilentlyContinue
if ($failed -eq 0) { Write-Host "`nAll passed." -ForegroundColor Green; Remove-Item -Recurse -Force $root } else { Write-Host "`n$failed failed; files left in $root" -ForegroundColor Red; exit 1 }


