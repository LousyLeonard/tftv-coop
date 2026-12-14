# coop-cli

The game syncs with the campaign repo by itself (COOP SETTINGS on the main menu; see `docs/stage2-campaign-lock.md`). `coop-cli` runs the same sync code (`TFTV/TFTVCoop/Net`, compiled for .NET Framework 4.7.2 like the mod) from the command line, to test it and to play a second player on one PC.

Build: `dotnet build coop-cli\CoopCli` → `coop-cli\CoopCli\bin\Debug\net472\coop-cli.exe`.

Commands: `setup <repo-url> [player-name] [coop-folder]`, `key`, `newkey`, `test`, `sync`, `take`, `handback`, `takeover`, `break`, `run [--handback-if-held]`, `status`. From PowerShell add `| Out-Host` so it waits.

`TFTVCOOP_HOME` picks the player's folder (default `%LOCALAPPDATA%\TftvCoop`, the game's). Don't run it on the same folder as a running game: both would sync the same files.

## The campaign repo

The owner creates an empty private repo (SHA-1, the default) and adds each player's public key as a deploy key with write access: repo Settings > Deploy keys, tick "Allow write access", or `gh repo deploy-key add key.pub --allow-write --title <player>`. A deploy key opens only that repo, needs no GitHub account, and can be removed per player. Keys have no passphrase (`%LOCALAPPDATA%\TftvCoop\id_ed25519`).

## What a sync does

1. Fetch the repo's latest commit (shallow, so history size doesn't matter).
2. Add complete pairs from `coop\outbox\tickets` and `coop\outbox\results` (a pair is complete once its `.json` exists; the mod writes the data file first).
3. Remove from the repo whatever this player finished: the names in `coop\inbox\done` (played tickets, applied results).
4. The campaign: the action asked for (take, take over, hand back, break) and, for the holder, the latest export in `coop\outbox\campaign`.
5. Commit and push. A rejected push (someone pushed first) starts again from their commit, up to 4 times; files have unique names, so this never conflicts.
6. Move pushed files to `coop\outbox\sent`; copy new repo tickets to `coop\inbox\tickets` (this player's own too, so a host can play a ticket after all and one PC can test the whole loop; the game marks them "(yours)") and new results to `coop\inbox\results`; take back inbox files that left the repo; copy the campaign save to `coop\campaign` and write `state.json`.

Repo layout: `tickets\coop_ticket_<id>.zsav/.json`, `results\result_<...>.zsav/.json`, `campaign\campaign.zsav/.json`, `campaign\lock.json`.

## Git and SSH

Git is `mingit\cmd\git.exe` from the mod's folder if present (MinGit, the portable Git for Windows build; to bundle in releases), otherwise `git` from PATH. SSH uses Windows' own OpenSSH client with only the player's key (`-i <key> -o IdentitiesOnly=yes`), accepts a host's key the first time and pins it in `%LOCALAPPDATA%\TftvCoop\known_hosts`. Commits carry the player name and a placeholder email.

## Tests

`powershell -ExecutionPolicy Bypass -File coop-cli\test-two-players.ps1`: two players on a local bare repo, the game's files simulated. Covers the lock (share, take, refusals, hand back, take over, stale saves, break, simultaneous takes), tickets and results, and the hand-back at start after a crash.

## A second player on one PC, with the game

```
git init --bare C:\temp\campaign.git
$env:TFTVCOOP_HOME="C:\temp\b"; .\coop-cli.exe setup C:\temp\campaign.git b C:\temp\b\coop | Out-Host
```

In the game, COOP SETTINGS: repo `C:\temp\campaign.git` (a local path needs no key). `coop-cli run` (with `TFTVCOOP_HOME=C:\temp\b`) then acts as player b: for example `take` while the game is on the main menu shows the campaign locked in LOAD COOP GAME. The game alone already delivers its own tickets back to itself, so DELEGATE, LOAD COOP GAME, play and the Battle Report all go through the repo with one player.
