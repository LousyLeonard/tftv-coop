# Stage 4: delegating a mission to another player

Built in `TFTV/TFTVCoop/CoopDelegation.cs`, on top of the Stage 1 export/import (`docs/stage1-mission-results.md`). Delegation must work for every mission type (CLAUDE.md, "Rule: every mission type"); the only approved exception is tutorial missions.

## How it works

Every mission type launches through `GeoLevelController.LaunchTacticalGame(mission, gameParams)`, after `GeoMission.Launch` has set the squad, threat level and launch-time TFTV state. When the host has armed delegation, the mod intercepts that call. It records the delegation in the campaign (`TFTVGSInstanceData.CoopDelegations`) and writes two saves:
- `coop_ticket_<id>`: what the other player loads;
- `coop_host_<id>`: the host's campaign with the mission delegated. It's written last, so the main menu's Continue picks it.

Neither save has a "mission to complete", so loading them never takes vanilla's no-result branch, which cancels raids and clears Behemoth missions.

Two routes:
- **Snapshot** (default): the ticket is the geoscape at launch. The host stays on the geoscape with no battle load. When the other player loads the ticket, the mod builds the battle with the game's own `GeoMission.PrepareTacticalGame` and launches it. That routine is where every mission type's battle setup lives, so one call covers all types. The map comes from the site's fixed seed; enemy and reinforcement rolls are made on the player's machine.
- **Battle**: the host's game enters the battle. Once the squad is on the map (after TFTV's deployment phase, if it's on), the mod saves the battle as the ticket and loads `coop_host_<id>`. The other player loads a normal battle save.

While a mission is delegated, on the host:
- it can't be launched again (`GeoMission.Launch` is refused, with a message);
- it can't be cancelled (`GeoMission.Cancel` is skipped);
- timed missions (haven defence, alien base assault: `GeoUpdateableMission`) stop their timers.

The ticket's battle exports its result with the ticket ID. `coop_import` matches the result to the delegation by that ID, applies it, and clears the delegation.

Checked and not a risk: vanilla's broken-event cleanup (`HackFixBrokenEncounters`), which spares only the mission-to-complete's story events, only edits a list it builds and throws away for current saves. So it can't remove a delegated story mission's events.

Console commands:
- `coop_delegate [battle]`: the next launch is delegated.
- `coop_delegate_cancel`: undo that.
- `coop_delegations`: list open delegations.
- `coop_undelegate <ticketId>`: take a mission back.

## Walkthrough: the host (player A)

1. Start Steam with "Play Phoenix Point with mods", on the group's tagged `coop` build. Load the campaign as usual.
2. Play the geoscape as normal: research, build, fly aircraft, and equip soldiers in the usual screens.
3. When a mission is ready to hand off, open the console (backtick) and type `coop_delegate`, or `coop_delegate battle` for the battle route.
4. Launch the mission as usual. Pick the site, the aircraft and the squad on the deployment screen, then press the launch button.
5. **Snapshot route:** the save curtain shows twice, the console says `delegated: ticket coop_ticket_<id> is ready`, and you're back on the geoscape. The mission stays on the map.
   **Battle route:** the battle loads. If TFTV's player-deployment option is on, you place the squad and press DEPLOY. The mod then saves the battle and loads your geoscape again, so that's two loading screens.
6. Send the ticket to the player: `%USERPROFILE%\AppData\LocalLow\Snapshot Games Inc\Phoenix Point\coop\tickets\<id>.zsav` (the `.json` next to it describes it). For now this is by hand; the launcher will do it.
7. Carry on playing. By agreement (CLAUDE.md, "Rule: players cooperate"), leave the delegated squad and aircraft alone until the result is in: the result sets those soldiers' health, items and XP to how the battle left them.
8. When the result comes back, put `result_<...>.zsav` and its `.json` in the `coop` folder and type `coop_import <file>` (or `coop_import latest`). The results screen shows as if you'd played it, and story missions fire their win or loss events.

What the host doesn't see: the battle itself (snapshot route), or anything after deployment (battle route).

## Walkthrough: the battle player (player B)

