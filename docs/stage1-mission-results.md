# Stage 1: can a battle played elsewhere be applied to the host's campaign?

Read from the decompiled `Assembly-CSharp.dll` (game build on D:, ILSpy 11.2) and TFTV `coop-0.1`. Prototype not built yet.

**Short answer: probably yes.** The game already applies a battle result to a geoscape that was loaded from saved bytes, and it has a code path that calls `Complete()` with no battle at all. The open risk is TFTV state that travels from the battle to the geoscape outside `TacMissionResult`.

## How vanilla gets from the battle back to the geoscape

1. `GeoMission.Launch(squad)` stores the squad in the private, serialised `_squad`, then `PrepareTacticalGame` builds the tactical level from the squad's `GenerateActorDeployData()`.
2. Before the tactical level loads, the geoscape is saved to bytes (`PhoenixSaveManager._currentGeoscapeSection`). That snapshot includes `GeoLevelInstanceData.MissionToComplete`. A tactical `.zsav` carries this snapshot, which is why a geoscape and a tactical section live in one file.
3. When the battle ends, `TacticalLevelController` builds a `TacMissionResult`, wrapped in a `TacticalGameResult`.
4. `PhoenixGame.ProcessTacticalGameResult` → `PhoenixSaveManager.LoadCurrentGeoscape(result)` reloads the snapshot from step 2, with `LastTacticalGameResult` set.
5. On geoscape start, `GeoLevelController` runs in this order: mod `ProcessGeoscapeInstanceData` (decomp line ~628) → `PhoenixStatisticsManager.SetStatistics(result.Statistics)` → autosave (which calls TFTV `RecordGeoscapeInstanceData`) → `_missionToComplete.Complete(result)` (~703) → mod `OnGeoscapeStart` (~757). TFTV's `OnGeoscapeStart` therefore runs **after** `Complete`.

So the game itself already does "load a geoscape from bytes, then apply a result to it". For parallel missions, the host's current geoscape takes the place of the snapshot from launch time.

There's a second proof: `GeoLevelController.LaunchTacticalGame` with `TacticalBattleSimulator` enabled calls `mission.Complete(simulatedResult)` straight away. No tactical level is ever loaded.

## What `Complete(result)` does

`Complete` → `ApplyMissionResults(result, _squad)` → `GenerateTacticalReward` → `OnMissionCompleted` → `AfterMissionCompleted`.

- `ApplyTacticalMissionResult`: for each `TacActorUnitResult`, looks up the unit by `GeoTacUnitId` in the geoscape and calls `ApllyTacticalResult`. That overwrites health, willpower, corruption, level progression, equipment, inventory, statuses and body-part health with absolute values. Stamina cost is worked out at apply time from `EndedAtTurn`. Also adds faction skill points, alien evolution, and marks dead squad members.
- `ManageGear`: recovers loot on a win, including items on the ground, dead soldiers' armour and turrets. **Uses `squad.Units`: a null squad throws.**
- `KillDeadUnits`, `CaptureLiveAlien`.
- `GenerateTacticalReward` / `ApplyOutcomes`: mission outcome defs (diplomacy, resources, destroying or clearing the site), reloads, and faction requests.

## What the host's mod has to supply

| Need | Detail |
|---|---|
| The squad | `_squad` is only set by `Launch`, which also starts the battle. The host's delegated mission was never launched, so set `_squad` with `AccessTools` to a `GeoSquad` holding the same `GeoCharacter`s. |
| Same unit IDs | Results are matched by `GeoTacUnitId`. The host forks from the same pre-launch save, so the IDs match as long as those soldiers aren't dismissed or swapped. |
| Squad frozen | `ApllyTacticalResult` writes absolute gear and health. Anything the host changes on those soldiers before the result arrives is lost, which is another reason to lock them. |
| Mission and site still alive | `ApplyOutcomes` uses `Site` and `MissionDef.Outcomes`. The site must not expire or be destroyed while the mission is handed off. |

## Moving the result as a file

- `TacticalGameResult`, `TacMissionResult`, `FactionResult`, `UnitResult` and `TacActorUnitResult` are all `[SerializeType]`, so the game's own serialiser handles them, including Def references.
- `SerializationComponent.WriteSavegame(metaData, IEnumerable<object> objects, ext, success)` writes objects in `.zsav` format, and `ReadStreamLevelData(stream, ext, result)` reads them back. No custom format is needed.
- A good export point is a Prefix on `PhoenixGame.ProcessTacticalGameResult(TacticalGameResult)`. TFTV doesn't patch it.

