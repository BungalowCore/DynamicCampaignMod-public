# DCM's own AAW / ASuW / ASW ratings: proposal for review

Status: proposal only. Nothing in the repo uses it yet, and the repo is unchanged. Everything here was computed by
`tools/Ratings/Program.cs` (moved into the repo). It reads `tests/Core.Tests/fixtures/game_units_1972.json` and
`_1985.json` through the repo's own `SnapshotCatalog.cs` and `AircraftSpec.cs` (linked, not copied), plus the game's
ini files for what the snapshot lacks. Run it with `dotnet run --project tools/Ratings`. It writes `ratings-table.csv`,
`ratings-table.md` and `surprises.txt` next to this file.

Coverage: every ship, submarine and aircraft that the four `campaign.json` files name (the 1972 snapshot for Atlantic
1972, the 1985 snapshot for East Asia and Red Tide; Red Storm Rising names no units), plus every aircraft in those
ships' air groups. Each loadout is listed for the campaign year: 239 ship and submarine rows and 398 aircraft and
helicopter loadout rows. Land units keep `Invasions.LandRating` (out of scope). Merchants (`civ_`) are left out (they
rate 0 everywhere).

---

## 1. What the game files give us, per factor

| Factor | Where | Keys (example) | In the snapshot? |
|---|---|---|---|
| Rounds aboard per loadout | unit ini `[WeaponSystemN]` / `[WeaponSystemN<Loadout>]` → `AssociatedMagazine` → `Ammunition<i>`, `_Count`; DateBased_ resolved by year | Ticonderoga Default: 68 `usn_rim-66c`, 20 `usn_rur-5`, 8 `usn_rgm-84c` | yes (`ShipSpec.Ammo`, `Loadouts[].Ammo`) |
| Weapon range, speed, warhead, Pk | `ammunition/<key>.ini` `[Guidance] MaxLaunchRange`, `MaxVelocity`; `[WarheadData] Power`, `KillProbability` | SM-1MR `rim-66a`: 20 nm, 1805 kn, Power 24, Pk 0.75 | yes (`WeaponSpec.RangeNm`, `SpeedKnots`, `Power`, `GunKill`; GunKill is KillProbability for every weapon, not only guns) |
| Weapon kind | ammo `[General] Type` (Missile, Torpedo, ASROC, RBU, Projectile, Sonobuoy, Bomb), `TargetType`, `SecondaryTargetType` | `usn_rur-5` Type=ASROC | partly (Category, Aaw/Asuw/Asw, Primary); ASROC vs RBU read from the ini |
| Guidance / midcourse | ammo `[Guidance] GuidanceType` (1 IR, 2 SARH, 3 ARH...), `MidCourseCorrection` (3 = datalink uplink) | SM-2 `MidCourseCorrection=3`; AIM-54 3/3 | no, read from the ini |
| Fire-control channels | unit ini `[WeaponSystemN] AssociatedSensors=SensorSystem6,...` → `[SensorSystemN] SystemName` → `systems/sensors.ini` `[name] Type=Targeting`, `WeaponChannels`, `TargetChannels`, `Mode=Illuminate/RadioCommand`, `DatalinkGuidance=True` | Ticonderoga: 4 × SPG-62 (1 channel each) + SPY-1A (DatalinkGuidance, 16 target channels); Belknap 1985: SYR-1 (datalink, 6) + SPG-55 | no, read from the ini |
| Air-search radar | `[SensorSystemN] Type=Radar` → sensors.ini `Type=Search/DirectedSearch`, `Role=Air/AirAndSurface`, `MaxRange` (km) | SPS-49 463 km, Top Pair 600 km | no |
| CIWS quality | unit `[WeaponSystemN] Type=CIWS, SystemName` → `systems/weapons.ini [name] MissileInterceptChance`, `AircraftInterceptChance`, `FireRate` | MK15 40, MK15_Blk1 50, AK630 20, AK230 10 | only a count (`ShipSpec.Ciws`); the quality comes from weapons.ini |
| Guns | `[WeaponSystemN] Type=Gun` → weapons.ini `FireRate`, sometimes `MissileInterceptChance`; shell from the ammo ini | MK45 20 rpm | rounds yes, mounts and rate no |
| ECM / chaff | `[SensorSystemN] Type=ECM` → sensors.ini `JamChance`, `Type=Defensive/Offensive`; `[WeaponSystemN] Type=Chaff` | AN/SLQ-32 JamChance 0.45 | only a bool (`ShipSpec.Ecm`) |
| Sonars | `[SensorSystemN] Type=Sonar` → sensors.ini `Type=Hull/Towed/VDS/Dipping`, `ActiveRange`, `PassiveRange` (km), `SignalProcessing`, `MaxConvergenceZones` | SQS-53 18/70 km, SP 4, 2 CZ; SQR-19 towed; VGS-3 dipping 6/4 km, SP 0 | no |
| Sonobuoys | ammo `[OnBoardSystems] Sonar=` → sensors.ini | `usn_ssq-53` → `SSQ-53_Sonar` | rounds yes (loadout weapons), sonar no |
| MAD | aircraft `[SensorSystemN] Type=MAD` | SH-3H AN/ASQ-81 | no |
| Submarine quietness | unit `[SensorData] BaseNoise` (dB at 1 m) | Los Angeles 124, Kilo 120, Victor III 130, Foxtrot 134, Echo II 142 (Knox, a surface ship: 145) | no |
| Embarked aircraft | `[AirGroup]`, variants' `CustomAirGroup` | Ticonderoga `usn_sh-2f=Default,2` | yes (`AirGroup`, `HullAirGroups`) |
| Game's ratings | `[AI] AAW_Capability`, `ASuW_Capability`, `ASW_Capability` (ships only; aircraft have none, the mod's `AutoResolve.AircraftRating` table stands in) | Ticonderoga 9/7/7 | yes (`ShipSpec.Aaw/Asuw/Asw`) |

