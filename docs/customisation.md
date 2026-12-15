# Soldier looks

What Phoenix Point lets players customise, how that compares with XCOM 2, and what this mod could add. Researched 2026-12-15 from the game's code (Assembly-CSharp) and data files; nothing here is built yet except the character pool.

## What the game's soldier editor offers

Body type (sex), head (race and face together), hair, facial hair, hair colour, eye colour, voice, armour primary and secondary colour, armour pattern, and a hide-helmet toggle that only applies inside the editor. TFTV adds custom portraits.

The coop mod adds the shared character pool (see the README): RECRUIT AS (faction and class) for each pool soldier, and the pool itself.

## Compared with XCOM 2 (War of the Chosen)

| Option | XCOM 2 | Phoenix Point |
|---|---|---|
| Name | first, last, nickname | one name |
| Sex, face, hair, facial hair, hair and eye colour, voice | yes | yes |
| Race / skin tone | yes | inside HEAD |
| Personality (idle poses) | yes | no |
| Nationality / flag | yes | stored on every soldier (`CountryTag`), not shown in the editor |
| Biography | yes | no |
| Helmets, face props (glasses, masks, cigars) | yes | no (hide helmet in the editor only) |
| Cosmetic armour pieces | yes, from the armour tier worn | no: the armour model is the item |
| Armour colours and pattern | yes | yes |
| Weapon colour and pattern | yes | no |
| Tattoos, scars, face paint | yes | no |
| Character pool | main menu; pool only / random / mix; VIP and Dark VIP use; export and import | ours: in the soldier editor, faction and class targeting, shared automatically through the campaign repo |

**XCOM 2's armour looks:** the armour item sets the stats and which cosmetic pieces are allowed (torso, arms, legs, helmet). Each armour tier adds its own pieces, and the look chosen is remembered per armour type. Mixing any piece with any armour needs mods ("unrestricted customisation").

**Mods for Phoenix Point:** none found that add faces, hair or props. There are skin unlocks (armour and weapon skins as items) and class or trait mods.

## How the game draws a soldier

- **Slots** (from game data): Head, Hair, FacialHair, HeadAttachment, Torso, LeftArm, RightArm, LeftHand, RightHand, MechArm, Legs, LeftLeg, RightLeg, LegsAttachment, BackPack, Holster, GunPoint, ShieldPoint. HeadAttachment, LegsAttachment, BackPack and MechArm hold gear with stats. There is no cosmetic accessory slot.
- **Armour** is items: a helmet, a torso (with the arms as sub-parts) and legs, each with its own model. Skins (Gold, Headhunter, Rising Sun...) are separate items.
- **Under the armour** a uniform shows where nothing covers: Phoenix, New Jericho, Anu, Synedrion or neutral (`UniformTagDef`).
- **From option to model:** every item and body part has a skin-data def; the game asks it for a model with `AddonSkinDataBase.GetVisuals(tags)`. Hair: hair tag -> model. Head: race -> face -> model. Each entry has male, female and injured variants (`HumanBodyPartVariant`, Addressables references).
- **Rigging:** a model's bones are moved onto the soldier's bones of the same name (`Addon.GetEquivalentBones`).
- **Colours** are shader parameters set on the model's renderers (`CustomizationColorTagDef.ShaderParamName`), so a model must use the game's shaders.
- **Helmets** are "strong" parts that hide "weak" ones (hair, head) on their slot (`AddonDef.HideWeakVisuals`).
- **Loading:** the game is Unity 2019.4.31f1; art comes from Addressables bundles (`StreamingAssets/aa`). Any def's art can be loaded on demand with an `AssetsReferencesLoader`.

## Ideas, most useful first

1. **Armour looks** (below): choose any armour model in the game as a soldier's look, independent of the armour that gives their stats. No new art.
2. **Head props** (glasses, goggles, cigar, bandana): a rigid model on the head bone, hidden with the helmet. Needs new art, but simple art (no rigging).
3. **New hair, then heads:** a hook on `GetVisuals` can return a model from the mod's own asset bundle for a new tag. Needs art built in Unity 2019.4.31f1 with the game's bone names and shaders. XCOM 2 assets and XCOM 2 mods can't be reused unless their author licenses them and they aren't derived from Firaxis or other games' models.
4. **Choose the uniform** per soldier (only visible where no armour covers).
5. Nationality, biography, nickname: data the game already has or can carry; little art.