## TFTV on this path

- `GeoMission_ApplyMissionResults_patch` (`TFTV/TFTVHarmonyGeoscape.cs:167`): its Prefix and Postfix run inside `Complete`, so they also fire for imported results. They cover merc item recovery, Delirium perk removal, the aircraft-rework ambush, affinity recovery and affinity inheritance.
- TFTV patches `add_OnMissionPreApplyResult` and `add_OnMissionCompleted` (`TFTVBaseDefenseGeoscape.cs:3521-3560`) for base defence. Base defence can't be handed off anyway.
- TFTV also carries some state from the battle to the geoscape in static fields, outside the result. The next section lists it.

## TFTV state that reaches the geoscape outside the result

Some TFTV state reaches the geoscape after a battle by surviving in memory, not inside `TacMissionResult`. On the host it won't be there, so the export has to carry it. Mapped by a full read of TFTV (`coop-0.1`); the key claims were checked against the code.

**How the state survives.** On return, `ProcessGeoscapeInstanceData` restores most statics from the launch-time snapshot and `ClearInternalVariablesOnStateChangeAndLoad` resets others, so most tactical changes are discarded. State still gets through in three ways:
- **Guarded restores.** `RevenantPoints` (`== 0` check) and `RevenantCaptured` (`!` check) in `TFTVGeoscape.cs:371-379`.
- **Never cleared on return.** `revenantID` and `revenantSpawned` are reset only by a real `LoadGame` (`RevenantDataToClearOnLoadOnly`).
- **Shared collections, apparently by accident.** `TFTVGSInstanceData` field initialisers point at the live static collections (`TFTVGeoscape.cs:30,34,41`). The save data is JSON, read with Newtonsoft defaults, which fill an existing collection rather than replacing it. The snapshot is therefore merged into the live tactical dictionaries, and that object is assigned back to the static. This applies to `charactersWithDisabledBodyParts`, `DeadSoldiersDelirium` and `ProjectOsirisStats`. One side effect is that the behemoth lists grow on every return; TFTV caps them at 1000. Not yet confirmed with a log line.

**Must export (player side), then apply on the host:**

| State | Set in the battle by | Used on the geoscape by | Effect | When |
|---|---|---|---|---|
| `TFTVRevenant.DeadSoldiersDelirium` | `AddtoListOfDeadSoldiers` (`TFTVRevenant.cs:1904`), from the `ActorDied` postfix | revenant spawn checks, `OnGeoscapeStart` bump, Project Osiris, ODI roll | which dead soldiers can return as Revenants | always; export only this battle's dead and merge |
| `TFTVRevenantResearch.ProjectOsirisStats` | `RecordStatsOfDeadSoldier` (`TFTVRevenant.cs:2589`) | `ActorKilledInGeoscape` postfix **inside `Complete`**; `RunProjectOsiris` | Osiris cloning, deferred death SP refund | only if Project Osiris is researched; must be set **before** `Complete` |
| `TFTVStamina.charactersWithDisabledBodyParts` | `TFTVStamina.cs:96-103` (if the stamina-penalty option is on) | `CheckBrokenLimbs` in `OnGeoscapeStart` | broken limbs → body part and stamina set to 0 | if `StaminaPenaltyFromInjury` is on |
| `TFTVRevenant.revenantID` | `TryToSpawnRevenant` (`TFTVRevenant.cs:1659`) | `OnGeoscapeStart` Delirium bump; captured-revenant name | revenant Delirium escalation | only if a revenant was in this battle (check the revenant tags in the alien unit results; the static can be stale from an earlier mission) |
| `TFTVRevenant.revenantSpawned` | `RevenantKilled` (`:1921`), `CheckRevenantCapturedOrKilled` (`:2775`) | `UpdateRevenantTimer` (autosave + `OnGeoscapeStart`) | revenant cooldown; event variable `Revenant_Spotted` | if a revenant was killed or captured |
| `TFTVRevenantResearch.RevenantPoints` | `RevenantKilled` (`:1930-1942`), capture (`:2781-2789`) | `CheckRevenantResearchRequirements` in `OnGeoscapeStart` | `RevenantsDestroyed` progress toward Project Osiris | same |
| `TFTVRevenantResearch.RevenantCaptured` | `CheckRevenantCapturedOrKilled` (`:2778`) | same | unlocks live-Revenant research | same |