`systems/weapons/*.ini` does not exist in this install: weapons.ini is the only file. `sensors.ini` holds every
radar, sonar, ECM and ESM definition, and units point to them by `SystemName`.

---

## 2. The formulas

Each category first gets a **raw strength**: a sum over the unit's weapons and sensors, in rough "kills per
engagement" units. The raw strength is then put on the 0-9 scale (section 3). Ships include their air group, as the
auto-resolve flies it (AirWingShare, 25 % of each type and at least one aircraft). The CSV also gives the hull alone.

### AAW (ships)

- **SAMs**, for each SAM type aboard: `Pk × fires × area`.
  - `fires = min(rounds aboard, channels × (1 + min(range nm, 60)/10))`. A channel guides one missile at a time, so a
    longer reach gives more shots in the same raid: about 3 a channel at 20 nm and 7 at 60 nm or more. The magazine
    caps it.
  - `channels` = the fire-control radars associated with the launchers that hold that missile (sum of
    `WeaponChannels`). A missile with datalink midcourse (`MidCourseCorrection=3`) on a ship with a `DatalinkGuidance`
    radar (Aegis SPY-1, SYR-1) gets `min(datalink TargetChannels, 3 × illuminators)`, which models the time-shared
    terminal illumination. IR and active-radar missiles, or a launcher without a radar, count their launchers (×2 for
    IR/ARH).
  - `area = 0.5 + min(range, 80)/40`. The reach that also covers the other ships: 0.6 at 5 nm, 1 at 20 nm, 2.5 at
    80 nm.
  - **Aegis bonus:** a SAM with datalink midcourse whose launchers a datalink radar serves counts
    `× (1 + 1.1 × share)`, share 1 for SPY-1 (Aegis: reaction time, saturation handling), 0.5 for SYR-1 (and the SYS-1/-2 it
    replaced), 0 otherwise. 1.1 is the smallest tenth that rates the 1985 Ticonderoga (Default, RIM-66C) AAW 9; the Kirov stays 8.
    The references stay frozen (an Aegis `Late` fit goes past the AAW reference: 9, the ceiling). Changed rows: Ticonderoga and
    Alaska Default 7 → 9; Belknap, Leahy, Long Beach (1983) and Coontz `Late` 7 → 8; Virginia `Late` stays 6. In the auto-resolve
    an Aegis ship's SAMs against missiles skip the fast-missile cut and hit at `× (1 + 1.1 × share)` (the engine's MaxPk cap).
