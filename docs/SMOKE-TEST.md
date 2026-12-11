# Smoke test in the game

The Core is tested offline (`tests/Core.Tests`, `tools/NavCheck`); the Game layer (Harmony patches, the battle's watcher and
readback, saves on disk, the map) runs only in Sea Power. Before a release, play through this list once on the game version the
release targets (0.22.0: Sea Power 0.8.4), then keep the BepInEx log as a release artefact.

- The log: `<Sea Power>/BepInEx/LogOutput.log` (Unity's own: `%USERPROFILE%/AppData/LocalLow/Triassic Games/Sea Power/Player.log`).
- Every line of the mod starts `[Info   :Dynamic Campaign Mod]` or `[Warning:Dynamic Campaign Mod]`; below, only the text after it.
- `<...>` stands for a name, a number or a date that varies; anything else is the exact text.
- Options: leave them as they are by default, the daily autosave on.

## Never expected

Search the log for these after the run; any one of them is a failure to report, with the lines before it:

- `MISSING` (a game member the mod needs is gone: the table follows `Game members (some missing: their features are off)`)
- `Off for this game version:` (a battle feature switched off for want of a game member)
- `failed; left out for this battle` (a part of the battle's watcher or readback failed: the exception follows), in particular
  `Battle: checking the land units ashore failed`, `Battle: checking the ships afloat failed`,
  `Battle: watching the aircraft's bingo fuel failed`, `Battle: watching the carriers' air wings failed`
- `Enemy left in the battle not looked at`, `Rounds of <tag> not counted`, `Fuel of <tag> not set`, `Damage of <ship> not applied`,
  `Rounds fired by <tag> not read`, `Position of <tag> not read`, `A weapon in flight not read`
- `Reading the battle result failed`, `The battle's contact not closed`
- `FAILED`, `not read`, `not done` or `not checked` in a `Battle readback:` line; `unverified` or `left where placed` in a
  `Land units:` or `Ships:` line (the terrain not loaded in time, or no land / deep water near: worth a look at where)
- `Back to the campaign map failed`, `Ending the battle failed`
- `The campaign's simulation failed`, `Campaign started without:`
- `[Error  :Dynamic Campaign Mod]` of any kind

## 1. Start the game

- `Dynamic Campaign Mod 0.22.0 loaded. Patches are applied once the main menu is up.`
- `Game members: all 57 found.`
- `Patched: the dynamic campaigns will appear in the Campaign menu.`

## 2. A new campaign

Campaign menu: the four campaigns, the playable ones by difficulty: Island by Island (2), DCM Atlantic 1972: Hold the Gap (3),
Red Tide (4), then Red Storm Rising (5) "(coming soon)". Play on Red Storm Rising opens its start screen greyed: the title with its stars
(hover: "Difficulty 5 of 5") and COMING SOON, the side card whole (three flags, "Soviet Union / Warsaw Pact"), its note "The side
you will command...", no LOAD, the button COMING SOON greyed (hover: "Coming soon"), pressing it does nothing; Back returns to the
menu. Nothing in the log but the menu's lines.

Then DCM Pacific 1985: Island by Island (the campaign.json name; 2 stars beside its title, its card as before), the US / Japan /
Australia side (`blue` in the log).

- `Starting 'DCM Pacific 1985: Island by Island' (bungalow.east_asia_1985) as blue (Normal): nav grid <cols>x<rows>, ...`
- `Campaign started.`

Check on the map (0.22 R4, R5): Darwin's port has the Darwin Replenishment Group (the T2 oiler and Flint AE-32) and Pearl
Harbor's the Pearl Harbor Replenishment Group (Sacramento AOE-1), loaded (their task force panel's cargo line); NAF Atsugi's AIR
OPS has the 9th ARS Detachment, one KC-10A with 90 t of fuel to give; under the fog, Soviet patrol craft (Osa, Tarantul and the
like) show off the Chinese and southern ports once seen.

## 3. A real 0.21 save, migrated

A save made with 0.21 must be in `%USERPROFILE%/AppData/LocalLow/Triassic Games/Sea Power/DynamicCampaignMod/saves/east_asia_1985/`
(the old folder name; `Saved-on-leaving.json` and its `.meta.json` are there from the last 0.21 session; keep a copy of the folder
first). Open the campaign's start screen, then Load that save.

- `Saves folder migrated: the saves of DCM Pacific 1985: Island by Island moved from saves/east_asia_1985 to saves/bungalow.east_asia_1985.` (once, at
  the first list of saves)
- `Format 1 save migrated to format 2: '<name>' (written by 0.21.<n>).`
- `Loaded 'DCM Pacific 1985: Island by Island' as blue, <yyyy-MM-dd HH:mm>Z.`

Check on the map: the groups, the bases' owners and the messages are as they were in 0.21.

## 4. Daily autosave, save and load

Run the clock past midnight (campaign time), then save from the pause menu (Save), then Load that save.

- `Saved 'Autosave, <d MMM yyyy> 00:<mm>Z' (<slot>), <yyyy-MM-dd> 00:<mm>Z.` (written in the background: a line or two later)
- `Saved '<your name>' (<slot>), <yyyy-MM-dd HH:mm>Z.`
- `Loaded 'DCM Pacific 1985: Island by Island' as blue, <yyyy-MM-dd HH:mm>Z.`

## 5. A carrier battle, with an airfield's flight low on fuel

A carrier group of ours in contact with an enemy group; on the deployment screen add a flight from an airfield that has flown
far (its tile says "fuel 35 %", "(bingo: will turn home)" if it is low). PLAY BATTLE. Launch some of the carrier's aircraft
and lose one if you can; let the flight reach bingo.

- `Battle: <n> units, mission <path>.` then `Loading the battle.`
- `Battle scene loaded: <n> campaign units to watch.`
- `Battle started: <n> of <m> campaign units in play.`
- `Battle: the mission's load is over; land units and ships checked now.`
- `Ships: <n> checked, all afloat.` (or `Ships: <n> checked, <k> afloat where placed, <m> moved into deeper water ...`, each move
  on its own line before it: `Ships: <tag> (<unit>, <group>) moved into deeper water, <x> nm (it had <d> m under it).`)
- `<flight> (<tag>) comes into the battle with <p> % of its fuel.`
- `Bingo: <tag> (<flight>) turns for home with <p> % of its fuel, <d> nm from its field.`, later
  `Bingo: <tag> (<flight>) leaves the battle for home with <p> % of its fuel.` (and in the game: "<flight> has left the battle for
  home (bingo fuel): not lost.")
- `Air wing: a <aircraft> of <carrier tag> lost.` (one lost)

End the battle (the no-enemy prompt's End battle, or the pause menu's Exit), then the debrief's exit:

- `Battle over after <h> h: <n> campaign units destroyed, <s> survived, <x> never in play.`
- `Rounds fired read from <n> units: <r> in all.`
- `Air wing of <carrier>: <n> aircraft lost, its magazine gave <p> points ...`
- `Leaving the battle: <n> carriers' aircraft lost, <b> campaign aircraft gone home at bingo fuel, <g> turned for home still in it.`
- `Battle readback: airliners ok / battle time ok / rounds fired ok / damage ok / positions ok / wings ok / fuel ok / in flight ok / enemy aircraft ok / ashore none / afloat ok / bingo ok.`
  (`ashore ok` when land units fought; `afloat ok (<n> moved)` when ships were moved into deeper water)
- `Battle result applied to the campaign: <n> destroyed in all.`
- `Campaign started.` (the map back)

Check on the map: the carrier's panel shows its wing short of the aircraft lost ("17/18 ..."), the flight flies home.

## 6. A base defence: the approach with land units

Let an enemy landing come within 50 nm of one of our bases (or send ours at an enemy port). The contact comes up; play it.

- `Message (Contact, Alert): An enemy landing group <d> nm off <base>: our defence stands to (...). The battle for it.` (the
  approach's alert; ours: `Message (Contact, Alert): <group>, <d> nm off <base>, meets its defence (...): the battle for it.`)
- `Battle: <n> units, mission <path>.` (no `land units left out` warning for an ordinary base)
- `Land units: <n> land units checked, all ashore.` (or `... <k> moved ashore ...`, each on its line)
- `Ships: <n> checked, all afloat.` (the ships that sortied from the port start in open water off it; before 0.22 they could
  start on land in the harbour)
- `No enemy left in the battle: asked to end it.` once every enemy unit is gone (the base's land units count)

## 7. A missile salvo in flight, then leave early

In a battle, fire a salvo at an enemy ship and leave (pause menu, Exit) while the missiles are in the air.

- `Leaving the battle: <n> weapons in flight at campaign units, <a> enemy aircraft not campaign units about.`
- `Battle readback: ... / in flight ok / ...`
- `Battle left after <m> min: the rest auto-resolved, <k> more destroyed, <h> h in all.` (or `Battle left with the enemy <d> nm
  off: ...`)

## 8. A strike on a base

A flight with a strike loadout: MISSION, Strike a base, an enemy airfield in reach.

- `Message (Air, Notice): <flight>: ...` (the strike's result, also in Messages and as a report "AIR STRIKE ON <BASE>")

## 9. Replace lost aircraft

The carrier from step 5 in port at a depot: base screen, Replace lost aircraft.

- `Message (Air, Notice): <group>: lost aircraft replaced at <base>, <n> <aircraft> (<points> points).`

## 10. Replenishment at sea

A loaded replenishment ship's group (Sacramento, say) selected, right-click another group of ours at sea, Replenish.

- `Message (Fleet, Notice): <group> has replenished <other> (<why>); holding. Left aboard: ...`

## 11. Restart from the debrief

In a battle, go to the debrief and choose Restart.

- `Battle restarted from its debrief (load 2): watched again from its start.`
- `Battle started: ...` and `Ships: ... checked, ...` again; then exit as in step 5: one `Battle over after ...` only.

## 12. Exit through the pause menu

On the campaign map: pause menu, Exit, Save & Exit.

- `Saved 'Saved on leaving' (<slot>), <yyyy-MM-dd HH:mm>Z.`
- `Campaign closed.`

## 13. The main menu during a battle

In a campaign battle, leave to the main menu any other way than the debrief's exit (the debrief's own exit to the menus, say,
if the load back fails; or the game's main menu from its pause menu).

- `Back at the main menu with a campaign battle under way: the battle is dropped (Continue loads the autosave before it).`
- `Campaign closed (left behind by its battle).`
- Continue on the campaign's start screen loads the autosave made before the battle (`Loaded ...`).

## 14. The enemy's airfields join a contact; a spy ship

A contact at sea within 300 nm of an enemy airfield with ready aircraft (off Vladivostok, Shanghai or Cam Ranh Bay, say). The
contact briefing says `Aircraft from <field> may join (enemy airfield within 300 nm).` (`airfields` for several). PLAY BATTLE: enemy aircraft from those fields head for your ships (anti-ship loadouts) or your aircraft
(fighters), with `Battle started: <n> of <m> campaign units in play.` counting them.

On a shipping lane, about one battle in four also has a Soviet spy ship (an Okean) 10-25 nm off, circling, radars on:

- `Battle: a spy ship shadows it (<unit ini>).` (after `Battle: <n> units, mission <path>.`)
- It doesn't keep the battle going: `No enemy left in the battle: asked to end it.` comes up with it still afloat.
- Sunk: `Message (Battle, Notice): A <side> spy ship (<class>) shadowing the battle <where> was sunk: +6 points, +6 renown.`,
  and a line on the battle report.

## 15. Replenishing a submarine

A loaded replenishment ship's group selected, right-click one of our submarine groups at sea, Replenish (or, the submarine
selected, right-click the oiler's group, Replenish from <group>). Alongside, the boat is surfaced.

- `Message (Fleet, Notice): <group> has replenished <submarine group> (<why>); holding. Left aboard: ...`

A replenishment ship in a port at or below half its stock (Darwin, once its convoys lag):

- `Message (Supply, Notice): <ship> can't load at <port>: the port keeps half its stock in reserve (...). It loads once convoys
  bring it above half, or at a depot.` (once a visit; the cargo line and the base screen say the same while it waits)

## 16. The KC-10 tanker

NAF Atsugi's AIR OPS: launch the KC-10A of 9th ARS Detachment (its load shown: `90 of 90 t of fuel to give`). Launch a fighter
flight from Atsugi too and fly it out.

- Refuel: select the tanker, right-click the fighter flight, Refuel <flight> (or the fighter selected, right-click the tanker,
  Refuel from <tanker>; under MISSION, the tanker's Refuel a flight and the fighter's Refuel from a tanker). The flight turns to
  meet it (a routine message), then within 5 nm:
  `Message (Air, Notice): <tanker> has refuelled <flight>: <t> t given, its fuel <p> %; <tanker> holding, <load> left.` The flight
  takes up its course again (or goes home); the tanker's flight panel, AIR OPS and the Fleet panel show the load left.
- A flight too short of fuel to turn and still get home keeps its course, the tanker flying to it:
  `<flight> is too short of fuel to turn to meet <tanker> and get home: it keeps its course, <tanker> flies to it.`
  (in Messages; Notice-level lines only are in the log)
- Tanker station: the tanker selected, MISSION, Tanker station..., a click on the map. It orbits there, a 20 nm ring drawn round it;
  a flight of ours below 90 % of its fuel passing within the ring tanks (Messages: `<flight> tanked from <tanker> on station:
  ...`).
- Once its load is given it flies home by itself; at its own bingo it goes home as any flight.
- In a battle: the tanker joins only when it is in the contact itself (never sent up from Atsugi into one), and doesn't keep the
  battle going.
- After a battle that leaves a flight of ours without fuel for any field, with a tanker in the air that can reach it:
  `Message (Air, Notice): <flight> is short of fuel for any field after the battle: <tanker> flies to refuel it.` (`... <tanker> is
  on its way to refuel it.` when it was already sent; `... it flies by <tanker>'s tanker station to tank, then home to <field>.`
  for a station), instead of the flight being lost.
- At a field below half its jet fuel: `Message (Supply, Notice): <aircraft> of 9th ARS Detachment can't load at <field>: the field
  keeps half its jet fuel in reserve (<p> % of target). It loads once supply brings the field above half.`
- The Shipyard's Aircraft tab (Support) lists the KC-10A from Admiral, 100 points; one bought comes loaded.