**Mission-specific, set at launch, not in the battle.** The host never launched, so it lacks these. Rebuild them, or export them:
- `AircraftReworkTacticalModules._captureDronesPresent`: set at `GeoMission.Launch`; the `ManageGear` patch reads it inside `Complete` to recover loot from no-recover missions. Only with aircraft rework and a salvage-drone module.
- `TFTVInfestation.HavenPopulation` / `OriginalOwner`: set at launch of an infested-haven mission; used during `Complete` to restore a cleansed haven. Only for those missions.

**No export needed:** captures (recomputed from geoscape state; the player's choice is in the result), Delirium perk removal, affinity inheritance (but autosave or reconcile before `Complete`), post-mission affinity recovery, aircraft ambush loss, merc gear, Ancients/Hoplites, base defence. Things TFTV writes into the result also travel by themselves: revenant tags, capture marks, crate moves, extra contribution points, unit stats and statuses.

**Settings that change how results apply, so both PCs must match:** `TFTVConfig.TacticalDifficulty` (swaps difficulty during `ApplyTacticalMissionResult`) and the aircraft-rework mode file. The launcher's manifest check should cover both.

**Vanilla state outside `TacMissionResult`:** `TacticalGameResult.ContextHelpData` (hints seen) is minor. `SetStatistics(result.Statistics)` must run **before** `Complete`, because TFTV's `ActorKilledInGeoscape` and `RunProjectOsiris` read `CurrentGameStats`.

**Open questions:**
- Whether TFTV's dead-soldier rename in `CurrentGameStats.DeadSoldiers` (`TFTVRevenant.cs:1866-1880`) is part of `result.Statistics`.
- Confirm the collection-merge behaviour with one log line after `ProcessGeoscapeInstanceData`.
- Only the return-path readers and the named features were traced, not every static in TFTV.

## Smaller risks

- Results land late: health is frozen at battle end, so soldiers miss the healing time that passed on the host meanwhile. A small, mostly favourable gap.
- `PhoenixStatisticsManager.SetStatistics(result.Statistics)` runs in the vanilla return path but not inside `Complete`. Campaign stats would miss the battle unless the import calls it too.
- The vanilla path autosaves before `Complete`. The import should do the same.
- `GeoMission.GlobalTime`, threat level and `OnMissionActivated` are set during `Launch`. Check whether outcomes or TFTV read them.

## Handing off every mission type: fork from the launch autosave

The first prototype forks from a save made **before** launch, which only works for missions that sit on a site permanently. Story missions (`GeoCustomMission`, created by the event choice that launches them) and temporary missions (sabotage and theft) don't exist yet at that point.

The game already makes a better fork point. `GeoLevelController.LaunchTacticalGameCrt` (~1442) sets `_missionToComplete = mission`, **autosaves the geoscape**, and only then loads the battle. That autosave is taken after `GeoMission.Launch`, so the mission is on its site with:
- `_squad` set;
- for story missions, `WinTriggerEventID`, `LoseTriggerEventID` and `KeepEncounterID` set from the event outcome;
- threat level and `GlobalTime` set;
- TFTV's launch-time values (capture drones, infested-haven population) recorded;
- `GeoLevelInstanceData.MissionToComplete` pointing at it.

Loading that autosave without a result takes vanilla's "no result" branch (~716). It keeps the mission on its site, **cancels temporary missions**, and clears `_missionToComplete`. "Temporary" is `GeoMission.IsTemporaryMission`, true for exactly four types, all raids the player starts on a faction haven: `GeoSabotageZoneMission`, `GeoStealAircraftMission`, `GeoStealResearchMission` and `GeoStealResourcesFromHavenMission`. With Festering Skies on, the same branch also removes Behemoth missions. Site missions and story missions (the two kinds tested so far) are not affected. This is what happens when you load the autosave after a crash mid-battle.

**Proposed host flow:**
1. The host launches mission A normally, whatever its type: story event choice, temporary mission, ordinary site mission. The game autosaves; the mod copies that autosave aside as the fork point and writes a ticket: result `MissionId` ↔ site ID, mission type and squad unit IDs.
2. In the battle, the host saves on turn 1. That tactical save goes to player A.
3. The host loads the fork point. The mod marks A as handed off: site timers frozen, aircraft and squad locked, relaunch blocked. For temporary missions it skips the cancel in the no-result branch.
4. The host carries on and hands off mission B the same way.
5. When A's result arrives, the import matches it by `MissionId` from the ticket and calls `Complete(result)` on the mission object, which already has its squad. Story missions then fire their own win or loss events (`GeoCustomMission`, lines 40-73).

**What this changes:**
- Story and temporary missions work, and the mission matching is exact.
- `_squad` doesn't need rebuilding, and TFTV's launch-time state comes for free.
- Still to check:
  - The broken-event fixer (~1028) only spares the story events of the mission in `MissionToComplete`. After the host saves again, a handed-off story mission's pending `_MISS` event could be removed, so it may need a patch.
  - Mission expiry and haven-defence timers must be frozen.
  - Forced missions (ambush, base defence) are possible in principle but leave the host's campaign in an odd state. Leave them for later.

### First successful import (2026-12-12)

- Battle: "The Dreamers Awaken" (`StoryNJ0_CustomMissionTypeDef`), played and exported on 2026-12-11 (Won, turn 4).
- Fork point: the game's launch autosave from a **separate** later launch of the same mission. The host quit to the menu as soon as the battle loaded, then loaded the autosave. The mission was on site 38. In the hand-made pre-launch save G it didn't exist.
- `coop_import <file>` matched it, ran TFTV's `ApplyMissionResults` patch and the affinity recovery, and fired the story's own `PROG_NJ0_WIN` event. The results screen showed. No exceptions in `TFTV.log`.
- Still to compare in detail against the vanilla outcome (save V): XP, injuries, loot, resources.

**Comparison (2026-12-12):** vanilla return (V) against import (I) of the same Dreamers Awaken battle, using the dumps below. All 128 lines match except one: Sophia Brown's stamina, **0/40 in V and 36/40 in I**. In the battle her head was disabled (`TFTV.log`: "Sophia Brown has a disabled Head"). On the vanilla path, TFTV's broken-limb state (`TFTVStamina.charactersWithDisabledBodyParts`) survives to the geoscape and `CheckBrokenLimbs` in `OnGeoscapeStart` sets her stamina to 0. The import doesn't carry that state, so she keeps 40 minus the normal mission cost. This is the gap the "Must export" table predicted. XP, levels, skill points, health, items, storage, resources, research, diplomacy, missions, event variables and statistics are identical.

### Automated self-test: `coop_selftest [basic|delirium|osiris|all] [parallel] [siteId [siteId2]]`

`TFTV/TFTVCoop/CoopSelfTest.cs` runs the whole comparison with no player input:
1. Saves a fork point (`coop_fork_<stamp>`).
2. Launches a site mission (the first scavenging site, or the given site ID) with the default squad from an aircraft with soldiers aboard, the same way the game's own debug launch does.
3. Two seconds into the battle, through the game's own damage code (so TFTV's patches see it): breaks a limb on the first soldier, kills the second, does 20 damage to the third. Then `win`.
4. After the normal return to the geoscape: dumps V, loads the fork point, runs `coop_import` on the exported result, dumps I.
5. Writes `coop\dumps\selftest_<stamp>_report.txt` with the scripted steps and every line where V and I differ.

