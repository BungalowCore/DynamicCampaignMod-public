using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((1.0.4 contact rings) The campaign's side of the
    // contact rings (the rules themselves: ContactRings):
    // - S1-S2: a group's ring now (RingNow for the screens; RingAgainst for Detect, worked out once a group a step, Detect's _rings), from its
    //   setting (TaskForce.Ring, else its navy's: SettingOf), the waters at its position, its row (a carrier with an aircraft up: AircraftUp),
    //   and what shrinks it there (the weather at it, night, its radars, a fast submarine);
    // - S3: who holds whom (HisHolds, EnemyHolds) and whether a pair opens a contact now, at whose ring (Opens);
    // - S4: the must-fight ring and the can-join area of a contact (MustFight, CanJoinAt), the far groups that join (FarJoins: his by his tick,
    //   an AI group's by its own order or the useful rule, FarChoiceOf; a flight by its own mission, OwnMission), his list to tick (CanJoin,
    //   Tick), and whether he may avoid (AvoidAllowed).
    internal sealed partial class Battles
    {
        // --- S1, S2: a group's ring -------------------------------------------------------------------------------------------------------

        // What a group's ring is made of now, before what it is against: its row and setting, its distance before the factors (the waters'),
        // the factors on it and the result, its row's Close distance (the floor), and whether the sea is rough where it is.
        internal struct RingParts
        {
            public ContactRings.Row Row;
            public ContactRing? Setting;
            public double BaseNm, CloseNm, Nm;
            public ContactRings.Shrink Shrink;
            public bool Rough;
            // The three distances of its row for its waters (Far, Medium, Close): a surface group's graded, a carrier's or a submarine's fixed.
            public double FarNm, MediumNm, Close3Nm;
            // A carrier group: the surface row's three for its waters (what she uses with no aircraft up).
            public bool Carrier;
            public double SurfaceFarNm, SurfaceMediumNm, SurfaceCloseNm;
            public bool Submarine, AircraftUp;
        }

        // ((S1, S6.2) A task force's setting: its own (TaskForce.Ring), else its navy's.)
        public ContactRing SettingOf(TaskForce group)
        {
            if (group.Ring is ContactRing own)
                return own;
            string nation = NavyOf(group);
            bool submarines = IsSubmarineGroup(group), carrier = HasCarrier(group);
            // (Its ships' missiles looked for only when the navy's setting turns on them.)
            bool missiles = ContactRings.SettingNeedsMissiles(nation, submarines, carrier) && CarriesAntiShipMissiles(group);
            return ContactRings.NavySetting(nation, submarines, carrier, missiles);
        }

        // A group's navy: its own nation, else (a group with none) its first ship's that has one.
        private static string NavyOf(TaskForce group)
        {
            if (group.Nation != null)
                return group.Nation;
            foreach (Hull hull in group.Ships)
                if (hull.Nation != null)
                    return hull.Nation;
            return null;
        }

        // ((S1) "Soviet groups with anti-ship missiles": any of its ships' classes carrying an anti-ship missile in its full load, kept by class
        // (ContactRings.AntiShipClass, the one cache the planning's SettingOf shares).)
        private bool CarriesAntiShipMissiles(TaskForce group)
        {
            foreach (Hull hull in group.Ships)
                if (ContactRings.AntiShipClass(_catalog, hull))
                    return true;
            return false;
        }

        // ((S6.5, my reading told to him) A carrier's "aircraft up": a flight launched from one of her carriers (a fleet carrier or a CVS) that
        // is in the air (every flight of the campaign is: Flight.CarrierHullId on her hull). In Detect read once a step (_flightsUp).
        public bool AircraftUp(TaskForce group)
        {
            if (!HasCarrier(group))
                return false;
            if (_detecting)
            {
                if (!_flightsUpRead)
                {
                    _flightsUp.Clear();
                    foreach (Flight f in _state.Flights)
                        if (f.CarrierHullId != 0)
                            _flightsUp.Add(f.CarrierHullId);
                    _flightsUpRead = true;
                }
                foreach (Hull hull in group.Ships)
                    if (_flightsUp.Contains(hull.Id) && IsCarrierHull(hull))
                        return true;
                return false;
            }
            foreach (Hull hull in group.Ships)
                if (IsCarrierHull(hull))
                    foreach (Flight f in _state.Flights)
                        if (f.CarrierHullId == hull.Id && f.SideId == group.SideId)
                            return true;
            return false;
        }

        private bool IsCarrierHull(Hull hull) => _catalog.Ship(hull.UnitIni) is ShipSpec spec && (spec.HasRole("Carrier") || spec.HasRole("CVS"));

        // (Detect's own, kept between steps: a group's ring parts once a step, the carriers' hulls with a flight up once a step.)
        private readonly Dictionary<Mover, RingParts> _rings = new Dictionary<Mover, RingParts>();
        private readonly HashSet<int> _flightsUp = new HashSet<int>();
        private bool _flightsUpRead, _detecting;

        // ((S1, S2) A group's or flight's ring parts now.)
        internal RingParts PartsOf(Mover mover)
        {
            if (_detecting && _rings.TryGetValue(mover, out RingParts kept))
                return kept;
            RingParts parts = Parts(mover);
            if (_detecting)
                _rings[mover] = parts;
            return parts;
        }

        private RingParts Parts(Mover mover)
        {
            GeoPoint at = mover.Position;
            double t = _nav == null ? 1 : ContactRings.WatersT(_nav.CoastDistanceNm(at));
            var parts = new RingParts();
            WeatherSample weather = WeatherFx?.At(at) ?? default;
            parts.Rough = weather.SeaState >= ContactRings.RoughSeaState;
            bool night = Weather.IsNight(at, _state.Now);
            bool rain = weather.HeavyRain || weather.Thunderstorm;
            if (mover is TaskForce group)
            {
                ContactRing setting = SettingOf(group);
                parts.Setting = setting;
                parts.Submarine = IsSubmarineGroup(group);
                parts.Carrier = !parts.Submarine && HasCarrier(group);
                parts.AircraftUp = parts.Carrier && AircraftUp(group);
                parts.Row = parts.Submarine ? ContactRings.Row.Submarine : parts.AircraftUp ? ContactRings.Row.Carrier : ContactRings.Row.Surface;
                parts.FarNm = ContactRings.Nm(parts.Row, ContactRing.Far, t);
                parts.MediumNm = ContactRings.Nm(parts.Row, ContactRing.Medium, t);
                parts.Close3Nm = ContactRings.Nm(parts.Row, ContactRing.Close, t);
                parts.SurfaceFarNm = ContactRings.Nm(ContactRings.Row.Surface, ContactRing.Far, t);
                parts.SurfaceMediumNm = ContactRings.Nm(ContactRings.Row.Surface, ContactRing.Medium, t);
                parts.SurfaceCloseNm = ContactRings.Nm(ContactRings.Row.Surface, ContactRing.Close, t);
                parts.BaseNm = ContactRings.Nm(parts.Row, setting, t);
                parts.CloseNm = parts.Close3Nm;
                bool radarsOff = Intel.Emcon.Of(_state, group) == EmconMode.Off;
                parts.Shrink = ContactRings.Factors(parts.Row, rain, weather.Fog, night, parts.Submarine && parts.Rough, radarsOff, parts.Submarine && FastSubmarine(group));
            }
            else
            {
                // ((S1) "A flight's distance is today's for the waters (100 nm open sea, 55 by a coast, graded), with the factors of S2.")
                parts.Row = ContactRings.Row.Flight;
                parts.BaseNm = RangesAt(at).ContactNm;
                parts.FarNm = parts.MediumNm = parts.Close3Nm = parts.BaseNm;
                // OPEN: a flight has no row and no Close distance; its floor (S6.4) is the surface row's Close for its waters (40-50 nm), the
                // least change from today's 55-100 nm.
                parts.CloseNm = ContactRings.Nm(ContactRings.Row.Surface, ContactRing.Close, t);
                parts.Shrink = ContactRings.Factors(parts.Row, rain, weather.Fog, night, false, false, false);
            }
            parts.Nm = ContactRings.Shrunk(parts.BaseNm, parts.Shrink, parts.CloseNm);
            return parts;
        }

        // ((S2) "A submarine faster than 12 kn": a submarine group under way (a course to sail) at more than 12 kn, its speed now (Movement.SpeedOf,
        // real knots, the weather's cap on it). A boat with no course is still.)
        public bool FastSubmarine(Mover mover) =>
            mover is TaskForce t && t.Route.Count > 0 && IsSubmarineGroup(t) && Movement.SpeedOf(t) > ContactRings.FastSubmarineKnots + 1e-9;

        // ((S2, S6.1) `x`'s ring against `y`: its own (S6.1: against a submarine its own usual ring, not the submarine row), with S2's sea state
        // factor when `y` is a submarine group in a sea of 6 or more (once: a submarine's own ring already has it from her sea).)
        internal double RingAgainst(Mover x, Mover y)
        {
            RingParts parts = PartsOf(x);
            if (!(y is TaskForce target) || !IsSubmarineGroup(target) || parts.Row == ContactRings.Row.Submarine)
                return parts.Nm;
            double baseNm = parts.BaseNm, closeNm = parts.CloseNm;
            if (!ContactRings.AgainstSubmarineOwnRing && parts.Setting is ContactRing setting)
            {
                baseNm = ContactRings.Nm(ContactRings.Row.Submarine, setting);
                closeNm = ContactRings.SubClose;
            }
            bool rough = PartsOf(y).Rough;
            if (!rough && baseNm == parts.BaseNm)
                return parts.Nm;
            return ContactRings.Shrunk(baseNm, rough ? parts.Shrink | ContactRings.Shrink.RoughSea : parts.Shrink, closeNm);
        }

        // ((S5, for the screens) A group's ring now, as its MISSION panel row and the map layer show it.)
        internal sealed class RingNow
        {
            // Its setting (null: a flight, which has none).
            public ContactRing? Setting;
            // The three distances for the waters it is in, for the row's labels ("Far 110 nm", "Medium 80 nm", "Close 50 nm").
            public double FarNm, MediumNm, CloseNm;
            // The distance in force now, and what shrinks it, in the order night, weather, radars ("night", "heavy rain", "fog", "rough sea",
            // "radars off", "above 12 kn"); empty: nothing.
            public double Nm;
            public List<string> Shrunk = new List<string>();
            // A carrier group: whether she has an aircraft up, and the surface row's three she uses with none ("with none she uses 110 / 80 / 50").
            public bool Carrier, AircraftUp;
            public double SurfaceFarNm, SurfaceMediumNm, SurfaceCloseNm;
            // A submarine group ("Above 12 kn her ring halves and she no longer chooses").
            public bool Submarine;
        }

        public RingNow RingOf(Mover mover)
        {
            RingParts p = Parts(mover);
            return new RingNow
            {
                Setting = p.Setting, FarNm = p.FarNm, MediumNm = p.MediumNm, CloseNm = p.Close3Nm, Nm = p.Nm, Shrunk = ContactRings.Words(p.Shrink),
                Carrier = p.Carrier, AircraftUp = p.AircraftUp, SurfaceFarNm = p.SurfaceFarNm, SurfaceMediumNm = p.SurfaceMediumNm, SurfaceCloseNm = p.SurfaceCloseNm,
                Submarine = p.Submarine,
            };
        }

        // ((S4: landings use the new system too, unit + base) A landing's contact (Invasions: an approach, the
        // assault, a beach), opened as before, made ringed for who is pulled in: its two ends the landing group and the base (or beach) it lands
        // on (his end the one on his side: his group, or his base under an enemy landing; the base end's id 0), its contact distance the landing
        // group's own ring in force (RingOf: its setting, its waters, the factors), the must-fight and can-join areas round them as any ringed
        // contact's. Who opened it, its Avoid and its announcement as before (TheyOpened false: a landing keeps its own buttons); its Ranges as
        // before (the landing battle itself unchanged).
        internal void RingLanding(Engagement engagement, TaskForce lander, GeoPoint baseAt)
        {
            if (engagement == null || lander == null)
                return;
            RingNow ring = RingOf(lander);
            bool his = lander.SideId == engagement.PlayerSideId;
            engagement.RingNm = Math.Max(1, ring.Nm);
            engagement.RingSetting = ring.Setting;
            engagement.RingMoverId = lander.Id;
            engagement.RingCentre = lander.Position;
            engagement.TheyOpened = false;
            engagement.HisId = his ? lander.Id : 0;
            engagement.TheirId = his ? 0 : lander.Id;
            engagement.HisAt = his ? lander.Position : baseAt;
            engagement.TheirAt = his ? baseAt : lander.Position;
            engagement.TheirShownAt = his ? baseAt : ShownAt(engagement, lander);
            engagement.ApartNm = GeoPoint.DistanceNm(lander.Position, baseAt);
            engagement.ShipJoinNm = ContactRings.ShipJoinNm(engagement.RingNm);
            engagement.AirJoinNm = ContactRings.AirJoinNm;
        }

        // ((S1, S5) The player sets a group's ring (its MISSION panel); null puts it back to its navy's.)
        public void SetRing(TaskForce group, ContactRing? ring)
        {
            if (group != null)
                group.Ring = ring;
        }

        // --- S3: who holds whom, and whether a pair opens a contact ------------------------------------------------------------------------

        // ((S3) "His side holds an enemy group when it knows roughly where it is: a fresh contact (SideIntel.Sees), a fresh bearing or far radar
        // look on it (SideIntel.Datums), or a fresh report, from any unit of the side.") `side`: his side's id. Without the fog every side holds
        // everything (as before). A datum fresh as a contact of its kind is; a bearing (Intel/Reveals: a shooter's, a launch point) while it is
        // kept (Reveals.KeepHours) and the group within its reach of where it points from; a report (IntelReports: a group at sea) while its area
        // is kept (IntelReports.AreaHours) and the group inside that area.
        internal bool HisHolds(string side, Mover enemy)
        {
            if (!Knowledge.SensorsSweep(_state))
                return true;
            SideIntel intel = _state.IntelOf(side);
            DateTime now = _state.Now;
            if (intel.Sees(enemy.Id, now))
                return true;
            if (intel.Datums.TryGetValue(enemy.Id, out Contact datum) && (now - datum.LastSeen).TotalHours <= SideIntel.FreshHoursOf(datum.Kind))
                return true;
            foreach (Contact reveal in intel.Reveals)
                if (reveal.MoverId == enemy.Id && (now - reveal.LastSeen).TotalHours <= Reveals.KeepHours
                    && GeoPoint.DistanceNm(reveal.DatumFrom, enemy.Position) <= reveal.DatumOuterNm + 1e-6)
                    return true;
            if (intel.ReportAreas.Count > 0 && _state.IntelReports != null)
            {
                SideReports reports = null;
                foreach (Contact area in intel.ReportAreas)
                {
                    if ((now - area.LastSeen).TotalHours > IntelReports.AreaHours || GeoPoint.DistanceNm(area.DatumFrom, enemy.Position) > area.DatumOuterNm + 1e-6)
                        continue;
                    reports ??= _state.IntelReports.Of(side);
                    foreach (IntelReport report in reports.Reports)
                        if (report.Id == -area.MoverId && report.MoverId == enemy.Id)
                            return true;
                }
            }
            return false;
        }

        // ((S3) "The enemy side holds a group or flight of his when its own sensor picture has it (IntelOf(enemy).Sees, today's SensorProfile
        // distances, unchanged) ... His radars on or off change nothing in this. Today's exceptions stay (a shadow never opens the fight, a pair
        // that fought is left alone for its hour).") Without the fog: always. A side that sweeps in full (the classic AI, EnemyBlind) holds what
        // its sweep holds.
        // ((Its own sensor picture) A side whose units sweep thin (Knowledge.Thin: a side the game master owns):
        // for opening a contact, and nothing else, its hold on a surface group or flight of his is faked as its sweep would have found it: a unit
        // of the side with it within its sensors' reach now (Detection.UnitsHold, the sweep's own test, weather and all). Remembered per side and
        // mover of his for the step (_theyHold, cleared by Detect). His submarines: its real contacts, as before. Its sweep, its planning, raids,
        // sorties and the battle commander read Knowledge.Thin as before.
        internal bool EnemyHolds(Mover enemy, Mover ours)
        {
            if (!Knowledge.SensorsSweep(_state))
                return true;
            if (AI.Rhythm.Shadowing(_state, enemy.SideId, enemy.Id, ours.Id))
                return false;
            if (FoughtLately(ours, enemy))
                return false;
            if (Knowledge.Thin(_state, enemy.SideId) && !IsSubmarineGroup(ours))
            {
                if (!_detecting)
                {
                    // (Asked outside a step's look: the side's units where they are now.)
                    Sight.BeginHolds();
                    return Sight.UnitsHold(enemy.SideId, ours);
                }
                if (!_theyHold.TryGetValue((enemy.SideId, ours.Id), out bool held))
                    _theyHold[(enemy.SideId, ours.Id)] = held = Sight.UnitsHold(enemy.SideId, ours);
                return held;
            }
            return _state.IntelOf(enemy.SideId).Sees(ours.Id, _state.Now);
        }

        // (Detect's own, kept between steps: a thin enemy side's faked hold on each mover of his, by side and mover, worked out at most once a
        // step per side.)
        private readonly Dictionary<(string Side, int Mover), bool> _theyHold = new Dictionary<(string Side, int Mover), bool>();

        // ((S3) Whether `p` (his) and `e` (theirs), `nm` apart, open a contact now, and at whose ring: only at a ring of a side that holds the
        // other group; both: the larger (OPEN: two rings of the same distance: his, he decides); his group on Avoid contact opens none with its
        // own (S6.3). ((Only her own ring halves) A submarine above 12 kn is caught only when held, as any submarine:
        // only her own ring halves, RingParts' Fast.)
        internal bool Opens(Mover p, Mover e, double nm, out bool theirs, out double ringNm)
        {
            theirs = false;
            ringNm = 0;
            bool hisHold = HisHolds(p.SideId, e);
            double his = hisHold && ContactRings.OpensWithOwnRing(p) ? RingAgainst(p, e) : 0;
            // ((The fake hold's cost) Their hold asked only when it can matter: the pair inside their ring, and his ring not already the larger
            // one opening it.)
            double theirRing = RingAgainst(e, p);
            bool matters = nm <= theirRing + 1e-9 && theirRing > his;
            double their = matters && EnemyHolds(e, p) ? theirRing : 0;
            if (his <= 0 && their <= 0)
                return false;
            theirs = their > his;
            ringNm = Math.Max(his, their);
            return nm <= ringNm + 1e-9;
        }

        // ((S3) "if it is theirs he gets no Avoid"; the surprise submarine's never.) The player's Avoid button.
        public static bool AvoidAllowed(Engagement engagement) => engagement != null && !engagement.TheyOpened && !HiddenSub(engagement);

        // ((S6.3) The one exception to "no Avoid when they opened it": his groups on Avoid contact caught at their ring
        // still try to break away by themselves, with today's chance (AvoidsByItself, Avoid's roll). Off: no break-away in a contact they opened.
        public const bool AvoidContactBreaksAwayWhenCaught = true;

        // Whether the groups' own break-away (Avoid contact) may roll in `engagement`: wherever the player's Avoid may, and in a contact they
        // opened by AvoidContactBreaksAwayWhenCaught; never against the surprise submarine.
        public static bool BreakAwayAllowed(Engagement engagement) =>
            engagement != null && !HiddenSub(engagement) && (AvoidAllowed(engagement) || AvoidContactBreaksAwayWhenCaught && engagement.TheyOpened);

        // --- S4: who is pulled in ---------------------------------------------------------------------------------------------------------

        // ((S4) "Must fight: every group, flight and airfield of both sides inside the ring that opened the contact (its distance at that
        // moment). This replaces the fixed 100 nm core (Battles.AlwaysJoinNm)"; and a
        // racetrack too: within the contact distance (RingNm) of the stretch between the two groups that made the contact, the same shape round
        // the same two ends as the can-join areas.) A landing is ringed (RingLanding: its group and the base). A contact opened otherwise (a SEAL
        // insertion, the surprise submarine, a stand-off raid, an older save's): AlwaysJoinNm of its point, as before.
        // (Every area goes by the two ends as shown: HisAt and Engagement.TheirEnd, the enemy end as the contact screen
        // draws it (ShownAt), so the drawn outline and the lists agree under the fog.)
        public static bool MustFight(Engagement engagement, GeoPoint at) =>
            engagement.Ringed ? ContactRings.ToSegmentNm(at, engagement.HisAt, engagement.TheirEnd) <= engagement.RingNm + 1e-6
                              : GeoPoint.DistanceNm(engagement.Point, at) <= AlwaysJoinNm;

        // ((S4) Whether `at` lies in the contact's can-join area, one for both sides: within the ships' (`air`
        // false) or the aircraft's and fields' (`air`) distance of the stretch between the two groups in the contact. A contact opened otherwise:
        // its join range of its point, as before.
        public static bool CanJoinAt(Engagement engagement, GeoPoint at, bool air) =>
            engagement.Ringed ? ContactRings.ToSegmentNm(at, engagement.HisAt, engagement.TheirEnd) <= (air ? engagement.AirJoinNm : engagement.ShipJoinNm) + 1e-6
                              : GeoPoint.DistanceNm(engagement.Point, at) <= (air ? (engagement.Ranges ?? ContactRanges.OpenSea).AirJoinNm : (engagement.Ranges ?? ContactRanges.OpenSea).SurfaceJoinNm);

        // How far `at` is from the can-join area's line (the stretch between the two groups; a contact opened otherwise: from its point).
        public static double FromContactNm(Engagement engagement, GeoPoint at) =>
            engagement.Ringed ? ContactRings.ToSegmentNm(at, engagement.HisAt, engagement.TheirEnd) : GeoPoint.DistanceNm(engagement.Point, at);

        // (The aircraft's and fields' join distance in force: a ringed contact's (250 nm), else its ranges' (300 nm).)
        public static double AirJoinOf(Engagement engagement) =>
            engagement.Ringed ? engagement.AirJoinNm : (engagement.Ranges ?? ContactRanges.OpenSea).AirJoinNm;

        // (The enemy end exactly where the contact screen draws `enemy` as the contact opens: ContactBriefing.Believed's
        // centre, called as the deployment screen calls it (under the fog with his side's contact on it, not one held only as a datum; without
        // the fog with none): the estimate's centre, or a stale hold's dead-reckoned place.)
        internal GeoPoint ShownAt(Engagement engagement, Mover enemy)
        {
            Contact contact = null;
            if (_state.Definition.fogOfWar)
            {
                SideIntel intel = _state.IntelOf(engagement.PlayerSideId);
                if (intel.Contacts.TryGetValue(enemy.Id, out Contact held) && !ContactMarkers.HeldAsDatum(intel, enemy.Id))
                    contact = held;
            }
            return ContactBriefing.Believed(this, _state, _nav, engagement, enemy, contact).Centre;
        }

        // ((S5, for the screens) The can-join area's two ends as the contact screen shows them: his group in the contact where it is, the enemy
        // end as shown (Engagement.TheirEnd: its estimate's centre under the fog, never its true place; a base end the base), and the two distances.)
        public (GeoPoint His, GeoPoint Theirs, double ShipsNm, double AircraftNm) JoinArea(Engagement engagement)
        {
            if (!engagement.Ringed)
            {
                var (surface, air) = JoinRanges(engagement);
                return (JoinCentre(engagement), JoinCentre(engagement), surface, air);
            }
            return (engagement.HisAt, engagement.TheirEnd, engagement.ShipJoinNm, engagement.AirJoinNm);
        }

        // (A flight at or below bingo: it has the fuel only to get home and never joins a
        // fight (InReach's must-fight area, the far rules, his "Can join" list: one predicate for all three).
        internal bool AtBingo(Mover m) => m is Flight f && BattleFuel.Of(_state, _air, f).AtBingo;

        // Whether a mover is in the fight already for the far rules (the contact's own, inside the must-fight ring, or his ticked).
        private bool InFight(Engagement engagement, int moverId)
        {
            if (moverId == 0)
                return false;
            foreach (Mover c in engagement.Contacts)
                if (c.Id == moverId)
                    return true;
            Mover m = _state.Mover(moverId);
            return m != null && (MustFight(engagement, m.Position) || engagement.Ticked.Contains(moverId));
        }

        // ((S4) A mover beyond the must-fight ring that joins (a ringed contact's far rule, InReach): one in the can-join area, not going home,
        // not a transport, not a convoy (convoys don't sail to a battle); his own (Career.Commands: every group of his side in Theatre Commander)
        // only once he ticked it; an AI task force (the enemy's, an allied commander's) by FarChoiceOf; an AI flight by its own mission.)
        // (`far`: the far AI groups' choices made once for the call (FarChoices); null: made here.)
        private bool FarJoins(Engagement engagement, Mover m, bool ignoreTicks, Dictionary<int, ContactRings.FarChoice> far = null)
        {
            if (Homebound(m) || IsTransport(m) || IsConvoy(m) || AtBingo(m))
                return false;
            if (!CanJoinAt(engagement, m.Position, m is Flight))
                return false;
            // ((1.0.5, A3: the battle's join rule puts every arm into one battle) His own, an arm of a converge of
            // his AI commanders (AI/AlliedConverge; ConvergeArm) at a mover in the fight: in by its order, ticked or not (in Theatre Commander every group
            // of his is his own, and a fight left to his commanders has no ticks).)
            if (m.SideId == engagement.PlayerSideId && Career.Commands(_state, m))
                return m is TaskForce own && !engagement.ArmsOffered && ConvergeArm(engagement, own) || !ignoreTicks && engagement.Ticked.Contains(m.Id);
            if (m is Flight flight)
                return OwnMission(engagement, flight);
            if (!(m is TaskForce group))
                return false;
            return far != null && far.TryGetValue(group.Id, out ContactRings.FarChoice choice) ? ContactRings.JoinsBy(choice) : ContactRings.JoinsBy(FarChoiceOf(engagement, group));
        }

        // ((S4) "An enemy flight beyond the must-fight ring, within 250 nm: only when this fight is its own mission (intercepting, covering this
        // group, striking it)": its air mission (its side's, or an allied commander's: TaskMemory) an interception, a cover, a strike, a spotter's
        // shadow or a strike's escort, at a mover in the fight.)
        // OPEN: an allied commander's flight (Career) is read by the same rule (the spec names the enemy's only; his own flights are ticked).
        private bool OwnMission(Engagement engagement, Flight flight)
        {
            if (!(TaskMemory(flight.SideId)?.TaskOf(flight.Id) is AI.AirMissionTask task))
                return false;
            return task.Mission is AI.AirMission.Intercept or AI.AirMission.Cover or AI.AirMission.Strike or AI.AirMission.Spot or AI.AirMission.Escort
                   && InFight(engagement, task.TargetId);
        }

        // ((S4) A far AI task force's choice: the fight its own order (an intercept or a commander's chase at a mover in the fight, the group it
        // escorts or covers in it); else it must be able to fight (a weapon or aircraft aboard that can hurt a group of the other side in the
        // fight, Hurts, or an air-to-air missile against the other side's flights there; not on its way home: Leaves, a ReturnTask, a homeward
        // intercept), then the useful rule on its side's odds in the fight (ContactRings.Useful, its navy's Doctrine), on another job (an escort,
        // a landing's cover, a landing, a transit) only at its navy's opportunity odds. The odds: the strength in the fight of each side
        // (StrengthInFight), it added to its own.)
        // (The far AI groups decide nearest first (FarChoices), each joiner's strength added to its side before the next
        // decides; one not among them (inside the must-fight ring, his own, ...) on the strengths in the fight alone.
        internal ContactRings.FarChoice FarChoiceOf(Engagement engagement, TaskForce group) =>
            FarChoices(engagement).TryGetValue(group.Id, out ContactRings.FarChoice choice) ? choice : Decide(engagement, group, null);

        // The far AI task forces of a ringed contact (both AI sides: the enemy's, an allied commander's) with their choices: each in the can-join
        // area beyond the must-fight ring, not in the contact nor ticked, not homebound, a transport or a convoy, nearest the area's line first
        // (then by id); the strength of each that joins added to its side (`added`) before the next decides. Made once a call of InReach.
        private Dictionary<int, ContactRings.FarChoice> FarChoices(Engagement engagement)
        {
            var choices = new Dictionary<int, ContactRings.FarChoice>();
            if (!engagement.Ringed)
                return choices;
            var far = new List<(TaskForce Group, double Nm)>();
            foreach (TaskForce t in _state.TaskForces)
                if (t.AtSea && !(t.SideId == engagement.PlayerSideId && Career.Commands(_state, t)) && !Homebound(t) && !IsTransport(t) && !IsConvoy(t)
                    && (t.SideId == engagement.PlayerSideId || t.SideId == engagement.EnemySideId)
                    && CanJoinAt(engagement, t.Position, air: false) && !MustFight(engagement, t.Position)
                    && !engagement.Contacts.Contains(t) && !engagement.Ticked.Contains(t.Id))
                    far.Add((t, FromContactNm(engagement, t.Position)));
            if (far.Count == 0)
                return choices;
            var added = new Dictionary<string, double>();
            var fight = new Dictionary<string, double>();
            foreach (var (group, _) in far.OrderBy(x => x.Nm).ThenBy(x => x.Group.Id))
            {
                ContactRings.FarChoice choice = Decide(engagement, group, added, fight);
                choices[group.Id] = choice;
                if (ContactRings.JoinsBy(choice))
                    added[group.SideId] = (added.TryGetValue(group.SideId, out double was) ? was : 0) + StrengthOf(group);
            }
            return choices;
        }

        // One far AI group's choice (FarChoiceOf's rule), its side's and the other side's strength in the fight with `added` (the far joiners
        // decided before it, by side; null: none).
        private ContactRings.FarChoice Decide(Engagement engagement, TaskForce group, Dictionary<string, double> added, Dictionary<string, double> fight = null)
        {
            AI.AiTask task = TaskMemory(group.SideId)?.TaskOf(group.Id);
            bool apart = HeldApart(engagement, group, task);
            if (!apart && (task is AI.InterceptTask { Homeward: false } intercept && InFight(engagement, intercept.TargetId)
                || task is AI.CommandChaseTask chase && InFight(engagement, chase.TargetId)
                || AI.CoverLandingTask.Guarded(task) is int guarded && InFight(engagement, guarded)))
                return ContactRings.FarChoice.OwnOrder;
            if (Leaves(group) || task is AI.ReturnTask || task is AI.InterceptTask { Homeward: true } || !CanFightIn(engagement, group))
                return ContactRings.FarChoice.CannotFight;
            string other = group.SideId == engagement.PlayerSideId ? engagement.EnemySideId : engagement.PlayerSideId;
            double Added(string side) => added != null && side != null && added.TryGetValue(side, out double nm) ? nm : 0;
            double InFightOf(string side)
            {
                if (fight == null)
                    return StrengthInFight(engagement, side);
                if (!fight.TryGetValue(side ?? "", out double sum))
                    fight[side ?? ""] = sum = StrengthInFight(engagement, side);
                return sum;
            }
            double ours = InFightOf(group.SideId) + Added(group.SideId), theirs = InFightOf(other) + Added(other), own = StrengthOf(group);
            double without = theirs <= 0 ? double.PositiveInfinity : ours / theirs, with = theirs <= 0 ? double.PositiveInfinity : (ours + own) / theirs;
            return ContactRings.Useful(without, with, Doctrine.Of(NavyOf(group)), OnAnotherJob(task) || apart);
        }

        // ((1.0.5, A3: an early one waits out of reach for the others; the same contact, not the same hour) One of his
        // side's commanders' groups holding off the enemy for a converge (AI/AlliedConverge: an arm not yet released, or its shadow), in a fight
        // none of the other arms of that converge is in (a contact opened by one of his aircraft over the enemy, say): not on its own order,
        // and only at its navy's opportunity odds, as a group on another job. In a fight one of them is in, its own order as before, so every
        // arm joins the converge's one battle. Never the game master's groups.
        // ((1.0.5, A3) One of his side's groups on Automatic on an arm's chase of a converge (AI/AlliedConverge) at a mover in the fight, and not
        // held apart (HeldApart): released, or one of its fellow arms in the fight.)
        private bool ConvergeArm(Engagement engagement, TaskForce group)
        {
            if (!(_state.Command is CommandTree tree) || !tree.Automatic(group.Id)
                || !(TaskMemory(group.SideId)?.TaskOf(group.Id) is AI.InterceptTask { Homeward: false, Shadow: false, AttackId: not 0 } arm))
                return false;
            return InFight(engagement, arm.TargetId) && !HeldApart(engagement, group, arm);
        }

        private bool HeldApart(Engagement engagement, TaskForce group, AI.AiTask task)
        {
            if (group.SideId != engagement.PlayerSideId || !(task is AI.InterceptTask { Homeward: false, AttackId: not 0 } arm) || arm.Released != default || arm.HoldAt == null)
                return false;
            foreach (AI.AiTask t in TaskMemory(group.SideId).Tasks)
                if (t is AI.InterceptTask { Homeward: false, Shadow: false } mate && mate.AttackId == arm.AttackId && mate.MoverId != group.Id && InFight(engagement, mate.MoverId))
                    return false;
            return true;
        }

        // ((S4) "On another job (an escort, a landing's cover, a transit)": a convoy's escort, a landing's cover, the landing itself, a regroup,
        // a commander's move, a crossing. A patrol, a station, a lane box, a lane's cover or no task: free.)
        private static bool OnAnotherJob(AI.AiTask task) =>
            task is AI.EscortTask || task is AI.CoverLandingTask || task is AI.InvasionTask || task is AI.RegroupTask || task is AI.CommandMoveTask || task is AI.CrossingTask;

        private bool CanFightIn(Engagement engagement, TaskForce group)
        {
            bool flights = false;
            foreach (Mover m in FightMovers(engagement))
            {
                if (m.SideId == group.SideId)
                    continue;
                if (m is TaskForce enemy && enemy.Ships.Count > 0 && Hurts(group, enemy, GeoPoint.DistanceNm(group.Position, enemy.Position)) != null)
                    return true;
                flights |= m is Flight;
            }
            if (!flights)
                return false;
            foreach (Hull hull in group.Ships)
                if (_catalog.Ship(hull.UnitIni) is ShipSpec spec)
                    foreach (KeyValuePair<string, int> ammo in hull.Ammo.Count > 0 ? hull.Ammo : (IReadOnlyDictionary<string, int>)Logistics.FullLoad(spec, hull))
                        if (ammo.Value > 0 && _catalog.Weapon(ammo.Key) is WeaponSpec w && w.Aaw && w.Missile)
                            return true;
            return false;
        }

        // The movers in the fight before any far group joins: the contact's own, those inside the must-fight ring, his ticked ones.
        private IEnumerable<Mover> FightMovers(Engagement engagement)
        {
            foreach (Mover m in _state.Movers)
                if (!(m is Flight { Unarmed: true }) && (engagement.Contacts.Contains(m) || MustFight(engagement, m.Position) || engagement.Ticked.Contains(m.Id)))
                    yield return m;
        }

        // A side's strength in the fight before any far group joins (FightMovers): its ships by their classes (UnitRatings, as the fields' sorties
        // weigh ours), each aircraft of its flights as an anti-ship aircraft (SortieAntiShipRating). OPEN: fields and their defences ashore are not
        // counted in these odds (the spec does not say; a field's own sortie is weighed by the same figure when its commander decides).
        private double StrengthInFight(Engagement engagement, string sideId)
        {
            double sum = 0;
            foreach (Mover m in FightMovers(engagement))
                if (m.SideId == sideId)
                    sum += StrengthOf(m);
            return sum;
        }

        private double StrengthOf(Mover m)
        {
            if (m is TaskForce t)
            {
                double sum = 0;
                foreach (Hull hull in t.Ships)
                    if (_catalog.Ship(hull.UnitIni) != null)
                        sum += UnitRatings.Sum(UnitRatings.Class(_catalog, hull.UnitIni));
                return sum;
            }
            return m is Flight f ? f.Airframes.Count * SortieAntiShipRating : 0;
        }

        // ((S4) An enemy field's sortie into a ringed contact (EnemySorties, which has chosen the fields: the enemy's, in the air reach or a
        // source, its runway in, not the landing's own place, not resting unless inside). `antiShip`, `fighters`: the kinds the fight needs
        // (his surface ships in it; his aircraft in it: KindsNeeded). "Inside the must-fight ring a field is in the fight with what it has
        // ready": every ready aircraft its stock arms in the kind's loadout, none kept. Beyond it "its commander decides by the same useful rule;
        // when it sends, one flight of 4 of the kind the fight needs (... 2 if it has fewer ready), so 8 at most when both are needed. It keeps a
        // third of its aircraft home and rests 2 hours after a sortie, as today": today's share kept (SortieKeepShare, SortieFightersKept first),
        // a flight of each kind needed (ContactRings.FlightOf) from what is left, sent only when ContactRings.Useful says it joins (the field's
        // nation's Doctrine, its sortie weighed SortieAntiShipRating an aircraft against the strength in the fight, StrengthInFight).
        // (`sentBefore`: what the nearer fields sent (SortieAntiShipRating an aircraft), added to its side's strength
        // before this one decides; what this one sends is added to it.)
        private void RingedSortie(Engagement engagement, IGrouping<string, Squadron> field, bool antiShip, bool fighters, Dictionary<string, BaseStock> fieldStocks,
                                  List<AirfieldSortie> sorties, ref double sentBefore)
        {
            if (!antiShip && !fighters)
                return;
            BaseDefinition b = _state.Base(field.Key);
            GeoPoint at = _state.Position(b);
            bool inside = MustFight(engagement, at);
            double nm = GeoPoint.DistanceNm(at, engagement.Point);
            if (!fieldStocks.TryGetValue(field.Key, out BaseStock stock))
                fieldStocks[field.Key] = stock = _state.StockOf(field.Key).Copy();
            var types = new List<(Squadron Squadron, string UnitIni, int Ready, bool Fighter, LoadoutSpec Loadout, bool AntiShip)>();
            foreach (Squadron squadron in field)
                foreach (var type in squadron.Airframes.Where(a => a.Status == AirframeStatus.Ready && !NoSortie(a.UnitIni)).GroupBy(a => a.UnitIni))
                {
                    AircraftSpec spec = _catalog.Aircraft(type.Key);
                    if (spec == null)
                        continue;
                    bool Reaches(LoadoutSpec l) => 2 * nm + SortieCombatNm <= spec.RangeNm(l) * (1 - AirOperations.ReserveFraction);
                    bool Armed(LoadoutSpec l) => l.InService(_state.Now.Year) && Reaches(l) && Logistics.CanArm(stock, _catalog, l, 1) > 0;
                    LoadoutSpec Of(AI.AirRole role, bool hitsShips = false) => AI.AirRoles.Pick(spec.Loadouts, role, _catalog, l => Armed(l)
                        && (!hitsShips || l.Weapons.Any(w => w.Value > 0 && _catalog.Weapon(w.Key) is WeaponSpec weapon && weapon.Asuw && weapon.Category != AmmoCategory.Gun)));
                    LoadoutSpec ship = antiShip ? Of(AI.AirRole.AntiShip) ?? Of(AI.AirRole.Strike, hitsShips: true) : null;
                    LoadoutSpec air = fighters ? Of(AI.AirRole.AirSuperiority) : null;
                    bool fighter = spec.Loadouts.Any(l => AI.AirRoles.For(l, AI.AirRole.AirSuperiority, _catalog));
                    // (As today: a type with a loadout for ships flies at them, a fighter with none for ships air-to-air.)
                    types.Add((squadron, type.Key, type.Count(), fighter && ship == null, ship ?? air, ship != null));
                }
            var kept = new int[types.Count];
            if (!inside)
            {
                int ready = types.Sum(t => t.Ready), fighterCount = types.Where(t => t.Fighter).Sum(t => t.Ready);
                int keep = Math.Max((int)Math.Ceiling(ready * SortieKeepShare), Math.Min(SortieFightersKept, fighterCount));
                int keepFighters = Math.Min(fighterCount, keep), keepOthers = keep - keepFighters;
                foreach (int i in Enumerable.Range(0, types.Count).OrderBy(i => types[i].Fighter ? 0 : 1))
                {
                    kept[i] = Math.Min(types[i].Ready, types[i].Fighter ? keepFighters : keepOthers);
                    if (types[i].Fighter)
                        keepFighters -= kept[i];
                    else
                        keepOthers -= kept[i];
                }
            }
            int Free(int i) => types[i].Loadout == null ? 0 : Math.Min(types[i].Ready - kept[i], Logistics.CanArm(stock, _catalog, types[i].Loadout, types[i].Ready - kept[i]));
            int shipRoom = int.MaxValue, airRoom = int.MaxValue;
            if (!inside)
            {
                int shipFree = 0, airFree = 0;
                for (int i = 0; i < types.Count; i++)
                    if (types[i].AntiShip)
                        shipFree += Free(i);
                    else
                        airFree += Free(i);
                shipRoom = antiShip ? ContactRings.FlightOf(shipFree) : 0;
                airRoom = fighters ? ContactRings.FlightOf(airFree) : 0;
                if (shipRoom + airRoom == 0)
                    return;
                // (The fields decide nearest first (EnemySorties' order), each one's flights sent before it counted.)
                double ours = StrengthInFight(engagement, engagement.EnemySideId) + sentBefore, theirs = StrengthInFight(engagement, engagement.PlayerSideId);
                double sent = (shipRoom + airRoom) * SortieAntiShipRating;
                double without = theirs <= 0 ? double.PositiveInfinity : ours / theirs, with = theirs <= 0 ? double.PositiveInfinity : (ours + sent) / theirs;
                if (!ContactRings.JoinsBy(ContactRings.Useful(without, with, Doctrine.Of(_state.NationOf(engagement.EnemySideId, b.nation)), false)))
                    return;
            }
            foreach (int i in Enumerable.Range(0, types.Count).OrderBy(i => types[i].Fighter ? 0 : 1))
            {
                var t = types[i];
                int room = t.AntiShip ? shipRoom : airRoom;
                int count = room <= 0 ? 0 : Math.Min(room, Free(i));
                if (count <= 0)
                    continue;
                Logistics.Reserve(stock, _catalog, t.Loadout, count);
                sorties.Add(new AirfieldSortie { Squadron = t.Squadron, UnitIni = t.UnitIni, LoadoutName = t.Loadout.Name, Count = count, Ai = true });
                sentBefore += count * SortieAntiShipRating;
                if (t.AntiShip)
                    shipRoom -= count;
                else
                    airRoom -= count;
            }
        }

        // ((S4) The kinds of aircraft a ringed contact needs from the enemy's fields: anti-ship against his surface ships in the plan, fighters
        // against his aircraft in it (1 each: needed; 0: not). As SortieNeeds, none anti-ship into a battle a timed attack's arm of a game master
        // side is in (the attack brings its own raid).
        internal (int AntiShip, int Fighters) KindsNeeded(BattlePlan plan)
        {
            Engagement engagement = plan.Engagement;
            bool ships = plan.Units.Any(u => u.SideId == engagement.PlayerSideId && u.Kind == BattleUnitKind.Ship);
            bool aircraft = plan.Units.Any(u => u.SideId == engagement.PlayerSideId && u.Kind == BattleUnitKind.Aircraft);
            if (ships && AI.Rhythm.OwnsSide(_state, engagement.EnemySideId) && TaskMemory(engagement.EnemySideId) is AI.SideAiState ai
                && plan.Units.Any(u => u.SideId == engagement.EnemySideId && u.TaskForce != null
                                       && (ai.TaskOf(u.TaskForce.Id) is AI.InterceptTask { AttackId: not 0 } || AI.Rhythm.AttackArm(ai, u.TaskForce.Id))))
                ships = false;
            return (ships ? 1 : 0, aircraft ? 1 : 0);
        }

        // ((S4) His task forces and flights out in the can-join area, not in the fight by any other rule, for the contact screen's "Can join"
        // list: each with its distance (from the can-join area's line, FromContactNm) and whether he ticked it. Nearest first. Empty for a
        // contact opened otherwise (its reach is as before).
        public List<(Mover Mover, double Nm, bool Ticked)> CanJoin(Engagement engagement)
        {
            var list = new List<(Mover, double, bool)>();
            if (engagement == null || !engagement.Ringed)
                return list;
            List<Mover> forced = InReach(engagement, engagement.PlayerSideId, ignoreTicks: true);
            foreach (Mover m in _state.Movers)
            {
                if (m.SideId != engagement.PlayerSideId || !(m is TaskForce || m is Flight) || m is Flight { Unarmed: true } || forced.Contains(m)
                    || !Career.Commands(_state, m) || Homebound(m) || IsTransport(m) || IsConvoy(m) || AtBingo(m) || m is TaskForce { AtSea: false }
                    || !CanJoinAt(engagement, m.Position, m is Flight) || Lessons.Grounds(_state, m.SideId) && m is Flight)
                    continue;
                list.Add((m, FromContactNm(engagement, m.Position), engagement.Ticked.Contains(m.Id)));
            }
            return list.OrderBy(x => x.Item2).ToList();
        }

        // ((1.0.5, A3: pre-ticked, not forced) A contact offered to him (the contact screen): each converge arm of his
        // commanders in its can-join area that would join by its order (ConvergeArm) ticked for him, and from now on in by his ticks alone.
        public void OfferConvergeArms(Engagement engagement)
        {
            if (engagement == null || !engagement.Ringed || engagement.ArmsOffered)
                return;
            List<int> arms = _state.TaskForces.Where(t => t.SideId == engagement.PlayerSideId && t.AtSea && !engagement.Contacts.Contains(t) && !MustFight(engagement, t.Position)
                                                          && CanJoinAt(engagement, t.Position, air: false) && ConvergeArm(engagement, t)).Select(t => t.Id).ToList();
            engagement.ArmsOffered = true;
            foreach (int id in arms)
                Tick(engagement, id, true);
        }

        // ((S4) Ticks or unticks one of his groups or flights on the "Can join" list before the battle starts: ticked, it joins as a joining group
        // does (InReach: the played battle, the auto-resolve, losses, credit); unticked, in no way. False: not on the list.
        public bool Tick(Engagement engagement, int moverId, bool ticked)
        {
            if (engagement == null || !engagement.Ringed)
                return false;
            if (!ticked)
            {
                Relink(engagement, () => engagement.Ticked.Remove(moverId));
                // ((1.0.5, A3) A converge arm he kept out: out of the converge too, its commander's work taken up again
                // (AI/AlliedConverge counts it "<group> left the attack").)
                if (engagement.ArmsOffered && _state.Command?.Memory is AI.SideAiState memory
                    && memory.TaskOf(moverId) is AI.InterceptTask { AttackId: not 0, Shadow: false } arm
                    && memory.Rhythm.Attacks.FirstOrDefault(a => a.Id == arm.AttackId && a.Sector != 0) is AI.TimedAttack converge)
                {
                    memory.Tasks.Remove(arm);
                    (engagement.KeptOutArms ??= new Dictionary<int, AI.InterceptTask>())[moverId] = arm;
                    if (!converge.StoodOut.Contains(moverId))
                        converge.StoodOut.Add(moverId);
                    if (_state.TaskForces.FirstOrDefault(t => t.Id == moverId) is TaskForce kept && kept.AtSea)
                    {
                        kept.Route.Clear();
                        kept.DestinationPortId = null;
                    }
                }
                return true;
            }
            foreach (var (mover, _, _) in CanJoin(engagement))
                if (mover.Id == moverId)
                {
                    Relink(engagement, () => engagement.Ticked.Add(moverId));
                    // ((1.0.5, A3: untick then re-tick) A converge arm he had unticked on this screen: back in the converge,
                    // its task as it was, no longer counted as having left (TimedAttack.StoodOut).)
                    if (engagement.KeptOutArms != null && engagement.KeptOutArms.TryGetValue(moverId, out AI.InterceptTask kept)
                        && _state.Command?.Memory is AI.SideAiState memory && memory.TaskOf(moverId) == null
                        && memory.Rhythm.Attacks.FirstOrDefault(a => a.Id == kept.AttackId && a.Sector != 0 && a.Over == default) is AI.TimedAttack converge)
                    {
                        converge.StoodOut.Remove(moverId);
                        memory.Tasks.Add(kept);
                        engagement.KeptOutArms.Remove(moverId);
                    }
                    return true;
                }
            return false;
        }

        // (Linked follows the ticks: InReach's deck rule links what a tick brings (a ticked flight's
        // carrier, a ticked carrier's flights aloft); once a tick or untick (`change`) no longer brings it, it leaves Linked, unless it was linked
        // before his first tick (Engagement.LinkedBeforeTicks: in the fight at opening) or is brought now without the ticks or by another tick.)
        private void Relink(Engagement engagement, Action change)
        {
            engagement.LinkedBeforeTicks ??= new HashSet<int>(engagement.Linked);
            HashSet<int> byTicksBefore = BroughtByTicks(engagement);
            change();
            HashSet<int> byTicksNow = BroughtByTicks(engagement);
            foreach (int id in byTicksBefore)
                if (!byTicksNow.Contains(id) && !engagement.LinkedBeforeTicks.Contains(id))
                    engagement.Linked.Remove(id);
            foreach (int id in byTicksNow)
                if (!engagement.Linked.Contains(id))
                    engagement.Linked.Add(id);
        }

        // What InReach links for his side with the ticks that it would not link without them (each run from an empty Linked, which InReach only
        // reads for movers in the contact, already in; Linked put back as it was).
        private HashSet<int> BroughtByTicks(Engagement engagement)
        {
            var kept = new List<int>(engagement.Linked);
            engagement.Linked.Clear();
            InReach(engagement, engagement.PlayerSideId, ignoreTicks: true);
            var without = new HashSet<int>(engagement.Linked);
            engagement.Linked.Clear();
            InReach(engagement, engagement.PlayerSideId, ignoreTicks: false);
            var with = new HashSet<int>(engagement.Linked);
            engagement.Linked.Clear();
            engagement.Linked.AddRange(kept);
            with.ExceptWith(without);
            return with;
        }
    }
}
