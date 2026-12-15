# tftv-coop

Hotseat / async shared campaign for Phoenix Point running the Terror from the Void (TFTV) overhaul. This repo is Lawrence's fork of TFTV (upstream: github.com/Voland163/TFTV; fork: github.com/LousyLeonard/tftv-coop).

## Goal

One shared campaign. A host runs the geoscape; tactical missions are handed to different players. Target capabilities, in build order:

1. **Shared save + save lock + sync** so only one person holds the campaign at a time and the save moves automatically.
2. **Exportable character pool** so players can design soldiers and have them appear as recruits.
3. **Parallel missions** ("fork and rebase"): several delegated battles played at once, results merged back into the host's campaign.

## Environment

- Windows, Visual Studio 2026 Community (.NET desktop development + ASP.NET and web development workloads).
- Mod code: C#, .NET Framework 4.7.2, Harmony patches (old-style csproj, `TFTV/TFTV.csproj`).
- Sync, campaign lock and their settings screen: in the mod (`TFTV/TFTVCoop/Net`, `CoopSync`, `CoopSettingsScreen`); git and ssh run as hidden processes. No separate launcher (removed 2026-12-14). `coop-cli/` is a .NET Framework 4.7.2 test tool that compiles the same `Net` code (second player on one PC; `coop-cli/test-two-players.ps1`).
- Game: Phoenix Point Complete Edition on Steam, Steam library on `D:\SteamLibrary`. TFTV requires all DLC.
- `TFTV/TFTV.csproj` references only the installed game: `$(GameDir)` (default `D:\SteamLibrary\steamapps\common\Phoenix Point`; override with `/p:GameDir=` or a `GameDir` environment variable), its `PhoenixPointWin64_Data\Managed` and the game's own `ModSDK\0Harmony.dll`. The repo's `ModSDK/` (upstream's outdated copy of game DLLs) was removed 2026-12-14: no game DLLs in this public repo.
- Releases: built locally with `tools/make-release.ps1 [-Publish]` (Release build, also installed to TestMod, zipped with MinGit, tagged `coop-<date>`, GitHub release marked Latest); no CI. Players install the zip into `<game>\Mods\TFTV` (README.md). See docs/releasing.md.
- Build flow: `TFTV.csproj` outputs to `Dist/`, and its post-build step copies `Dist/*` to `%USERPROFILE%\AppData\LocalLow\Snapshot Games Inc\Phoenix Point\Steam\WorkshopTool\TestMod`, which the game loads as a local mod (launch Steam with "Play Phoenix Point with mods", enable it in the Mods menu).
- Branches: `coop` is the working branch, based on upstream tag `v.1.1.4.7` (latest public TFTV release, Hotfix 2 for Patch 26). `master` mirrors upstream master, which carries unreleased internal-beta builds (1.1.4.8+); never commit coop work to it. Only one remote: `origin` = the fork (the `upstream` remote was removed 2026-12-14 so nothing can be pushed or released there by accident; `gh repo set-default` is the fork). When upstream publishes a new release, fetch its tag by URL and merge it into `coop`: `git fetch https://github.com/Voland163/TFTV.git tag <tag>` then `git merge <tag>`.
- All players must run the same build of `coop`; tag each build the group plays.
- Never have two copies of TFTV active at once (Workshop subscription, `<game>\Mods\TFTV`, TestMod): they share mod ID `phoenixrising.tftv`.
- Reading game code: ILSpy on `Assembly-CSharp.dll`.
- Finding what TFTV already patches: `python3 -I tools/code_outline.py . TFTV --grep "<regex>"` (lists Harmony patches, defs, values, loc keys with path:line). Run it before adding any patch.
- Upstream code conventions are in `.github/copilot-instructions.md` (Copilot-only file; follow its "Code Style" section here too: one combined Harmony patch per target method, don't Harmony-patch TFTV's own code, persist tactical mission state via `TFTVTacInstanceData`). Its feature notes (Affinities, Incidents, Marketplace, etc.) are upstream TFTV work, not this project.

## Game facts

- Single-player only; no official or modded multiplayer.
- Geoscape runs in real time with pause. Each squad rides its own aircraft; several can travel at once. Geoscape time stops during a tactical battle; one battle at a time per save.
- Saves: `.zsav`, in `%USERPROFILE%\AppData\LocalLow\Snapshot Games Inc\Phoenix Point\Steam\<SteamID64>\`. Geoscape and tactical data live in one file, written in sections (`GeoLevelSavegame`, `TacLevelSavegame`).
- Steam Cloud syncs that whole folder (Auto-Cloud, 150 MiB quota). It must be disabled per player or it can overwrite saves the mod places.
- The save folder is named per Steam ID, so one shared folder cannot be junctioned for everyone; the mod copies the campaign file into each player's own folder (a `coop_campaign` subfolder).
- Mods can store per-save data via `RecordGeoscapeInstanceData` / `ProcessGeoscapeInstanceData` (TFTV uses this).

## Relevant game types (from Assembly-CSharp metadata; method bodies not yet read)

Mission results:
- `TacMissionResult`: MissionId, FactionResults (FactionDef, State, UnitResults, SkillPoints, ObjectiveResults), BodypartDamageStatistics, GameplayEventsStatistics, EndedAtTurn, Statistics.
- Unit results keyed by geoscape unit ID (`FactionResult.GetUnitByGeoUnitId`).
- `GeoMission`: `ApplyMissionResults(result, squad)` (protected; TFTV already has one combined Postfix on it in `TFTV/TFTVHarmonyGeoscape.cs` (`GeoMission_ApplyMissionResults_patch`) — extend that rather than adding a second patch), `ApplyTacticalMissionResult(result, squad)`, public `Complete(TacMissionResult)`, `Launch(squad)`, `Cancel()`, events `OnMissionPreApplyResult`, `OnMissionCompleted`.

Soldier identity / customisation:
- `CharacterIdentity`: Name, Sex, VoiceProfileTag, CountryTag, FaceTag, RaceTag, HairTag, FacialHairTag, HairColorTag, EyeColorTag, PrimaryColorTag, SecondaryColorTag, PatternTag, FancyTag.
- `CustomSoldierDbDef`: `Soldiers` (List<CharacterIdentity>), WeightMultiplier, `GenerateRandomSoldierIdentity` — a built-in pool of predefined soldiers fed into recruit generation (`RandomIdentityOptions.UseCustomSoldiers`). Likely the backer-soldier feature.
- In-game customisation UI (`UIModuleSoldierCustomization`, `UIModuleUnitCustomization`): sex, race/skin, face, hair, facial hair, hair colour, eye colour, voice, armour primary/secondary colour, pattern, helmet toggle. No character pool screen, no import/export, no bios.
- TFTV supports custom portraits (`Assets/Textures/Portraits`, see readme there).

## Design

### Rule: every mission type
Anything built for delegating missions (hand-off, import, freeze, merge, tests) must work for every mission type the game has, story missions especially, not a convenient subset. A design that only covers some types needs Lawrence's explicit approval before it is built, and each approved exception is listed here with its reason. When a type looks hard, find a way to make it work, or explain the problem and ask; don't quietly leave it out.

Mission types (`GeoMission` subclasses): scavenging, ambush, ancient site, story (`GeoCustomMission`), infestation cleanse, Phoenix base infestation, Phoenix base defence, haven defence, alien base, alien base assault, sabotage, steal aircraft, steal research, steal resources. All launch through `GeoLevelController.LaunchTacticalGameCrt`.

Approved exceptions:
- **Tutorial missions** (mission type name contains "Tutorial") must not be delegated: the host plays them. Approved 2026-12-12. TFTV disables saving in them and the result export already skips them.

### Rule: players cooperate
Everyone in the campaign works together. Don't build guards against a player misusing the system (locking a delegated squad or aircraft, blocking the host from cancelling, redeploying or re-equipping): coordination is the players' job. Build protection only against things the game does by itself, such as timers expiring or the game cancelling a mission on load.

### Save lock and sync
- **Lock store**: the campaign repo (the one tickets and results already sync through). Pushing the lock commit is the lock: a rejected push means someone else took it first.
- **Decided workflow** (2026-12-14):
  - **Anyone takes the campaign when it is free**; no turn order.
  - **Handed back when the holder exits the campaign**: closes the game, returns to the main menu or loads something else (another save, a coop mission). The campaign's latest save is uploaded and the lock freed. After a crash, the hand-back happens at the next start (decided 2026-12-14: no watchdog process).
  - While held, each save of the campaign is pushed, so the latest state is always in the repo.
  - **No automatic takeover.** A manual Take over / Break lock is available to everyone (players cooperate), and gets the last pushed save.
  - Battle Reports wait in the repo until a holder loads the campaign.
  - Discord notifications: later.
  - **Reloading an older save is accepted as is**: the holder's latest save becomes the campaign. A reload to before a Battle Report was applied loses that result (it has left the repo), and the mission must be replayed; a ticket made after the reload point is orphaned (its result is refused). Lawrence accepted this 2026-12-14; no protection needed for now.
- **Which saves are the campaign**: every save carries `PPSavegameMetaData.GameId` (`PPGameId`: a GUID made when the campaign starts, `PhoenixSaveManager` line ~269), kept by every later save of that game. Delegation tickets are saves of the same game too, so the campaign's saves are those with its GameId whose name does not start with `coop_ticket_`.
- **All in the game** (decided 2026-12-14, replacing the .NET 10 launcher): setup (name, repo, SSH key, connection test) in COOP SETTINGS on the main menu; taking the campaign = loading it from LOAD COOP GAME; Take over / Free lock in COOP SETTINGS. Git: a MinGit in the mod's `mingit` folder if present, else git on PATH. Later: verify game build + TFTV version + mod list against a pinned manifest.
- Prune old local saves (large save lists slow the load screen).

### Character pool (built 2026-12-15, not yet tested in the game)
- 3D editing (`CoopPoolWorkshop`): CHARACTER POOL beside the geoscape's SYNC button (or `coop_pool`) opens the game's own soldier editor on one stand-in (made with `CreateCharacterFromDescriptor`, in no container, removed with `DestroyTacUnit` when the editor's `ExitState` runs), with a panel on the right: the pool list (click loads that soldier onto the stand-in via `Identity.CopyFrom` + `RefreshSelectedCharacter`), NEW, COPY (adds " (1)"), DELETE; changes save automatically (once the soldier stays unchanged ~0.75 s; a clashing name gets a number) and are sent 20 s later or on leaving the soldier/editor; the name bar's arrows step through the pool (`UIModuleActorCycle.NextSoldier`/`PrevSoldier` prefixes). Choices left open (Random / Faction's) stay open unless changed. Lawrence would prefer it reachable from the main menu (load a geoscape behind the scenes, open the editor, return to the menu): a later step on top of this.
- The pool is edited only in the game's soldier editor (a main-menu CHARACTER POOL screen was built and removed 2026-12-15 at Lawrence's request). `CoopCharacterPool.Slots` remains as the list of appearance choices (used by Randomize).
- Stored in the campaign repo's `pool/`: one `soldier_<id>.json` per soldier (appearance by Def name, so it is portable) and `pool.json` (`RecruitChance`, default 100%: with no free pool soldier the game's own recruit). A soldier can be kept for one faction (`Faction`: Phoenix / NewJericho / Anu / Synedrion, null = any) and, within it, one class (`Class`: a ClassTagDef name, null = any); recruits are drawn only for a matching faction and class. Classes = the faction's StartingUnits + UnitTemplateResearchRewardDef templates of its research (every class, not story-gated). The editor keeps one stand-in per class template (`TemplateFor`) so the model wears that class's gear in the faction's colours; switching re-Inits the ActorCycleModule on the new stand-in. Phoenix templates carry little armour, so Phoenix stand-ins are shown in PX_<class>_Helmet/Torso/Legs + the class weapon (preview only). One RECRUIT AS row (anyone, then each faction with "any class" and each class) at the top of the editor's left-hand options: a copy of its HEAD row with the UIModuleCustomizationSection removed, arrows wired to the pool (`SideRows`). Race is part of HEAD in the game's editor (faces of each race in turn). Edits go through `coop\outbox\pool` and the normal sync (`Net/CoopPool`); `coop\pool` mirrors the repo. Copying `pool/` into another campaign's repo gives that campaign the same pool.
- Recruits (`CoopCharacterPool`), only in the shared campaign (`SaveManager.CurrentGameId` = the synced GameId; the player's own games keep the game's recruits): the game's `CustomSoldierDbDef` only lends name + sex, so the pool hooks `FactionCharacterGenerator.RandomizeIdentity(unit, sex)` and `GeoUnitDescriptor.GetIdentity` (unnamed units) and sets the whole identity. Only human recruits of Phoenix / NJ / Anu / Synedrion. Drawn soldiers are kept in the save (`TFTVGSInstanceData.CoopPoolDrawn`); redrawn after 30 days only if nobody of that name serves.
- The main menu row (one line along the bottom) wraps onto two rows in the same order: LOAD COOP GAME and COOP SETTINGS follow LOAD GAME; the second half (Mods to Quit Game) drops underneath (`CoopMenuRows`).

### Custom heads and hair (investigated 2026-12-15, nothing built)
Lawrence wants meaningful new looks (new models), not more colours. XCOM / XCOM-mod assets can't be used unless their author licenses them and they aren't derived from Firaxis or other games' models.
- Game: Unity 2019.4.31f1; art loads through Addressables (`StreamingAssets/aa`, `catalog.json`, ~90 bundles).
- Option to model: a tag (`HairTagDef`, `FaceTagDef` + `RaceTagDef`) listed in `HumanCustomizationDef`; a skin-data def maps tag -> prefab: `HumanoidHairSkinDataDef.Variants[]` (HairTag -> `HumanBodyPartVariant`), `HumanoidHeadSkinDataDef.Variants[]` (Race -> Faces[] -> variant). A variant holds `AssetReferenceGameObject` MaleNormal / MaleDisabled / FemaleNormal / FemaleDisabled.
- Lookup is the virtual `AddonSkinDataBase.GetVisuals(tags)` (called from `Addon` ~line 999/1024): a Harmony postfix can return a prefab loaded from our own AssetBundle for our own tag, bypassing Addressables. (Alternative: load an extra Addressables catalog and add real VariantBinds.)
- Rigging: `SkinsToRig` re-parents each prefab bone onto the soldier rig bone of the same name (`Addon.GetEquivalentBones`), so a model must use PP's bone names (copy them from an extracted PP hair/head prefab).
- Colours: hair/eye/armour colour = `MaterialPropertyBlock.SetColor(tag.ShaderParamName, colour)` on the renderers (`HighlightControllerComponent`), so a model must use PP's shader: give it an existing PP hair/head material's shader at load time and swap only textures.
- Helmets: hair and heads are weak addons; a helmet (strong addon, `HideWeakVisuals`) hides them, so hair can't clip through helmets.
- Hair is the easy case (one mesh, no face). Heads are harder: per race, eyes (eye colour), facial-hair fit, possibly face bones.
- Human slots (from game data): Head, Hair, FacialHair, HeadAttachment, Torso, LeftArm/RightArm, LeftHand/RightHand, MechArm, Legs, LeftLeg/RightLeg, LegsAttachment, BackPack, Holster, GunPoint, ShieldPoint. HeadAttachment / LegsAttachment / BackPack / MechArm hold gear with stats, not cosmetics; no cosmetic accessory slot exists.
- Under armour: a uniform (`UniformBodyPartSkinDataDef`, picked by `UniformTagDef`: PhoenixPoint / NewJericho / Anu / Synedrion / Neutral) shows where no armour covers. Armour pieces are items (helmet, torso with arms, legs) with their own models; skins (Gold, Headhunter, RisingSun...) are separate items.
- Ideas raised: a cosmetic prop (glasses, cigar, bandana) parented to the head bone, hidden with the helmet (rigid mesh, no rigging); per-soldier armour look (show another armour model of the same slot, e.g. a skin variant, over the worn item: a GetVisuals override, no new art).

### Armour looks and free colours (built 2026-12-15)
- `ArmourLooks`: per soldier, a helmet / torso / legs look from every armour model in the game (any faction, enemies, aliens); the worn armour keeps its stats. Each worn part shows the look's part for the same slot via a prefix on every `AddonSkinDataBase.GetVisuals`; a worn part the look has no part for shows nothing and hides nothing; what a piece hides (head, hair) follows the look's `HideWeakVisuals` (patches on `IsHiddenByDirectStrongAddon`, `ShouldBeHiddenByParents`, `HideVisualsUsingHidePolicy`). The uniform stays hidden under looks (gaps preferred to poke-through, Lawrence 2026-12-15). Whose model: battle actor (`GeoUnitId`), battle squad-bar portrait builder, geoscape squad bay (ActorCycle `_charBuilder` / `_displayedCharacter`); the portrait capture model isn't wired (shows the worn armour). A look change rebuilds the whole squad bay model (the legs item is what the rest hangs from). Errors while attaching a look drop it for the session.
- `CoopColours`: hair / eye / primary / secondary can be any colour; the colour rows have no arrows or preset number, their swatch opens a popup palette (with the presets). Applied in `HighlightControllerComponent.CustomizeColor`.
- Both live in one string per soldier (`Head=ItemDef;Torso=..;Legs=..;HairColor=#RRGGBB;..`): `TFTVGSInstanceData.CoopArmourLooks`, `TFTVTacInstanceData.CoopArmourLooks`, `PoolSoldier.Looks` (given to the recruit when they join Phoenix, `GeoFaction.OnCharacterAdded`).
- Editor (`ArmourLooksEditor`): HELMET / TORSO / LEGS LOOK rows (copies of ARMOR PATTERN) right of the soldier; in the pool editor four columns: options, soldier (squad bay `SceneRoot` moved mid-screen, kept in LateUpdate), looks, pool. Diagnostics: `[Coop] armour looks:` lines in TFTV.log (parts of chosen and worn pieces, swaps, model tree).

### Parallel missions ("fork and rebase")
1. Host launches mission A, saves at battle start; that save goes to player A.
2. Host reloads the pre-launch geoscape; the mod marks A as delegated (timer and site frozen, aircraft + squad locked).
3. Host continues and delegates mission B the same way.
4. Each player's mod exports the `TacMissionResult` to a file when the battle ends.
5. Host's mod imports each result and runs the game's completion path (`Complete` / `ApplyMissionResults`) on the matching mission.

Risks: delegated site must be frozen; results land late (keep gaps short); results carry absolute health/stamina; `Complete()` may need state that only exists after a real launch; `TacMissionResult` references Defs, so serialisation must reuse the game's serializer or map to a custom format; forced missions (ambushes, base defence) can't be delegated.

## Next steps

1. Install Phoenix Point (Steam, D: library), run once unmodded, disable Steam Cloud for it.
2. Build the solution (post-build copies it into TestMod).
3. Launch with mods, enable TFTV, start a campaign to confirm the build loads.
4. Read `GeoMission.Complete` / `ApplyMissionResults` and `CustomSoldierDbDef` bodies in ILSpy.
5. Prototype: mod that exports `TacMissionResult` at battle end and imports it into a second copy of the save via `Complete()`; verify XP, injuries and rewards.
