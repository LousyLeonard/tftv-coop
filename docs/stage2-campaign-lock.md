# Stage 2: the campaign lock

One person at a time plays the shared campaign's geoscape: the **holder**. The lock and the campaign's latest save live in the campaign repo, next to tickets and results. Decisions: see CLAUDE.md, "Save lock + launcher".

## Workflows

**Share a campaign (once).** Load the campaign in the game (or start a new one), make sure the launcher is running, and type `coop_share` in the console. The game saves (`coop_shared`) and the launcher uploads it as the campaign; you hold it. Sharing again replaces the campaign (only while nobody else holds it).

**Play the campaign.** In the launcher, **Play campaign**: it takes the lock (refused if someone holds it), fetches the latest save, and starts Phoenix Point through Steam (choose to play with mods). In the game, **LOAD COOP GAME** lists **COOP CAMPAIGN: <save> (<date>)** at the top; load it. When the campaign is free it is listed too ("free, loading it takes it"), so a player in the game can pick it up without the launcher window. When someone else holds it, it is listed with "held by <name> since <time>" and a padlock instead of the Load button. LOAD COOP GAME is greyed out while the launcher isn't running. While you hold the campaign, every save you make (manual, quick, auto) is sent to the repo.

**Hand back.** Happens by itself when you go back to the main menu, close the game, or load anything that isn't the campaign (another save, a coop mission). The launcher sends your last save (if you saved since taking it) and frees the lock. Loading without saving changes nothing. **Hand back** in the launcher does it by hand.

**Someone else holds it.** The launcher shows who and since when. **Take over** (anyone, after a warning) takes the lock with the holder's last sent save; their later saves stop being sent. The CLI also has `break` (free the lock without taking it).

**Battle players** are unaffected: tickets and results need no lock. Battle Reports wait in the repo for whoever holds the campaign next.

## What the game does

- Exports each save of the held campaign to `coop\outbox\campaign\campaign.zsav` + `.json` (`PhoenixSaveManager.SaveGame` patch). Not while playing a ticket, never `coop_ticket_*` saves, and only saves of the campaign's game (its `GameId`).
- Writes `coop\sync\handback` when its player, holding the campaign, loads something else or returns to the main menu; `coop\sync\take` when they load the free campaign from LOAD COOP GAME.
- LOAD COOP GAME: for the holder, copies `coop\campaign\campaign.zsav` (the repo's latest, kept by the launcher) to `<save folder>\coop_campaign\campaign.zsav` and lists it. The game's save scan doesn't read subfolders, so the campaign never clashes with the player's own saves: the game keys saves by their inner name and deletes duplicate autosaves when it rescans, so a copy in the save folder itself could hide or delete one.
- Loading the campaign without holding it (an old local copy) shows a warning, and Battle Reports are not offered there.

## What the launcher does

Repo: `campaign/campaign.zsav` + `campaign.json` (latest save: game ID, save name, in-game date, who saved it), `campaign/lock.json` (holder; no file = free). Each sync starts from the remote's latest commit; taking the lock is a commit whose push is refused if someone else pushed first, so two players pressing Play campaign at once get one winner.

- Sends the game's export only while this player holds the lock, only if it was saved during this hold (an export from before a hand-back must not overwrite what others played since), and only for the campaign's game.
- Hands back when the game asks, or when it sees the game close while holding (it watches `PhoenixPointWin64`), retrying until it goes through.
- Writes `coop\campaign\state.json` for the game: campaign, holder, `HolderIsMe`.

## Tested

Two launchers on one local repo (CLI, the game's exports simulated): take refused with no campaign and while held; share; saves reach the other player; save + hand back; take gets the latest; take over gets the other's latest (an old export is not re-sent: this was a bug, fixed); a player who lost the lock doesn't send; a save from another game isn't sent; break; two players taking at once, three rounds, one winner each. The window shows the campaign, holder and buttons.

Not yet tested in the game: `coop_share`, the campaign entry in LOAD COOP GAME, exports on save, hand-back on load and on closing the game, the warning.

## Not built yet

- Version check (game build, TFTV build, mod list) before playing.
- Starting a **new game** while holding doesn't hand back until the game closes.
- Discord notifications.