1. Copy the ticket `<id>.zsav` into your own save folder: `%USERPROFILE%\AppData\LocalLow\Snapshot Games Inc\Phoenix Point\Steam\<your SteamID64>\`. Do this before starting the game; the save list is read at startup.
2. Start the game with mods, on the same tagged build as the host. Load → pick `coop_ticket_<id>`.
3. **Snapshot route:** the host's geoscape appears for about a second, then the battle loads. **Battle route:** you go straight into the battle.
4. Deployment: on the snapshot route, TFTV's deployment phase (if on) is yours. On the battle route, the host already deployed.
5. Play the battle. Saving and loading mid-battle works as usual, and the battle-start statistics are kept in the save.
6. Win, lose or retreat, then press Return to Geoscape on the summary. The mod exports the result and the game goes to the main menu.
7. Send `coop\result_<...>.zsav` and its `.json` to the host.

What player B doesn't see or choose:
- the campaign's geoscape (except the brief flash on the snapshot route);
- which soldiers go, their equipment and loadout, or which aircraft;
- anything outside the battle: the results screen and story events happen in the host's game.

## Test: `coop_selftest delegate [battle|both] [siteId]`

Plays both roles on one machine with no input:
1. Sets up the scenario (Delirium and Osiris, as in the other self-tests) and saves a fork point.
2. **Vanilla reference V:** launches the mission normally, scripts the battle (limb, death, wound, win), returns.
3. For each route (snapshot by default; `battle` or `both`):
   - load the fork point, arm delegation, launch;
   - as player B, load the ticket and play the same scripted battle; the result carries the ticket ID;
   - as the host, load `coop_host_<id>` and import the result;
   - dump `I_<route>`.
4. The report compares V with each `I_<route>`, plus checks:
   - the host stayed on the geoscape;
   - the ticket was written;
   - the delegation was in the host's save;
   - the result carries the ticket;
   - the delegation was cleared after the import;
   - the scenario checks.

How to run:
- **Site mission:** load your usual save and type `coop_selftest delegate both`.
- **Story mission:** load save G (the launch autosave of The Dreamers Awaken). Type `coop_missions`, note the StoryNJ0 site ID, then type `coop_selftest delegate both <siteId>`. The mission keeps the squad it was launched with.

It takes roughly 5 battle loads for `both`. The report is in `coop\dumps\selftest_<stamp>_report.txt`.

## Test results

2026-12-14, `coop_selftest delegate` on the launch save of "The Dreamers Awaken" (`StoryNJ0_CustomMissionTypeDef`, site 38), Delirium and Osiris scenario:
- snapshot and battle routes: the host's campaign after the import is identical to the vanilla playthrough, all checks passed;
- scavenging site 178: same result.

Fixed along the way: the snapshot ticket was saved before `GeoMission.Launch` finished (mission counts and the Osiris skill-point refund were missing); the ticket copy looked for the save file in the wrong place (save paths are relative to the Steam save folder); TFTV's food tooltip threw while a geoscape was being unloaded (null guard in `TFTVCapturePandoransGeoscape`).

## Not built yet / to investigate

Needed before real play:
- **Recovery while away** (low priority): delegated soldiers are healthy at launch, so the game recovering them on the host changes little; the result then sets their health to how the battle left them, and they recover from there. The difference from vanilla is only that recovery starts when the result is applied, not when the battle ended.
- **A Delegate button** on the deployment screen instead of the console command, with the route as an option.
- **Launcher and mission board (Stage 2):** list tickets, claim with a lock, copy the ticket into B's save folder, start the game, upload the result, and have the host's mod import it on arrival (a popup: "Mission X completed by B. Apply?").
- **Raids, base defence, haven defence, ambush and the other types in the self-test.** The code path is the same for all of them, but the test needs those missions on the map, which takes gameplay. Investigate the game's debug commands for spawning missions, so the self-test can create each type itself.

Smoother experience:
- **Hide the geoscape flash** on the snapshot route: keep the loading curtain down from load until the battle starts.
- **Prune saves:** `coop_ticket_*` and `coop_host_*` saves pile up in the host's list (a long list slows the load screen).
- **A taken-back mission:** if the host runs `coop_undelegate` and B's result still arrives, the import currently falls back to matching by mission type. It should refuse instead.
- **Host plays the ticket after all:** loading `coop_ticket_<id>` on the host's machine plays it (snapshot) and returns to the menu; then load `coop_host_<id>` and import. Works today, but deserves a one-step command.

Player B's loadout: settled. The squad and its equipment are fixed at launch: `PrepareTacticalGame` builds each soldier's deployment data (`GeoCharacter.GenerateActorDeployData`) from the campaign at that moment, and both ticket routes carry that moment. The host picks the squad and loadout, as part of launching.
