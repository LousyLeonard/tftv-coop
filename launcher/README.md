# tftv-coop launcher

Syncs delegation tickets and battle results between players through a private git repo (the campaign repo). The game never touches the network: the mod writes to `coop\outbox`, reads `coop\inbox`, and talks to the launcher through `coop\sync` (`coop` = `%USERPROFILE%\AppData\LocalLow\Snapshot Games Inc\Phoenix Point\coop`).

It also holds the campaign lock and moves the campaign save: see `docs/stage2-campaign-lock.md`. Not built yet: version checks.

## Running it

Built to `launcher\TftvCoopLauncher\bin\Debug\net10.0-windows\tftv-coop-launcher.exe` (needs the .NET 10 Desktop Runtime until releases bundle it). Double-click it, or start it with the game, and leave it running.

**First run** opens the setup window:
- **Your name**: shown to the others in the repo history.
- **Campaign repo**: the address the campaign owner gives out, e.g. `git@github.com:owner/our-campaign.git`. The owner creates an empty private repo for the campaign.
- **Your public key**: created on first run (`%LOCALAPPDATA%\TftvCoop\id_ed25519`, no passphrase). **Copy** it and send it to the owner, who adds it to the repo as a deploy key with write access (repo Settings > Deploy keys, tick "Allow write access", or `gh repo deploy-key add key.pub --allow-write --title Lawrence`). A deploy key opens only that repo, needs no GitHub account, and can be removed per player.
- **Test connection** checks the repo can be read and written, and says what is wrong if not (key not added yet, added read-only, address wrong, no connection).

**The main window** shows when it last synced, **Sync now**, **Settings** (change name or repo; a new repo is cloned fresh), the missions waiting for you and the battle reports waiting for the campaign holder, and a log. Closing it keeps it running next to the clock; a notification appears when a mission or report arrives. Quit from the tray icon's right-click menu.

It syncs every 45 seconds (`SyncIntervalSeconds` in launcher.json), and at once when the game asks (SYNC button, `coop_sync`, opening LOAD COOP GAME) or on **Sync now**.

### Command line

The same exe takes commands, for tests and scripts (from PowerShell add `| Out-Host` so it waits): `setup <repo-url> [player-name]`, `key`, `newkey`, `test`, `sync` (once), `run` (keep syncing in the console), `status`, and for the campaign `take`, `handback`, `takeover`, `break`.

## What a sync does

1. Fetch the repo's latest commit (shallow, so history size doesn't matter).
2. Add complete pairs from `coop\outbox\tickets` and `coop\outbox\results` (a pair is complete once its `.json` exists; the mod writes the data file first).
3. Remove from the repo whatever this player finished: the names in `coop\inbox\done` (played tickets, applied results).
4. Commit and push. A rejected push (someone pushed first) starts again from their commit, up to 4 times; files have unique names, so this never conflicts.
5. Move pushed files to `coop\outbox\sent`; copy new repo tickets to `coop\inbox\tickets` (this player's own too, so a host can play a ticket after all and one PC can test the whole loop; the game marks them "(yours)", the window "(delegated by you)") and new results to `coop\inbox\results`; take back inbox files that left the repo (someone else played or applied them).
6. Write `coop\sync\status.json`. While running, the launcher also writes a heartbeat there every 5 seconds; the mod shows LAUNCHER OFF after 20 seconds without one.

Repo layout: `tickets\coop_ticket_<id>.zsav/.json`, `results\result_<...>.zsav/.json`.

## Git and SSH

The launcher runs `mingit\cmd\git.exe` from its own folder if present (MinGit, the portable Git for Windows build, to bundle in releases), otherwise `git` from PATH. SSH uses Windows' own OpenSSH client with only the player's key (`-i <key> -o IdentitiesOnly=yes`), accepts a host's key the first time and pins it in `%LOCALAPPDATA%\TftvCoop\known_hosts`. Commits carry the player name and a placeholder email.

## Testing on one PC

`TFTVCOOP_HOME` overrides `%LOCALAPPDATA%\TftvCoop`, so one PC can run two players. A local bare repo stands in for GitHub:

```
git init --bare C:\temp\campaign.git
$env:TFTVCOOP_HOME="C:\temp\host"; .\tftv-coop-launcher.exe setup C:\temp\campaign.git host | Out-Host
$env:TFTVCOOP_HOME="C:\temp\b";    .\tftv-coop-launcher.exe setup C:\temp\campaign.git b | Out-Host
```

One launcher is enough: it delivers your own tickets back to you, so DELEGATE, SYNC, LOAD COOP GAME, play, and the Battle Report all go through the repo. A second launcher (its own `TFTVCOOP_HOME`, one window each) acts as another player, for testing what a second player sees.
