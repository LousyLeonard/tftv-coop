# TFTV Coop

A shared Phoenix Point campaign for a group of friends, built on the [Terror from the Void](https://github.com/Voland163/TFTV) (TFTV) mod. Phoenix Point is single-player; this mod lets several people take turns on one campaign and play its battles for each other.

## What it does

- **One shared campaign.** The campaign lives in a private GitHub repo the group shares. One person at a time plays the geoscape (the *holder*). Anyone can take the campaign when it's free; every save the holder makes is sent to the repo, and the campaign is handed back when they leave it (main menu, another save, or closing the game).
- **Hand battles to other players.** On a mission's deployment screen the holder presses **DELEGATE** instead of launching. The mission goes to the repo as a *ticket*, and the holder carries on with the geoscape. Any player can pick the ticket up from **LOAD COOP GAME** and play the battle.
- **Battle Reports.** When a delegated battle ends, its result goes back through the repo. The next time the holder is on the geoscape, a **Battle Report** pops up: debrief it and the result is applied as if the holder had played it (soldiers' XP, injuries, loot, story events).
- **A shared character pool.** Design soldiers in the game's own 3D soldier editor; they're shared with the whole group and join the shared campaign as recruits.
- **Armour looks and free colours.** Dress any soldier in any armour model in the game while the armour they wear keeps giving the stats, and give hair, eyes and armour any colour from a palette.
- **Everything happens in the game.** It syncs with the repo by itself (every 45 seconds, and at once when something happens); nothing else to run.

Everyone in the campaign must run the **same release** of this mod.

## Before you install

- Phoenix Point (Steam) with **all DLC** (TFTV needs them).
- **Turn off Steam Cloud for Phoenix Point**, or it can overwrite the campaign saves the mod puts in place: Steam library > right-click Phoenix Point > Properties > General > untick "Keep game saves in the Steam Cloud".
- **Only one TFTV at a time.** If you're subscribed to TFTV on the Steam Workshop, unsubscribe; if you have another TFTV in the game's `Mods` folder, delete it. They share an ID and clash.

## Install

1. Download `tftv-coop-<version>.zip` from the latest [release](../../releases/latest).
2. Open the game folder: Steam library > right-click Phoenix Point > Manage > Browse local files. Open its `Mods` folder (create it if missing).
3. Extract the zip there, so you get `Mods\TFTV\TFTV.dll` (and `Assets`, `mingit`, `meta.json` next to it).
4. Start Phoenix Point from Steam and choose **Play Phoenix Point with mods**. In the main menu, **MODS**: enable **TFTV**, then restart the game when asked.

**Updating:** delete the `Mods\TFTV` folder, then extract the new zip the same way. `COOP-BUILD.txt` in that folder says which release you have.

## Set up (once)

1. Main menu > **COOP SETTINGS**.
2. Enter **your name** and the **campaign repo** address the campaign owner gave you (like `git@github.com:owner/our-campaign.git`).
3. Press **COPY KEY** and send the key to the campaign owner. It's a public key: safe to share.
4. Once the owner has added it, press **TEST CONNECTION**: it should say "Connected". Then **SAVE**.

Your settings and key are in `%LOCALAPPDATA%\TftvCoop`.

## Playing

- **Play the campaign:** main menu > **LOAD COOP GAME** > **COOP CAMPAIGN**. If it's free, loading it makes you the holder. If someone else holds it, it shows who and since when, with a padlock.
- **While you hold it:** play as normal and save as usual; each save is sent. The **SYNC** button (left of Bases) shows when it last synced; press it to sync now.
- **Delegate a battle:** send the squad, pick soldiers and equipment on the deployment screen, then press **DELEGATE**. Leave that squad and aircraft alone until its Battle Report is in.
- **Play someone's battle:** main menu > **LOAD COOP GAME** lists waiting tickets by aircraft and mission. Load one and play it; when it ends you're back at the main menu and the result is on its way.
- **Battle Reports:** they wait until someone holds the campaign. Debrief now, or later from the **REPORTS** button.
- **Stop playing:** go to the main menu or close the game; the campaign is handed back with your last save. If the game crashes, it's handed back the next time you start it.
- **Someone left the campaign held:** COOP SETTINGS > **TAKE OVER** (press twice) gives you the campaign as of their last save.

## Character pool

![The character pool in the soldier editor: options, soldier, armour looks and the pool list](docs/images/character-pool-editor.webp)

Soldiers the group designs, like XCOM's character pool. They're kept in the campaign repo, so everyone sees and edits the same pool.

- **Open it:** on any geoscape (the shared campaign or a game of your own), press **CHARACTER POOL** beside SYNC, or type `coop_pool` in the console. It opens the game's soldier editor on a stand-in soldier, who never joins your squad.
- **Edit:** the screen has four columns: the options, the soldier, their armour looks, and the pool list on the right. Click a soldier in the list (or use the arrows by their name) to edit them. Every option is available, whatever the story has unlocked. Changes save by themselves and are sent to the repo shortly after.
- **NEW** adds a random soldier; rename them by clicking their name at the top. **COPY** duplicates the soldier you're on as "Name (1)". **DELETE** (press twice) removes them for everyone; recruits already made from them stay.
- **RECRUIT AS** (top of the options on the left) sets who they can join: anyone, a faction (Phoenix, New Jericho, Anu, Synedrion), or one class of that faction. The model wears that class's gear in that faction's colours.
- **In the campaign:** every new human recruit (your base's, havens', rewards) is a pool soldier when one fits their sex, faction and class and isn't already serving (a soldier is drawn again 30 days later only if nobody of that name serves). With no fit, the game's own recruit. Only the shared campaign recruits from the pool; your own games don't.
- **What the pool sets:** name and looks (head, hair, colours, voice; armour colours and pattern, or the faction's if left open; armour looks and free colours). The recruit's class, stats, abilities and gear come from the game as usual.
- **Another campaign:** copy the repo's `pool` folder into the other campaign's repo to give it the same pool.

## Armour looks and colours

![A soldier in the editor with an Anu priest helmet, berserker torso and legs as looks](docs/images/armour-looks-soldier.webp)

In the soldier editor (CUSTOMIZE on a soldier, or the character pool), for any human soldier:

- **HELMET LOOK, TORSO LOOK, LEGS LOOK** (right of the soldier): show any armour model in the game on that part, from every faction, enemies and aliens included, skins too. The armour the soldier actually wears still gives the stats and is still earned through research and manufacturing as usual; **AS WORN** shows the worn armour. Hold Shift on the arrows to step 10 at a time.
- **Colours:** click the swatch on HAIR COLOR, EYE COLOR, PRIMARY COLOR or SECONDARY COLOR for a palette: pick any colour, or one of the game's presets underneath.
- **Where they show:** the soldier editor and other screens with the rotating soldier, and in battle (the soldier and their portrait in the squad bar). They're saved with the campaign and go with the soldier into delegated battles. Personnel and recruit portrait pictures still show the worn armour and preset colours.
- **Mixing armour lines:** pieces come from different armours, so some combinations leave gaps (a short torso over long legs) or overlap, and some enemy or alien pieces look odd on a soldier. A helmet look decides what it covers: an open one shows the face, a closed one hides it. A piece that fails to draw is dropped for the session and the worn armour shows instead.
- **Pool soldiers:** set looks and colours in the character pool too; a recruit drawn from that soldier joins with them.

## For the campaign owner

1. Create an empty **private** repo on GitHub (default settings).
2. Add each player's key: repo Settings > Deploy keys > Add deploy key, paste it, tick **Allow write access**. A deploy key opens only this repo, needs no GitHub account, and can be removed per player.
3. Start (or load) the campaign in the game, then open the console (`~`) and type `coop_share`. You now hold it; hand it back by going to the main menu.

## More

- How it works: [docs/stage2-campaign-lock.md](docs/stage2-campaign-lock.md) (campaign and lock), [docs/stage4-delegation.md](docs/stage4-delegation.md) (delegated battles).
- Soldier looks: what Phoenix Point lets you customise, how it compares with XCOM 2, and what could be added: [docs/customisation.md](docs/customisation.md).
- Making a release: [docs/releasing.md](docs/releasing.md).
- The original TFTV readme: [README.txt](README.txt).