Scenarios: `coop_selftest [basic|delirium|osiris|all] [siteId]`, default `all`. Each is set up by code before the fork point, so no campaign progress is needed:
- `delirium`: the soldier who dies and the wounded one get Delirium 3. Checks that the death lands in `DeadSoldiersDelirium` (the revenant candidate list).
- `osiris`: completes `PX_Project_Osiris_Research` (the research only, no rewards) and turns on TFTV's Osiris flag. Checks that the dead soldier lands in `ProjectOsirisStats` and that TFTV defers their skill-point refund.

The report has `check (...)` lines for these in battle, after the vanilla return and after the import, so an identical diff can't come from a scenario silently not happening. The test also presses Return to Geoscape on the battle summary itself.

The Osiris cloning offer is not tested separately: TFTV decides it from `ProjectOsirisStats` and the dead-soldier list, which the dump compares, and the import runs the same `RunProjectOsiris` call a vanilla return makes. The stats are saved with the campaign, so a missed call would only delay the offer to the next load.

The setup changes the campaign in memory and in the fork save. Your own saves are untouched, but the game's autosaves during the run will include it.

`coop_selftest_reset` clears a stuck run. It only works for missions that exist on their site before launch, because the fork point is a save made before launch.

The export now also carries TFTV's broken limbs (`charactersWithDisabledBodyParts`, applied after `Complete` with `TFTVStamina.CheckBrokenLimbs`) and dead soldiers' Delirium (`DeadSoldiersDelirium`, merged before `Complete`), Project Osiris stats of the dead (`ProjectOsirisStats`) and the squad's `SlugOGStrength` (both merged before `Complete`, since TFTV's death refund reads them). After `Complete` the import also runs `CheckRevenantResearchRequirements` and `RunProjectOsiris`, as `OnGeoscapeStart` does on a vanilla return.

