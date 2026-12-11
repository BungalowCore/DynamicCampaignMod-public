using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (1.0.1 package 6: the AI's aircraft are reduced, removed and spawned the same way as its ships)
    // The game master's aircraft managed as its ships are (AI/RhythmCap): a cap, refills and arrivals inside it, a quiet trim over it. Before it
    // the aircraft rule only refilled every squadron to its start and nothing ever took any away (Hold the Gap: red's 234 land
    // aircraft against blue's 90).
    // - Counted ("2. Airfields only", both sides: LandAircraft): the aircraft of every squadron of the side at a field, its detachments at other
    //   fields included (Cast.Aircraft's count); never an airlift fleet (Squadron.AirliftOf), a carrier's air wing (her hull's count, aboard or
    //   aloft) nor her wing ashore (Squadron.DetachedFromHullId). For him his whole side (in Career the allies under the other commanders too).
    // - The cap (AirCapOf): the difficulty's factor (the ships' Pace.Cap: Easy 1.2, Normal 1.5, Hard 1.8) times his side's land aircraft, rounded
    //   down; it runs exactly where the ships' cap runs (CapRuns). AirRoom: the cap less the side's land aircraft. An air arrival is made at once
    //   (nothing of it waits to be placed), so nothing pending is counted.
    // - Refills (Cast.AircraftBack): within AirRoom only, every other rule as it was; ((M3) never the cast's own
    //   squadrons, as its ships are never refilled: Cast.Keep keeps no record of them; (1.0.1) of its aircraft, Airframe.CastAdded, wherever they
    //   joined).
    // - The trim (AirTrim, after the ships' Trim): while over the cap, MostAirTrimsPerPlan squadrons a plan at most leave quietly (Cast.
    //   RemoveSquadronQuietly, every one of its refusals kept: a field he looked at in the last 12 h or has a unit near, a satellite pass or an
    //   intel report of his on it (Cast.FieldRefusal, the arrivals' own field test), aircraft of it aloft or on a task, a land front holding
    //   it...), in the ships' order: the cast's own (its aircraft, Airframe.CastAdded, in whichever squadron), the newest first; then the starting ones with no use (none of its
    //   aircraft flew in the last Back hours), then those he never saw (no look of his at their field's aircraft), then the rest. A squadron with
    //   more aircraft than the side is over by gives only that many (closest to the cap, as a group of ships would bring it); ((S3) one with
    //   detachments at other fields keeps one aircraft, the root they belong to). Nothing told.
    // - ((1.0.3) Leaving as its ships do (AirLeave, before the trim): the cast's own aircraft unused for a Back period leave quietly, at or under
    //   the cap too, with the trim's refusals.)
    // - Arrivals (AirArrival, "whatever he needs for the mission, just like ships"; "2. With the ship rhythm"): where its commander wants one of the
    //   rhythm's paced air missions (Commander.AirArrival: a raid beyond the day's own, a counter raid, a timed attack's, one defending; a base
    //   strike beyond the day's or the return strike; their escorts and spotters; (S1) fighters over its own groups and fields, a patrol
    //   aircraft's search) and nothing of its own in reach can fly it at all, an air arrival is decided ((M2) through the rhythm's gate:
    //   counted in the region's committed against its top, Back's quiet honoured: Allows) and made for it: its aircraft of a type fitting
    //   the mission (a loadout for its role in service by the campaign's year, its point within a third of the type's range of the field, as
    //   Commander.Launch reaches), of the types its side flies, those it started with and its catalogue's (AirTypes, the type in service by the
    //   year: AircraftSpec.InService; at a field those flown there first, then its own flag's, each only where its flag is at home as the ships'
    //   home waters say: AirTypesAt), sized as the mission asks within AirRoom and the field's room (FieldLimits) and stock (Logistics.CanArm), at
    //   the nearest field of its side in reach that it holds, is not starved (Cast.Starved), passes the field test (Cast.FieldRefusal), has its
    //   runway up and lost no aircraft to the trim in the last Cast.LeftPortHours. Born in the air on its way from there (Cast.AirSpot: unseen all
    //   the way out, 300 nm from his units) when it can be, ((M1) never an escort), else ready at the field, taking off as any.
    //   MostAirArrivalsPerPlan a plan at most, on the plan round only (the cast's minute: never in React).
    internal sealed partial class Rhythm
    {
        // (As the ships': MostTrimsPerPlan; and a raid, its escort and its spotter at most each plan, MostPeakArrivalsPerPlan.)
        public const int MostAirTrimsPerPlan = MostTrimsPerPlan, MostAirArrivalsPerPlan = MostPeakArrivalsPerPlan;

        // Whether a squadron's aircraft count for the air cap (see the class).
        public static bool LandSquadron(Squadron s) => s.AirliftOf == null && s.DetachedFromHullId == 0 && s.BaseId != null;

        // The land aircraft of `sideId` and of the player's side, in one walk of the squadrons.
        public static (int Side, int His) LandAircraftOf(CampaignState state, string sideId)
        {
            int side = 0, his = 0;
            string player = state.PlayerSideId;
            foreach (Squadron s in state.Squadrons)
            {
                if (!LandSquadron(s))
                    continue;
                if (s.SideId == sideId)
                    side += s.Airframes.Count;
                else if (player != null && s.SideId == player)
                    his += s.Airframes.Count;
            }
            return (side, his);
        }

        public static int LandAircraft(CampaignState state, string sideId) => LandAircraftOf(state, sideId).Side;

        public static int HisLandAircraft(CampaignState state) => state.PlayerSideId == null ? 0 : LandAircraftOf(state, state.PlayerSideId).Side;

        // The air cap: the difficulty's factor times his side's land aircraft, rounded down.
        public static int AirCapOf(CampaignState state) => AirCapOf(state, HisLandAircraft(state));

        private static int AirCapOf(CampaignState state, int his) => (int)Math.Floor(Of(state).Cap * his + 1e-9);

        // How many more land aircraft the game master of `sideId` may have now: the cap less its land aircraft. Null where the cap does not run.
        public static int? AirRoom(CampaignState state, string sideId)
        {
            if (!CapRuns(state, sideId))
                return null;
            var (side, his) = LandAircraftOf(state, sideId);
            return AirCapOf(state, his) - side;
        }

        // Whether `sideId` is over its air cap now.
        public static bool OverAirCap(CampaignState state, string sideId) => AirRoom(state, sideId) < 0;

        // ((Package 6) The long run's and the tests' readouts: aircraft trimmed, squadrons (or shares) trimmed, air arrivals made, side-wide.)
        internal int AirTrimmed { get; private set; }
        internal int AirTrims { get; private set; }
        internal int AirArrived { get; private set; }
        // ((1.0.3) The cast's unused aircraft that left (AirLeave), side-wide.)
        internal int AirLeft { get; private set; }

        // ((1.0.3) The cast's own aircraft leave as its ships do (Leave): on a side the game
        // master owns where the air cap runs, those it brought (Airframe.CastAdded) unused for a Back period since they came or were last seen
        // aloft or arming (Airframe.CastSince, moved on here at each plan) leave quietly, at or under the cap too, MostAirTrimsPerPlan squadrons a
        // plan at most, every refusal of the trim kept (Cast.RemoveSquadronQuietly: a field he looked at or has a unit near, a satellite pass or an
        // intel report of his, aircraft of it aloft or arming, a mission planned for it, a land front holding it). Its field takes no air arrival
        // for Cast.LeftPortHours after, as after the trim. Before it the room an arrival took was never given back while the side stayed under the
        // cap: East Asia's 8 aircraft of room went on its first fighters over its groups, and nothing more came for days.
        private void AirLeave(string sideId, SideAiState ai)
        {
            if (!OwnsSide(_state, sideId) || AirRoom(_state, sideId) == null)
                return;
            double back = Of(_state).BackHours;
            int left = 0;
            foreach (Squadron s in _state.Squadrons.Where(s => s.SideId == sideId && LandSquadron(s) && s.Airframes.Any(a => a.CastAdded)).ToList())
            {
                foreach (Airframe a in s.Airframes.Where(a => a.CastAdded))
                    if (a.CastSince == default || a.Status is AirframeStatus.Airborne or AirframeStatus.Arming)
                        a.CastSince = _state.Now;
                bool Unused(Airframe a) => a.CastAdded && a.Status != AirframeStatus.Airborne && a.Status != AirframeStatus.Arming && (_state.Now - a.CastSince).TotalHours >= back;
                int count = s.Airframes.Count(Unused);
                if (count == 0 || left >= MostAirTrimsPerPlan)
                    continue;
                string field = s.BaseId;
                if (_cast.RemoveSquadronQuietly(s, count, cast: true, only: Unused) != null)
                    continue;
                ai.Rhythm.AirLeftField[field] = _state.Now;
                left++;
                AirLeft += count;
            }
        }

        // (See the class) Over the air cap, up to MostAirTrimsPerPlan squadrons leave quietly, in the trim's order, until it is under.
        private void AirTrim(string sideId, SideAiState ai)
        {
            // ((1.0.3) First the cast's unused aircraft, as its ships leave: AirLeave.)
            AirLeave(sideId, ai);
            if (!(AirRoom(_state, sideId) is int room) || room >= 0)
                return;
            int over = -room;
            RhythmState r = ai.Rhythm;
            double back = Of(_state).BackHours;
            SideIntel intel = _state.PlayerSideId != null ? _state.IntelOf(_state.PlayerSideId) : null;
            bool Seen(Squadron s) =>
                intel != null && _state.Base(s.BaseId) is BaseDefinition b && intel.Bases.TryGetValue((_state.Definition.ColocatedPort(b) ?? b).id, out BaseSighting seen)
                && seen.ForcesAt != null;
            bool Used(Squadron s) => ai.SquadronFlew.TryGetValue(s.Id, out DateTime flew) && (_state.Now - flew).TotalHours < back;
            // ((1.0.1, the squadron rule for every side) Its arrivals join the side's squadron of their type: "the cast's own" goes by each
            // aircraft (Airframe.CastAdded), a squadron holding any of them first, the newest arrival first (as Squadron.CastAdded and its id
            // ordered them before, when its arrivals were squadrons of their own).
            int Arrived(Squadron s) => s.Airframes.Count(a => a.CastAdded);
            int Newest(Squadron s) => s.Airframes.Where(a => a.CastAdded).Select(a => a.Id).DefaultIfEmpty(0).Max();
            List<Squadron> order = _state.Squadrons.Where(s => s.SideId == sideId && LandSquadron(s) && s.Airframes.Count > 0)
                .Select((s, i) => (Squadron: s, Index: i))
                .OrderBy(x => Arrived(x.Squadron) > 0 ? 0 : 1)
                .ThenByDescending(x => Newest(x.Squadron))
                .ThenBy(x => Arrived(x.Squadron) > 0 ? 0 : !Used(x.Squadron) ? 0 : !Seen(x.Squadron) ? 1 : 2)
                .ThenBy(x => x.Index)
                .Select(x => x.Squadron)
                .ToList();
            // ((S3) A squadron with detachments at other fields keeps one aircraft at least: the root stays for them.)
            var parents = new HashSet<int>(_state.Squadrons.Where(s => s.SideId == sideId && s.ParentId != 0).Select(s => s.ParentId));
            int trims = 0;
            // The cast's own aircraft first, all of them, the newest first (its arrivals, as its ships: not the side's own order of battle).
            foreach (Squadron s in order.Where(s => Arrived(s) > 0))
            {
                if (trims >= MostAirTrimsPerPlan || over <= 0)
                    return;
                int count = Math.Min(over, parents.Contains(s.Id) && Arrived(s) == s.Airframes.Count ? s.Airframes.Count - 1 : Arrived(s));
                if (count <= 0)
                    continue;
                string field = s.BaseId;
                if (_cast.RemoveSquadronQuietly(s, count, cast: true) != null)
                    continue;
                r.AirLeftField[field] = _state.Now;
                over -= count;
                trims++;
                AirTrims++;
                AirTrimmed += count;
            }
            // ((1.0.1 package 7: the same diversity kept; the runtime air trim takes aircraft
            // proportionally across squadrons, no whole squadron or type removed) Then the rest of what is over, from every squadron of its own
            // that may give some now (Cast.SquadronRefusal for a share: every refusal kept), each in proportion to its aircraft, and inside it each
            // type in proportion, the largest remainders first: every squadron keeps an aircraft of each type it has, so no squadron and no type
            // leaves the map. A squadron refused gives none this plan; what is still over waits for the next.
            if (over <= 0)
                return;
            // ((1.0.1, the squadron rule for every side) Of the side's own aircraft only (not Airframe.CastAdded): the same squadrons as before
            // where its arrivals formed squadrons of their own.)
            List<Squadron> own = order.Where(s => s.Airframes.Count > Arrived(s) && _cast.SquadronRefusal(s) == null).ToList();
            var takes = Proportional(own.Select(s => (Key: s.Id, Have: s.Airframes.Count - Arrived(s), Keep: s.Airframes.Where(a => !a.CastAdded).Select(a => a.UnitIni).Distinct().Count())).ToList(), over);
            foreach (Squadron s in own)
            {
                if (!takes.TryGetValue(s.Id, out int take) || take <= 0)
                    continue;
                var types = s.Airframes.Where(a => !a.CastAdded).GroupBy(a => a.UnitIni).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (Key: g.Key, Have: g.Count(), Keep: 1)).ToList();
                var byType = Proportional(types, take);
                string field = s.BaseId;
                int taken = 0;
                foreach (var t in types)
                    if (byType.TryGetValue(t.Key, out int n) && n > 0 && _cast.RemoveSquadronQuietly(s, n, t.Key, cast: false) == null)
                        taken += n;
                if (taken == 0)
                    continue;
                r.AirLeftField[field] = _state.Now;
                AirTrims++;
                AirTrimmed += taken;
            }
        }

        // ((1.0.1 package 7) `take` shared out over `items` in proportion to what each has, never more than it has less what it keeps; the largest
        // remainders get the odd ones, the earlier first on a tie. Fewer than `take` when the items can't give that many.)
        internal static Dictionary<T, int> Proportional<T>(List<(T Key, int Have, int Keep)> items, int take)
        {
            var result = new Dictionary<T, int>();
            int room = items.Sum(i => Math.Max(0, i.Have - i.Keep));
            take = Math.Min(take, room);
            if (take <= 0)
                return result;
            int total = items.Sum(i => Math.Max(0, i.Have - i.Keep));
            var shares = items.Select((i, n) => (i.Key, Cap: Math.Max(0, i.Have - i.Keep), Exact: (double)take * Math.Max(0, i.Have - i.Keep) / total, Index: n)).ToList();
            foreach (var s in shares)
                result[s.Key] = Math.Min(s.Cap, (int)Math.Floor(s.Exact));
            int left = take - result.Values.Sum();
            var ordered = shares.OrderByDescending(s => s.Exact - Math.Floor(s.Exact)).ThenBy(s => s.Index).ToList();
            while (left > 0 && ordered.Any(s => result[s.Key] < s.Cap))
                foreach (var s in ordered)
                {
                    if (left <= 0)
                        break;
                    if (result[s.Key] < s.Cap)
                    {
                        result[s.Key]++;
                        left--;
                    }
                }
            return result;
        }

        // --- Air arrivals ---------------------------------------------------------------------------------------------------------------

        // What an air arrival brought (AirArrival): its squadron (null on a probe), its type, loadout and aircraft, and its flight when born in
        // the air (null: ready at the field).
        internal sealed class AirArrivalMade
        {
            public Squadron Squadron;
            public string Unit, Loadout;
            public int Count;
            public Flight Flight;
        }

        // This plan round's air work, for the side it is for (made anew at each minute): the arrivals made, the side's types, its fields' aircraft.
        private DateTime _airAt = DateTime.MinValue;
        private string _airSide;
        private int _airMade;
        private List<(string Unit, AircraftSpec Spec)> _airTypes;
        private Dictionary<string, int> _airBased;
        private Dictionary<string, HashSet<string>> _airFlownAt;

        // ((Package 6, as the ships' home waters: no Australian ships in Japan and vice versa, the US and
        // Soviet navies excepted, which can be everywhere) The types `field` may take, in its order: those flown there now first, then those of the field's own
        // flag, then the others; each only where its flag is at home (Cast.Home: within HomeWaters.RangeNm of a port of its flag its side holds;
        // the US and Soviet ones anywhere).
        private IEnumerable<(string Unit, AircraftSpec Spec)> AirTypesAt(string sideId, BaseDefinition field)
        {
            HashSet<string> here = _airFlownAt != null && _airFlownAt.TryGetValue(field.id, out HashSet<string> h) ? h : null;
            GeoPoint at = _state.Position(field);
            return _airTypes
                .Select((t, i) => (Type: t, Index: i, Nation: Flags.OfAircraft(_state, sideId, t.Unit, field.nation)))
                .Where(x => !_cast.HomeWatersOn || here?.Contains(x.Type.Unit) == true || _cast.Home.Allows(sideId, x.Nation, at))
                .OrderBy(x => here?.Contains(x.Type.Unit) == true ? 0 : x.Nation == _state.NationOf(sideId, field.nation) ? 1 : 2)
                .ThenBy(x => x.Index)
                .Select(x => x.Type);
        }

        // (See the class) The types `sideId` may bring: those its squadrons at fields fly now (the most first), those it started with (the game
        // master's records), then its catalogue's aircraft entries; in service by the campaign's year; never a tanker or a transport.
        private List<(string Unit, AircraftSpec Spec)> AirTypes(string sideId, SideAiState ai)
        {
            var units = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string unit)
            {
                if (!string.IsNullOrEmpty(unit) && seen.Add(unit))
                    units.Add(unit);
            }
            var flown = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            _airFlownAt = new Dictionary<string, HashSet<string>>();
            // (Not its own arrivals': a field's types are those its campaign put there.) ((1.0.1) By each aircraft: Airframe.CastAdded.)
            foreach (Squadron s in _state.Squadrons)
                if (s.SideId == sideId && LandSquadron(s))
                    foreach (Airframe a in s.Airframes.Where(a => !a.CastAdded))
                    {
                        flown[a.UnitIni] = (flown.TryGetValue(a.UnitIni, out int n) ? n : 0) + 1;
                        if (!_airFlownAt.TryGetValue(s.BaseId, out HashSet<string> here))
                            _airFlownAt[s.BaseId] = here = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        here.Add(a.UnitIni);
                    }
            foreach (var type in flown.OrderByDescending(f => f.Value).ThenBy(f => f.Key, StringComparer.Ordinal))
                Add(type.Key);
            foreach (SquadronRecord record in ai.Squadrons.Values)
                Add(record.Type);
            foreach (CatalogueEntry entry in _state.Definition.catalogue)
                if (entry.aircraft && entry.side == sideId)
                    Add(entry.unit);
            int year = _state.Now.Year;
            var types = new List<(string, AircraftSpec)>();
            foreach (string unit in units)
                if (_catalog.Aircraft(unit) is AircraftSpec spec && spec.InService(year) && !Tankers.IsTanker(_state.Definition, unit) && !Airlift.IsTransport(_state.Definition, unit))
                    types.Add((unit, spec));
            return types;
        }

        // A loadout of `spec` for `role` in service by the year that `fits` and `reaches` (Commander.LoadoutFor's choice; a patrol aircraft
        // spots with whatever it carries), or null.
        private LoadoutSpec AirLoadout(AircraftSpec spec, AirRole role, Func<LoadoutSpec, bool> fits, Func<LoadoutSpec, bool> reaches)
        {
            List<LoadoutSpec> inService = spec.LoadoutsIn(_state.Now.Year);
            LoadoutSpec loadout = AirRoles.Pick(inService, role, _catalog, l => (fits == null || fits(l)) && reaches(l));
            if (loadout == null && role == AirRole.Recon && spec.HasRole("MPA"))
                loadout = inService.FirstOrDefault(reaches);
            return loadout;
        }

        // (See the class) An air arrival for a mission of `role` at `point` that nothing of the side's can fly (Commander.AirArrival has seen to
        // that): `count` aircraft wanted, `fewest` the least the mission flies with; `fits` the loadouts it may fly, `launchFrom` where a loadout
        // lets go from a field (a stand-off strike's launch point; null: the point); `inAir`: whether it may be born in the air (an escort never
        // is: it comes ready at the field and waits for its strike there, AirMissionTask.EscortWaits). `probe`: only whether one could be made
        // (nothing made, nothing committed). `callsign`: its flight's name when born in the air. Null: none.
        // ((M2: paced with the ship rhythm) Decided through the rhythm as a ship arrival is: its strength
        // (each aircraft a sortie's anti-ship rating, Battles.SortieAntiShipRating, the unit the commander's raids are sized by) counted in the
        // region's committed against its share's top (Allows: a peak's factor in a peak's region, Back's quiet honoured), refused where it would
        // pass it. (S4) A plan's "none" kept per role, mission and region (nothing asked again that plan), and no field farther than the
        // longest-reaching fitting type's third of its range looked at.)
        internal AirArrivalMade AirArrival(SideAiState ai, AirRole role, AirMission mission, GeoPoint point, int count, int fewest, Func<LoadoutSpec, bool> fits,
                                           Func<GeoPoint, LoadoutSpec, GeoPoint> launchFrom, bool inAir, bool probe, Func<string> callsign, bool gate = true)
        {
            string sideId = ai?.SideId;
            if (sideId == null || !Paced(_state) || !RunsFor(_state, sideId) || ai.CastThrough != _state.Now)
                return null;
            if (_airAt != _state.Now || _airSide != sideId)
            {
                _airAt = _state.Now;
                _airSide = sideId;
                _airMade = 0;
                _airTypes = null;
                _airBased = null;
                _airNone.Clear();
                _airReach.Clear();
            }
            if (_airMade >= MostAirArrivalsPerPlan)
                return null;
            string region = RegionKey(_state, point);
            string key = $"{role}:{mission}:{region}";
            if (_airNone.Contains(key))
                return null;
            fewest = Math.Max(1, fewest);
            // (Only within the air cap: where it does not run (the tests' frozen worlds, NoShipCap) none comes at all.)
            if (!(AirRoom(_state, sideId) is int room) || room < fewest)
                return null;
            int want = Math.Min(Math.Max(count, fewest), room);
            // (The rhythm's gate, asked without committing: a region in Back's quiet, or one whose committed would pass its top even with the
            // fewest, brings none.)
            // ((S7) A raid defending its bases (`gate` false) never asks it: the defence of its bases is never paced, nor
            // scaled by distance.)
            if (gate && !Allows(_state, ai, region, fewest * Battles.SortieAntiShipRating, AirGateId(), asw: false, commit: false))
            {
                AirGateRefused++;
                return null;
            }
            _airTypes ??= AirTypes(sideId, ai);
            if (_airTypes.Count == 0)
                return null;
            _airBased ??= FieldLimits.Based(_state, sideId);
            // ((S4) The farthest any type of the side reaches for this role, once a plan: no field beyond it looked at. A stand-off strike lets go
            // short of its point: AirReachSlackNm more then.)
            string reachKey = $"{role}";
            if (!_airReach.TryGetValue(reachKey, out double reach))
                _airReach[reachKey] = reach = _airTypes.Select(t => AirLoadout(t.Spec, role, fits, l => true) is LoadoutSpec l ? t.Spec.RangeNm(l) / 3 : 0).DefaultIfEmpty(0).Max();
            double farthest = reach + (launchFrom != null ? AirReachSlackNm : 0);
            RhythmState r = ai.Rhythm;
            IEnumerable<BaseDefinition> fields = _state.Definition.bases
                .Where(b => b.kind == BaseKind.AirBase && _state.OwnerOf(b.id) == sideId && GeoPoint.DistanceNm(_state.Position(b), point) <= farthest
                            && !Cast.Starved(_state, b) && !BaseStrikes.Grounded(_state, b.id)
                            && !(r.AirLeftField.TryGetValue(b.id, out DateTime left) && (_state.Now - left).TotalHours < Cast.LeftPortHours))
                .OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), point)).ThenBy(b => b.id, StringComparer.Ordinal);
            foreach (BaseDefinition field in fields)
            {
                GeoPoint home = _state.Position(field);
                int roomAt = FieldLimits.Of(field, _catalog) - FieldLimits.Count(_airBased, field.id);
                // ((S2) The trim's own field test: not looked at, nothing of his near, no satellite pass over it now, no intel report on it.)
                if (roomAt < fewest || _cast.FieldRefusal(field) != null)
                    continue;
                GeoPoint AimOf(LoadoutSpec l) => launchFrom == null ? point : launchFrom(home, l);
                foreach (var (unit, spec) in AirTypesAt(sideId, field))
                {
                    LoadoutSpec loadout = AirLoadout(spec, role, fits, l => GeoPoint.DistanceNm(home, AimOf(l)) <= spec.RangeNm(l) / 3);
                    if (loadout == null)
                        continue;
                    int n = Math.Min(Math.Min(want, roomAt), Logistics.CanArm(_state.StockOf(field.id), _catalog, loadout, Math.Min(want, roomAt)));
                    if (n < fewest)
                        continue;
                    // (The gate for what it brings: as many as its top takes, the fewest at least.)
                    while (gate && n > fewest && !Allows(_state, ai, region, n * Battles.SortieAntiShipRating, AirGateId(), asw: false, commit: false))
                        n--;
                    if (probe)
                        return new AirArrivalMade { Unit = unit, Loadout = loadout.Name, Count = n };
                    double outNm = 0;
                    GeoPoint? spot = inAir ? _cast.AirSpot(field, AimOf(loadout), unit, out outNm) : null;
                    var (squadron, flight) = _cast.MakeAir(sideId, field, unit, loadout.Name, n, spot, outNm, spot != null ? callsign?.Invoke() : null);
                    if (squadron == null)
                        continue;
                    if (gate)
                        // ((1.0.1) Keyed by its newest aircraft, not its squadron: two arrivals may join one squadron of their type.)
                        Allows(_state, ai, region, n * Battles.SortieAntiShipRating, -squadron.Airframes[squadron.Airframes.Count - 1].Id, asw: false, commit: true);
                    _airBased[field.id] = FieldLimits.Count(_airBased, field.id) + n;
                    _airMade++;
                    AirArrived++;
                    return new AirArrivalMade { Squadron = squadron, Unit = unit, Loadout = loadout.Name, Count = n, Flight = flight };
                }
            }
            _airNone.Add(key);
            return null;
        }

        // ((S4) How much nearer than its point a stand-off strike's launch point may lie (BaseStrikes.LaunchPoint): the fields' filter's slack.)
        public const double AirReachSlackNm = 300;

        private readonly HashSet<string> _airNone = new HashSet<string>();
        private readonly Dictionary<string, double> _airReach = new Dictionary<string, double>();
        private int _airGate;

        // A key for the gate's question that is no group's (asked uncommitted; Allows reads a group already counted by its id).
        private int AirGateId() => int.MinValue + ++_airGate % 1000000;

        // ((M2) The tests' readout: air arrivals the rhythm's gate refused.)
        internal int AirGateRefused { get; private set; }
    }
}
