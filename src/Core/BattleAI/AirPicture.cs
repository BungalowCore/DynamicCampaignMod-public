using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package C: the air operations commander: scouting to find the
    // enemy (search sectors from the last known position); target choice by doctrine priority, not the first contact; strike packages
    // (strikers + escort fighters + EW/SEAD where the side has them) from carriers and airfields, joined to B's time-on-target; CAP zones
    // over the fleet on the threat axis; AEW kept up; re-strikes after rearming) What ONE computer side knows of its air at a look of
    // its commander, beside its surface picture (BattlePicture): its decks (its carriers and airfields in the battle) with what each has
    // aboard, ready by loadout, as far as the game shows it; its own aircraft in the air by mission; its strikes under way (the game's
    // AirStrike objects the commander made); the other side's aircraft its own plotting table holds that aren't campaign units (a
    // carrier's wing launched in the battle). Plain data, built by AirPictures from what the Game layer reads (BattleSession.AirOps):
    // only its own deck and its own table, no cheating.

    // A flight deck the commander can launch from: a carrier (the game's Carrier role), an aviation cruiser (CVS: the game runs its air
    // ops only while it leads its formation, AI.HandleCarrierFunctions), an airfield of the battle (Airfield).
    internal enum DeckKind
    {
        Carrier,
        Cvs,
        Airfield,
    }

    // What an aircraft of ours in the air is doing, as the commander or the game gave it: a CAP station (the game's StationRole.CAP),
    // an intercept (StationRole.Intercept), AEW, a patrol aircraft's station (MPA), a search the commander (or the battle's start pair,
    // CarrierSearch) sent, one of the commander's strikes (the game's AirStrike), an escort of one, anything else (an aircraft of a
    // raid from beyond the battle, a helicopter, one going home).
    internal enum AirMission
    {
        Other,
        Cap,
        Intercept,
        Aew,
        Mpa,
        Search,
        Strike,
        Escort,
        // ((Package D) On one of the ASW commander's hunts: launched for it, or a search pulled into it.)
        Hunt,
        // ((Package F) A scout the carrier ops commander launched to take a lost or leaving spotter's orbit (DeckCommander): it flies the
        // orbit, then home; not one of the air commander's searches.)
        Spotter,
        // ((Package J) One of a strike's anti-radiation shooters (SeadPlanner): it holds outside the emitters' SAMs, fires its ARMs to arrive
        // just before its strike, then home.)
        Sead,
        // ((Package K) One of a strike's stand-off jammers (ElectronicWarfare): held with it, orbiting beside its axis outside the target's
        // SAMs, jamming at the side's own aim from shortly before the raid reaches its launch point, home with it.)
        Jammer,
    }

    // (Package D) One of the side's ASW aircraft in the air as the ASW commander weighs it: a helicopter or a patrol aircraft, where, its
    // sonobuoys and anti-submarine weapons (torpedoes, depth charges) left, whether its way is flown (Idle), whether it is going home or can
    // do no more (Leaving: returning to base, bingo fuel, no weapons), the hunt it flies for (null: an air commander's search it may pull in).
    internal sealed class AswAircraftPicture
    {
        public string Key, Type;
        public int? Hunt;
        public bool Helicopter, Idle, Leaving;
        // ((1.0.1 aswflank) A helicopter with a dipping sonar (the game's SensorSystem._isDippingSonar among its towed sonars, as its own
        // Helicopter code finds it); false: a buoy-only one (an SH-2F, an SH-60B), which lays a sonobuoy line as a patrol aircraft does.)
        public bool Dips = true;
        // (The game has it busy: an engage task (its attack's drop under way) or a weapon aligning.)
        public bool Busy;
        public AirMission Mission;
        public GeoPoint Position;
        public int Buoys, Weapons;
        // ((Package L2) Its home deck (its campaign tag) and the minutes before it must turn home (as AircraftPicture.BingoMinutes): a hunt's
        // helicopter relieved before then by a helicopter of its deck (AswCommander.Air).)
        public string HomeTag;
        public double BingoMinutes = double.PositiveInfinity;
    }

    // One of the side's decks at a look.
    internal sealed class DeckPicture
    {
        public string Tag, Name, Nation;
        public DeckKind Kind;
        public GeoPoint Position;
        // Its flight deck working (not Inoperable); the game's own air ops run on it (a CVS only while it leads its formation: CAP, AEW,
        // interceptors and MPA are the game's, so the commander's CAP steering applies only then).
        public bool Working = true, RunsAirOps = true;
        // ((Package L2, the second test: the Minsk's strike launched while it sank) Its ship sinking (the game's compartments): no strike, no
        // CAP aimed from it.)
        public bool Sinking;
        // Its aircraft aboard by type (helicopters too, for the record: they neither strike nor scout; (package L2) a helicopter with a
        // surface search radar, a Ka-25T or a LAMPS, searches: AirCommander.ScoutPick).
        public readonly List<AboardPicture> Aboard = new List<AboardPicture>();
        // Its CAP as the commander last set it (null bearing: none set, the game's own rotating stations).
        public double? ThreatBearingDeg;
        public double CapRadiusNm;
        // ((Package F, the carrier ops commander: DeckCommander) Planned: its deck logic is the commander's (the game's own AEW, CAP,
        // interceptor and patrol launches stopped on it: Patches/DeckLaunchPatch); Tasks: the commander's launches still on its deck
        // (readying, held on deck alert, taxiing); Holds: what its plan keeps aboard at this look by type (the stations' next reliefs, its
        // fighter reserve), taken off the counts the strikes, searches and hunts draw from.)
        public bool Planned;
        public readonly List<DeckTaskPicture> Tasks = new List<DeckTaskPicture>();
        public readonly Dictionary<string, int> Holds = new Dictionary<string, int>();
        // ((Package F) Readied: aircraft kept readied for its strikes and hunts (DeckCommander.Mix); ActiveMinutes: its
        // flight deck's active time (FlightDeck._activeTime: a computer side's launch is readied that much sooner, PendingLaunchTask);
        // MpaRadiusNm: its patrol station's radius as the game has it (FlightDeck._currentMPARadius; 0: not read).)
        public readonly List<DeckReady> Readied = new List<DeckReady>();
        public double ActiveMinutes, MpaRadiusNm;

        public IEnumerable<(AboardPicture Type, LoadoutPicture Loadout)> Loadouts() => Aboard.SelectMany(a => a.Loadouts.Select(l => (a, l)));
    }

    // One type aboard a deck: how many, what it is to the commander (a fighter: an air-to-air loadout and not a large aircraft; a
    // helicopter; its catalogue roles), and its loadouts with how many could fly each now.
    internal sealed class AboardPicture
    {
        public string Type;
        public int Count;
        public bool Fighter, Helicopter, Large;
        // ((Package K) A stand-off jammer: the game's EW role (the EA-6B, the Tu-16P; not AEW), which its own jammer positioning goes by
        // (AI.UpdateJammerPositioning: HasRole(EW)); its jammers are the airframe's (ALQ-99 pods), whatever its loadout.)
        public bool Jammer;
        public readonly List<string> Roles = new List<string>();
        public readonly List<LoadoutPicture> Loadouts = new List<LoadoutPicture>();

        public bool HasRole(string role) => Roles.Any(r => string.Equals(r, role, System.StringComparison.OrdinalIgnoreCase));
    }

    // One loadout of a type aboard: how many of the type could fly it now (its aircraft aboard, the deck's magazine: the game's
    // Loadout.Available), how many of those its deck lets fly a strike or a CAP (the type's PermittedUsages: the game's own
    // FlightDeckGetUnitAndNumberForLoadout), whether it sees at night (the game's LoadoutSummary.HasNightCapableSensors), what it is for
    // (AirRoles.Of its name), and from the catalogue: its anti-ship missile (per aircraft; its range and flight, as a salvo shooter's
    // weapon), its bombs, its air-to-air missiles, its aircraft's radius of action with it (half its range; a VTOL's off a ship cut to
    // its vertical take-off's range), the minutes to ready it.
    internal sealed class LoadoutPicture
    {
        public string Name;
        public int Ready, StrikeReady, CapReady;
        // (Night: it sees surface targets at night (strikes, searches); NightAir: air targets (escorts), as the
        // game's own CAP test asks, HasNightCapableSensors(airTargets: true).)
        public bool Night = true, NightAir = true;
        public Core.AI.AirRole Role;
        public WeaponPicture AntiShip;
        public int Bombs, AirToAir;
        public double RadiusNm, ReadyUpMinutes = 30;
        // ((Package J) Arm: its anti-radiation missile (the game's GuidanceType AntiRadiationHoming: a HARM, a Shrike, a Kh-58; the one it
        // carries most of), kept apart from AntiShip: what its SEAD shooters fire at the emitters, not a strike's main weapon. LandBombs:
        // its bombs for targets ashore; LandMissile: its missile for targets ashore (an installation, the game's LandAttackCapability), the
        // one it carries most of: what a strike on a base drops or fires.)
        public WeaponPicture Arm, LandMissile;
        public int LandBombs;

        public int MissilesEach => AntiShip?.Rounds ?? 0;
    }

    // One of the side's aircraft in the air.
    internal sealed class AircraftPicture
    {
        // The game unit's instance ("air:<id>"), or its campaign tag.
        public string Key, Type, HomeTag;
        public AirMission Mission;
        public GeoPoint Position;
        public double CourseDeg, SpeedKn;
        // It can fight in the air now (air-to-air missiles aboard, not going home nor short of fuel or weapons: the game's own states,
        // BattleSession.Fighting), and whether the game has it engaged on something of its own (its AI target, an engage task).
        public bool Fighter, Busy;
        // (A campaign unit (a raid's strikers and escorts, a campaign CAP flight): it flies its campaign
        // mission (BattleSession.CheckStrikes, CheckBingo), never one of the commander's intercepts.)
        public bool Campaign;
        // Its pair's leader (its formation's, else itself): one target to a pair.
        public string PairKey;
        // The commander's strike it flies in or escorts (StrikeOrder.Number); 0: none.
        public int Strike;
        // ((Package F) BingoMinutes: the minutes before it must turn for home (the game's own RangeOnMap, the miles it may still fly out
        // and back, at its speed; infinity: unlimited fuel, or not read); Leaving: going home (its order, the game's bingo, no-weapons and
        // return-to-base states, a deck state, sent home by the mod); Scout: an AEW, patrol, search or reconnaissance aircraft (its
        // deck's station, the commander's searches and spotters, a campaign spotter); NightAir: it sees air targets at night (the game's
        // own CAP test); Orbit: a spotter's orbit (a campaign flight's loop, or the commander's replacement's), null: none.)
        public double BingoMinutes = double.PositiveInfinity;
        public bool Leaving, Scout, NightAir = true;
        public List<GeoPoint> Orbit;
        // ((Package K) HasRadar: a search radar aboard (air or surface search, working); RadarOn: one of them on now; Jammer: an offensive
        // jammer aboard and working (the game's LoadoutCapabilities._hasJammer, an EW type).)
        public bool HasRadar, RadarOn, Jammer;
        // ((Package K) An AEW type (the game's AEW role), whatever it flies: its radar is its sensor.)
        public bool AewType;
        // ((Package L5) A SEAD aircraft's anti-radiation missile's reach from where it is, at its height and speed, by
        // the game's own kinematics (ObjectBase.GetKinematicRange: a Shrike's ApplyKinematics) in nm; 0: not read.)
        public double ArmKinematicNm;
    }

    // Where one of the commander's strikes is, as the game's AirStrike state machine has it (AirStrikeStates): readying its aircraft on
    // the deck (AssigningAircraft, WaitForSupportStrike), launching (Launch), forming up over the deck (AssembleAndDepart), on its way
    // (Transition, and MissileAttack before its run), attacking (its run begun: its aircraft firing), going home (Retreat), over.
    internal enum StrikePhase
    {
        Preparing,
        Launching,
        Assembling,
        Transit,
        Attacking,
        Retreating,
        Finished,
    }

    // One of the commander's strikes at a look.
    internal sealed class StrikePicture
    {
        public int Number;
        public string TargetKey;
        public StrikePhase Phase;
        // Its attack aircraft in the air, its formation leader's position and speed, the range its run starts at (the game's
        // AirStrike._maxRelevantWeaponRangeNM: its farthest anti-ship weapon; MissileAttack begins there), its anti-ship missiles aboard
        // (one ammunition: the strike's loadout's) and that weapon (for a salvo's flight time); a bomb strike has none.
        public int Aircraft, Missiles;
        public GeoPoint? Leader;
        public double LeaderSpeedKn, LaunchNm;
        // (Its launches still to come (the game's AirStrike._attackAircraftToLaunch: counted up by Launch, down
        // by each aircraft's Spawn): with Aircraft, its launch progress, which the form-up time-out goes by.)
        public int ToLaunch;
        public WeaponPicture Weapon;
        public string Nation;
        // ((Package L5) In the game's attack state (MissileAttack, BombingRun) with its run not begun (InAttack); and Stalled: a missile
        // strike whose leader has been inside the attack's start range (the missile's launch range) a while without its run beginning (the
        // game's MissileAttack fires only on a track its side holds to 20 nm).)
        public bool InAttack, Stalled;
        // ((Package L6; the sixth test: strike 1 reckoned at its launch point by 35 min, there at 49) Its leader's waypoints still to fly, in
        // order (the game's AirStrike.BuildTransitionRoute: nine strikes in ten come in on the flank, 90 deg off their deck's bearing of the
        // target, a dogleg to a point at their run's range); null or empty: none read (straight in).
        public List<GeoPoint> Route;
    }

    internal static class AirPictureExtensions
    {
        public static DeckPicture Deck(this BattlePicture picture, string tag) => picture.Decks.FirstOrDefault(d => d.Tag == tag);
    }
}