### Change-based statistics merge (`CoopStatsMerge.cs`)

A result carries the whole campaign statistics block (`TacMissionResult.Statistics`, a `PhoenixStatistics`), and vanilla's return replaces the campaign's block with it (`PhoenixStatisticsManager.SetStatistics`). That block was copied at launch, so with two delegated missions the second import would wipe the first, and any statistics the host gained since the launch would be lost.

Everything else a result applies is either the squad's own (health, items, XP, TFTV per-soldier state) or added on top (skill points, evolution, rewards), so statistics are the one shared value that needed merging. The import now keeps the host's block and takes from the battle:
- **The squad's entries**, which replace the host's: `SoldierStats` for each squad member (moved from living to dead if they died), death details of squad ground vehicles, `GameWon`.
- **The change in shared counters**, added to the host's: shots fired, explosives fired, healings used, and kills per faction and enemy class. The change is the value at the end minus the value at the start of the battle. The start values are captured when the battle starts and kept in TFTV's tactical save data (`TFTVTacInstanceData.CoopStatsBase`), so a battle that is saved and resumed still has them. They travel in the sidecar as `StatsBase`.
- **Launch bookkeeping**, only when the mission wasn't launched in this campaign (an import into a save from before the launch): `OnStartMission`, which counts the mission.

The list of what a battle changes comes from `PhoenixStatisticsManager`'s tactical handlers (`OnActorKilled`, `ActivateAbility`, `ActorWounded`, `OnGameOver`).

The state dump's statistics section now lists every soldier's statistics, mission counts, the numeric geoscape counters, faction kills and ground vehicles.

### Parallel self-test: `coop_selftest parallel [siteId siteId2]`

Splits the soldiers on one aircraft into two squads (at least 4 soldiers) for two missions, and builds:
- **V**: the fork point, battle 1, then battle 2, played one after the other (the vanilla reference);
- **R2**: battle 2 played again from the fork point, as a second player would;
- **I12**: the fork point, import R1, import R2;
- **I21**: the fork point, import R2, import R1.

The report compares V with I12 and with I21, and runs the scenario checks plus "dead in campaign statistics" on every dump. Battles are scripted as before (limb, death, wound per squad), so battle 2 plays out the same whether it starts from the fork point or after battle 1. Three battles in all; it takes a few minutes.

Not covered: health recovery while a delegated squad is away. Absolute health in a result is correct as long as the host doesn't let the squad recover while it's away, which is the plan for the delegated-mission freeze.

### Comparing two campaigns with a state dump

`TFTV/TFTVCoop/CoopStateDump.cs` writes the campaign state to `...\Phoenix Point\coop\dumps\<name>.txt`, sorted so that two dumps can be diffed. It includes:
- geoscape time, skill points, resources and alien evolution;
- every Phoenix character: level, XP, skill points, health, stamina, stats, abilities, armour, equipment, inventory and tags;
- faction storage, completed research, diplomacy, sites with missions;
- event-system variables, campaign statistics, and the TFTV revenant, Osiris and broken-limb state.

It runs automatically after every `GeoMission.Complete` (`after_<mission>_<time>.txt`) and on demand with `coop_dump [name]`. The automatic dump is taken before TFTV's `OnGeoscapeStart` work on the vanilla path, so for a like-for-like comparison take manual dumps once both campaigns are back on the geoscape.