## Armour looks

First version built 2026-12-15 (`TFTV/TFTVCoop/ArmourLooks.cs`, `ArmourLooksEditor.cs`), not yet tested in the game. Every armour model is offered, enemy and alien ones included; a look that throws while being drawn is dropped for the session and logged (`[Coop] armour looks:` in TFTV.log). The plan it was built from follows.

**Goal (first step):** for each armour slot (helmet, torso, legs) a soldier can have a *look*: any armour model in the game, chosen in the soldier editor without regard to research or story. The armour they *equip* still decides stats, and stays gated by research and manufacturing as now. An empty look shows the armour actually worn.

**Verdict: feasible with the game's own models, no new art.** Estimated at roughly the size of the character pool work.

### How it would work

- **Data:** per soldier, slot -> armour item def name (empty = the worn one). Kept in the geoscape save (`TFTVGSInstanceData`), copied into the battle save at mission start (`TFTVTacInstanceData`), so delegated battles (tickets are battle-start saves) carry it.
- **Choices:** every armour item def for that slot: human, tagged as armour, not a permanent augment (bionics and mutations always show as they are, since they are the body). Includes other factions' armour, enemy human armour and skins.
- **Drawing it:** one hook for both the geoscape and battle: when an armour part of a soldier with a look asks for its model, `GetVisuals` returns the look item's model for the same slot instead (the torso's arm sub-parts matched by slot). The worn item stays the real item, so stats, body-part health, damage and disabled limbs are untouched. The owner is found from the part's `AddonsManager`: the squad bay's character builder (the soldier on show) or the battle's `TacticalActor`.
- **Loading:** look items' art is loaded with `AssetsReferencesLoader` when a geoscape or battle loads (and when a look is chosen); until it's in, the worn armour shows.
- **Colours and pattern** keep working: they are applied to whatever model is shown.
- **Editor:** HELMET LOOK, TORSO LOOK and LEGS LOOK rows on the right of the soldier in the soldier editor (copies of the HEAD row); "AS WORN" first, then every armour model for the slot; Shift steps 10 at a time.

### Risks and open questions

- **Hair under the helmet:** whether hair hides follows the *worn* helmet's rule. A look of an open helmet over a closed worn one would show a bald head (and the reverse, hair through a closed look). Fix: also patch the hide check (`Addon.IsHidden`'s strong-addon rule) to use the look's rule. Small.
- **Models that don't fit the human rig:** some enemy armour (Pure, Forsaken, mechanical arms) may use bones a soldier doesn't have, or exist only as a male model (female soldiers would show the male mesh). Needs testing; such items can be left out of the list.
- **Sub-part mismatch:** a look torso with different sub-parts from the worn one (extra arm parts, or none) can't add or remove parts; mismatched pieces show the worn armour.
- **Where it shows:** a look applies wherever the game builds a soldier's model, because the hook is the shared model lookup; only finding which soldier a model belongs to differs. Wired: battle (each actor's own model), the battle squad bar's portraits (their own model, told which actor) and the geoscape squad bay (the soldier on show: editor, equipment and other screens with the rotating soldier). Not wired yet: the portrait capture model (personnel/recruit pictures) and the alien research brief; those show the worn armour.
- **Pool soldiers** could carry looks too (a later step).

### Effort

| Step | Size |
|---|---|
| Look data, save and battle carry-over, list of armour per slot | small |
| `GetVisuals` override and owner lookup, geoscape and battle, art loading | medium |
| Hair hide rule follows the look | small |
| Editor page with the three look rows | medium |
| Testing across armour (skins, factions, enemy armour), male and female | medium, mostly in-game checks by a player |

## Free colours

Built 2026-12-15 (`TFTV/TFTVCoop/CoopColours.cs`), not yet tested in the game. Hair, eye, armour primary and secondary colour can be any colour: clicking a colour row's swatch in the soldier editor opens a palette (saturation/brightness square, hue bar, and the game's presets for that colour); the rows' left/right arrows are gone. A free colour is kept in the soldier's looks string next to their armour looks (`HairColor=#RRGGBB;Primary=#...`), so it is saved, carried into battle, kept for pool soldiers and given to their recruits. The soldier's preset stays as well and shows wherever the free colour isn't applied. Applied in `HighlightControllerComponent.CustomizeColor` (the one place every customisation colour reaches the shader), for the soldier the model belongs to; picking a preset in the palette clears the free colour.