- **CIWS**: `MissileInterceptChance/100 × 6` a mount (Phalanx 2.4, Phalanx Block 1 3.0, AK-630 1.2).
- **AA guns**: `max(KillProbability × sqrt(min(rate, 240)/60) × 1.2, MissileInterceptChance/100 × 4)` a mount.
- **ECM** `JamChance × 5` (SLQ-32 2.25), **chaff** +1, **air-search radar** `min(range km, 450)/150` (up to +3),
  counted only when the ship has an anti-air weapon.
- **Air group**: the aircraft aloft × their best AAW loadout raw (a carrier's fighters).

### ASuW (ships)

- **Anti-ship missiles**: `rounds × Pk × (Power/25)^0.75 × fast × sqrt(min(range, 300)/30)`. `fast` is 1.67 at 1200 kn
  or more (the engine's FastMissileFactor 0.6 inverted). On the range term, Harpoon 65 nm gives 1.47, SS-N-12/19 about
  3.1 and Exocet 0.86. A ship with a helicopter and a missile beyond 40 nm gets ×1.1 for over-the-horizon targeting.
- **A SAM's anti-ship mode**: the same, ×0.15 (fired only once the anti-ship missiles are gone, and SamReserve keeps
  half), with range capped at 30.
- **Guns**: `(Power/25) × sqrt(min(rate, 120)/20) × min(1, range/10) × 0.8` a mount (small: a 5-inch is about 0.2).
- **Torpedoes**: `min(rounds, 24) × 0.5 × Power/25`. ×0.5 for a surface ship (close in only). ×1.5 × sqrt(quietness)
  for a submarine (no SAM or CIWS stops them, and they come unseen). A submarine's missiles get × quietness^0.25.
- **Air group**: the aircraft aloft × their best ASuW loadout raw.

### ASW (ships and submarines)

- **Sensors** `S`: the best sonar `(active km/5 + passive km/20) × sqrt(SignalProcessing/4) × (1 + 0.1 × CZs)`, plus 0.6
  × the best of each other sonar type (hull + towed + VDS).
- **Weapons** `K`: per weapon type `min(rounds, 16) × (0.5 guided, 0.12 unguided RBU/depth charge) × reach ×
  clamp(Power/40, 0.5, 2)`. `reach = 1 + min(range, 30)/30` for stand-off weapons (ASROC 1.2, SS-N-14 2.0, Ikara 1.6).
- **Hull ASW = 2 × sqrt(max(S, 0.5) × K)**. A unit needs both a way to find a submarine and a way to kill it: a sonar
  without weapons rates 0, and depth charges without a sonar rate very little.
- **Submarines**: the same, × sqrt(quietness), where `quietness = 2^((140 − BaseNoise)/8)`: Los Angeles 4.0, Kilo 5.7,
  Victor III 2.4, Foxtrot 1.7, Echo II 0.8.
- **Air group**: the helicopters and S-3s aloft × their best ASW loadout raw.

### Aircraft, by loadout

- **AAW**: `Σ air-to-air missiles × Pk × sqrt(min(range, 100)/10)` (6 Phoenix 15.4, 4 Sparrow + 4 Sidewinder about 9,
  2 Atolls about 1.4).
- **ASuW**: the ships' anti-ship-missile formula. Bombs: `(Power/25)^0.75 × 0.3` a bomb (BombHit 0.25 × DefendedBombShare
  0.6, ×2 because nothing stops a bomb once released). Rockets `× 0.14`. Anti-radiation missiles 0.4 each. Anti-ship
  torpedoes `0.5 × Power/25`.
- **ASW**: `2 × sqrt(S × K)` as for ships. `S` = sonobuoys (`min(n, 40)/10 × buoy sonar value × 0.5`) + dipping sonar
  + 0.5 for MAD. `K` = torpedoes and depth charges as above. A buoys-only "Hunter" loadout rates 0: it finds but cannot
  kill (see the risks).

---

## 3. The scale: one absolute 0-9 for the whole period

`rating = round(9 × ln(1 + raw/k) / ln(1 + ref/k))`, with a floor of 1 for anything above 0 and a ceiling of 9.