Compare, for example in PowerShell: `Compare-Object (Get-Content V.txt) (Get-Content I.txt)`, or with VS Code's diff view (`code --diff V.txt I.txt`).

## Prototype (built, not yet tested in game)

Code: `TFTV/TFTVCoop/CoopMissionTransfer.cs`, plus one line in `TFTVTactical.OnTacticalEnd` to note the mission type.

- **Export** happens automatically after every non-tutorial battle. A Postfix on `PhoenixGame.ProcessTacticalGameResult` writes the `TacticalGameResult` with the game's own serialiser, plus a JSON sidecar, to `%USERPROFILE%\AppData\LocalLow\Snapshot Games Inc\Phoenix Point\coop\result_<utc time>_<mission type>.zsav`. If the export fails, the error is logged and the game carries on.
- **Import** is the console command `coop_import [file|latest] [siteId]`, run on the geoscape. It matches the mission by type, or by site ID if given. It rebuilds the squad from the unit IDs in the result and refuses to import if any of them aren't in the campaign. It then follows vanilla's order: `SetStatistics`, autosave, `Complete`, results screen. Imported files get `.imported` appended to their names. `coop_list` shows the waiting files.
- Console: press the backtick key. If it doesn't open, first type `↑ ↓ ← → S N A P S H O T`, the game's unlock sequence.
- The TFTV state from the "Must export" table isn't handled yet, so use a mission with no revenant.
- **Story missions can't be imported yet.** A `GeoCustomMission` only exists after its event choice is made. `GeoFactionReward` (~line 234) calls `site.CreateCustomMission(def)` and sets `WinTriggerEventID` / `LoseTriggerEventID` / `KeepEncounterID` from the event outcome, and launch follows straight after. A save from before that point has no mission to complete. Seen in testing with `StoryNJ0_CustomMissionTypeDef` ("The Dreamers Awaken"). To support them later, export the site ID and trigger IDs and recreate the mission on the host, or hand off only after the host has made the event choice. Temporary missions (`IsTemporaryMission`: sabotage and theft missions) have the same problem.

### Test

1. On the geoscape, pick a plain mission: not story, ambush, base defence or infested haven. Send a squad and **save just before launching** (save "G").
2. Launch and play the mission to the end. In `TestMod\TFTV.log`, check for the `[Coop] exported ...` line. On the results screen and after it, note the XP and levels, injuries, deaths, loot, resources, diplomacy and what happens to the site. Save "V".
3. Load G. Open the console and run `coop_list`, then `coop_import`. The mission-results screen should appear. Save "I".
4. Compare I with V. They should match apart from random rolls. Check `TFTV.log` and `Player.log` for exceptions.

## Prototype plan

1. **Export** (player side): Prefix on `PhoenixGame.ProcessTacticalGameResult` writes `TacticalGameResult` with the game serialiser to `<save folder>\coop\result_<missionId>.zsav`, plus a JSON sidecar with the mission ID, site ID, squad unit IDs, `EndedAtTurn` and outcome.
   The sidecar also carries the TFTV state from the "Must export" table and the two launch-time values.
2. **Import** (host side, debug-console or keybind trigger first), copying the vanilla order: read the result; find the `GeoMission` by site and mission ID; set `_squad` from the sidecar's unit IDs; restore the TFTV launch-time values; merge `DeadSoldiersDelirium`, `ProjectOsirisStats` and `charactersWithDisabledBodyParts`, and set the revenant fields; call `PhoenixStatisticsManager.SetStatistics`; autosave; call `Complete(result)`; run the `OnGeoscapeStart` pieces that consume the imported state (`CheckBrokenLimbs`, the revenant Delirium bump, `UpdateRevenantTimer`, `CheckRevenantResearchRequirements`, `RunProjectOsiris`); show the mission-results screen with `View.ResetViewState(new UIStateInitial.Params { LastMission, CompletedMissionResult })`.
3. **Test**: from a pre-launch geoscape save G, launch mission M and play it to the end (export happens). Reload G, import, and compare the outcome with the vanilla result of M: XP and levels, injuries, deaths, loot, resources, diplomacy, site state, alien evolution, and TFTV extras (Delirium, affinities).
4. First test with a mission that has no revenant and no infested haven, then add the revenant and Osiris cases.
