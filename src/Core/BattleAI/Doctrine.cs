using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul: national doctrines (Soviet, Chinese, US, Japanese, Australian; a generic fallback for
    // any other nation, e.g. the Atlantic 1972 navies until they get their own)) How a navy fights, as numbers the commander reads
    // (BattleCommander). One table per doctrine (below), a nation mapped to one (Of). Package A reads the surface values: when a group
    // closes, stands off or leaves (by BattleOdds' odds), when damage or missiles spent send it home, how far it leaves its task for a
    // target of opportunity, what it goes for first, its radars. Package B reads the salvo values (SalvoPlanner).
    internal sealed class Doctrine
    {
        public string Name;
        // Odds (BattleOdds.Odds: its strength over the enemy's as its side knows them) at or above which a group with business fighting
        // (an attack, a charge) closes to its own weapons' range; below WithdrawOdds it leaves; in between it stands off or shadows.
        // A change back needs Hysteresis more (a group closing stays on at CloseOdds - Hysteresis; one leaving comes back only at
        // WithdrawOdds + Hysteresis), and none but an emergency (damage, missiles spent) comes within MinDwellMinutes of the last.
        public double CloseOdds, WithdrawOdds, Hysteresis, MinDwellMinutes;
        // (A group keeps its campaign task but may drop it to attack when the odds are good) The odds a group on
        // another task (holding, in transit, escorting) needs to go for a target, and how far beyond its own weapons' reach it goes for
        // one (from where it holds; an escort never beyond its convoy's leash).
        public double OpportunityOdds, OpportunityReachNm;
        // It leaves once its ships have taken DamageWithdraw of what they can take (their mean), or once its anti-ship missiles are down
        // to MissilesWithdraw of what it came in with (0: all fired; a group that came in with none isn't held to it).
        public double DamageWithdraw, MissilesWithdraw;
        // It closes to CloseFraction of its own anti-ship reach; it stands off StandOffMarginNm beyond a stronger enemy's estimated reach;
        // it shadows ShadowNm off (a contact it can't identify yet, and the Soviet tattletale); a target lost is searched for at its
        // last place for SearchMinutes; a track older than StaleMinutes is no target.
        public double CloseFraction, StandOffMarginNm, ShadowNm, SearchMinutes, StaleMinutes;
        // A tattletale: it trails a stronger enemy it can't out-range rather than open (the VMF's shadowing ship for targeting).
        public bool Shadows;
        // An unidentified contact counts as UnknownFactor times the median class of its side (conservative: >= 1).
        public double UnknownFactor;
        // Its other groups within SupportNm fight with it (their strength added to its odds).
        public double SupportNm;
        // (Package A, EMCON: "silent while unseen, radiate to attack, the game's alert stays") Its search radars off while in transit,
        // holding or leaving and not under attack (SilentUnseen; the game's own alert turns them on at a threat), on to close, stand off,
        // shadow or search (RadiateToAttack). A doctrine with neither leaves them to the game.
        public bool SilentUnseen, RadiateToAttack;
        // (PLAN: "fall back toward the coast and its air cover") It withdraws toward its nearest port when that isn't toward the enemy.
        public bool FallsBackHome;
        // What it goes for first (a higher weight first; nearer first among equals).
        public Dictionary<ContactRole, double> Priority = new Dictionary<ContactRole, double>();
        // (Package B, massed salvos: SalvoPlanner; the plan: "missiles needed to swamp a target from its AAW (doctrine factor) ... hold
        // fire to mass (doctrine) unless under attack") How many missiles it puts on a target for each point of anti-air defence round it
        // (its AAW, its group-mates' at half: SalvoPlanner.Defence), never fewer than MinSalvo; whether it holds its fire to mass a full
        // first salvo, waiting up to MassHoldMinutes for its shooters still closing (else it fires when ready); the window its missiles
        // are timed to arrive in (TotWindowSeconds: a shooter's ripple longer than that is cut); the share of each shooter's rounds kept
        // for a second salvo (SalvoReserve; none against a carrier, nor by a ship a missile is seen coming at); everything it has at a
        // carrier (AllInOnCarrier, on a live track); what it puts on a track gone stale up to SalvoStaleMinutes (StaleSalvoShare of a full
        // salvo; 0: it waits for a live track; older ones nothing); how long after a salvo's arrival it looks again before the next
        // (AssessMinutes).
        public double SalvoFactor = 2;
        public bool HoldsFireToMass;
        public double MassHoldMinutes;
        public double TotWindowSeconds = 90;
        public double SalvoReserve = 0.25;
        public bool AllInOnCarrier;
        public int MinSalvo = 2;
        public double StaleSalvoShare = 0.5, SalvoStaleMinutes = 3;
        public double AssessMinutes = 2;
        // (0.26, auto-resolve step 6: SAM doctrine values, a SAM reserve kept for later raids, and a firing mode) How
        // its ships fire their SAMs:
        // - SamKeep: the share of a ship's SAMs it keeps for later raids: below it, it fires them only in its own defence (at a missile or a
        //   raider coming at itself), not for its formation-mates nor at aircraft passing (US Navy 25 %, JMSDF and RAN 20 %, generic 15 %,
        //   VMF 10 %, PLAN none);
        // - SamRipple: two SAMs at once at each target (VMF, PLAN), else shoot-look-shoot: one, a second only if it missed (US Navy, JMSDF,
        //   RAN, generic); SamRippleVsFast: a ripple of two against fast missiles (WeaponExchange.FastKnots) all the same (US Navy).
        // Read by the auto-resolve (Sim/WeaponExchange.SamsAt). In played battles the game fires every ship's SAMs itself (its AI.AutoAttack-
        // SalvoSize: one missile an air target for a computer-controlled ship, the TacticalDoctrine's AASalvoSize for the player's) and the
        // mod's battle AI doesn't direct them: these values aren't applied there (yet).
        public double SamKeep = 0.15;
        public bool SamRipple, SamRippleVsFast;
        // (Package C, the air operations commander: AirCommander; the plan: "strike packages (strikers + escort fighters + EW/SEAD where
        // the side has them) ... CAP zones over the fleet on the threat axis; AEW kept up; re-strikes after rearming"; the task's doctrine
        // list: "strike sizing factor, escort ratio, CAP distance on threat axis, scouting habits, re-strike cooldown, night ops")
        // - StrikeFactor: anti-ship missiles an air strike carries for each point of the target's air defence (SalvoPlanner.Defence, as a
        //   ship's salvo), never fewer than MinSalvo; a bomb strike BombersPerAaw bombers a point (two at least);
        // - StrikeStaleMinutes: the oldest track it launches a strike on (0: a live one only; its aircraft search the datum otherwise);
        //   StrikeAbortStaleMinutes: a strike not yet attacking is called back once its target's track is older (or gone);
        // - MinStrikeShare: it launches only once that share of the package it wants is ready on its decks (else it waits for more: a
        //   regiment strikes together); MaxStrikes: strikes under way at once; RestrikeMinutes: the same target struck again no sooner
        //   after a strike ends (its aircraft rearmed meanwhile on the deck, the game's own);
        // - EscortRatio: escort fighters per striker when it knows of enemy fighters (none otherwise); CapReserve: fighters each deck
        //   keeps for its CAP and interceptors (the game's own launches); CapAttrition: strikers added for each enemy fighter its escorts
        //   don't match;
        // - CapNm: its CAP's station out on the threat axis (the deck's _currentCAPRadius: its AEW at two thirds of it, the game's);
        //   InterceptNm: how far from its ships and decks an identified raid is intercepted by its fighters in the air;
        // - ScoutAfterMinutes: its search goes out once it has held no live track on the enemy's ships so long (since the battle began
        //   when it never had one); ScoutEveryMinutes: a new search sortie at most so often; ScoutsUp: search aircraft in the air at once;
        //   ScoutPreference: what it searches with, first to last (AEW, a patrol aircraft, a reconnaissance one, fighters);
        // - NightOps: it launches strikes and searches at night (with aircraft that see at night: the game's own test per loadout).
        public double StrikeFactor = 2, BombersPerAaw = 1;
        public double StrikeStaleMinutes = 5, StrikeAbortStaleMinutes = 15;
        // ((Package L5) BombSamCapNm: a bomb strike goes at a ship force only when no ship of it is known to have SAMs reaching beyond this
        // (point defence only), unless its SEAD can take on every such ring (AirCommander.BombsRefused). 0: none with any SAM.)
        public double BombSamCapNm = 0;
        // ((Package L5: they may fire on a poor track if it comes to it) DatumStrikeMinutes: a missile strike at
        // its launch range whose run the game doesn't begin (a track short of its 20 nm) fires at the target's datum while its side's
        // track is no older than this; older, it is called back. SeadAltitudeFt: its SEAD aircraft hold at this height (an ARM's
        // kinematic reach and its seeker's horizon are short low down).)
        public double DatumStrikeMinutes = 15, SeadAltitudeFt = 20000;
        public double MinStrikeShare = 0.6, RestrikeMinutes = 40;
        public int MaxStrikes = 1;
        public double EscortRatio = 0.5, CapAttrition = 0.4;
        public int CapReserve = 2;
        public double CapNm = 50, InterceptNm = 80;
        public double ScoutAfterMinutes = 10, ScoutEveryMinutes = 30;
        public int ScoutsUp = 2;
        public AirScout[] ScoutPreference = { AirScout.Aew, AirScout.Mpa, AirScout.Recon, AirScout.Fighter };
        public bool NightOps = true;
        // (Package D, submarines: SubCommander; the plan: "approach on intercept geometry (sprint and drift), attack depth and range by
        // weapon, fire, then evade and clear datum; SSGNs join B's salvos")
        // - SubPriority: what its submarines go for first (ContactRole weights; a submarine contact under SubPriorityOfSubmarine, 0: never);
        // - SubApproachNm / DieselApproachNm: how far from it a nuclear / diesel boat goes after a target (its side's track); a diesel boat
        //   that can't catch a faster target lies in ambush on its track (Ambush) when the track passes within AmbushNm of it;
        // - SprintTelegraph / DieselSprintTelegraph: its sprint leg's telegraph (the game's own Sprint state; a diesel boat lower on a
        //   flat battery), SprintMinutes / DriftMinutes (DieselSprintMinutes / DieselDriftMinutes): its sprint-and-drift cadence on an
        //   approach (drifting: Ahead Slow, listening); AttackTelegraph: closing to fire; EvadeTelegraph / DieselEvadeTelegraph;
        // - TorpedoFireShare: it fires within that share of its torpedo's range of where its side has the target; TorpedoSalvo torpedoes
        //   a shot (TorpedoSalvoHvu at a carrier or an amphibious ship), again no sooner than ReattackMinutes;
        // - EvadeMinutes: it clears the datum that long after firing or while hunted (an enemy ship or aircraft its side holds within
        //   SubHuntedNm of it), unless PressWhenHunted and its target is within firing range;
        // - SubWithdrawDamage: damage taken in the battle that sends it home; DieselWithdrawBattery: a diesel boat's battery share that
        //   sends it away to snorkel; AttackBelowLayer: its approach and attack depth below the layer (else just above it);
        // - SubStaleMinutes: the oldest track it approaches; SubSearchMinutes: how long it searches where a target was lost;
        // - SubsHuntSubs: its nuclear boats hunt the enemy's submarines too (the US Navy's SSNs).
        public Dictionary<ContactRole, double> SubPriority = Weights(carrier: 4, amphibious: 3, combatant: 2, merchant: 2.5, unknown: 1.5);
        public double SubPriorityOfSubmarine = 1;
        public double SubApproachNm = 60, DieselApproachNm = 25, AmbushNm = 15;
        public bool Ambush = true;
        public int SprintTelegraph = BattleOrders.AheadFull, DieselSprintTelegraph = BattleOrders.AheadStandard;
        public double SprintMinutes = 10, DriftMinutes = 4, DieselSprintMinutes = 5, DieselDriftMinutes = 15;
        public int AttackTelegraph = BattleOrders.AheadHalf, EvadeTelegraph = BattleOrders.AheadFull, DieselEvadeTelegraph = BattleOrders.AheadStandard;
        public double TorpedoFireShare = 0.5;
        public int TorpedoSalvo = 2, TorpedoSalvoHvu = 3;
        public double ReattackMinutes = 6, EvadeMinutes = 8, SubHuntedNm = 6;
        public bool PressWhenHunted;
        public double SubWithdrawDamage = 0.35, DieselWithdrawBattery = 0.3;
        public bool AttackBelowLayer = true;
        public double SubStaleMinutes = 20, SubSearchMinutes = 30;
        public bool SubsHuntSubs;
        // ((1.0.1 subharpoon; a player: "I love fishing for Harpoon strikes from submarines with a Udaloy") SubMissileHuntBackAsw: a boat
        // not yet found keeps its anti-ship missiles off a force whose ASW (its ships' ratings as its side knows them, summed) is at least
        // this, unless its target is worth giving itself away for (SubCommander.HoldsMissiles). A Udaloy is rated 7, a Perry 5.
        public double SubMissileHuntBackAsw = 5;
        // ((1.0.1 subharpoon) SubHuntBackNm: only the force's ships within this of the boat count (its helicopters' reach): an
        // SSGN 100-250 nm off a Perry group fires as before.)
        public double SubHuntBackNm = 60;
        // (Package D, ASW: AswCommander; the plan: "a detected sub is hunted together by helicopters (dipping, buoys), patrol aircraft and
        // ships (the game assigns only ships); hunts give up after a doctrine time")
        // - HuntGiveUpMinutes: a hunt is given up once its side has held nothing of the submarine for so long; MaxHunts at once;
        // - HuntReachNm: its ASW groups within that of the datum hunt it (a blockade's or a hunt's within its charge reach, a convoy's
        //   escort only within its leash), HuntGroups of them a hunt; HuntTelegraph near the datum (sonar speed), Ahead Full beyond
        //   AswCommander.HuntSlowNm; its ships' active sonars on within ActiveSonarNm of the datum;
        // - HelosPerHunt dipping helicopters from decks within HeloReachNm, keeping HeloReserve aboard each deck; MpaPerHunt patrol
        //   aircraft (a search of the air commander's within MpaPullNm pulled in first), BuoysPerLine sonobuoys BuoySpacingNm apart, a
        //   helicopter's DipsPerPattern dips; an aircraft attacks a live track again no sooner than AswReattackMinutes;
        // - SubEscapeKn: how fast it reckons a submarine slips away from its datum (the furthest-on circle).
        public double HuntGiveUpMinutes = 45, HuntReachNm = 25;
        public int MaxHunts = 2, HuntGroups = 1, HuntTelegraph = BattleOrders.AheadHalf;
        public double ActiveSonarNm = 10;
        public int HelosPerHunt = 2, HeloReserve, MpaPerHunt = 1, BuoysPerLine = 6, DipsPerPattern = 4;
        public double HeloReachNm = 40, MpaPullNm = 80, BuoySpacingNm = 2.5, AswReattackMinutes = 4, SubEscapeKn = 6;
        // (Package E, 1985 naval doctrine: imperfect coordination, missile-boat dash, kill the archer,
        // defensive helm and deception)
        // - TotJitterSeconds: each shooter's launch is off the plan by up to half that either way (JitterSeconds: no navy's salvo arrived to
        //   the second; the US Navy's NTDS ships 20 s, the VMF's 60, a PLAN flotilla's 90);
        // - SsgnTrails: its SSGNs keep trailing a carrier group they know of at SubCommander.SsgnCloseShare of their missiles' reach until
        //   the salvo, rather than hold a box where they came into reach (the Echo II's and Oscar's anti-carrier practice);
        // - InfersCarrier: an unidentified ship at the centre of a formation its side has classified counts at InferredCarrierShare of a
        //   carrier's priority (PriorityOf(picture, contact): its own tracks only);
        // - MissileBoatDash: a group of small missile boats only (UnitPicture.SmallCraft: the catalogue's type) within DashHomeNm of a port
        //   of its side, holding or in ambush, closes at flank speed at DashOdds or better whatever the range gap (no stand-off), fires
        //   everything (its doctrine keeps no reserve) and runs home;
        // - KillsArchers: its fighters' intercepts take identified scouts (patrol, reconnaissance aircraft) first, and its strikes put an
        //   identified ship shadowing its groups (BattleOdds.Shadowing) at a carrier's priority;
        // - SplitsCap: with no threat known, its CAP splits over the two likeliest axes (the enemy's nearest bases, else its last contacts);
        // - DefensiveHelm: a group seeing a missile coming turns its leader to put the threat DefensiveOffBowDeg off the bow (its CIWS and
        //   launchers unmasked; the formation turns with it);
        // - Decoys: a carrier group its side has a threat axis for is silent while one picket escort DecoyNm out toward the threat radiates.
        public double TotJitterSeconds;
        public bool SsgnTrails, InfersCarrier;
        public bool MissileBoatDash;
        public double DashHomeNm = 120, DashOdds = 1;
        public bool KillsArchers, SplitsCap;
        public bool DefensiveHelm = true;
        public double DefensiveOffBowDeg = 35;
        public bool Decoys;
        public double DecoyNm = 25;
        public const double InferredCarrierShare = 0.8;
        // (Package F, the carrier ops commander: DeckCommander, which decides
        // what goes up, what stays up and organises all of the aircraft) Each deck's standing air plan, as far as the deck holds the aircraft:
        // - AewUp / AewUpThreat: AEW aircraft on station, quiet / with the enemy known (the US Navy's E-2C always up, two under threat);
        // - CapUp / CapUpThreat: CAP fighters on station (the US Navy's two pairs on its two axes; a Kiev's Yak-38s only under threat);
        // - AlertUp / AlertUpThreat: fighters readied on deck and held for a scramble (Alert 5: the game's own ready-up done, its launch
        //   held); FighterReserve: fighters kept aboard (Alert 30), never given to strikes, escorts or searches;
        // - MpaUp: a patrol aircraft on station (an S-3, a P-3, an Il-38) from a deck that holds one;
        // - ScramblePerRaider: interceptors up for each raider its side holds (the game's own MaintainAirDefence: about one for two);
        // - ReliefMarginMinutes: a station's relief is up and on station this long before the aircraft it relieves reaches its bingo;
        // - ScoutThreatNm / ScoutFleeNm: a scout seeing hostile fighters closing within ScoutThreatNm backs off ScoutFleeNm at full speed;
        //   ScoutsUnderCap: its AEW and patrol stations kept inside its CAP's radius, its scouts running home under it, its fighters going
        //   for fighters heading for them (US Navy, JMSDF, RAN, NATO; the Soviet Bear-D flew alone, replaced when lost).
        public int AewUp = 1, AewUpThreat = 1, CapUp = 2, CapUpThreat = 4, AlertUp = 2, AlertUpThreat = 2, FighterReserve, MpaUp = 1;
        public double ScramblePerRaider = 0.5, ReliefMarginMinutes = 10, ScoutThreatNm = 60, ScoutFleeNm = 50;
        public bool ScoutsUnderCap;
        // ((Package F: which loadouts are readied: strike / CAP / ASW mix by doctrine and threat) StrikeReadyShare: the
        // share of a deck's strike aircraft kept readied in their strike loadout once an enemy surface force is known (its strikes sized from
        // them; the rest kept back); AswHelosReady / AswMpaReady: helicopters and patrol aircraft kept readied for the hunts, quiet / with a
        // submarine known (the Soviets' Ka-25s and Ka-27s the most).)
        public double StrikeReadyShare = 0.6;
        // ((0.26, auto-resolve 10d C: carriers and their lethality) StrikeWaveShare: the share of a
        // carrier's strike aircraft her first wave flies in the auto-resolve (WeaponExchange.AirWing): the US Navy's 60 %, the Soviets' and any
        // other navy's 50 %; her next waves go once StrikeReadyShare of them are ready (WeaponExchange.Waves).)
        public double StrikeWaveShare = 0.5;
        public int AswHelosReady = 1, AswHelosReadyThreat = 2, AswMpaReady, AswMpaReadyThreat = 1;
        // (Package H, the side plan and threat-axis formations: SidePlan, ThreatStations: an operations layer giving
        // groups roles (main effort, support, screen, decoy) and concentrating weak groups before engaging; escorts re-stationed on the
        // threat axis (pickets toward the air threat, ASW screen ahead, high-value units in the centre))
        // - RoleDwellMinutes: a group keeps its role that long before another (but for a role it can no longer hold: its main effort gone,
        //   its high-value group gone, no target); RoleStick: another group takes the main effort only scoring that many times the current;
        // - SupportRoleNm: a support group (and a pair's partner) adds its strength to its main effort's odds, and they to its, within that
        //   (beyond the doctrine's SupportNm, which any fighting group within adds);
        // - ScreensFirst: a side with a high-value group (a carrier's, a landing, an unescorted convoy) and a threat known gives it a screen
        //   before it picks its main effort (the US Navy's, the JMSDF's, the RAN's, NATO's: the battle group's defence first); ScreenNm: the
        //   screen's post, out toward the threat from it (half the threat's distance at most), ScreenLeashNm: how far from its post the
        //   screen goes for a target (it never leaves its post for the odds), ScreenReachNm: the groups within that of the HVU may screen it;
        // - Feints: a spare cheap group (FeintShare of its main effort's strength at most) shows itself on another axis, FeintOffsetDeg off
        //   the main effort's from the target, FeintNm out (outside the target's reach and its margin at least), radiating, to draw its CAP
        //   and strikes; it accepts lower odds (it never closes) but withdraws early: under attack, hit, or something able to reach it at
        //   less than its CloseOdds (the VMF's and the US Navy's deception);
        // - ConcentrateNm: two groups that can't win alone (under CloseOdds against the priority target's force) and can together, within
        //   that of each other, join at a rendezvous on deep water between them before they engage; JoinsAllies: across the doctrine's
        //   nations (NATO's), else of one nation only, but the Soviets and the PLAN together (MayJoin);
        // - AawPickets AAW ships AawPicketNm out toward the air threat (a group with a high-value unit, or four ships or more; its best AAW
        //   ship staying InnerAawNm out on that axis with the HVU), ASW escorts AswScreenNm ahead on the course (toward the submarine
        //   threat when one is known), the HVUs in the centre; re-stationed only for an axis turned 45 deg after RestationMinutes.
        public double RoleDwellMinutes = 12, RoleStick = 1.3, SupportRoleNm = 40;
        public bool ScreensFirst;
        public double ScreenNm = 20, ScreenLeashNm = 15, ScreenReachNm = 80;
        public bool Feints;
        public double FeintNm = 80, FeintShare = 0.5, FeintOffsetDeg = 70;
        public double ConcentrateNm = 60;
        public bool JoinsAllies;
        public int AawPickets = 1;
        public double AawPicketNm = 12, InnerAawNm = 3, AswScreenNm = 4, RestationMinutes = 10;
        // (Package I, campaign value, damaged ships and crews)
        // - RiskAversion: how much what a group is worth to the campaign, against what it would fight, weighs on its odds' thresholds
        //   (CampaignValue.Risk: the exponent on our value over theirs; 0: not at all). The Soviets' lowest (a first-salvo navy, its
        //   cruisers built to be traded for a carrier, and the larger fleet), the PLAN's and the coastal navies' low (cheap boats, fought
        //   near home), the US Navy's higher (every carrier group a national asset, the Maritime Strategy's offensive notwithstanding),
        //   the JMSDF's, NATO's and the RAN's highest (small fleets, each ship hard to replace in a war's time);
        // - DetachDamage: a ship of a group that has taken that much in this battle is sent home with one escort (Detachments), the group
        //   going on with its task; EscortReturnNm: the escort turns back for its group once its cripple is that far from every enemy ship
        //   its side knows of (0: it stays with it all the way home: the US Navy's, the JMSDF's, the RAN's and NATO's habit of never
        //   leaving a damaged ship alone); DetachLastHvuEscort: it may take the last escort of a carrier's or a landing's group (none does);
        // - CrewBaseline: its navy's crews in 1985 (CrewSkills' table; the Atlantic 1972 navies by the same).
        public double RiskAversion = 0.25;
        public double DetachDamage = 0.4, EscortReturnNm = 60;
        public bool DetachLastHvuEscort;
        public CrewSkill CrewBaseline = CrewSkill.Trained;
        // (Package J, strikes on bases, SEAD, weather and night)
        // - Fields: when the other side's airfields in the battle are strike targets (FieldStrikes): Rarely (only one that threatens the
        //   fleet, and only once no ship can be struck: the PLAN's, the coastal navies'), ThreatOnly (one that threatens the fleet, weighed
        //   among the ships at FieldThreatPriority: the VMF's anti-airfield raids, after the carrier), Alpha (one that threatens weighed so,
        //   and a quiet one at FieldPriority once no ship can be struck: the US Navy's alpha strikes on fields when no fleet target, or to
        //   suppress land-based air); FieldThreatNm: a field threatens when strike aircraft were seen on it or over it (its campaign intel,
        //   its own table) and it is within that of its groups or decks;
        // - Sead: its strikes facing radiating SAMs it holds on ESM take anti-radiation shooters (SeadPlanner), SeadPerEmitter a radar,
        //   MaxSead in all, their missiles timed to arrive SeadLeadSeconds before the strike's;
        // - HeloMaxSeaState: above it its hunts launch no helicopters and call their dipping ones home (the 1985 rule of thumb: an SH-3,
        //   an SH-60, a Ka-27 dipped and recovered to about sea state 5 or 6); SmallCraftMaxSeaState: above it its missile boats don't
        //   dash (a Type 021 or an Osa slows and can't hold a firing solution in a heavy sea; a Tarantul or Nanuchka a state more);
        // - NightAttack: its submarines and missile boats, unseen, wait for darkness if it comes within NightWaitMinutes (the VMF's, the
        //   PLAN's and the coastal navies' night-attack doctrine: the dark hides the periscope and the small craft).
        public FieldHabit Fields = FieldHabit.Alpha;
        public double FieldPriority = 1.5, FieldThreatPriority = 2.5, FieldThreatNm = 200;
        public bool Sead = true;
        public double SeadLeadSeconds = 90;
        public int SeadPerEmitter = 2, MaxSead = 4;
        public int HeloMaxSeaState = 6, SmallCraftMaxSeaState = 4;
        public bool NightAttack;
        public double NightWaitMinutes;
        // (Package K, electronic warfare: ElectronicWarfare)
        // - SweepOnMinutes / SweepOffMinutes: its searches', patrol stations' and spotters' radars in on/off sweeps (0 off: continuous); a
        //   scout whose radar is its targeting (the Tu-95RT, ElectronicWarfare.TargetingScouts) radiates whatever its doctrine;
        //   ScoutQuietNm: a scout of a silent group radiates only once that far from it (its radar doesn't give the group away);
        // - StandOffJamming: its strikes take their jammers (EW aircraft: the EA-6B, the Tu-16P), JammersPerStrike of them, orbiting
        //   JamStandOffNm from the target (outside its SAMs as its side knows them) JamOffsetDeg beside the raid's axis, jamming from
        //   JamLeadMinutes before the raid reaches its launch point (or its SEAD's shot); the strike held on deck for them JamHoldMinutes at most;
        // - StrobeWarning: a jamming strobe on its ships or aircraft is a raid warning (the deck plan's raid level, radars on to burn
        //   through and defend); BurnThrough: its CAP pushed out along the strobe (closer: its radars burn through) when it has fighters
        //   up; StrobeRangeNm: how far down a single strobe it takes the jammer to be (a cross-fix of two gives the place);
        // - EsmSalvoShare: its salvos on a track held by ESM alone (a radiating ship heard, not seen) sized as on a stale one, fired at the
        //   ESM fix (the seekers search; 0: none on ESM alone); EsmRadarsOff: its shooters keep their radars off until they have fired;
        // - ShipJamming: its ships' own offensive jammers on a raid within ShipJamNm or a missile seen coming (off again after, jamming
        //   gives the ship away); DecoyJams: its decoy picket (package E) jams toward the threat too, the carrier silent behind it.
        public double SweepOnMinutes = 2, SweepOffMinutes = 4, ScoutQuietNm = 50;
        public bool StandOffJamming = true;
        public int JammersPerStrike = 1;
        public double JamStandOffNm = 40, JamOffsetDeg = 30, JamLeadMinutes = 5, JamHoldMinutes = 15;
        public bool StrobeWarning = true, BurnThrough = true;
        public double StrobeRangeNm = 60;
        public double EsmSalvoShare = 0.5;
        public bool EsmRadarsOff = true;
        public bool ShipJamming = true, DecoyJams;
        public double ShipJamNm = 60;
        // (Package L2, landings, convoys, context, identification)
        // - ObjectiveMinutes: how long a landing or a convoy held off by a strong enemy waits, from when it was first held off, before it turns
        //   home (GroupPicture.HoldOffMinutes; never measured from the battle's start); ObjectiveHoldOdds: below these odds against what can reach it, it holds out of reach (back on at
        //   these and the hysteresis); ObjectiveLossShare: that share of its landing ships or merchants lost, it turns home at once;
        //   ObjectiveThreatFactor: a contact able to reach one of its landings or convoys weighs that much more as a strike's target;
        // - IdRingNm: its fighters go to identify an unknown air contact within that of its ships or decks (the game's Identify: AI
        //   _objectToIdentify); ScoutInvestigateNm: a search aircraft goes to identify an unidentified ship within that of it, then shadows it;
        // - HeloSamMarginNm: a radar helicopter put out for over-the-horizon targeting (AirCommander.OthHelos) stays that far outside the
        //   target's SAMs; HeloFighterNm: its helicopters drawn back toward their ships when hostile fighters close within that.
        //   (OthHeloNm, read by nothing, removed: OthHelos places the helicopter by its own constants.)
        public double ObjectiveMinutes = 60, ObjectiveHoldOdds = 1.0, ObjectiveLossShare = 0.5, ObjectiveThreatFactor = 1.5;
        public double IdRingNm = 60, ScoutInvestigateNm = 40;
        public double HeloSamMarginNm = 5, HeloFighterNm = 40;
        // - ObjectiveDatumMinutes: a campaign report (BattlePicture.Datums) younger than this, its strike reach across a landing's or a convoy's
        //   way, has it sail round that reach (BattleCommander.Detour; press on unless seen: never a hold-off on a report
        //   alone); OthWaitMinutes: a salvo on a stale or ESM-only track waits
        //   that long for its over-the-horizon helicopter's live track (SalvoPlanner.OthWaiting), never under attack.
        public double ObjectiveDatumMinutes = 180, OthWaitMinutes = 15;

        // ((Package H) Whether groups of these two nations may join up: one nation; the Soviets and the PLAN; the
        // nations of one doctrine that JoinsAllies (NATO's).)
        public static bool MayJoin(string a, string b)
        {
            string x = (a ?? "").Trim().ToUpperInvariant(), y = (b ?? "").Trim().ToUpperInvariant();
            if (x == y)
                return true;
            Doctrine dx = Of(a), dy = Of(b);
            if (dx == dy && dx.JoinsAllies)
                return true;
            return (dx == Soviet || dx == Chinese) && (dy == Soviet || dy == Chinese);
        }

        public double PriorityOf(ContactRole role) => Priority.TryGetValue(role, out double weight) ? weight : 1;

        // (Package D) What its submarines go for: a surface contact by its role (unknown: not identified), a submarine contact by
        // SubPriorityOfSubmarine. ((Package E) With its side's picture, an unidentified ship at a formation's centre inferred a carrier for
        // a doctrine that InfersCarrier, as PriorityOf.)
        public double SubPriorityOf(ContactPicture contact, BattlePicture picture = null)
        {
            if (contact.Kind == TrackKind.Submarine)
                return SubPriorityOfSubmarine;
            double weight = SubPriority.TryGetValue(contact.Identified ? contact.Role : ContactRole.Unknown, out double w) ? w : 1;
            if (picture != null && !contact.Identified && InfersCarrier && BattleOdds.AtFormationCentre(picture, this, contact))
                weight = Math.Max(weight, InferredCarrierShare * (SubPriority.TryGetValue(ContactRole.Carrier, out double carrier) ? carrier : 1));
            return weight;
        }

        // The doctrine of a nation (the campaign's "nation", BattleUnit.Nation): the Soviet Union's, China's, the US's, Japan's,
        // Australia's; ((package E) NATO's blue-water navies; the coastal navies, the campaigns' names for them and the common others);
        // any other the generic one (Iceland's coast guard, a neutral).
        public static Doctrine Of(string nation)
        {
            switch ((nation ?? "").Trim().ToUpperInvariant())
            {
                case "SOVIET":
                case "USSR":
                    return Soviet;
                case "CHINA":
                case "PRC":
                    return Chinese;
                case "US":
                case "USA":
                    return UsNavy;
                case "JAPAN":
                    return Japanese;
                case "AUSTRALIA":
                    return Australian;
                case "UK":
                case "NETHERLANDS":
                case "CANADA":
                case "FRANCE":
                case "ITALY":
                case "SPAIN":
                case "PORTUGAL":
                    return Nato;
                case "NORWAY":
                case "DENMARK":
                case "GERMANY":
                case "WEST GERMANY":
                case "FRG":
                case "GREECE":
                case "TURKEY":
                case "POLAND":
                case "DDR":
                case "GDR":
                case "EAST GERMANY":
                case "BULGARIA":
                case "ROMANIA":
                case "EGYPT":
                case "SYRIA":
                case "ROC":
                case "TAIWAN":
                case "SOUTH_KOREA":
                case "SOUTH KOREA":
                case "ROK":
                case "INDONESIA":
                case "MALAYSIA":
                case "SINGAPORE":
                case "PHILIPPINES":
                    return Coastal;
                default:
                    return Generic;
            }
        }

        // ((Package E:imperfect coordination) A shooter's launch off its planned time, in seconds: within half the
        // doctrine's TotJitterSeconds either way, drawn from `seed` (its shooter, salvo and target: the same on every look, so a salvo
        // re-timed at the half-second watcher keeps its error, and tests are stable). 0 for a doctrine with none. ((Package
        // E) Within half of EffectiveJitterSeconds: TotJitterSeconds, never more than half the window, so that with the ripple cut
        // to SalvoPlanner.RippleWindow every doctrine's salvo stays within its window (the PLAN's 90 s jitter in its 120 s window: 60 s).)
        public double EffectiveJitterSeconds => Math.Max(0, Math.Min(TotJitterSeconds, TotWindowSeconds / 2));

        public double JitterSeconds(string seed)
        {
            if (EffectiveJitterSeconds <= 0)
                return 0;
            // (FNV-1a: string.GetHashCode differs between runs on .NET.)
            uint hash = 2166136261;
            foreach (char ch in seed ?? "")
                hash = (hash ^ ch) * 16777619;
            return ((hash % 10001) / 10000.0 - 0.5) * EffectiveJitterSeconds;
        }

        // ((Package E:Soviet inference) What it goes for first, with its side's picture: an identified contact by its
        // role; an unidentified one by the Unknown weight, but a doctrine that InfersCarrier takes one in the middle of a formation its side
        // has classified (BattleOdds.AtFormationCentre: its own tracks only) at InferredCarrierShare of the carrier's weight.
        public double PriorityOf(BattlePicture picture, ContactPicture contact)
        {
            double weight = PriorityOf(contact.Identified ? contact.Role : ContactRole.Unknown);
            return !contact.Identified && InfersCarrier && BattleOdds.AtFormationCentre(picture, this, contact)
                ? Math.Max(weight, InferredCarrierShare * PriorityOf(ContactRole.Carrier)) : weight;
        }

        private static Dictionary<ContactRole, double> Weights(double carrier, double amphibious, double combatant, double merchant, double unknown) =>
            new Dictionary<ContactRole, double>
            {
                [ContactRole.Carrier] = carrier, [ContactRole.Amphibious] = amphibious, [ContactRole.Combatant] = combatant,
                [ContactRole.Merchant] = merchant, [ContactRole.Unknown] = unknown,
            };

        // Middle-of-the-road values (the plan's "Generic"): any nation with no table of its own (the Atlantic 1972 navies for now).
        public static readonly Doctrine Generic = new Doctrine
        {
            Name = "generic", CloseOdds = 1.4, WithdrawOdds = 0.6, Hysteresis = 0.15, MinDwellMinutes = 8,
            // ((Package E:"the missile reserve equals the withdraw threshold, so a group withdraws right after its
            // first salvo") It leaves at a tenth of its missiles, below the quarter its salvos keep back: the reserve is for a second salvo.)
            OpportunityOdds = 1.8, OpportunityReachNm = 40, DamageWithdraw = 0.45, MissilesWithdraw = 0.10,
            CloseFraction = 0.8, StandOffMarginNm = 10, ShadowNm = 25, SearchMinutes = 30, StaleMinutes = 20, Shadows = false,
            UnknownFactor = 1.25, SupportNm = 25, SilentUnseen = true, RadiateToAttack = true, FallsBackHome = false,
            Priority = Weights(carrier: 3, amphibious: 3, combatant: 2, merchant: 1, unknown: 1.5),
            // (Package B) Salvos sized to the target, fired when ready, timed to arrive within 90 s; a quarter kept back; half a salvo on a
            // track up to 3 min stale; ((package E) each shooter's launch off the plan by up to 22 s either way).
            SalvoFactor = 2, HoldsFireToMass = false, TotWindowSeconds = 90, SalvoReserve = 0.25, AllInOnCarrier = false, MinSalvo = 2,
            // ((0.26, auto-resolve step 6) SAMs: 15 % kept for later raids, shoot-look-shoot.)
            SamKeep = 0.15, SamRipple = false, SamRippleVsFast = false,
            StaleSalvoShare = 0.5, SalvoStaleMinutes = 3, AssessMinutes = 2, TotJitterSeconds = 45,
            // (Package C) Middle of the road: strikes sized as its salvos, a track up to 5 min old, 60 % of the package ready, one strike at
            // a time, the target again after 40 min; half an escort a striker against known fighters; CAP 50 nm out, raids met 80 nm off;
            // AEW, then patrol and reconnaissance aircraft, then fighters search after 10 min without a track.
            StrikeFactor = 2, BombersPerAaw = 1, StrikeStaleMinutes = 5, StrikeAbortStaleMinutes = 15, MinStrikeShare = 0.6, RestrikeMinutes = 40, MaxStrikes = 1,
            EscortRatio = 0.5, CapReserve = 2, CapAttrition = 0.4, CapNm = 50, InterceptNm = 80, ScoutAfterMinutes = 10, ScoutEveryMinutes = 30, ScoutsUp = 2,
            ScoutPreference = new[] { AirScout.Aew, AirScout.Mpa, AirScout.Recon, AirScout.Fighter }, NightOps = true,
            // (Package D) Middle of the road: its boats go after a carrier or a landing first, nuclear ones out to 60 nm, diesel ones 25
            // (lying in ambush for a faster target within 15 nm), firing within half their torpedoes' range, two a shot (three at a carrier
            // or an amphibious ship); hunts given up after 45 min, one ASW group and two helicopters a hunt.
            SubPriority = Weights(carrier: 4, amphibious: 3, combatant: 2, merchant: 2.5, unknown: 1.5), SubPriorityOfSubmarine = 1,
            SubApproachNm = 60, DieselApproachNm = 25, Ambush = true, AmbushNm = 15,
            SprintTelegraph = BattleOrders.AheadFull, DieselSprintTelegraph = BattleOrders.AheadStandard, SprintMinutes = 10, DriftMinutes = 4, DieselSprintMinutes = 5, DieselDriftMinutes = 15,
            AttackTelegraph = BattleOrders.AheadHalf, EvadeTelegraph = BattleOrders.AheadFull, DieselEvadeTelegraph = BattleOrders.AheadStandard,
            TorpedoFireShare = 0.5, TorpedoSalvo = 2, TorpedoSalvoHvu = 3, ReattackMinutes = 6, EvadeMinutes = 8, SubHuntedNm = 6, PressWhenHunted = false,
            SubWithdrawDamage = 0.35, DieselWithdrawBattery = 0.3, AttackBelowLayer = true, SubStaleMinutes = 20, SubSearchMinutes = 30, SubsHuntSubs = false,
            HuntGiveUpMinutes = 45, HuntReachNm = 25, MaxHunts = 2, HuntGroups = 1, HuntTelegraph = BattleOrders.AheadHalf, ActiveSonarNm = 10,
            HelosPerHunt = 2, HeloReserve = 0, MpaPerHunt = 1, BuoysPerLine = 6, DipsPerPattern = 4, HeloReachNm = 40, MpaPullNm = 80, BuoySpacingNm = 2.5,
            AswReattackMinutes = 4, SubEscapeKn = 6,
            // (Package H) Middle of the road: roles kept 12 min, support within 40 nm, a screen 20 nm out, no feint; weak groups within 60 nm
            // join up; one AAW picket 12 nm out, ASW escorts 4 nm ahead.
            RoleDwellMinutes = 12, RoleStick = 1.3, SupportRoleNm = 40, ScreensFirst = false, ScreenNm = 20, ScreenLeashNm = 15, ScreenReachNm = 80,
            Feints = false, ConcentrateNm = 60, JoinsAllies = false, AawPickets = 1, AawPicketNm = 12, InnerAawNm = 3, AswScreenNm = 4, RestationMinutes = 10,
            // (Package I) Middle of the road: value weighed at the quarter power; a ship 40 % damaged sent home, its escort back once it is
            // 60 nm clear; Trained crews.
            RiskAversion = 0.25, DetachDamage = 0.4, EscortReturnNm = 60, DetachLastHvuEscort = false, CrewBaseline = CrewSkill.Trained,
            // (Package J) Middle of the road: a threatening field weighed as a warship and a half, a quiet one once no ship can be struck;
            // SEAD where its decks hold ARMs, their missiles 90 s ahead of the strike's; helicopters to sea state 6, missile boats to 4; no
            // night habit.
            Fields = FieldHabit.Alpha, FieldPriority = 1.5, FieldThreatPriority = 2.5, FieldThreatNm = 200, Sead = true, SeadLeadSeconds = 90, SeadPerEmitter = 2, MaxSead = 4,
            HeloMaxSeaState = 6, SmallCraftMaxSeaState = 4, NightAttack = false, NightWaitMinutes = 0,
            // (Package K) Middle of the road (the field defaults): sweeps of two minutes every six, a scout 50 nm from a silent group before
            // it radiates; one jammer a strike, 40 nm out, 30 deg off the raid's axis, five minutes ahead; half a salvo on an ESM-only track,
            // radars off until it fires; its ships jam a raid within 60 nm.
        };

        // VMF: carrier first, then amphibious, then SAG; presses on (closes at lower odds, leaves at heavier damage), leaves when its
        // missiles are gone; a shadowing tattletale; silent until it attacks, then emits freely; masses its first salvo (package B).
        public static readonly Doctrine Soviet = new Doctrine
        {
            Name = "Soviet", CloseOdds = 1.2, WithdrawOdds = 0.5, Hysteresis = 0.15, MinDwellMinutes = 10,
            // ((Package E) It leaves at half its strength knocked out, not 60 %: a VMF group that has lost half is no
            // longer a strike force, and its commanders were expected to save what was left for the next salvo.)
            OpportunityOdds = 1.6, OpportunityReachNm = 60, DamageWithdraw = 0.5, MissilesWithdraw = 0,
            CloseFraction = 0.85, StandOffMarginNm = 10, ShadowNm = 20, SearchMinutes = 40, StaleMinutes = 20, Shadows = true,
            UnknownFactor = 1.25, SupportNm = 30, SilentUnseen = true, RadiateToAttack = true, FallsBackHome = false,
            Priority = Weights(carrier: 4, amphibious: 3, combatant: 2, merchant: 1, unknown: 1.5),
            // (Package B) The VMF's saturation attack: three missiles a point of air defence, at least four; the first salvo held until its
            // shooters still closing are in range (20 min at most) and timed to arrive within two minutes ((package E)
            // not one: a regiment's and a group's missiles from several platforms were planned to a window of minutes, not seconds); each
            // shooter's launch off the plan by up to half a minute either way (TotJitterSeconds 60: voice and Kasatka-era data links, not
            // NTDS); everything at a carrier, a fifth kept back otherwise; never at a stale track (it fires on live targeting data: a
            // tattletale's, a Bear-D's); the result looked at 3 min after it arrives.
            SalvoFactor = 3, HoldsFireToMass = true, MassHoldMinutes = 20, TotWindowSeconds = 120, SalvoReserve = 0.2, AllInOnCarrier = true,
            // ((0.26, auto-resolve step 6) SAMs: 10 % kept for later raids, a ripple of two at each target.)
            SamKeep = 0.10, SamRipple = true, SamRippleVsFast = true,
            MinSalvo = 4, StaleSalvoShare = 0, SalvoStaleMinutes = 0, AssessMinutes = 3, TotJitterSeconds = 60,
            // ((Package E) Its SSGNs (Echo II, Charlie, Oscar) trail a carrier group they know of at their missiles'
            // reach until the salvo (SsgnTrails), and an unidentified ship in the middle of a formation it has classified is taken for the
            // carrier it screens (InfersCarrier: the VMF's targeting practice; its own tracks only).
            SsgnTrails = true, InfersCarrier = true,
            // (Package C) Naval aviation's regimental strike: three missiles a point of air defence (as its salvos), launched only on live
            // targeting (a Bear-D's, a tattletale's) and only once three quarters of the regiment is ready, everything at a carrier, one
            // strike at a time; Backfires and Badgers flew mostly unescorted (a quarter of an escort a striker, more strikers against
            // fighters); the Kiev's Yak-38s keep a short CAP (25 nm) and meet raids 60 nm off; a reconnaissance aircraft (the Bear-D)
            // first, searching at once and every half hour; it strikes at night (the regiments' radar bombers). ((Package
            // E) A strike on its way is called back only once its target's track is 25 min stale, not 15: a regiment's raid flew a
            // long leg on the last fix and found the carrier with its own radars.)
            StrikeFactor = 3, BombersPerAaw = 1, StrikeStaleMinutes = 0, StrikeAbortStaleMinutes = 25, MinStrikeShare = 0.75, RestrikeMinutes = 45, MaxStrikes = 1,
            DatumStrikeMinutes = 20,
            EscortRatio = 0.25, CapReserve = 2, CapAttrition = 0.5, CapNm = 25, InterceptNm = 60, ScoutAfterMinutes = 0, ScoutEveryMinutes = 30, ScoutsUp = 2,
            ScoutPreference = new[] { AirScout.Recon, AirScout.Mpa, AirScout.Aew, AirScout.Fighter }, NightOps = true,
            // (Package D, the task's doctrine: "Soviet subs as part of combined-arms strikes (SSGN with B), Kilos/Foxtrots ambush near home and
            // on approaches") The carrier above all (the anti-carrier mission), then the landing; its SSNs and SSGNs range out to 80 nm,
            // its Kilos and Foxtrots 25 nm, ambushing on the enemy's track within 15; it presses an attack when hunted once in range,
            // four torpedoes at a carrier, firing at 60 % of their range (the 65-cm and 53-cm wakehomers' long reach); active sonars early
            // (its Krivaks and Udaloys went active), helicopters (Ka-25/27) from every deck, the hunt given up after 40 min. ((Package E)
            // Its Victors hunt the enemy's submarines too (their bastion-defence and anti-SSN role, SubsHuntSubs: its
            // nuclear boats only), a submarine contact weighed as a combatant's 2.)
            SubPriority = Weights(carrier: 5, amphibious: 3, combatant: 1.5, merchant: 2.5, unknown: 1.5), SubPriorityOfSubmarine = 2,
            SubApproachNm = 80, DieselApproachNm = 25, Ambush = true, AmbushNm = 15,
            SprintTelegraph = BattleOrders.AheadFull, DieselSprintTelegraph = BattleOrders.AheadStandard, SprintMinutes = 12, DriftMinutes = 3, DieselSprintMinutes = 5, DieselDriftMinutes = 15,
            AttackTelegraph = BattleOrders.AheadHalf, EvadeTelegraph = BattleOrders.AheadFull, DieselEvadeTelegraph = BattleOrders.AheadStandard,
            TorpedoFireShare = 0.6, TorpedoSalvo = 2, TorpedoSalvoHvu = 4, ReattackMinutes = 6, EvadeMinutes = 8, SubHuntedNm = 6, PressWhenHunted = true,
            SubWithdrawDamage = 0.4, DieselWithdrawBattery = 0.3, AttackBelowLayer = false, SubStaleMinutes = 20, SubSearchMinutes = 30, SubsHuntSubs = true,
            HuntGiveUpMinutes = 40, HuntReachNm = 25, MaxHunts = 2, HuntGroups = 2, HuntTelegraph = BattleOrders.AheadStandard, ActiveSonarNm = 15,
            HelosPerHunt = 2, HeloReserve = 0, MpaPerHunt = 1, BuoysPerLine = 6, DipsPerPattern = 4, HeloReachNm = 50, MpaPullNm = 80, BuoySpacingNm = 2.5,
            AswReattackMinutes = 4, SubEscapeKn = 6,
            // ((Package F) No AEW at sea (the Ka-25Ts targets, it doesn't warn); a Kiev's few Yak-38s fly a short CAP only once the enemy is
            // known, two on deck alert meanwhile; a field's Il-38 or Tu-142 on patrol; its Bear-Ds fly alone, backing off early (80 nm:
            // big and slow) and replaced when lost.)
            AewUp = 0, AewUpThreat = 0, CapUp = 0, CapUpThreat = 2, AlertUp = 2, AlertUpThreat = 2, FighterReserve = 0, MpaUp = 1,
            ScramblePerRaider = 0.5, ScoutThreatNm = 80, ScoutFleeNm = 60, ScoutsUnderCap = false,
            StrikeReadyShare = 1, AswHelosReady = 2, AswHelosReadyThreat = 4, AswMpaReady = 1, AswMpaReadyThreat = 2,
            // ((0.26, auto-resolve 10d C) Half her strike aircraft in the auto-resolve's first wave.)
            StrikeWaveShare = 0.5,
            // (Package H) The attack first (no screen before the main effort); a spare cheap group feints 90 nm out, 70 deg off the main
            // axis, radiating (the VMF's demonstrative group drawing the carrier's air); groups within 80 nm concentrate, support within 50;
            // roles kept 15 min; an AAW ship 15 nm out toward the air threat, the ASW ships 5 nm ahead.
            RoleDwellMinutes = 15, SupportRoleNm = 50, ScreensFirst = false, ScreenNm = 25, Feints = true, FeintNm = 90, FeintShare = 0.5, FeintOffsetDeg = 70,
            ConcentrateNm = 80, AawPickets = 1, AawPicketNm = 15, InnerAawNm = 3, AswScreenNm = 5,
            // (Package I) The least risk-averse: a cruiser may be spent for the carrier; a ship sent home only at half its strength gone, its
            // escort back to the fight once it is 80 nm clear (the mission first); Trained crews (conscripts, long-service officers).
            RiskAversion = 0.15, DetachDamage = 0.5, EscortReturnNm = 80, CrewBaseline = CrewSkill.Trained,
            // (Package J) Naval aviation's anti-airfield raid: a field that threatens the fleet (strike aircraft seen on it or over it) is
            // its target after the carrier (3.5, above the landing's 3), a quiet one never; its Su-24s' Kh-58s (AS-11) suppress the radars,
            // two minutes ahead (a regiment's raid, not a seconds-tight TOT); its Ka-25s and Ka-27s dip to sea state 5, its Tarantuls and
            // Nanuchkas dash to 5; its submarines and missile boats, unseen, wait for darkness within 90 min.
            Fields = FieldHabit.ThreatOnly, FieldPriority = 0, FieldThreatPriority = 3.5, FieldThreatNm = 300, Sead = true, SeadLeadSeconds = 120, SeadPerEmitter = 2, MaxSead = 4,
            HeloMaxSeaState = 5, SmallCraftMaxSeaState = 5, NightAttack = true, NightWaitMinutes = 90,
            // (Package K) The Bear-D's Big Bulge radiates the whole time (its targeting for the Kingfishers and the SSGNs, by type); the
            // Il-38's and Tu-142's Berkut in three-minute sweeps, every six; a regiment's raid takes two Tu-16P jammers, orbiting 50 nm out,
            // 20 deg off its axis, jamming from eight minutes before the raid reaches its launch point (a regiment's raid waits 20 min on them); a strobe is a
            // raid warning and its few fighters go out along it; its ships' Rum Tub / Bell jammers on a raid within 80 nm; its SSGNs and
            // Backfires fire on an ESM bearing (the Soviet radar-off attack: three quarters of a salvo, the seekers searching), radars off.
            SweepOnMinutes = 3, SweepOffMinutes = 3, ScoutQuietNm = 60, StandOffJamming = true, JammersPerStrike = 2, JamStandOffNm = 50, JamOffsetDeg = 20,
            JamLeadMinutes = 8, JamHoldMinutes = 20, StrobeWarning = true, BurnThrough = true, StrobeRangeNm = 80, EsmSalvoShare = 0.75, EsmRadarsOff = true,
            ShipJamming = true, DecoyJams = false, ShipJamNm = 80,
        };

        // PLAN: coastal; ambushes near home (a short reach for opportunity), avoids deep-water duels with stronger forces (closes only at
        // good odds, leaves early), falls back toward the coast; silent in ambush; the landing that threatens its coast first.
        public static readonly Doctrine Chinese = new Doctrine
        {
            // ((Package E) Less timid than package A had it: it closes at 1.25 and leaves below 0.6 (a coastal navy
            // fighting in its own waters, under its shore-based air, commits), and goes 40 nm beyond its reach for a target of opportunity
            // (its boats' sorties from the coast reached that far).)
            Name = "Chinese", CloseOdds = 1.25, WithdrawOdds = 0.6, Hysteresis = 0.15, MinDwellMinutes = 10,
            OpportunityOdds = 2.0, OpportunityReachNm = 40, DamageWithdraw = 0.4, MissilesWithdraw = 0.2,
            CloseFraction = 0.8, StandOffMarginNm = 10, ShadowNm = 25, SearchMinutes = 30, StaleMinutes = 20, Shadows = false,
            UnknownFactor = 1.5, SupportNm = 20, SilentUnseen = true, RadiateToAttack = true, FallsBackHome = true,
            Priority = Weights(carrier: 2, amphibious: 3, combatant: 2.5, merchant: 1.5, unknown: 1.5),
            // (Package B, the plan: "short-range SY-1/HY-2 boats fire together when in range") Its boats hold their few missiles until the
            // flotilla is in range (10 min at most) and fire them all together, within two minutes ((package E): a
            // flotilla's boats by voice, not a minute's window), each boat off the plan (TotJitterSeconds 90, cut to half its window: up to 30 s either way, EffectiveJitterSeconds); only
            // on a live track (radar targeting).
            SalvoFactor = 2, HoldsFireToMass = true, MassHoldMinutes = 10, TotWindowSeconds = 120, SalvoReserve = 0, AllInOnCarrier = false,
            // ((0.26, auto-resolve step 6) SAMs: none kept back, a ripple of two at each target.)
            SamKeep = 0, SamRipple = true, SamRippleVsFast = true,
            MinSalvo = 2, StaleSalvoShare = 0, SalvoStaleMinutes = 0, AssessMinutes = 2, TotJitterSeconds = 90,
            // ((Package E) Its missile boats near home dash in at flank speed, fire everything and run home
            // (MissileBoatDash: Huangfens and Hegus within 120 nm of a port of theirs, at even odds or better).
            MissileBoatDash = true, DashHomeNm = 120, DashOdds = 1,
            // (Package C, the plan's "PLAN: little") Shore-based naval aviation, cautious: a live track only, four fifths of the package
            // ready ((package E) not all of it: one aircraft short on a field shouldn't hold a whole raid), half a
            // bomber more a point of air defence, the target again only after an hour; short-ranged fighters as escorts; CAP 15 nm, raids
            // met 40 nm off; a search after 15 min, every 45, one aircraft; no night strikes.
            StrikeFactor = 2, BombersPerAaw = 1.5, StrikeStaleMinutes = 0, StrikeAbortStaleMinutes = 10, MinStrikeShare = 0.8, RestrikeMinutes = 60, MaxStrikes = 1,
            EscortRatio = 0.5, CapReserve = 2, CapAttrition = 0.5, CapNm = 15, InterceptNm = 40, ScoutAfterMinutes = 15, ScoutEveryMinutes = 45, ScoutsUp = 1,
            ScoutPreference = new[] { AirScout.Recon, AirScout.Mpa, AirScout.Fighter }, NightOps = false,
            // (Package D, the task's doctrine: "PLAN diesel ambush near the coast") Its Romeos and Mings lie in ambush close to the coast (15
            // nm for a target, 12 for an ambush), the landing and the convoy first, sprinting slowly on old batteries, closing to 40 % of
            // their straight-running torpedoes' range for a spread of three (four at a landing ship), leaving early on a flat battery;
            // its ASW weak: one group, one helicopter, one patrol aircraft a hunt, given up after 25 min.
            SubPriority = Weights(carrier: 3, amphibious: 4, combatant: 1.5, merchant: 3, unknown: 1.5), SubPriorityOfSubmarine = 0,
            SubApproachNm = 40, DieselApproachNm = 15, Ambush = true, AmbushNm = 12,
            SprintTelegraph = BattleOrders.AheadStandard, DieselSprintTelegraph = BattleOrders.AheadHalf, SprintMinutes = 10, DriftMinutes = 5, DieselSprintMinutes = 5, DieselDriftMinutes = 20,
            AttackTelegraph = BattleOrders.AheadHalf, EvadeTelegraph = BattleOrders.AheadStandard, DieselEvadeTelegraph = BattleOrders.AheadStandard,
            TorpedoFireShare = 0.4, TorpedoSalvo = 3, TorpedoSalvoHvu = 4, ReattackMinutes = 8, EvadeMinutes = 10, SubHuntedNm = 6, PressWhenHunted = false,
            SubWithdrawDamage = 0.3, DieselWithdrawBattery = 0.35, AttackBelowLayer = true, SubStaleMinutes = 15, SubSearchMinutes = 20, SubsHuntSubs = false,
            HuntGiveUpMinutes = 25, HuntReachNm = 15, MaxHunts = 1, HuntGroups = 1, HuntTelegraph = BattleOrders.AheadStandard, ActiveSonarNm = 10,
            HelosPerHunt = 1, HeloReserve = 0, MpaPerHunt = 1, BuoysPerLine = 4, DipsPerPattern = 3, HeloReachNm = 30, MpaPullNm = 50, BuoySpacingNm = 2,
            AswReattackMinutes = 5, SubEscapeKn = 5,
            // ((Package F) Its fields' limited air: no AEW, no patrol aircraft kept up, fighters on deck alert and up only once the enemy is
            // known (Coastal: the Norwegian P-3s and German Atlantics patrol, MpaUp 1).)
            AewUp = 0, AewUpThreat = 0, CapUp = 0, CapUpThreat = 2, AlertUp = 2, AlertUpThreat = 2, FighterReserve = 0, MpaUp = 0,
            ScoutThreatNm = 50, ScoutFleeNm = 40,
            StrikeReadyShare = 0.8, AswHelosReady = 0, AswHelosReadyThreat = 1, AswMpaReady = 0, AswMpaReadyThreat = 1,
            // (Package H) Coastal flotillas: support within 30 nm, a screen 15 nm out, no feint, groups within 40 nm join up (with the Soviets'
            // too: MayJoin); no AAW picket (the Ludas' guns and few SAMs keep together), the ASW ships 3 nm ahead.
            RoleDwellMinutes = 12, SupportRoleNm = 30, ScreensFirst = false, ScreenNm = 15, ScreenLeashNm = 10, ScreenReachNm = 50, Feints = false,
            ConcentrateNm = 40, AawPickets = 0, AawPicketNm = 0, InnerAawNm = 2, AswScreenNm = 3,
            // (Package I) Cheap boats near home: value weighed lightly; the escort back once its cripple is 40 nm clear (under the coast's
            // cover); Green crews (a navy short of sea time in 1985).
            RiskAversion = 0.2, DetachDamage = 0.4, EscortReturnNm = 40, CrewBaseline = CrewSkill.Green,
            // (Package J) Rarely at a field (a threatening one, once no ship can be struck: its naval aviation's H-5s and Q-5s were for
            // ships); no ARMs in 1985 (no SEAD); its Z-5 and Z-8 helicopters to sea state 4, its Type 021 and 024 boats dash to 4; its
            // boats and submarines, unseen, wait for darkness within three hours (the PLAN's night ambush).
            Fields = FieldHabit.Rarely, FieldPriority = 0, FieldThreatPriority = 1, FieldThreatNm = 200, Sead = false, SeadLeadSeconds = 120, SeadPerEmitter = 2, MaxSead = 2,
            HeloMaxSeaState = 4, SmallCraftMaxSeaState = 4, NightAttack = true, NightWaitMinutes = 180,
            // (Package K) No stand-off jammers (its naval aviation had none) and no salvo on an ESM bearing alone (its Styx and Silkworm
            // boats fired on their own radars); its patrol aircraft sweep two minutes in six; a strobe still a raid warning, but its few
            // fighters held over the coast; its ships' jammers left off (the 1985 PLAN's ECM was dated).
            SweepOnMinutes = 2, SweepOffMinutes = 4, ScoutQuietNm = 40, StandOffJamming = false, JammersPerStrike = 0, StrobeWarning = true, BurnThrough = false,
            StrobeRangeNm = 50, EsmSalvoShare = 0, EsmRadarsOff = false, ShipJamming = false, ShipJamNm = 40,
        };

        // US Navy: Harpoon salvos at the threat, the enemy's carrier first (a Kiev and her Yak-38s, 4), then its main surface combatants
        // (the Kirovs and Slavas whose missiles threaten the battle group, 3), the amphibious ships after (2.5); keeps a missile reserve;
        // radiates (the outer air battle: its radars stay the game's to sweep with).
        public static readonly Doctrine UsNavy = new Doctrine
        {
            Name = "US Navy", CloseOdds = 1.3, WithdrawOdds = 0.6, Hysteresis = 0.15, MinDwellMinutes = 8,
            // ((Package E) It leaves at a tenth of its Harpoons, below the quarter kept for a second salvo; silent while
            // unseen (the battle group's EMCON before it is found: the 1980s practice of hiding the carrier), the outer air battle's E-2C and
            // CAP still up.)
            OpportunityOdds = 1.8, OpportunityReachNm = 50, DamageWithdraw = 0.4, MissilesWithdraw = 0.10,
            CloseFraction = 0.8, StandOffMarginNm = 10, ShadowNm = 25, SearchMinutes = 30, StaleMinutes = 20, Shadows = false,
            UnknownFactor = 1.25, SupportNm = 30, SilentUnseen = true, RadiateToAttack = true, FallsBackHome = false,
            Priority = Weights(carrier: 4, amphibious: 2.5, combatant: 3, merchant: 1.5, unknown: 2),
            // (Package B) Harpoon salvos sized to the target (two a point of air defence), fired when ready, timed to arrive within two
            // minutes; a quarter kept back; half a salvo on a track up to 5 min stale (Harpoon's bearing-only launch at a datum).
            // ((Package E) Its ships' launches 20 s apart at most from the plan: Link 11 and NTDS coordinate well.)
            SalvoFactor = 2, HoldsFireToMass = false, TotWindowSeconds = 120, SalvoReserve = 0.25, AllInOnCarrier = false, MinSalvo = 2,
            // ((0.26, auto-resolve step 6) SAMs: 25 % kept for later raids, shoot-look-shoot, but a ripple of two against fast missiles.)
            SamKeep = 0.25, SamRipple = false, SamRippleVsFast = true,
            StaleSalvoShare = 0.5, SalvoStaleMinutes = 5, AssessMinutes = 2, TotJitterSeconds = 20,
            // (Package C, the plan: "outer air battle (CAP far out on the threat axis, E-2C first); escorted A-6/A-7 strikes with EA-6B")
            // Alpha strikes sized as its Harpoon salvos on a track up to 10 min old (the A-6's radar finds the datum), launched with three
            // quarters of the package ready (an alpha strike goes as one, not in halves), two strikes at a time, the
            // target again after an hour (a full cycle: recovery, rearming, spotting the deck), a bomb strike one and a half A-6/A-7s a point
            // of air defence (iron bombs need more aircraft through the SAMs than missiles do); an escort F-14 for two strikers against
            // known fighters (the EA-6B comes with every strike: the game's own jamming support, AirStrikeStates.WaitForSupportStrike), four
            // fighters kept for the CAP; the barrier CAP 150 nm out on the threat axis with the E-2C at two thirds of it, raids met 220 nm
            // off (the outer air battle: the F-14s meet the Backfires before their launch range, about 150-200 nm from the carrier); an S-3
            // or a P-3 searches first (the E-2C stays the fleet's eye), 5 min after losing a track, every 20; night strikes.
            StrikeFactor = 2, BombersPerAaw = 1.5, StrikeStaleMinutes = 10, StrikeAbortStaleMinutes = 20, MinStrikeShare = 0.75, RestrikeMinutes = 60, MaxStrikes = 2,
            DatumStrikeMinutes = 30, SeadAltitudeFt = 25000,
            EscortRatio = 0.5, CapReserve = 4, CapAttrition = 0.3, CapNm = 150, InterceptNm = 220, ScoutAfterMinutes = 5, ScoutEveryMinutes = 20, ScoutsUp = 2,
            ScoutPreference = new[] { AirScout.Mpa, AirScout.Recon, AirScout.Aew, AirScout.Fighter }, NightOps = true,
            // ((Package E:"kill the archer") Its fighters go for the Bear-Ds, May and Badger-Fs that target it before
            // the raids they cue, its strikes for the tattletale shadowing it (KillsArchers); with no threat known its CAP splits over the two
            // likeliest axes (SplitsCap: toward the enemy's bases); a carrier group silent while one picket 25 nm out toward the threat
            // radiates (Decoys: the deceptive EMCON of the 1980s battle groups).
            KillsArchers = true, SplitsCap = true, Decoys = true, DecoyNm = 25,
            // (Package D, the task's doctrine: "USN SSNs aggressive hunters"; the plan: "layered ASW (S-3, P-3, SH-3/SH-60, towed arrays)")
            // Its SSNs range out to 100 nm on sprint-and-drift, hunt submarines too, the Kiev and the Kirovs first, and fire Mk 48s in pairs
            // within half their range, evading after; three hunts at once, two ASW groups (towed arrays: active sonars only within 8 nm of
            // the datum), two helicopters and two patrol aircraft a hunt, eight buoys a line, given up after an hour.
            SubPriority = Weights(carrier: 5, amphibious: 3, combatant: 3.5, merchant: 2.5, unknown: 2), SubPriorityOfSubmarine = 3,
            SubApproachNm = 100, DieselApproachNm = 30, Ambush = false, AmbushNm = 15,
            SprintTelegraph = BattleOrders.AheadFull, DieselSprintTelegraph = BattleOrders.AheadStandard, SprintMinutes = 10, DriftMinutes = 4, DieselSprintMinutes = 6, DieselDriftMinutes = 12,
            AttackTelegraph = BattleOrders.AheadHalf, EvadeTelegraph = BattleOrders.AheadFull, DieselEvadeTelegraph = BattleOrders.AheadStandard,
            TorpedoFireShare = 0.5, TorpedoSalvo = 2, TorpedoSalvoHvu = 3, ReattackMinutes = 5, EvadeMinutes = 6, SubHuntedNm = 5, PressWhenHunted = false,
            SubWithdrawDamage = 0.35, DieselWithdrawBattery = 0.3, AttackBelowLayer = true, SubStaleMinutes = 20, SubSearchMinutes = 30, SubsHuntSubs = true,
            HuntGiveUpMinutes = 60, HuntReachNm = 30, MaxHunts = 3, HuntGroups = 2, HuntTelegraph = BattleOrders.AheadHalf, ActiveSonarNm = 8,
            HelosPerHunt = 2, HeloReserve = 0, MpaPerHunt = 2, BuoysPerLine = 8, DipsPerPattern = 4, HeloReachNm = 50, MpaPullNm = 100, BuoySpacingNm = 3,
            AswReattackMinutes = 3, SubEscapeKn = 8,
            // ((Package F) The 1985 carrier air wing's routine: an E-2C always up (two once the enemy is known), the F-14s' barrier CAP of
            // two pairs (three under threat), two Alert 5 Tomcats on the catapults (four under threat) and two more kept aboard, an S-3
            // under the umbrella; one interceptor for each raider; the E-2C and S-3 run home under the CAP when fighters come for them.)
            AewUp = 1, AewUpThreat = 2, CapUp = 4, CapUpThreat = 6, AlertUp = 2, AlertUpThreat = 4, FighterReserve = 2, MpaUp = 1,
            ScramblePerRaider = 1, ScoutThreatNm = 60, ScoutFleeNm = 50, ScoutsUnderCap = true,
            StrikeReadyShare = 0.75, AswHelosReady = 1, AswHelosReadyThreat = 2, AswMpaReady = 1, AswMpaReadyThreat = 2,
            // ((0.26, auto-resolve 10d C: USN 60 %) The auto-resolve's first wave: 60 % of her strike aircraft.)
            StrikeWaveShare = 0.6,
            // (Package H) The battle group's defence first (a screen 25 nm out toward the threat before the main effort); a spare cheap group
            // feints 80 nm out, radiating (the 1980s battle group's deception); groups within 80 nm concentrate, support within 45; the
            // AAW picket 20 nm out toward the air threat (the 1980s Aegis or Terrier picket on the threat axis; the Ticonderoga with the
            // carrier, 4 nm out), the ASW screen (Spruances, Knoxes) 6 nm ahead.
            RoleDwellMinutes = 12, SupportRoleNm = 45, ScreensFirst = true, ScreenNm = 25, Feints = true, FeintNm = 80, FeintShare = 0.5, FeintOffsetDeg = 70,
            ConcentrateNm = 80, AawPickets = 1, AawPicketNm = 20, InnerAawNm = 4, AswScreenNm = 6,
            // (Package I) Its carrier groups weighed as national assets; a ship sent home at 35 %, its escort staying with it; Seasoned
            // crews (long deployments, a professional all-volunteer navy).
            RiskAversion = 0.3, DetachDamage = 0.35, EscortReturnNm = 0, CrewBaseline = CrewSkill.Seasoned,
            // (Package J) Alpha strikes on a field: one that threatens the fleet (land-based air to suppress) weighed as a combatant and a
            // half (3), a quiet one (1) once no ship can be struck; HARM and Shrike shooters (A-7E, F/A-18, EA-6B) a minute ahead of the
            // strike's arrival, two a radar, four at most; SH-3s and SH-60s to sea state 6; no night habit (its strike groups fight round
            // the clock).
            Fields = FieldHabit.Alpha, FieldPriority = 1, FieldThreatPriority = 3, FieldThreatNm = 200, Sead = true, SeadLeadSeconds = 60, SeadPerEmitter = 2, MaxSead = 4,
            HeloMaxSeaState = 6, SmallCraftMaxSeaState = 4, NightAttack = false, NightWaitMinutes = 0,
            // (Package K) The S-3's and P-3's search radars in one-minute sweeps every five (the outer battle's EMCON); two EA-6Bs with an
            // alpha strike, orbiting 40 nm off the target, 30 deg off its axis, jamming from five minutes before the raid reaches its launch point (the strike
            // held 15 min for them); a strobe is a raid warning, the CAP pushed out along it to burn through; Harpoons fired at an emitting
            // ship held on ESM alone (half a salvo, the seeker's search), radars off until they fire; the SLQ-32(V)3's jammers on a raid
            // within 60 nm; its decoy picket jams too.
            SweepOnMinutes = 1, SweepOffMinutes = 4, ScoutQuietNm = 50, StandOffJamming = true, JammersPerStrike = 2, JamStandOffNm = 40, JamOffsetDeg = 30,
            JamLeadMinutes = 5, JamHoldMinutes = 15, StrobeWarning = true, BurnThrough = true, StrobeRangeNm = 60, EsmSalvoShare = 0.5, EsmRadarsOff = true,
            ShipJamming = true, DecoyJams = true, ShipJamNm = 60,
        };

        // JMSDF: ASW-first escorts, defensive: guard what they escort, close only at very good odds, a short reach, leave early.
        public static readonly Doctrine Japanese = new Doctrine
        {
            Name = "JMSDF", CloseOdds = 1.6, WithdrawOdds = 0.7, Hysteresis = 0.15, MinDwellMinutes = 8,
            // ((Package E) It leaves at a tenth of its Harpoons, below the 30 % kept back for a second salvo.)
            OpportunityOdds = 2.5, OpportunityReachNm = 20, DamageWithdraw = 0.35, MissilesWithdraw = 0.10,
            CloseFraction = 0.8, StandOffMarginNm = 12, ShadowNm = 25, SearchMinutes = 20, StaleMinutes = 20, Shadows = false,
            UnknownFactor = 1.5, SupportNm = 25, SilentUnseen = false, RadiateToAttack = true, FallsBackHome = false,
            Priority = Weights(carrier: 2, amphibious: 3, combatant: 3, merchant: 1, unknown: 2),
            // (Package B) Harpoon salvos as the US Navy's, more kept back (its escorts' few missiles guard what they escort); ((package E)
            // launches 20 s apart at most from the plan, as the US Navy's).
            SalvoFactor = 2, HoldsFireToMass = false, TotWindowSeconds = 120, SalvoReserve = 0.3, AllInOnCarrier = false, MinSalvo = 2,
            // ((0.26, auto-resolve step 6) SAMs: 20 % kept for later raids, shoot-look-shoot.)
            SamKeep = 0.20, SamRipple = false, SamRippleVsFast = false,
            StaleSalvoShare = 0.5, SalvoStaleMinutes = 5, AssessMinutes = 2, TotJitterSeconds = 20,
            // (Package C) Shore-based and defensive: the P-3C searches first, 5 min after losing a track; the JASDF's fighters cover the
            // fleet 40 nm out and meet raids 80 nm off; F-1 strikes sized as its salvos, half the package ready.
            StrikeFactor = 2, BombersPerAaw = 1, StrikeStaleMinutes = 5, StrikeAbortStaleMinutes = 15, MinStrikeShare = 0.5, RestrikeMinutes = 30, MaxStrikes = 1,
            EscortRatio = 0.5, CapReserve = 2, CapAttrition = 0.3, CapNm = 40, InterceptNm = 80, ScoutAfterMinutes = 5, ScoutEveryMinutes = 20, ScoutsUp = 2,
            ScoutPreference = new[] { AirScout.Mpa, AirScout.Aew, AirScout.Recon, AirScout.Fighter }, NightOps = true,
            // ((Package E) Its fighters go for the scouts that target it first (KillsArchers, as the US Navy's).)
            KillsArchers = true,
            // (Package D, the task's doctrine: "JMSDF diesel boats patrol chokepoints"; "ASW-first escorts") Its Yushios hold their patrol
            // boxes on the straits and ambush within 20 nm, the landing first; ((package E) SubsHuntSubs set as the
            // allied practice, but it only steers nuclear boats and the JMSDF has none: its diesel boats never stalk submarines); its ASW
            // the most patient: hunts kept up 90 min, two groups, two HSS-2Bs and two P-3Cs a hunt, eight buoys a line.
            SubPriority = Weights(carrier: 3, amphibious: 4, combatant: 2.5, merchant: 2, unknown: 1.5), SubPriorityOfSubmarine = 2,
            SubApproachNm = 60, DieselApproachNm = 30, Ambush = true, AmbushNm = 20,
            SprintTelegraph = BattleOrders.AheadFull, DieselSprintTelegraph = BattleOrders.AheadStandard, SprintMinutes = 10, DriftMinutes = 4, DieselSprintMinutes = 6, DieselDriftMinutes = 14,
            AttackTelegraph = BattleOrders.AheadHalf, EvadeTelegraph = BattleOrders.AheadFull, DieselEvadeTelegraph = BattleOrders.AheadStandard,
            TorpedoFireShare = 0.5, TorpedoSalvo = 2, TorpedoSalvoHvu = 3, ReattackMinutes = 6, EvadeMinutes = 8, SubHuntedNm = 6, PressWhenHunted = false,
            SubWithdrawDamage = 0.3, DieselWithdrawBattery = 0.35, AttackBelowLayer = true, SubStaleMinutes = 20, SubSearchMinutes = 30, SubsHuntSubs = true,
            HuntGiveUpMinutes = 90, HuntReachNm = 40, MaxHunts = 3, HuntGroups = 2, HuntTelegraph = BattleOrders.AheadHalf, ActiveSonarNm = 10,
            HelosPerHunt = 2, HeloReserve = 0, MpaPerHunt = 2, BuoysPerLine = 8, DipsPerPattern = 4, HeloReachNm = 50, MpaPullNm = 120, BuoySpacingNm = 3,
            AswReattackMinutes = 3, SubEscapeKn = 8,
            // ((Package F) Shore-based: a P-3C always on patrol, the JASDF's fighters a pair on CAP (two pairs under threat), its scouts
            // kept under them.)
            AewUp = 1, AewUpThreat = 1, CapUp = 2, CapUpThreat = 4, AlertUp = 2, AlertUpThreat = 2, FighterReserve = 0, MpaUp = 1,
            ScoutsUnderCap = true,
            // (ASW first: half its F-1s for a strike, its HSS-2Bs and P-3Cs kept for the hunts.)
            StrikeReadyShare = 0.5, AswHelosReady = 2, AswHelosReadyThreat = 4, AswMpaReady = 1, AswMpaReadyThreat = 2,
            // (Package H) Defensive: what it guards screened first, 20 nm out; no feint; groups within 50 nm join up; its Tachikaze 8 nm out
            // toward the air threat, its ASW destroyers (its first task) 5 nm ahead.
            RoleDwellMinutes = 12, SupportRoleNm = 35, ScreensFirst = true, ScreenNm = 20, ScreenLeashNm = 12, Feints = false,
            ConcentrateNm = 50, AawPickets = 1, AawPicketNm = 8, InnerAawNm = 3, AswScreenNm = 5,
            // (Package I) A small, defensive fleet: risk weighed heavily; a ship sent home at 35 %, its escort staying with it; Seasoned crews
            // (the JMSDF's training standards).
            RiskAversion = 0.35, DetachDamage = 0.35, EscortReturnNm = 0, CrewBaseline = CrewSkill.Seasoned,
            // (Package J) Defensive: a field only when it threatens and no ship can be struck; no ARMs (no SEAD); HSS-2s to sea state 6.
            Fields = FieldHabit.Rarely, FieldPriority = 0, FieldThreatPriority = 1.5, FieldThreatNm = 200, Sead = false, SeadLeadSeconds = 60, SeadPerEmitter = 2, MaxSead = 2,
            HeloMaxSeaState = 6, SmallCraftMaxSeaState = 4, NightAttack = false, NightWaitMinutes = 0,
            // (Package K) Its P-3Cs in one-minute sweeps every five; no strike jammers (no EW aircraft); defensive: a strobe raises the alarm
            // but its CAP stays over the fleet; Harpoons on an ESM-only track at 40 % of a salvo, radars off; its ships jam a raid within 50 nm.
            SweepOnMinutes = 1, SweepOffMinutes = 4, ScoutQuietNm = 50, StandOffJamming = false, JammersPerStrike = 0, StrobeWarning = true, BurnThrough = false,
            StrobeRangeNm = 60, EsmSalvoShare = 0.4, EsmRadarsOff = true, ShipJamming = true, DecoyJams = false, ShipJamNm = 50,
        };

        // RAN: as the US Navy, smaller and more cautious (higher odds to close, earlier to leave, silent while unseen).
        public static readonly Doctrine Australian = new Doctrine
        {
            Name = "RAN", CloseOdds = 1.6, WithdrawOdds = 0.75, Hysteresis = 0.15, MinDwellMinutes = 8,
            // ((Package E) It leaves at 15 % of its Harpoons, below the 35 % kept back for a second salvo.)
            OpportunityOdds = 2.2, OpportunityReachNm = 30, DamageWithdraw = 0.3, MissilesWithdraw = 0.15,
            CloseFraction = 0.8, StandOffMarginNm = 12, ShadowNm = 25, SearchMinutes = 20, StaleMinutes = 20, Shadows = false,
            UnknownFactor = 1.5, SupportNm = 25, SilentUnseen = true, RadiateToAttack = true, FallsBackHome = false,
            Priority = Weights(carrier: 4, amphibious: 2.5, combatant: 3, merchant: 1.5, unknown: 2),
            // (Package B) The US Navy's Harpoon salvos, the most kept back; ((package E) launches 20 s apart at most from the plan).
            SalvoFactor = 2, HoldsFireToMass = false, TotWindowSeconds = 120, SalvoReserve = 0.35, AllInOnCarrier = false, MinSalvo = 2,
            // ((0.26, auto-resolve step 6) SAMs: 20 % kept for later raids, shoot-look-shoot.)
            SamKeep = 0.20, SamRipple = false, SamRippleVsFast = false,
            StaleSalvoShare = 0.5, SalvoStaleMinutes = 5, AssessMinutes = 2, TotJitterSeconds = 20,
            // (Package C) The US Navy's, smaller and more cautious: 60 % of the package ready, the target again after 40 min, CAP 60 nm out,
            // raids met 100 nm off; the P-3C searches first.
            StrikeFactor = 2, BombersPerAaw = 1, StrikeStaleMinutes = 5, StrikeAbortStaleMinutes = 15, MinStrikeShare = 0.6, RestrikeMinutes = 40, MaxStrikes = 1,
            EscortRatio = 0.5, CapReserve = 2, CapAttrition = 0.4, CapNm = 60, InterceptNm = 100, ScoutAfterMinutes = 5, ScoutEveryMinutes = 25, ScoutsUp = 2,
            ScoutPreference = new[] { AirScout.Mpa, AirScout.Recon, AirScout.Aew, AirScout.Fighter }, NightOps = true,
            // (Package D) Its Oberons as the JMSDF's Yushios ((package E) SubPriorityOfSubmarine 1 weighs a submarine
            // contact only for a doctrine whose nuclear boats hunt submarines, SubsHuntSubs: the RAN's diesel Oberons never go after one);
            // its ASW the US Navy's, smaller: one group, one helicopter and one P-3C a hunt, given up after 45 min.
            SubPriority = Weights(carrier: 4, amphibious: 3, combatant: 3, merchant: 2, unknown: 2), SubPriorityOfSubmarine = 1,
            SubApproachNm = 60, DieselApproachNm = 30, Ambush = true, AmbushNm = 20,
            SprintTelegraph = BattleOrders.AheadFull, DieselSprintTelegraph = BattleOrders.AheadStandard, SprintMinutes = 10, DriftMinutes = 4, DieselSprintMinutes = 6, DieselDriftMinutes = 14,
            AttackTelegraph = BattleOrders.AheadHalf, EvadeTelegraph = BattleOrders.AheadFull, DieselEvadeTelegraph = BattleOrders.AheadStandard,
            TorpedoFireShare = 0.5, TorpedoSalvo = 2, TorpedoSalvoHvu = 3, ReattackMinutes = 6, EvadeMinutes = 8, SubHuntedNm = 6, PressWhenHunted = false,
            SubWithdrawDamage = 0.3, DieselWithdrawBattery = 0.35, AttackBelowLayer = true, SubStaleMinutes = 20, SubSearchMinutes = 30, SubsHuntSubs = false,
            HuntGiveUpMinutes = 45, HuntReachNm = 25, MaxHunts = 2, HuntGroups = 1, HuntTelegraph = BattleOrders.AheadHalf, ActiveSonarNm = 10,
            HelosPerHunt = 1, HeloReserve = 0, MpaPerHunt = 1, BuoysPerLine = 6, DipsPerPattern = 4, HeloReachNm = 40, MpaPullNm = 100, BuoySpacingNm = 3,
            AswReattackMinutes = 4, SubEscapeKn = 7,
            // ((Package F) No carrier after 1982: its fields' pair on CAP whatever the threat, a P-3C on patrol under it.)
            AewUp = 1, AewUpThreat = 1, CapUp = 2, CapUpThreat = 2, AlertUp = 2, AlertUpThreat = 2, FighterReserve = 0, MpaUp = 1,
            ScoutsUnderCap = true,
            // (Package H) The US Navy's, smaller and more cautious: a screen first, 20 nm out; no feint; groups within 60 nm join up; its
            // DDGs' picket 10 nm out, the ASW ships 4 nm ahead.
            RoleDwellMinutes = 12, SupportRoleNm = 35, ScreensFirst = true, ScreenNm = 20, Feints = false,
            ConcentrateNm = 60, AawPickets = 1, AawPicketNm = 10, InnerAawNm = 3, AswScreenNm = 4,
            // (Package I) The smallest fleet: risk weighed most; a ship sent home at 35 %, its escort staying with it; Trained crews.
            RiskAversion = 0.4, DetachDamage = 0.35, EscortReturnNm = 0, CrewBaseline = CrewSkill.Trained,
            // (Package J) As the US Navy, smaller: alpha strikes on a threatening field (2.5), a quiet one once no ship can be struck; SEAD
            // where its decks hold ARMs, 90 s ahead; Sea Kings to sea state 6.
            Fields = FieldHabit.Alpha, FieldPriority = 1, FieldThreatPriority = 2.5, FieldThreatNm = 200, Sead = true, SeadLeadSeconds = 90, SeadPerEmitter = 2, MaxSead = 2,
            HeloMaxSeaState = 6, SmallCraftMaxSeaState = 4, NightAttack = false, NightWaitMinutes = 0,
            // (Package K) As the US Navy, smaller: one jammer a strike (where it has any), the same sweeps and ESM habits; no decoy jamming.
            SweepOnMinutes = 1, SweepOffMinutes = 4, ScoutQuietNm = 50, StandOffJamming = true, JammersPerStrike = 1, JamStandOffNm = 40, JamOffsetDeg = 30,
            JamLeadMinutes = 5, JamHoldMinutes = 15, StrobeWarning = true, BurnThrough = true, StrobeRangeNm = 60, EsmSalvoShare = 0.5, EsmRadarsOff = true,
            ShipJamming = true, DecoyJams = false, ShipJamNm = 60,
        };

        // ((Package E: two more doctrines, NATO (UK, NL, Canada, France, Italy, Spain, Portugal) and Coastal) NATO's
        // blue-water navies: the RAN's cautious tables (its reserve and withdrawal of package E), their SSNs hunting submarines (the
        // Royal Navy's and the French Navy's first task), two patrol aircraft a hunt kept up an hour (Nimrods, Atlantics: the GIUK gap's
        // practice), a short CAP of the few carriers' Sea Harriers and Super Etendards (60 nm); its fighters go for the scouts first and
        // its carrier groups hide behind a radiating picket, as the US Navy's.
        public static readonly Doctrine Nato = Australian.Copy(d =>
        {
            d.Name = "NATO";
            d.DatumStrikeMinutes = 30;
            d.SubsHuntSubs = true;
            d.MpaPerHunt = 2;
            d.HuntGiveUpMinutes = 60;
            d.CapNm = 60;
            d.KillsArchers = true;
            d.Decoys = true;
            // ((Package F) The Sea Harriers' and Phantoms' pair on CAP, two pairs under threat; Nimrods and Atlantics on patrol.)
            d.CapUpThreat = 4;
            // ((Package H) NATO's navies join up across nations (a STANAVFORLANT's practice), their Type 42s' and Tromps' picket 12 nm out.)
            d.JoinsAllies = true;
            d.AawPicketNm = 12;
            // ((Package I) The RAN's caution and damaged-ship habits, a little less risk-averse (larger fleets); Trained crews.)
            d.RiskAversion = 0.35;
            d.CrewBaseline = CrewSkill.Trained;
            // ((Package K) The RAN's EW habits; its decoy picket (a Type 42's UAA-1 and Type 675) jams toward the threat, as the US Navy's.)
            d.DecoyJams = true;
        });

        // ((Package E) Coastal: the small navies of the Baltic, the Norwegian fjords, the Aegean, the Eastern Mediterranean and the Western
        // Pacific (Norway, Denmark, West Germany, Greece, Turkey, Poland, the GDR, Bulgaria, Romania, Egypt, Syria, the RoC, South Korea,
        // Indonesia, Malaysia, Singapore, the Philippines): the PLAN's ambush tables, its missile boats dashing in near home (Hauks, Tigers,
        // Osas and Tarantuls: their whole doctrine), within 100 nm of a port; strikes at night too (the Baltic and Norwegian air forces
        // trained for it).
        public static readonly Doctrine Coastal = Chinese.Copy(d =>
        {
            d.Name = "Coastal";
            d.NightOps = true;
            d.MissileBoatDash = true;
            d.DashHomeNm = 100;
            d.MpaUp = 1;
            // ((Package I) The PLAN's value and damaged-ship tables; Green crews (short-service conscripts, little sea time).)
            d.CrewBaseline = CrewSkill.Green;
            // ((Package J) The PLAN's rare field strikes and night ambush (two hours' wait: northern summer nights are short); helicopters
            // (Lynx, Sea King, Mi-14) to sea state 5; the Hauks, Tigers, Osas and Tarantuls dash to 4; no ARMs (no SEAD).
            d.NightWaitMinutes = 120;
            d.HeloMaxSeaState = 5;
            // ((Package K) The PLAN's EW tables: no strike jammers, no salvo on an ESM bearing alone, ships' jammers left off.)
        });

        public static IReadOnlyList<Doctrine> All => new[] { Soviet, Chinese, UsNavy, Japanese, Australian, Nato, Coastal, Generic };

        // A copy of this table changed by `change` (its weight tables copied too: no table shares them; the tests' variants too).
        internal Doctrine Copy(Action<Doctrine> change)
        {
            var copy = (Doctrine)MemberwiseClone();
            copy.Priority = new Dictionary<ContactRole, double>(Priority);
            copy.SubPriority = new Dictionary<ContactRole, double>(SubPriority);
            copy.ScoutPreference = (AirScout[])ScoutPreference.Clone();
            change(copy);
            return copy;
        }

        public override string ToString() => Name;
    }

    // ((Package J) When a doctrine strikes the other side's airfields in the battle: Doctrine.Fields.)
    internal enum FieldHabit
    {
        Rarely,
        ThreatOnly,
        Alpha,
    }

    // (Package C) What a doctrine searches with (Doctrine.ScoutPreference): an AEW aircraft (an E-2C; never the deck's last, the game
    // keeps one on station: AI.CheckAEWLaunch), a patrol aircraft (the game's MPA role: an S-3, a P-3, a Bear), a reconnaissance
    // loadout (a Bear-D's, an RF-4's), fighters doubling as scouts. Fixed-wing only: a helicopter is too slow to send out and back.
    internal enum AirScout
    {
        Aew,
        Mpa,
        Recon,
        Fighter,
    }
}