- `ref` is the best raw of the whole period (1972 and 1985 together), so it rates 9 by definition. Ships (with their
  air groups) and submarines form one scale. Aircraft form their own, because one aircraft is not one ship (see the
  risks).
- The scale is logarithmic: each doubling of raw strength adds about the same number of points. With
  `k = ref/40` for ships, a unit with a fortieth of the best's raw rates about 2. Aircraft use `k = ref/10`, because
  their spread is narrower.
- Because `ref` is a fixed constant once chosen, the scale is absolute. A 1972 ship with Terrier/Talos rates below a
  1985 one with SM-2ER of the same role, and adding units later doesn't move anyone. Recommendation: freeze the six
  `ref` values in code, not "the max of whatever is loaded".

### Anchors (default loadouts)

| | 9 | about 5 | 1 |
|---|---|---|---|
| Ship AAW | America (1985) with its F-14s aloft; hull alone: Ticonderoga with SM-2MR Blk II (`Late`, Vincennes and later) and Virginia/Alaska `Late`; Kirov and Long Beach (1972, Talos + Terrier) 8 | Coontz 1972 (Terrier, 9 channels), Sovremenny (SA-N-7, 12 channels but 19 nm), Kiev | gun-only ships: Yamagumo, Minegumo, Luda, Chengdu, Blackwood |
| Ship ASuW | Oscar I (24 SS-N-19 + torpedoes), Slava (16 SS-N-12) | Spruance ABL with Tomahawk, Virginia, Long Beach 1972, Sovremenny, Permit/Sturgeon SSNs | gun-only frigates, landing ships |
| Ship ASW | Los Angeles (`Late`, ADCAP + TB-16 + 124 dB) and Oberon `Late` (Mk 48 + Kariwara towed array + 126 dB); best surface: Spruance, Ticonderoga, Kidd, Knox, Udaloy, Kirov 7 | Yamagumo/Minegumo (ASROC + SQS-23 class), Perth, Leahy, Han | patrol craft with depth charges only (2) |
| Aircraft AAW | F-14A AirToAirIntercept (6 AIM-54) | MiG-23MLD (R-23/R-24 + R-60), F-4E with Sparrows in a CAS load | MiG-21 / J-7 / F-5 (2 IR missiles): 2 |
| Aircraft ASuW | Tu-22M2 AntiShipHeavy (3 AS-4) | A-6E or F/A-18 AntiShipHeavy (Harpoon + bombs), P-3C AntiShip | a fighter with bombs: 1 |
| Aircraft ASW | P-3C ASW, Tu-142M, SH-3H ASWKiller | SH-2F, Ka-27, S-3A ASWBomb | buoys-only "Hunter" loadouts: 0 |

---

## 4. "Out of that ammo": how a rating changes in a battle

The rating is the sum of its weapons' contributions. Each contribution is computed once, from the class's **full**
load in the hull's loadout (`ShipSpec.AmmoFor(loadout)`, with `Shipyards.HullLoadout` deciding the loadout). It is
then either counted whole or not at all:

1. A weapon's contribution counts in full while the unit has **at least one round** of that ammunition left
   (`hull.Ammo[key] − spent[key] > 0`). It drops to 0 once the unit has none. There is no gradual decline: 68 SM-2s or
   3 SM-2s left rate the same.
2. Terms without a stock stay: CIWS (its own gun ammo counts as a weapon and drops when empty), ECM, chaff, and the
   radar bonus (while any anti-air weapon is left). In ASW, a sonar counts only through the `sqrt(S × K)` product: with
   all ASW weapons gone, ASW = 0.
3. The rating is recomputed from the remaining contributions through the same scale. Example: a Kara out of SA-N-3 keeps
   its SA-N-4 and radar terms, and its AAW drops from 4 to 2.
4. Air group: the aircraft aboard and aloft, as now (`CarrierWings.CameIn`). Lost aircraft leave; a flight whose
   weapon type is spent loses that weapon's term (not a share of its load as `LoadoutShareLeft` does now).
5. This replaces `AutoResolve.ArmedShare`, `GunsOnly` and the aircraft's `Share()`. **Open question:** should
   battle damage still scale the rating (today `× Logistics.DamagedSpeed`, down to half)? That isn't ammunition, so the
   rule above doesn't cover it. The recommendation is to keep it.

