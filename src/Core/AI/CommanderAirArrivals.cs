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
    // (1.0.1 package 6) Whatever it needs for the mission, as with ships, spawned in the air where that is realistic, at the ship rhythm.
    // The game master's air arrival where its commander wants a
    // mission that nothing of its own can fly (Launch: none of its fields' squadrons free, none of its carriers) AND no squadron of its side with a
    // fitting type and loadout is in reach at all, resting, tasked or refused ones included ((M3) AnyInReach: those fly it
    // in their turn).
    // - Which missions ((M2) the rhythm's paced ones, `_airPaced`, set by their callers): a raid at one of his groups beyond the day's own (a
    //   peak's second, the lean's extra raid: Rhythm.ExtraStrikes), a counter raid (the return strike, a cripple's raid), a timed attack's
    //   bombers, a raid defending its bases; a strike on his base beyond the day's (the doorstep peak's second) or the return strike; their
    //   escorts and the spotter a raid waits for. The day's own raids and base strike fly with what exists; ((1.0.3) The
    //   game master spawns what it needs: on a side the game master owns, the day's own raid at his groups too, with its
    //   spotter and escort (StrikeAt), and "in reach" there means could do it (AnyInReach). ((S1) whatever it needs for the
    //   mission) And its fighters over its own groups and fields (Cap, Cover) and its patrol aircraft's searches (BringScout). Each through the
    //   rhythm's gate (Rhythm.AirArrival: the region's share and top, Back's quiet, the air cap, MostAirArrivalsPerPlan).
    // - Born in the air its flight flies its mission at once (its task launched, its flight up); ((M1) never an escort: it comes ready at the
    //   field and is armed only in time to go up with its strike (AirMissionTask.EscortWaits), so it never flies in ahead of its bombers). Ready
    //   at a field it is launched from there as any (LaunchFrom). Never for the player's commanders, never a standing patrol or an interception.
    internal sealed partial class Commander
    {
        // The missions an air arrival may come for.
        public static bool AirArrivalFor(AirMission mission) =>
            mission is AirMission.Strike or AirMission.StrikeBase or AirMission.Escort or AirMission.Spot or AirMission.Cap or AirMission.Cover or AirMission.Search;

        // (M2) Whether the raid being planned is one of the rhythm's paced ones (see the class): set around its launches by StrikeAt and
        // FlyBaseStrike, false otherwise.
        private bool _airPaced;

        // ((S7) Whether that raid defends its bases (StrikeAt's kind null, no timed attack): its air arrival skips the
        // rhythm's gate, the defence of its bases never paced nor scaled by distance.)
        private bool _airDefence;

        // (Launch's own arguments) Whether an air arrival flies (or, `probe`, could fly) the mission.
        private bool AirArrival(SideView view, SideAiState ai, AirRole role, GeoPoint point, int count, AirMission mission, int targetId, Func<LoadoutSpec, bool> fits, string baseId,
                                int fewest, Func<GeoPoint, LoadoutSpec, GeoPoint> launchFrom, bool probe)
        {
            if (ForPlayer || _rhythm == null || !AirArrivalFor(mission) || !Rhythm.RunsFor(_state, ai.SideId))
                return false;
            // (A search only a patrol or recon aircraft's scouting (BringScout): an ASW search at one of his boats never makes contact, P1's
            // "enemy aircraft never meet his submarines".)
            bool own = mission is AirMission.Cap or AirMission.Cover || mission == AirMission.Search && role == AirRole.Recon;
            if (!own && !_airPaced)
                return false;
            if (AnyInReach(view, ai, role, point, fits, launchFrom, fewest, mission))
                return false;
            Rhythm.AirArrivalMade made = _rhythm.AirArrival(ai, role, mission, point, count, fewest, fits, launchFrom, inAir: mission != AirMission.Escort, probe, () => NextCallsign(ai),
                                                            gate: own || !_airDefence);
            if (made == null)
                return false;
            if (probe)
                return true;
            bool fighters = role == AirRole.AirSuperiority;
            if (made.Flight == null)
            {
                LaunchFrom(ai, made.Squadron, made.Unit, made.Loadout, point, made.Count, mission, targetId, rest: !fighters, baseId: baseId);
                return true;
            }
            // (Up already: its task launched and holding its flight, flown from this step on as any of its missions (AirMissionTask.Execute).)
            ai.Tasks.Add(new AirMissionTask
            {
                Id = _state.NextId(),
                Since = _state.Now,
                Mission = mission,
                SquadronId = made.Squadron.Id,
                UnitIni = made.Unit,
                LoadoutName = made.Loadout,
                Callsign = made.Flight.Name,
                Count = made.Count,
                TargetId = targetId,
                Point = point,
                BaseId = baseId,
                Launched = true,
                MoverId = made.Flight.Id,
                UpSince = _state.Now,
            });
            if (!fighters)
                ai.SquadronFlew[made.Squadron.Id] = _state.Now;
            return true;
        }

        // ((M3) "nothing of its own in reach at all") A squadron of the side at a field it holds with a type (not a tanker) that has a loadout of
        // `role` in service that `fits` and reaches `point` (a third of its range, as Launch reaches), whatever its aircraft are doing now:
        // resting, armed for another mission, in maintenance, its field refused it lately or its runway out.
        // ((1.0.3) "In reach" means "could do it": on a side the game master owns (OwnsRound):
        // a squadron counts only with at least the mission's `fewest` aircraft of the type (a lone Backfire never flies a raid of two), and for a
        // spotter (AirMission.Spot) only where it would hold its target before it is called home (SpotterInTime). Elsewhere as before.
        private bool AnyInReach(SideView view, SideAiState ai, AirRole role, GeoPoint point, Func<LoadoutSpec, bool> fits, Func<GeoPoint, LoadoutSpec, GeoPoint> launchFrom,
                                int fewest, AirMission mission)
        {
            int year = _state.Now.Year;
            bool could = OwnsRound(ai);
            foreach (Squadron s in view.Squadrons)
            {
                if (s.AirliftOf != null || _state.OwnerOf(s.BaseId) != view.SideId || !(_state.Base(s.BaseId) is BaseDefinition b))
                    continue;
                GeoPoint home = _state.Position(b);
                foreach (string unit in s.Airframes.Select(a => a.UnitIni).Distinct())
                {
                    if (Sim.Tankers.IsTanker(_state.Definition, unit) || !(_catalog.Aircraft(unit) is AircraftSpec spec))
                        continue;
                    if (could && s.Airframes.Count(a => a.UnitIni == unit) < fewest)
                        continue;
                    List<LoadoutSpec> inService = spec.LoadoutsIn(year);
                    bool Reaches(LoadoutSpec l) => GeoPoint.DistanceNm(home, launchFrom == null ? point : launchFrom(home, l)) <= spec.RangeNm(l) / 3
                                                   && (!could || mission != AirMission.Spot || SpotterInTime(spec, GeoPoint.DistanceNm(home, point)));
                    if (AirRoles.Pick(inService, role, _catalog, l => (fits == null || fits(l)) && Reaches(l)) != null
                        || role == AirRole.Recon && spec.HasRole("MPA") && inService.Any(Reaches))
                        return true;
                }
            }
            return false;
        }

        // A free callsign for a flight of the side (LaunchFrom's choice: none a mission planned this round took).
        private string NextCallsign(SideAiState ai)
        {
            var taken = new HashSet<string>(ai.Tasks.OfType<AirMissionTask>().Where(t => t.MoverId == 0).Select(t => t.Callsign));
            return Callsigns.Available(_state, ai.SideId, taken.Count + 1).FirstOrDefault(c => !taken.Contains(c)) ?? $"Flight {_state.NextId()}";
        }

        // ((S1) "maritime patrol searches") A side the game master runs with no patrol or recon type of its own at any field: one search of a
        // patrol or recon aircraft it brings (AirArrival), toward his nearest base from its nearest field, when its picture of him is thin
        // (Scout's own condition). Whether one went.
        private bool BringScout(SideView view, SideAiState ai)
        {
            if (ForPlayer || _rhythm == null || !Rhythm.RunsFor(_state, ai.SideId) || view.Bases.Count == 0)
                return false;
            List<BaseDefinition> his = _state.Definition.bases.Where(b => _state.OwnerOf(b.id) != null && _state.OwnerOf(b.id) != view.SideId).ToList();
            List<BaseDefinition> fields = view.Bases.Where(b => b.kind == BaseKind.AirBase).ToList();
            if (his.Count == 0 || fields.Count == 0)
                return false;
            var (field, toward) = fields.SelectMany(f => his.Select(h => (Field: f, His: h)))
                .OrderBy(x => GeoPoint.DistanceNm(_state.Position(x.Field), _state.Position(x.His))).ThenBy(x => x.Field.id, StringComparer.Ordinal).First();
            GeoPoint from = _state.Position(field), at = _state.Position(toward);
            double nm = GeoPoint.DistanceNm(from, at);
            GeoPoint point = GeoPoint.Offset(from, GeoPoint.BearingDeg(from, at), Math.Min(ScoutBringNm, nm * 0.7));
            return Launch(view, ai, AirRole.Recon, point, 1, AirMission.Search, 0);
        }

        // ((S1) How far out a brought search flies at most toward his nearest base.)
        public const double ScoutBringNm = 500;
    }
}
