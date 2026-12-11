using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.State
{
    internal enum ContactKind
    {
        Surface,
        Submarine,
        Air,
    }

    // (Rework O2: EMCON is Off / Full only) A group's emissions: Full, its radars on (as O1); Off, all its radars off (it
    // sees by eyes, ESM and sonar, and no ESM hears it). The resolved state (Intel/Emcon.Of) and the side's default (CampaignState.EmconDefault):
    // Full first, so an older save reads Full.
    internal enum EmconMode
    {
        Full,
        Off,
    }

    // (Rework O2) A group's own EMCON setting (TaskForce.Emcon, its MISSION panel): its side's default, or Off or Full whatever that is.
    internal enum EmconSetting
    {
        Default,
        Off,
        Full,
    }

    // (Rework O2) What made a datum (Contact.DatumOf): a radar seen beyond its firm band (O1's wedge), an ESM bearing (a cone from the
    // listener, no range), a submarine's missile launch point (a circle round it) or a surface group's bearing from where its missiles struck
    // (a cone from there toward it). Radar first: an older save's datums.
    internal enum DatumKind
    {
        Radar,
        Esm,
        LaunchPoint,
        ShooterBearing,
        // ((Rework O5: a graded datum area, never a firm contact) A graded report's area (Intel/IntelReports): a circle round
        // where the report puts an enemy group at sea, its radius by the report's grade, among SideIntel.ReportAreas; Source its grade ("C3").)
        Report,
    }

    // What a side knows about one enemy group: where it was last seen and what it looked like. Kept after the
    // group is lost from sight (the position grows uncertain) until it is too old.
    internal sealed class Contact
    {
        // The enemy task force or flight (known to the simulation; the side sees only a contact).
        public int MoverId;
        public ContactKind Kind;
        public GeoPoint Position;
        public DateTime LastSeen;
        public int Count;
        // Seen close enough to know what it is (names and types); stays known once seen.
        public bool Identified;
        // What saw it last, for briefings ("radar, DESRON 15"; "aircraft, Eagle 1"; "coastal radar, Naha").
        public string Source;
        // Its track (Detection): course and speed over the last TrackHours between two fixes, null until known; or
        // stopped (it hasn't moved in that time). FixPosition and FixTime: the fix the track is measured from.
        public double? CourseDeg;
        public double SpeedKnots;
        public bool Stopped;
        public GeoPoint FixPosition;
        public DateTime FixTime;
        // (0.25) What the side saw of the group, kept with the contact (Remember, at each sighting): the map and the
        // Intelligence panel go on showing it as last seen once it is gone from the sea (sunk, in port, merged, landed), as the
        // side doesn't know it is gone, until the contact is forgotten (Intel/ContactMarkers). Its side, its name and flag (shown
        // only once identified), its units (the map's symbol) and whether it is a convoy (a convoy's dot, once identified). An
        // older save's contacts have none (Name null) until seen again.
        public string SideId, Name, Nation;
        public readonly List<string> Units = new List<string>();
        public bool Convoy;
        // ((Rework O1) A datum's wedge: a group a radar sees beyond its firm band (SensorSuite.FirmShare of its
        // reach), unidentified, somewhere in a cone from where that sensor was (DatumFrom) along DatumBearingDeg, DatumHalfAngleDeg each side,
        // between DatumInnerNm (its firm band's edge) and DatumOuterNm (its reach); Position the wedge's middle (Detection.Datum). DatumOuterNm
        // 0: a firm contact, every contact of SideIntel.Contacts (an older save's too); datums live in SideIntel.Datums only.)
        public GeoPoint DatumFrom;
        public double DatumBearingDeg, DatumInnerNm, DatumOuterNm, DatumHalfAngleDeg;
        // ((Cones not updated fast enough, completely disconnected from fast-moving aircraft) The group or
        // flight whose radar or ESM holds it (0: a base's, none, an older save's): between two sweeps the map draws its wedge from where that
        // sensor is now, not where it was at the sweep (Intel/ContactMarkers.DatumApex).
        public int DatumSensorId;
        // ((Rework O2) What made it (DatumKind; Radar in an older save). An ESM datum is a cone from the listener (DatumInnerNm 0,
        // DatumOuterNm the ESM's range on that radar); a launch point a circle (DatumHalfAngleDeg 180: DatumFrom its centre, DatumOuterNm its
        // radius); a shooter's bearing a cone from where its missiles struck. The last two among SideIntel.Reveals, LastSeen the strike, FixTime
        // the launch.)
        public DatumKind DatumOf;
        // ((1.0.4: no ring round the base, the base marked instead) A landing report's area that
        // names a base (IntelReports: LandingStage above 0, its BaseId): the base it names; null for any other and in an older save. The area
        // stands as before for the rules (Battles.Rings: who holds whom); the map draws no ring round it, only "Landing reported (C4)" at the
        // base (UI/Map/DatumLayer, ContactMarkers.DatumName).
        public string ReportBaseId;
        // ((Rework O6) This track's serial, given when the contact (or datum, reveal, report area) is made, never saved: the INTELLIGENCE
        // window numbers its tracks by it (Intel/IntelBoard), so a track lost and picked up again is a new one with a new number, never its old.)
        [NonSerialized] public long Track = System.Threading.Interlocked.Increment(ref _tracks);
        private static long _tracks;

        public bool IsDatum => DatumOuterNm > 0;
        // (Rework O2) A circle round DatumFrom rather than a wedge: a launch point's.
        public bool IsCircle => DatumHalfAngleDeg >= 180;

        // (0.25) Keeps what the side sees of `group` now (above).
        // ((Perf: the campaign map must never chug) Copied with plain loops: the fog's sweep remembers every contact it holds
        // firm, each sweep, and AddRange over a Select allocated an iterator and a buffer each time.)
        public void Remember(Mover group)
        {
            SideId = group.SideId;
            Name = group.Name;
            Nation = group.Nation;
            Convoy = group is TaskForce t && t.Convoy != null;
            Units.Clear();
            if (group is TaskForce taskForce)
                foreach (Hull hull in taskForce.Ships)
                    Units.Add(hull.UnitIni);
            else if (group is Flight flight)
                foreach (Airframe airframe in flight.Airframes)
                    Units.Add(airframe.UnitIni);
        }

        // How far it may have gone since it was last seen, at a typical top speed for its kind ((rework A) on the map: a ship's 6x,
        // 150 kn for a surface group and 90 for a submarine, MapKnots).
        public double UncertaintyNm(DateTime now) => Math.Max(0, (now - LastSeen).TotalHours) * MapKnots(Kind);

        // How strongly a lost contact is still shown on the map: 1 while fresh (seen within SideIntel.FreshHours, a ship's a sixth of it:
        // FreshHoursOf), then fading evenly to 0 when it is forgotten (`forgetHours` after it was last seen: Intel.Detection.ForgetAfterHours).
        public double Visibility(DateTime now, double forgetHours)
        {
            double fresh = SideIntel.FreshHoursOf(Kind);
            double lost = (now - LastSeen).TotalHours - fresh;
            return lost <= 0 ? 1 : Math.Max(0, 1 - lost / Math.Max(0.01, forgetHours - fresh));
        }

        // A typical top speed for a kind, real knots (the battles' pictures reckon with it: BattleAI/BattlePictures).
        public static double TypicalKnots(ContactKind kind) => kind switch
        {
            ContactKind.Air => 450,
            ContactKind.Submarine => 15,
            _ => 25,
        };

        // (Rework A: ships move 6x faster on the campaign map; now 3x) A kind's factor on the map: MapScale.ShipFactor
        // for a surface group or a submarine, 1 for aircraft (and missiles). The ages a contact is judged by (fresh, tracked, spotted, located)
        // are a third for a ship's: in a third of the time it has sailed as far as it did; an aircraft's are unchanged. Its typical speed on
        // the map: TypicalKnots times it (UncertaintyNm).
        public static double MapFactor(ContactKind kind) => kind == ContactKind.Air ? 1 : MapScale.ShipFactor;

        public static double MapKnots(ContactKind kind) => TypicalKnots(kind) * MapFactor(kind);
    }

    // One side's picture of the enemy.
    internal sealed class SideIntel
    {
        // Seen this recently: the side knows where it is now (not only where it was). An aircraft's (and a missile's); (rework A) a
        // ship's or a submarine's a sixth of it, 5 min, as they sail 6x on the map: FreshHoursOf.
        public const double FreshHours = 0.5;

        public static double FreshHoursOf(ContactKind kind) => FreshHours / Contact.MapFactor(kind);

        public string SideId;
        // (Sorted: the same order whatever was added and removed before, so a loaded campaign runs on as the original.)
        public readonly SortedDictionary<int, Contact> Contacts = new SortedDictionary<int, Contact>();
        // ((Rework O1: beyond the firm band, out to the reach, a datum: a rough area, unidentified, no exact position) The
        // enemy groups a radar of the side sees only beyond its firm band at the last sweep, by id (Contact's Datum wedge): kept apart from
        // Contacts so that nothing that plans on the side's contacts (the player's commanders and the blind enemy, raids and their spotters,
        // battles, briefings; ((Rework P1) the enemy's plan reads the truth, Intel/Knowledge) ever reads one; only the player's map draws them (ContactMarkers.Datums, UI/Map/DatumLayer). Each sweep sets them anew
        // (a firm look takes the group out; one no longer seen is dropped). Empty in an older save.
        public readonly SortedDictionary<int, Contact> Datums = new SortedDictionary<int, Contact>();
        // ((Rework O2: firing reveals the shooter to the player's side only for now) The datums enemy fire gave the side away
        // from its sweeps (Intel/Reveals: a submarine's launch point, a surface group's bearing), each kept Reveals.KeepHours from the strike
        // (LastSeen), fading, then dropped (Detection.Update). Like Datums, nothing plans on them; only the player's map draws them. Empty in an
        // older save.
        public readonly List<Contact> Reveals = new List<Contact>();
        // ((Rework O5) The areas its graded reports put enemy groups at sea in (DatumKind.Report circles, MoverId the report's id
        // negated: never a group's), each kept IntelReports.AreaHours from the report (LastSeen), fading, then dropped. Like Reveals, nothing plans
        // on them (the AI side's are stored, unused until package P); only the player's map draws his. Empty in an older save.)
        public readonly List<Contact> ReportAreas = new List<Contact>();
        // (0.22) The enemy's bases as last seen, by place (a port's id for it and the airfield beside it):
        // Sim/Invasions.LookAtBases. Empty in an older save.
        public readonly SortedDictionary<string, BaseSighting> Bases = new SortedDictionary<string, BaseSighting>();
        // (0.24.3: a spotter is required) When a spotter of the side last held each enemy group (by its id) on its own sensors: a
        // recon or patrol aircraft, a ship group or a submarine (Detection.Update); an anti-ship raid goes only at a group held so
        // lately (SideView, KnownEnemy.Spotted). Empty in an older save.
        public readonly SortedDictionary<int, DateTime> Spotted = new SortedDictionary<int, DateTime>();
        // (0.24.3: the aircraft whose sighting launches a raid stays on the target) Which of the side's spotters held each enemy group (by its
        // id) at that sweep: the unit (Mover.Id) that saw it best (Detection.Update). Empty in an older save.
        public readonly SortedDictionary<int, int> SpottedBy = new SortedDictionary<int, int>();
        // ((Rework P2: the cast is added only outside every circle his side looked at in the last 12 h (a saved history: every 30
        // minutes, each of his movers' and bases' position and reach, kept 12 h)) Where the player's side has had eyes: one circle per unit and
        // place, sampled on the game master's plan clock (AI/Cast.Sample, LookedThrough the last sample), a unit still where it was and seeing as
        // far stretching its circle's time (Until) rather than adding one; dropped LookedHours after its Until. The player's side's only; empty
        // in a save from before (the game master then starts from what it finds).
        public readonly List<LookedAt> Looked = new List<LookedAt>();
        public DateTime LookedThrough;
        // ((Rework P, K3: a scouted port keeps its forces 24 hours) The last time his looked-at history took in each port of the other
        // sides (its place key, as Bases), kept AI/Cast.PortKeepHours (the history itself only LookedHours): a removal from that port waits it out.
        // Empty in a save from before.)
        public readonly Dictionary<string, DateTime> PortLooked = new Dictionary<string, DateTime>();

        public bool Sees(int moverId, DateTime now) => Contacts.TryGetValue(moverId, out Contact c) && (now - c.LastSeen).TotalHours <= FreshHoursOf(c.Kind);
    }

    // (Rework P2) One circle the player's side looked at (SideIntel.Looked): whose (Key: "m" and a mover's id, "b" and a base's), where, how far
    // it saw a surface ship (the reference destroyer, Detection.SensorsOf) and a submarine, and from when until when it was so.
    // ((C2) Was: where a moving sensor was at the sample before (null: it stood, or none): it swept the segment from there to At.
    // MaxNm: the farthest it sees anything (SensorProfile.MaxNm, the cap on a bigger target's reach; 0 in an older save: no cap).)
    // ((Never cheated: a flight's last leg is never stored) HomeBaseId, CarrierHullId: a flight's field or carrier (its squadron's
    // base, Flight.CarrierHullId), kept so that when it is gone at the next sample the leg from its last place home is stored as swept (AI/Cast.
    // Sample); null and 0 for anything else, for that last leg's own entry, and in an older save.)
    internal sealed class LookedAt
    {
        public string Key;
        public GeoPoint At;
        public GeoPoint? Was;
        public double SurfaceNm, SubNm, MaxNm;
        public DateTime From, Until;
        public string HomeBaseId;
        public int CarrierHullId;
    }

    // (0.22: forces are added to the intel screen if friendly forces were within 200 nm of the base;
    // land units 200 nm, the rest closer) An enemy base (its place) as we last saw it, in two parts, each kept as it was until its
    // next look (the Intelligence panel's "as last seen"), each with its own time: its land units standing (anti-ship
    // batteries, SAM sites, ground units: At), seen when one of our groups or flights is within Sim/Invasions.LookNm, or listed
    // in a battle's screens (Invasions.NoteDefences); its holder's ships in port and aircraft on the ground (ForcesAt, null:
    // never), seen only by a flight of ours within Invasions.ReconNm. Its holder then: a base that has changed hands since is
    // unknown.
    internal sealed class BaseSighting
    {
        public DateTime At;
        public string Holder;
        public int Batteries, SamSites, GroundUnits;
        // (Its radars, and its stored units by type as last seen: what the contact line may name of an enemy field beyond 25 nm. Empty in an older save.)
        public int Radars;
        public readonly List<string> StoredSeen = new List<string>();
        public DateTime? ForcesAt;
        public int ShipsInPort, Aircraft;
        // ((Rework O4: RORSAT updates only ships in port, ELINT only radar sites) The satellites' partial looks, each with its
        // own time: a radar satellite's count of the ships in port alone (ShipsAt: ShipsInPort from then, the aircraft as of ForcesAt), an ELINT
        // satellite's of the radar sites alone (SitesAt: Batteries and SamSites from then, the ground units as of At). Null: none, or older than
        // the full look (a later SeeLand / SeeForces counts everything again). A sighting first made by such a look has At default (land units
        // never looked at: LandSeen false) or ForcesAt null. Null in an older save.
        public DateTime? ShipsAt, SitesAt;
        // ((Rework G8) Who made the last full look at its land units and at its ships and aircraft when it was not our forces' own (the SEAL team ashore: "the SEAL team ashore",
        // Invasions.SealLook); null: ours, as before (IntelBoard's words).)
        public string LandBy, ForcesBy;

        public bool LandSeen => At != default;
        // Whether the partial looks are the newer word on their part.
        public bool ShipsNewer => ShipsAt is DateTime s && (ForcesAt == null || s > ForcesAt.Value);
        public bool SitesNewer => SitesAt is DateTime s && (!LandSeen || s > At);

        private static string Of(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

        // "3 anti-ship batteries, 2 SAM sites" (the radar sites, an ELINT's look).
        public string DescribeSites() => $"{Of(Batteries, "anti-ship battery", "anti-ship batteries")}, {Of(SamSites, "SAM site", "SAM sites")}{(Radars > 0 ? $", {Of(Radars, "radar", "radars")}" : "")}";

        // "4 ships in port" ("no ships in port").
        public string DescribeShips() => ShipsInPort == 0 ? "no ships in port" : Of(ShipsInPort, "ship in port", "ships in port");

        // "3 anti-ship batteries, 2 SAM sites, 3 ground units".
        public string DescribeLand() =>
            $"{Of(Batteries, "anti-ship battery", "anti-ship batteries")}, {Of(SamSites, "SAM site", "SAM sites")}, {Of(GroundUnits, "ground unit", "ground units")}";

        // "4 ships in port, 12 aircraft" ("no ships in port, no aircraft"), or null when never seen.
        public string DescribeForces() => ForcesAt == null ? null
            : $"{(ShipsInPort == 0 ? "no ships in port" : Of(ShipsInPort, "ship in port", "ships in port"))}, {(Aircraft == 0 ? "no aircraft" : $"{Aircraft} aircraft")}";

        // Both: "3 anti-ship batteries, 2 SAM sites, 3 ground units; 4 ships in port, 12 aircraft".
        public string Describe() => DescribeForces() is string forces ? $"{DescribeLand()}; {forces}" : DescribeLand();
    }
}
