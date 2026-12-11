using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (1.0.1 package 6) The AI's aircraft are managed the same way as its ships: removed and spawned like ships, only what it needs for the
    // mission, and spawned in the air where that is realistic. HOW the game master's aircraft come and go, as its ships do (the rest of
    // Cast): WHEN and HOW MANY is the rhythm's (AI/RhythmAirCap). Plan rounds only.
    // - Made (MakeAir): its new aircraft of one type at a field of its side, each its own (Airframe.CastAdded), in the side's squadron of that type
    //   there (the squadron rule, Sim/SquadronRule: one a type at a base, the AI's too since 1.0.1), else in a new squadron (the aircraft carry
    //   the flag, never the squadron: the side's own that join it later stay its own); the field's stock target raised for them as a delivery
    //   does, no stock brought, no message to anyone. Either ready on the ground there, or one flight of them born
    //   in the air on its way out from that field (AirSpot), as if it had taken off from there: its weapons and fuel drawn from the field's stock
    //   as an arming takes them, the way out's fuel used. It lands at that field after its mission (its squadron's), where it counts in the cap.
    // - Born in the air only where it could have flown unseen (AirSpot, AirRefusal): every point of its way out from the field, the field itself
    //   included, outside every sensor of his that would see an aircraft there (Detection.WatchOf, as the sea test: no ESM, calm weather), with a
    //   sweep of his fastest mover's motion and of its own as the margin, and outside every circle or swept segment of his looked-at history since
    //   it would have taken off, at the farthest that sensor sees anything (LookedAt.MaxNm); the place itself also Cast.ArriveClearNm from every
    //   mover of his (the ships' "Always 300 nm"); at least AirLeastOutNm out (nearer: it takes off from the field instead).
    // - Removed (RemoveSquadronQuietly, refused by SquadronRefusal as RemoveRefusal refuses a group): never at a field he looked at in the last
    //   LookedHours or has a unit of his within look range of now (PortRefusal, aircraft), under a satellite pass of his now or named by an
    //   intelligence report of his on it; never with an aircraft of it aloft or arming, a flight of it up, a mission of its side's planned for it
    //   or a land front holding it; never an airlift fleet nor a carrier's wing ashore. It never pays, logs or tells anything; the stores of the
    //   aircraft gone come off the field's target (Logistics.DropAircraftStores: supply follows the aircraft, as a rebase moves them).
    internal sealed partial class Cast
    {
        // How far out on its way from its field a flight born in the air is at least, and the step its way out is looked at by.
        public const double AirLeastOutNm = 60, AirStepNm = 30;

        // ((Package 6) The tests' watch, null in the game: told of each squadron or share of one RemoveSquadronQuietly lets go, before it goes.)
        internal Action<Squadron, int> AirLeaving { get; set; }

        // How a flight of `unit` looks to his sensors: its type's RCS and identification range, high (Detection.SignatureOf for a flight).
        private TargetSignature AirLooks(string unit)
        {
            AircraftSpec spec = _catalog.Aircraft(unit);
            return new TargetSignature(spec?.RcsM2 ?? TargetSignature.ReferenceAircraft.RcsM2, spec?.Sight?.VidNm ?? TargetSignature.ReferenceAircraft.VidNm);
        }

        // Why a flight of `unit` could not have been at `at` on its way out unseen (null: it could): inside his sensors now (the margin: a sweep of his
        // fastest mover's and of its own motion), or inside a circle or swept segment of his looked-at history since `since` (its take-off).
        public string AirWayRefusal(GeoPoint at, string unit, DateTime since)
        {
            string player = _state.PlayerSideId;
            if (player == null)
                return null;
            double knots = _catalog.Aircraft(unit)?.CruiseKnots ?? 450;
            if (WatchNow() is Detection.Watch watch && watch.Sees(at, ContactKind.Air, AirLooks(unit), MarginNm() + knots * CampaignSim.DetectEveryMinutes / 60))
                return "inside his sensors";
            foreach (LookedAt seen in _state.IntelOf(player).Looked)
            {
                if (seen.Until < since)
                    continue;
                double reach = Math.Max(seen.MaxNm, seen.SurfaceNm);
                if (reach > 0 && (seen.Was is GeoPoint was ? SegmentNm(at, was, seen.At) : GeoPoint.DistanceNm(seen.At, at)) <= reach)
                    return $"looked at in the last {LookedHours:0} h";
            }
            return null;
        }

        // Why a flight of `unit` may not be born in the air at `at` (null: it may), having taken off at `since`: its way's test, and ArriveClearNm
        // from every mover of his.
        public string AirRefusal(GeoPoint at, string unit, DateTime since) => ClearOfHim(at) ?? AirWayRefusal(at, unit, since);

        // ArriveClearNm from every mover of his, or why not.
        private string ClearOfHim(GeoPoint at)
        {
            foreach (Mover m in His())
                if (GeoPoint.DistanceNm(m.Position, at) < ArriveClearNm)
                    return $"within {ArriveClearNm:0} nm of {m.Name}";
            return null;
        }

        // ((S2) The field test an air arrival and the air trim share: not looked at in LookedHours nor anything of his
        // within look range (PortRefusal, aircraft), no satellite pass of his over it now, no intelligence report of his on it (LookedHours).)
        public string FieldRefusal(BaseDefinition field)
        {
            if (field == null)
                return "no field";
            if (PortRefusal(field, aircraft: true) is string looked)
                return looked;
            if (SatelliteOverNow(_state.Position(field)))
                return "under a satellite pass of his now";
            string player = _state.PlayerSideId;
            if (player != null && IntelReports.OnBase(_state, player, field.id, LookedHours))
                return "an intelligence report on its field";
            return null;
        }

        // The farthest place out on the line from `field` toward `aim` (no farther than `aim`) where a flight of `unit` may be born in the air,
        // every point of its way out from the field passing (the walk stops at the first that doesn't), and how far out it is; null: none at
        // AirLeastOutNm or more. The take-off it is tested from is the earliest it could have been (as if it had flown all the way to `aim`).
        public GeoPoint? AirSpot(BaseDefinition field, GeoPoint aim, string unit, out double outNm)
        {
            outNm = 0;
            if (field == null)
                return null;
            GeoPoint from = _state.Position(field);
            double total = GeoPoint.DistanceNm(from, aim), knots = Math.Max(100, _catalog.Aircraft(unit)?.CruiseKnots ?? 450);
            if (total < AirLeastOutNm)
                return null;
            DateTime since = _state.Now.AddHours(-total / knots);
            double bearing = GeoPoint.BearingDeg(from, aim);
            GeoPoint? best = null;
            for (double nm = 0; ; nm += AirStepNm)
            {
                double d = Math.Min(nm, total);
                GeoPoint p = d <= 0 ? from : GeoPoint.Offset(from, bearing, d);
                // ((S4) Its way's test once a point; the place itself then only kept clear of his units.)
                if (AirWayRefusal(p, unit, since) != null)
                    break;
                if (d >= AirLeastOutNm && ClearOfHim(p) == null)
                {
                    best = p;
                    outNm = d;
                }
                if (d >= total)
                    break;
            }
            return best;
        }

        // An air arrival's aircraft made (see the class): `count` new aircraft of `unit`, the game master's own, at `field` in its side's squadron
        // of the type there (the squadron rule), else in a new squadron of its own; the field's stock target raised for them. `spot` (null: ready
        // on the ground there): one flight of them, `callsign`, born in the air there with `loadout`, `outNm` of its fuel used, its weapons and fuel
        // drawn from the field's stock. Null when the type is unknown.
        public (Squadron Squadron, Flight Flight) MakeAir(string sideId, BaseDefinition field, string unit, string loadout, int count, GeoPoint? spot = null,
                                                       double outNm = 0, string callsign = null)
        {
            if (field == null || count <= 0 || !(_catalog.Aircraft(unit) is AircraftSpec spec))
                return (null, null);
            Squadron squadron = SquadronRule.Applies(_state, sideId) ? SquadronRule.TypeAt(_state, field.id, sideId, unit) : null;
            bool joins = squadron != null;
            squadron ??= new Squadron { Id = _state.NextId(), Name = SquadronRule.NewName(_state, _catalog, unit, field), SideId = sideId, BaseId = field.id };
            // (Joining a squadron under another flag (an ally's air force's), each keeps the flag its type flies from that field: KeepFlag.)
            string flag = joins ? Flags.OfAircraft(_state, sideId, unit, field.nation) : null;
            var made = new List<Airframe>(count);
            for (int i = 0; i < count; i++)
            {
                var airframe = new Airframe { Id = _state.NextId(), UnitIni = unit, Status = AirframeStatus.Ready, TankerFuelT = Tankers.Capacity(_state.Definition, unit)?.fuelT ?? 0,
                                              CastAdded = true, CastSince = _state.Now };
                squadron.Airframes.Add(airframe);
                if (joins)
                    SquadronRule.KeepFlag(_state, squadron, airframe, flag);
                made.Add(airframe);
            }
            if (!joins)
                _state.Squadrons.Add(squadron);
            Logistics.AddAircraftStores(Logistics.TargetFor(_state, field.id), _catalog, spec, count);
            if (!(spot is GeoPoint at))
                return (squadron, null);
            LoadoutSpec kit = spec.Loadout(loadout);
            var weapons = kit.Weapons.Where(w => w.Value > 0).ToDictionary(w => w.Key, w => w.Value * count);
            Logistics.Take(_state.StockOf(field.id), _catalog, weapons, count * kit.FuelKg / 1000);
            double fuel = spec.RangeNm(kit);
            var flight = new Flight
            {
                Id = _state.NextId(),
                Name = callsign ?? $"Flight {_state.NextId()}",
                SideId = sideId,
                SquadronId = squadron.Id,
                UnitIni = unit,
                LoadoutName = kit.Name,
                Position = at,
                SpeedKnots = spec.CruiseKnots,
                FuelNm = Math.Max(0, fuel - outNm),
                MaxFuelNm = fuel,
            };
            // (Only the aircraft just made: a squadron it joined keeps its own as they are.)
            foreach (Airframe a in made)
            {
                a.Status = AirframeStatus.Airborne;
                flight.Airframes.Add(a);
            }
            flight.Nation = Flags.OfAirframes(_state, squadron, unit, flight.Airframes);
            flight.AircraftAtTakeOff = flight.Airframes.Count;
            foreach (var w in weapons)
                flight.Weapons[w.Key] = w.Value;
            _state.Flights.Add(flight);
            return (squadron, flight);
        }

        // Why squadron `s` (or a share of it) may not leave now (null: it may): see the class. `whole`: all of it would go, refused for a
        // squadron with detachments at other fields ((S3) the root stays for them; a share of it may go).
        public string SquadronRefusal(Squadron s, bool whole = false)
        {
            if (s == null || !_state.Squadrons.Contains(s))
                return "no such squadron";
            if (!Active(s.SideId))
                return "the game master doesn't run for its side";
            if (_state.PendingEngagement != null || _state.PendingMerge != null)
                return "a contact waits for the player";
            if (s.AirliftOf != null)
                return "an airlift fleet";
            if (s.DetachedFromHullId != 0)
                return "a carrier's wing ashore";
            if (!(_state.Base(s.BaseId) is BaseDefinition field))
                return "no field";
            if (FieldRefusal(field) is string looked)
                return looked;
            if (whole && _state.Squadrons.Any(q => q.ParentId == s.Id && q.SideId == s.SideId))
                return "detachments of it at other fields";
            foreach (Airframe a in s.Airframes)
                if (a.Status is AirframeStatus.Airborne or AirframeStatus.Arming)
                    return "aircraft of it aloft or arming";
            foreach (Flight f in _state.Flights)
                if (f.SquadronId == s.Id)
                    return "a flight of it up";
            foreach (PendingFlight p in _state.PendingFlights)
                if (p.SquadronId == s.Id)
                    return "a flight of it arming";
            if (_state.AiSides.TryGetValue(s.SideId, out SideAiState ai))
                foreach (AiTask task in ai.Tasks)
                    if (task is AirMissionTask air && air.SquadronId == s.Id)
                        return $"busy: {air.Describe(_state)}";
            foreach (FrontSupport fs in _state.FrontSupports)
                if (fs.CarrierHullId == 0 && fs.SquadronId == s.Id)
                    return "on a land front";
            return null;
        }

        // `count` of squadron `s`'s aircraft taken off the map if SquadronRefusal lets it (all of them: the squadron gone): ready ones first, then
        // those in maintenance; their stores off the field's target; the game master's record of the squadron (or of its parent, for a
        // detachment) lowered by them, so that no "loss" is seen and nothing is given back for them (Keep, AircraftBack). Null when gone, else why not.
        // ((1.0.1 package 7, the proportional trim) `unitIni`: only aircraft of that type (null: any).
        // ((1.0.1, the squadron rule for every side) `cast`: only the game master's own aircraft (true), only the others (false), any (null); the
        // record lowered only by the others (its own are in none: Airframe.CastAdded).
        // ((1.0.3) `only`: only those aircraft (null: any): the cast's unused ones, Rhythm.AirLeave.)
        public string RemoveSquadronQuietly(Squadron s, int count, string unitIni = null, bool? cast = null, Func<Airframe, bool> only = null)
        {
            if (SquadronRefusal(s, whole: count >= s.Airframes.Count) is string refused)
                return refused;
            List<Airframe> pool = s.Airframes.Where(a => (unitIni == null || a.UnitIni == unitIni) && (cast == null || a.CastAdded == cast.Value) && (only == null || only(a))).ToList();
            count = Math.Min(count, pool.Count);
            if (count <= 0)
                return "no aircraft";
            AirLeaving?.Invoke(s, count);
            List<Airframe> gone = pool.Where(a => a.Status == AirframeStatus.Ready).Reverse()
                .Concat(pool.Where(a => a.Status != AirframeStatus.Ready).Reverse()).Take(count).ToList();
            foreach (var type in gone.GroupBy(a => a.UnitIni))
                if (_catalog.Aircraft(type.Key) is AircraftSpec spec)
                    Logistics.DropAircraftStores(_state, _catalog, spec, type.Count(), s.BaseId);
            foreach (Airframe a in gone)
                s.Airframes.Remove(a);
            bool whole = s.Airframes.Count == 0;
            if (_state.AiSides.TryGetValue(s.SideId, out SideAiState ai))
            {
                if (s.ParentId == 0 && whole)
                    ai.Squadrons.Remove(s.Id);
                else if (ai.Squadrons.TryGetValue(s.ParentId != 0 ? s.ParentId : s.Id, out SquadronRecord record))
                {
                    int own = gone.Count(a => !a.CastAdded);
                    record.Start = Math.Max(0, record.Start - own);
                    record.Seen = Math.Max(0, record.Seen - own);
                }
            }
            if (whole)
                _state.Squadrons.Remove(s);
            return null;
        }
    }
}
