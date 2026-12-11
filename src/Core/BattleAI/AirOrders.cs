using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package C: the air operations commander, AirCommander) Its orders, plain records the Game layer applies
    // through the game's own levers (BattleSession.AirOps), each side-level (GroupId -1) with its reason for the decision log.

    // A deck's CAP: its stations out on `BearingDeg` (null: no threat known, the game's own rotating stations) at `RadiusNm` (the deck's
    // _threatBearing and _currentCAPRadius, its own threat bearing switched off: _recalculateThreatBearing; AI.UpdateAirStations moves the
    // CAP, AEW and MPA stations up there, the game's own CheckCAPLaunch keeps how many are up).
    internal sealed class CapOrder : CommandOrder
    {
        public string DeckTag, DeckName;
        public double? BearingDeg;
        // ((Package E) Every other CAP station on this second bearing (the US Navy's split over the two likeliest axes); null: none.)
        public double? SplitBearingDeg;
        public double RadiusNm;
        // ((Package F) Its patrol aircraft's station radius (FlightDeck._currentMPARadius), kept inside the CAP for a doctrine that keeps its
        // scouts under it (DeckCommander.MpaRadius); null: the game's own.)
        public double? MpaRadiusNm;
        // ((Package L2, per-role stations) Its AEW stations' bearing (the most dangerous sector its side doesn't see: ThreatAxes.Unseen) and its
        // patrol stations' (MPA, an ASW helicopter's MPA station: the submarine axis, else ahead along its ship's course); null: on the CAP's
        // bearing, as the game puts them (AI.UpdateAirStations). Placed by the Game layer after the game's own (FlightDeck.
        // SetThreatBearingStationPosition with its threat bearing set for the station: BattleSession.AirOps.RoleStations).)
        public double? AewBearingDeg, MpaBearingDeg;
        public string AewWhy, MpaWhy;

        public CapOrder() => GroupId = -1;

        public override string Describe() =>
            $"{DeckName}: CAP {(BearingDeg is double b ? $"{RadiusNm:0} nm out on bearing {b:000}{(SplitBearingDeg is double s ? $" and {s:000}" : "")}" : $"{RadiusNm:0} nm round it, no threat bearing known")} ({Reason})"
            + (AewBearingDeg is double a ? $"; AEW on {a:000} ({AewWhy})" : "") + (MpaBearingDeg is double m ? $"; patrol stations on {m:000} ({MpaWhy})" : "");
    }

    // A search from a deck: `Count` of `Type` in `Loadout` out along `Way` and back (FlightDeckLaunchUnit with the way as its launch
    // task's waypoints, as the game's own MPA launch and the 0.24.3 search pairs).
    internal sealed class ScoutOrder : CommandOrder
    {
        public string DeckTag, DeckName, Type, Loadout;
        public int Count;
        public List<GeoPoint> Way = new List<GeoPoint>();
        public GeoPoint Datum;
        // ((Package F) A spotter's replacement (DeckCommander): the orbit it takes over (its way: laps of it, then home), the spotter it
        // replaces; null: a search.)
        public List<GeoPoint> Orbit;
        public string Replaces;
        // ((Package L2) A radar helicopter searching: flown low (CarrierSearch.HeloAltitudeFt), its way kept outside known SAM rings.)
        public bool Helicopter;

        public ScoutOrder() => GroupId = -1;

        public override string Describe() => Orbit != null
            ? $"{DeckName} sends {Count} {Type} ({Loadout}) to take a spotter's orbit {GeoPoint.DistanceNm(Way.Last(), Datum):0} nm off ({Reason})"
            : $"{DeckName} sends {Count} {Type} ({Loadout}) to search, bearing {(Way.Count > 0 ? GeoPoint.BearingDeg(Way.Last(), Way[0]) : 0):000}, "
            + $"{(Way.Count > 0 ? GeoPoint.DistanceNm(Way.Last(), Way[0]) : 0):0} nm out ({Reason})";
    }

    // Escort fighters of a strike launched from one deck: `Count` of `Type` in `Loadout`, holding at `HoldAt` until the strike is on its way.
    internal sealed class EscortLaunch
    {
        public string DeckTag, Type, Loadout;
        public int Count;
        public GeoPoint HoldAt;
    }

    // ((Package J, SEAD: SeadPlanner) A strike's anti-radiation shooters launched from one deck: `Count` of `Type` in `Loadout` (its ARM
    // `Ammo`, `Rounds` an aircraft, reaching `RangeNm` at `SpeedKn`), for the radar of `EmitterKey`, flying to `HoldAt` (outside its SAMs,
    // inside its ARMs' reach) and holding there for their shot.)
    internal sealed class SeadLaunch
    {
        public string DeckTag, Type, Loadout, Ammo, EmitterKey, EmitterName;
        public int Count, Rounds;
        public double RangeNm, SpeedKn, SamReachNm;
        public GeoPoint HoldAt;
    }

    // A strike (the game's AirStrike, made as a mission trigger's: Trigger.CreateAirStrike): `Strikers` aircraft of `Types` in `Loadout`
    // from `Decks` at `TargetKey` only (its radius 0: no other ship of the target's group taken on by the game's own count), a missile
    // strike (MissileAttack) or a bomb one (BombingRun), aimed at the side's own track (`Datum`); its escorts launched beside it
    // (EscortLaunch); `Ew`: a deck of its holds an EW loadout (until package K the game's own jamming support came with it then,
    // AirStrikeStates.WaitForSupportStrike; now its own stand-off jammers, `Jammers`, and the game's no longer). `Needed`: the missiles that swamp the target's air defence (`Defence`); `EnemyFighters`: what it reckons
    // the target's CAP.
    internal sealed class StrikeOrder : CommandOrder
    {
        public int Number;
        public string TargetKey, TargetName, Loadout, Doctrine;
        public bool Missile, Ew;
        public readonly List<string> Types = new List<string>();
        public readonly List<string> Decks = new List<string>();
        public readonly List<string> DeckNames = new List<string>();
        public int Strikers, Missiles, Needed, EnemyFighters;
        public double Defence;
        public readonly List<EscortLaunch> Escorts = new List<EscortLaunch>();
        public GeoPoint Datum;
        // ((Package J) Field: its target is one of the other side's airfields (FieldStrikes), its weapons for targets ashore (bombs, else
        // `LandAmmo`, a land-attack missile); Sead: its anti-radiation shooters (SeadPlanner).)
        public bool Field;
        public string LandAmmo;
        public readonly List<SeadLaunch> Sead = new List<SeadLaunch>();
        // ((Package K) Its stand-off jammers (ElectronicWarfare.JammersFor), and how long the strike is held on deck for them at most (the
        // Game layer's hold in the game's WaitForSupportStrike, whose own support strike is no longer made for the commander's strikes).)
        public readonly List<JamLaunch> Jammers = new List<JamLaunch>();
        public double JamHoldMinutes;

        public StrikeOrder() => GroupId = -1;

        public override string Describe() =>
            $"strike {Number} ({Doctrine}) on {TargetName}: {Strikers} {string.Join("/", Types)} ({Loadout}{(Missile ? $", {Missiles} missiles" : ", bombs")}) from {string.Join(" and ", DeckNames)}"
            + (Escorts.Count > 0 ? $", {Escorts.Sum(e => e.Count)} escort {string.Join("/", Escorts.Select(e => e.Type).Distinct())}" : ", no escort")
            + (Sead.Count > 0 ? $", {Sead.Sum(s => s.Count)} SEAD {string.Join("/", Sead.Select(s => s.Type).Distinct())} ({string.Join(", ", Sead.Select(s => s.Ammo).Distinct())}) at "
                                + string.Join(" and ", Sead.Select(s => s.EmitterName).Distinct()) + "'s radars" : "")
            + (Jammers.Count > 0 ? $", {Jammers.Sum(j => j.Count)} stand-off jammer(s) {string.Join("/", Jammers.Select(j => j.Type).Distinct())} (held for {JamHoldMinutes:0} min at most)" : "")
            + $" ({Reason})";
    }

    // ((Package J, SEAD: SeadPlanner) A strike's anti-radiation shooters (`Keys`, up, for the radar of `EmitterKey`): to `To` and holding
    // there (Hold); their ARMs fired at it at `AtMinutes` (Fire: `Rounds` of `Ammo` each, an engage task on the emitter while its side holds
    // it live on ESM, as a salvo's shot), so as to arrive `LeadSeconds` before the strike's weapons (`StrikeArrivalMinutes`); home (Home).)
    internal enum SeadStep
    {
        Hold,
        Fire,
        Home,
    }

    internal sealed class SeadOrder : CommandOrder
    {
        public int Strike;
        public SeadStep Step;
        public readonly List<string> Keys = new List<string>();
        public string EmitterKey, EmitterName, Ammo;
        public int Rounds;
        public GeoPoint To;
        public double AtMinutes, StrikeArrivalMinutes, LeadSeconds;
        // ((Package L5) Hold: the height (ft) its aircraft hold at (the doctrine's SeadAltitudeFt). Fire: the SAM rings its side knows (its
        // tracks' positions, their reach): a shooter flying within SeadPlanner.GuardMarginNm of one, its ARM not away, is called off.)
        public double AltitudeFt;
        public readonly List<(GeoPoint At, double Nm)> Rings = new List<(GeoPoint, double)>();

        public SeadOrder() => GroupId = -1;

        public override string Describe() => Step switch
        {
            SeadStep.Hold => $"strike {Strike}'s SEAD: {Keys.Count} aircraft to hold {To} for {EmitterName}'s radars ({Reason})",
            SeadStep.Fire => $"strike {Strike}'s SEAD: {Keys.Count} aircraft fire {Rounds} {Ammo} each at {EmitterName}'s radars at {AtMinutes:0.0} min, "
                             + $"arriving {LeadSeconds:0} s before the strike's weapons ({StrikeArrivalMinutes:0.0} min) ({Reason})",
            _ => $"strike {Strike}'s SEAD: {Keys.Count} aircraft home ({Reason})",
        };
    }

    // A strike called back before its attack (AirStrike._retreating: the game's Retreat state sends its aircraft and escorts home).
    internal sealed class StrikeAbortOrder : CommandOrder
    {
        public int Number;
        public string TargetName;

        public StrikeAbortOrder() => GroupId = -1;

        public override string Describe() => $"strike {Number} on {TargetName} called back ({Reason})";
    }

    // ((Package L5: they may fire on a poor track if it comes to it) A missile strike at its launch
    // range whose run the game doesn't begin (its side's track short of the game's 20 nm): every striker's missiles fired at the target's
    // datum (its last known position led along its track to the missiles' arrival), the seekers searching; then home.
    internal sealed class StrikeDatumOrder : CommandOrder
    {
        public int Number;
        public string TargetKey, TargetName;
        public GeoPoint Aim;
        public double AgeMinutes, RangeNm;

        public StrikeDatumOrder() => GroupId = -1;

        public override string Describe() => $"strike {Number} fires at the datum of {TargetName} (its track {AgeMinutes:0} min old), {RangeNm:0} nm off ({Reason})";
    }

    // A strike's escorts sent to `To` (ahead of the strike on its way), or home (`Home`: the game's return to base, to their own deck).
    internal sealed class EscortOrder : CommandOrder
    {
        public int Strike;
        public readonly List<string> Keys = new List<string>();
        public GeoPoint To;
        public bool Home;

        public EscortOrder() => GroupId = -1;

        public override string Describe() => Home ? $"strike {Strike}'s {Keys.Count} escort(s) sent home ({Reason})" : $"strike {Strike}'s {Keys.Count} escort(s) to {To} ({Reason})";
    }

    // A pair of fighters (a leader and its wingmen) sent at an air contact, as a player's attack order (Order.Type.Attack); given every
    // look while it stands (the game drops an attack's engage task before it is in range: the Game layer orders it again then), told when
    // `Fresh`. `Escort`: a strike's escorts on a fighter threatening it.
    internal sealed class InterceptOrder : CommandOrder
    {
        public string PairKey, TargetKey, TargetName;
        public readonly List<string> FighterKeys = new List<string>();
        public double Nm;
        public bool Escort, Fresh;

        public InterceptOrder() => GroupId = -1;

        public override string Describe() =>
            $"{FighterKeys.Count} {(Escort ? "escort" : "fighter")}(s) of pair {PairKey} on {TargetName}, {Nm:0} nm off ({Reason})";
    }

    // A pair let go of its target (its attack called off if still the commander's: CeaseFire, the game's CAP then carries on).
    internal sealed class InterceptReleaseOrder : CommandOrder
    {
        public string PairKey;
        public readonly List<string> FighterKeys = new List<string>();

        public InterceptReleaseOrder() => GroupId = -1;

        public override string Describe() => $"pair {PairKey} let go of its target ({Reason})";
    }

    // A line of the air commander's for the log (waiting for more aircraft, nothing in reach, a strike over).
    internal sealed class AirNote : CommandOrder
    {
        public string Text;

        public AirNote() => GroupId = -1;

        public override string Describe() => Text;
    }
}