Implementation sketch: a `Core/Data/Ratings.cs` with `Contributions(spec, loadout)` (a list of `(category, ammoKey or
null, raw)`, cached per class and loadout) and `Of(spec, loadout, has: key => bool)`. The game adapter (`UnitCatalog`)
and the snapshot tool fill the sensor and fire-control facts it needs, so the tests see the same numbers. Add new fields
`ShipSpec.Sensors` (sonars, radars, ECM, FC channels per SAM, BaseNoise, CIWS quality), and rename the game's ratings
`GameAaw/GameAsuw/GameAsw` so that a site still on them stands out.

---

## 5. Call sites: the split

### KEEP the game's ratings (campaign-map submarine detection only)

| Site | Use | Change |
|---|---|---|
| `Intel/Detection.cs:327` `AswRated` (`HasRole("ASW") \|\| spec.Asw >= 5`) → `SensorProfile.AswShip` (50 nm vs 20 nm sonar on the map, `Detection.cs:322`) | map fog | none: reads `GameAsw` |
| `Sim/Admiralty.cs:386` `Asw(hull)` (route clearing counts ASW ships, through `AswRated`) | Admiralty orders | none: same test, `GameAsw` |

### USE the new ratings (everything else)

| Site | Today | With the new ratings |
|---|---|---|
| `Sim/WeaponExchange.cs:1175` `SamChannelsOf` | `max(1, (game AAW + 1)/2)`: Ticonderoga 5, Kirov 5, Sovremenny 4, Udaloy 2, Kitty Hawk 1 | **Recommended: the fire-control channels themselves**, the sum over SAM types with rounds left. Ticonderoga 12, Kirov 12 + 4, Sovremenny 12, Udaloy 8, Belknap 6, Kidd 3, Perry 2, Kashin 4, Kitty Hawk 16, Nimitz 24 (Sea Sparrow). That is up to about 2.5× more SAM shots a band for the big ships. **Question:** use them raw, cap them (for example at 8), or keep the old `(AAW+1)/2` formula on the new AAW rating? |
| `Sim/AutoResolve.cs:42-75` `RatingOf` | game rating × ArmedShare × damage; carrier `max(hull, wing)`; aircraft from the role table × share left | `Ratings.Of` with the ammo rule (section 4). A carrier's hull + wing are one sum of raw strength, not a max. Aircraft get per-loadout ratings |
| `AutoResolve.cs:82-103` `AirWingRating`, `Sim/CarrierWings.cs:295` `Rating` | best aircraft + 1 per 4, capped at 9 | Σ (aircraft aloft × raw) put on the ship scale (the same as the ship sum above) |
| `AutoResolve.cs:142` `AircraftRating` | a fixed table (fighter 6, anti-ship 7, ASW 6...) | the computed aircraft table |
| `AutoResolve.cs:235-252` `EstimateOf`, `UI/Contact/AutoResolveViewModel.cs:89` (odds window "Anti-air · Anti-ship · Anti-submarine") | summed game ratings | summed new ratings. Most Harpoon ships show lower ASuW, carriers much higher in all three |
| `Sim/Invasions.cs:1044` landing support (`SupportPerAsuw × Σ RatingOf.Asuw`) | game ASuW | new ASuW. Harpoon escorts give less support (7 → 4), Iowa about the same, Kirov/Slava the most. **SupportPerAsuw needs recalibrating** (or the cap is reached more slowly) |
| `AI/CommanderGroups.cs:81, 83, 105` `AswEscort` (`ASW role \|\| Asw >= 5`), `AawEscort` (`Aaw >= 5`), `KindOf` | game ratings | new ratings, same thresholds. AAW escorts (`Aaw >= 5`) lost: Kara (6 → 4), Kresta II (5 → 4), Kidd (6 → 4), Kresta I (5 → 3), Moskva (5 → 4). Kept: Belknap, Leahy, Coontz, Ticonderoga, Sovremenny, Kirov, Slava. Perry and Adams (4) were not AAW escorts before and still aren't. ASW escorts (`Asw >= 5`) gained: Kashin-mod (2 → 5), Perth (4 → 5), Adams (4 → 5), Grisha (4 → 5), Minegumo (4 → 5). Lost: Petya II/III (5 → 3); Slava (8 → 5) still passes. Groups' kind (Asw vs SurfaceAction) shifts accordingly. Ships with the game's ASW role pass regardless |
| `AI/AiWishes.cs:177, 282` (`Aaw >= 5` counts AAW ships and boosts their purchase weight) | game AAW | new AAW: fewer ships count as AAW, so the AI buys more cruisers. **Check the threshold** (4 may fit the new scale better) |
| `AI/Commander.cs:249-256` `Strength` (Σ Aaw + Asuw + Asw, carrier max with wing) | game | new, with the carrier as one sum. Escorts' sums drop (Perry 4+7+5 = 16 → 3+3+5 = 11), carriers rise (2+2+1 → 8+6+7). The AI sends more against carrier groups and fewer against escort groups. `InterceptShare` and similar constants may need retuning |
| `Sim/AdmiraltyOperations.cs:509` `Strength` (finding the enemy's strongest group) | game sum | new sum |
| `Sim/Battles.cs:715` `SortieNeeds` (known ship strength = Σ ratings, 9 when unknown; `/ SortieAntiShipRating`) | game sum | new sum. The "9 a ship" unknown stand-in and `SortieAntiShipRating` should be re-anchored (for example the median new sum is about 10 for a 1985 escort) |
| `BattleAI/BattlePictures.cs:278, 397, 424` (`UnitPicture.Rating` and contact estimates via `AutoResolve.RatingOf`) | game, with what was fired taken off | new, with the ammo rule |
| `BattleAI/BattlePictures.cs:262` (an unidentified emitting land site rated AAW 4) | constant | unchanged (land), but 4 now means less than on the old scale. Consider 3 |
| `BattleAI/BattleOdds.cs:21` `Strength = Asuw + 0.5 × Aaw` (surface odds, breaking off) | game | new. Harpoon groups look weaker, Soviet missile cruisers stronger |
| `BattleAI/SalvoPlanner.cs:609-613` `Defence` (AAW of the target + its neighbours, to size a salvo) and `AirCommander.cs:876-880` (`BombersPerAaw × Defence`) | game AAW | new AAW. Salvos at a Perry group get smaller (4 → 3 a ship), at an Aegis or Kirov group the same, at a carrier group much bigger (2 → 8): more missiles or bombers at carriers |
| `BattleAI/BattleCommander.cs:163-164` (carrier escorts ordered by `Rating.Aaw`) | game | new. Picks the ship with the best real area SAM |
| `BattleAI/ThreatStations.cs:150` (AAW pickets by `Rating.Aaw`), `:171` (ASW screen `Rating.Asw >= AswLeast 3`) | game | new. Kashin (2 → 4), Turya and Shanghai II (0 → 3) now pass ASW 3; the Petyas just pass (5 → 3) |
| `BattleAI/Detachments.cs:190-205` (escort pick by `Aaw + Asw`, value order by the sum) | game | new |
| `BattleAI/AswCommander.cs:169` (`Rating.Asw > 0`, or sonar + weapons) | game | new. Almost the same set (ASW 0 = no ASW weapon) |
| `BattleAI/FieldStrikes.cs:85-90` (`Defence` = Σ land SAMs' `LandRating.Aaw`) | land | unchanged (land units are out of scope), but it is compared with ship AAW on another scale |
| `UI/Strategy/ProcurementViewModel.cs:556` ("anti-air x, anti-surface y, anti-submarine z (of 9)") and any tile or panel showing a class | game | new, for the class's loadout in service. Suggest showing the hull alone and "with air group" for carriers |

### Open question (later, auto-resolve step 5: detection)

When the auto-resolve gets its own detection step, should its submarine-detection chance use the new ASW rating, or
better, the sonar term `S` and the quietness behind it? The map keeps the game's ratings either way.

---

## 6. The biggest differences (3 or more, default loadouts)

55 of the 178 default ship and submarine rows differ by 3 or more in some category (`surprises.txt` lists all 301 rows,
other loadouts and aircraft included). The ones worth a look:

1. **Carriers**: game 2/2/1, ours 8/6/7 (Nimitz, Kitty Hawk, Enterprise), 9/6/7 (America), Forrestal 7/7/7. The game
   rates the hull only, and the engine then takes the max with the wing. Ours adds the wing aloft. Hull alone: Nimitz
   5/1/0, Kitty Hawk 4/1/0.
2. **Harpoon ships lose ASuW**: Ticonderoga 7 → 4, Spruance 7 → 4, Perry 7 → 3, Kidd 7 → 4, Adams 6 → 3, Adelaide 7 → 3,
   Lütjens 6 → 3. Eight Harpoons are about 8 % of sixteen SS-N-12s in raw strength. On an absolute scale that is a 4.
3. **Ticonderoga Default (SM-2MR Blk I, 40 nm in the game's data) AAW 7, not 9**. Only the `Late` fit (SM-2 Blk II
   90 nm, Vincennes and later in 1985) reaches 9. Long Beach 1972 (Talos 130 nm + Terrier) 8 vs the game's 5.
4. **Long Beach ASW 0 in the game, 5 ours** (ASROC + SQS-23 + Mk 46): the game's value looks like a data slip.
5. **Slava ASW 8 in the game, 5 ours**: no ASROC-type weapon and a weak MGK-335 sonar in the game's own data.
6. **Sovremenny AAW 7 → 5, ASuW 8 → 5**. SA-N-7 has 12 channels but only 19 nm. SS-N-22 is 50 nm and counts 8 rounds.
7. **Soviet ASW ships gain**: Kashin 2 → 4, Kashin-mod 2 → 5, Charlie II 3 → 7, Delta III 3 → 6, Echo II 1 → 4,
   Victor I 3 → 5.
8. **Quiet diesels gain ASW**: Oberon 2 → 7 (1972), and 9 for the RAN `Late` fit (Mk 48 + towed array). Foxtrot 2 → 4.
9. **Old diesels lose ASuW**: Type 205 6 → 2, Kobben 6 → 4, Daphne 4 → 0 (its L3 torpedoes are ASW-only in the
   game's data).
10. **Iowa AAW 1 → 4** (4 × Phalanx Block 1 + ECM), ASuW 9 → 7 (Default) or 8 (AntiShip).
11. **Missile boats lose ASuW**: Nanuchka 7 → 4, Tarantul 6 → 2, Snögg 5 → 1 (torpedoes), Jianghu III 5 → 2.
12. **Aircraft** (systematic): every fighter in air-to-air was 6. Now F-14 9, F-15C 8, F-4 6-7, MiG-23 5-6, MiG-21 /
    J-7 / F-5 2-3. Every anti-ship loadout was 7. Now Tu-22M2 9, B-52G 8, A-6E 3-5, F/A-18 3-5, F-1 2, AV-8A / Yak-38
    1. Strike loadouts were 4 against ships, now 1-3 (bombs). Strikers with self-defence missiles gain AAW 2-6 (the
    game's table gave 0). ASW: P-3C / Tu-142M / SH-3H 9, S-3A 7, SH-2F / Ka-27 5. Buoys-only Hunter loadouts drop to 0.

---

## 7. Risks

- **Balance shifts everywhere at once.** Summed strengths and thresholds (`Aaw >= 5`, `Asw >= 5`, `AswLeast 3`,
  `SupportPerAsuw`, `SortieAntiShipRating`, `InterceptShare`, the "9 a ship" unknown stand-in, `BombersPerAaw`) were
  tuned on the game's numbers. Re-run the auto-resolve benchmarks (`tests/Core.Tests/Benchmarks`, scoreboard) and
  retune before shipping. Treat it as one batch.
- **SAM channels from the data** give the big ships 2-3× the SAM shots a band. With channels uncapped, Nimitz's 24
  Sea Sparrow channels look high, and the game's FC data for point-defence systems needs a check. That's why the cap
  is a question.
- **Two scales.** Aircraft are on their own 0-9. The odds window adds aircraft and ship ratings together, as it does
  today, but a "6" aircraft and a "6" ship are not equal. The engine itself fights with weapons (WeaponExchange), not
  with ratings, so this affects only the displayed sums and the AI's sums.
- **Data quirks drive the result.** Examples are the Ka-27's VGS-3 dipping sonar (6/4 km, SignalProcessing 0) and the
  40 nm SM-2MR Block I. Fixing the game's own data, or a mod overriding it, changes our ratings, which is mostly good
  (they follow the files). Regenerate the snapshot (it already checks `DataHash`).
- **Formula weights are judgement calls** (×6 for CIWS, the area term, the 0.75 warhead exponent, ASW `2 × sqrt(S ×
  K)`, quietness `2^((140 − dB)/8)`). The table is there to review them. Each factor's contribution is in the CSV's
  `*_why` columns.
- **Loadout per hull.** Ratings differ by loadout (Ticonderoga Default 7 vs Late 9 AAW), so every site must look up the
  hull's loadout (`Shipyards.HullLoadout`), not the class default. Class-level sites (AiWishes, procurement) should use
  the loadout in service at the campaign date.
- **Buoys-only and recon loadouts rate 0** in ASW and ASuW, which is right for killing but wrong for finding. Anything
  that picks "ASW aircraft" by rating rather than by role (`AirRoles`) would skip them. Today none does.
- **Land units keep their hand table** (`Invasions.LandRating`: SAM 4, coastal missile 6), which is now on a different
  footing. A later pass could rate them with the same formulas (their ammo and sensors are in the same files).
- **Performance**: computing the ratings needs ini reads of the sensors and weapons. Cache per class and loadout at
  catalogue load. The per-battle ammo rule is then a cheap sum.

---

## 8. Changes to the approved table

- **Game 0.9.3 data: the table follows the game.** The formulas are unchanged; the game's files
  moved, and 47 figures of `ratings-table.csv` now take what the formulas give on the game 0.9.3 snapshot (Build 261116).
  By cause:
  - **The close-in guns of game 0.9.x** (`MissileInterceptChance` Phalanx 40 → 65, Block 1 50 → 70, AK-630 20 → 40,
    AK-230 10 → 20; a mount is `MissileInterceptChance/100 × 6` raw AAW), 38 figures, each one step up. AAW with the air
    group and the hull alone: California Default and Late 4 → 5, Virginia Late 6 → 7, Spruance 3 → 4, Spruance ABL
    (AntiShip, Default, LandAttack) 3 → 4, Ivan Rogov 3 → 4, Kanin (1972, Default and Late) 2 → 3, Kashin-mod 3 → 4,
    Kresta II (1972 and 1985) 4 → 5, Udaloy Early 3 → 4 and Late 4 → 5, Sverdlov (1972) 2 → 3, Tarantul
    (`wp_ptg_tarantul_re`) 1 → 2, Slava 6 → 7. The hull alone only: Nimitz 5 → 6 (8 with her wing, as before). With the
    air group only: Kiev 5 → 6.
  - **Evasion lost by the Harpoon D and the SS-N-22** (`MissileEvasiveness` gone from their files), 3 figures: Alaska
    Late ASuW 8 → 7, with her air group and her hull alone; Sovremenny's hull alone ASuW 6 → 5 (6 with her helicopter,
    as before).
  - **The Su-15's AirToAir loadout of game 0.9.2**, 2 figures: AAW 2 → 4 in 1972 and 1985.
  - **The F-4J's SEAD loadout of game 0.9.3** (its 2 AGM-45 Shrikes gone: now 12 Rockeye, 4 Sparrow, 4 Sidewinder), 4
    figures: AAW 3 → 6 (1972) and 4 → 7 (1985), ASuW 1 → 3 in both years.

  Only these 47 cells were changed, in the columns `our_aaw`, `our_asuw`, `hull_aaw` and `hull_asuw`; the table keeps its
  637 rows and `RatingsTests.EveryRowOfTheApprovedTable` holds on the game 0.9.3 fixtures. `tools/Ratings`, run the same
  day, gives the same six figures for every one of the 637 rows. The table was not written out again by the tool: today
  it would also add 35 rows for loadouts of units the campaigns have come to name since (672 rows). So the csv's
  `d_*`, `raw_*` and `*_why` columns, `ratings-table.md` and `surprises.txt` still show the earlier figures for
  these rows.
