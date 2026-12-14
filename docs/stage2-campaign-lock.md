# Stage 2: the campaign lock

One person at a time plays the shared campaign's geoscape: the **holder**. The lock and the campaign's latest save live in the campaign repo, next to tickets and results. Decisions: see CLAUDE.md, "Save lock and sync". Everything below runs inside the game (the mod): there is no separate launcher any more.

## Workflows

**Set up (once per player).** Main menu, **COOP SETTINGS**: your name and the campaign repo address (from the campaign owner). Your SSH key is made the first time the screen opens; **COPY KEY** and send it to the owner, who adds it to the repo as a deploy key with write access (see `coop-cli/README.md`). **TEST CONNECTION** says what's wrong, if anything; **SAVE** starts syncing. Settings live in `%LOCALAPPDATA%\TftvCoop` (`settings.json`, the key, `known_hosts`, the local copy of the repo); a `launcher.json` from the old launcher is taken over, so an existing player keeps their key and lock identity.

**Share a campaign (once).** Load the campaign in the game (or start a new one), make sure COOP SETTINGS is set up, and type `coop_share` in the console. The game saves (`coop_shared`) and sends it as the campaign; you hold it. Sharing again replaces the campaign (only while nobody else holds it).

**Play the campaign.** Start Phoenix Point with mods. **LOAD COOP GAME** syncs, then lists **COOP CAMPAIGN: <save> (<date>)** at the top. When it is free ("free, loading it takes it"), loading it takes the lock. When someone else holds it, it is listed with "held by <name> since <time>" and a padlock instead of the Load button. Until COOP SETTINGS is set up, LOAD COOP GAME is dimmed and opens COOP SETTINGS. While you hold the campaign, every save you make (manual, quick, auto) is sent to the repo.

**Hand back.** Happens by itself when you go back to the main menu, close the game, or load anything that isn't the campaign (another save, a coop mission): your last save (if you saved since taking it) is sent and the lock freed. Loading without saving changes nothing. Closing the game waits for the hand-back ("Handing the coop campaign back...", a few seconds, at most about 45) and then closes. If the game crashes or is killed, or the hand-back fails (no connection), it is done the next time the game starts (as soon as the main menu shows): every save was already sent, so only the lock waits, and anyone can take over meanwhile. **HAND BACK** in COOP SETTINGS (or `coop_handback`) does it by hand.

**Someone else holds it.** COOP SETTINGS shows who and since when. **TAKE OVER** (anyone; press twice) takes the lock with the holder's last sent save; their later saves stop being sent. **FREE LOCK** frees it without taking it. Console: `coop_takeover`, `coop_breaklock`.

**Battle players** are unaffected: tickets and results need no lock. Battle Reports wait in the repo for whoever holds the campaign next.

## What the game does

- Exports each save of the held campaign to `coop\outbox\campaign\campaign.zsav` + `.json` (`PhoenixSaveManager.SaveGame` patch). Not while playing a ticket, never `coop_ticket_*` saves, and only saves of the campaign's game (its `GameId`).
- Hands back when its player, holding the campaign, loads something else or returns to the main menu (`CoopCampaign.OnLoading`, `OnMainMenu`) or closes the game (`Application.wantsToQuit`, `CoopSync`); takes the lock when they load the free campaign from LOAD COOP GAME; cancels a pending hand-back when the holder loads the campaign again before it went through.
- LOAD COOP GAME: for the holder, copies `coop\campaign\campaign.zsav` (the repo's latest, kept by the sync) to `<save folder>\coop_campaign\campaign.zsav` and lists it. The game's save scan doesn't read subfolders, so the campaign never clashes with the player's own saves: the game keys saves by their inner name and deletes duplicate autosaves when it rescans, so a copy in the save folder itself could hide or delete one.
- Loading the campaign without holding it (an old local copy) shows a warning, and Battle Reports are not offered there.

## The sync

`TFTV/TFTVCoop/Net/` (no Unity; also compiled into `coop-cli`): `CoopSyncEngine` (one sync: tickets, results, campaign, lock), `CoopSyncService` (a background thread: every 45 s and on request; one sync at a time), `CoopGit` (runs git and ssh as hidden processes; key; connection test), `CoopNetSettings`. `CoopSync` starts the service on the main menu and handles closing the game; `CoopSettingsScreen` is COOP SETTINGS.

Repo: `campaign/campaign.zsav` + `campaign.json` (latest save: game ID, save name, in-game date, who saved it), `campaign/lock.json` (holder; no file = free). Each sync starts from the remote's latest commit; taking the lock is a commit whose push is refused if someone else pushed first, so two players taking at once get one winner.

- Sends the game's export only while this player holds the lock, only if it was saved during this hold (an export from before a hand-back must not overwrite what others played since), and only for the campaign's game.
- A hand-back asked for is retried with each sync until it goes through. At start the service hands back a lock this player still holds (left from a session that didn't hand back): its first sync learns who holds the campaign, the next hands back.
- Writes `coop\campaign\state.json` for the game: campaign, holder, `HolderIsMe`.

## Tested

`coop-cli/test-two-players.ps1` (two players on one local repo, the mod's own sync code on .NET Framework, the game's exports simulated), 20 checks, all passing 2026-12-14: take refused with no campaign and while held; share; saves reach the other player; save + hand back; take gets the latest; take over gets the other's latest (an old export is not re-sent); a player who lost the lock doesn't send; break; tickets out, played, result back, ticket withdrawn; two players taking at once, three rounds, one winner each; a crash (lock still held at start) handed back with the last save.

Not yet tested in the game (since moving into the mod): COOP SETTINGS, git and ssh run from the game (Mono), `coop_share`, the campaign entry in LOAD COOP GAME, exports on save, hand-back on load, on the main menu and on closing the game, the hand-back at the next start, the warning.

## Not built yet

- Version check (game build, TFTV build, mod list) before playing.
- Starting a **new game** while holding doesn't hand back until the game closes.
- Discord notifications.
