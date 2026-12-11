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
    // ((1.0.1 package 7: the AI estimates losses to SAMs before raiding) Before a base strike (FlyBaseStrikePaced) the commander
    // reckons what the base's SAM sites its side knows of (KnownSamSites: its last look's; none known, none reckoned) would take of it, by the same defence model the strike meets (BaseStrikes.ExpectedLosses: the sites'
    // channels, rounds, reach and the raiders' height, the expected value, no dice), for its nearest squadron able to fly it in each kind of
    // load:
    // - a raid of StrikeBaseFlight in the load it would fly expected to lose LightLossShare of its aircraft or less: flown as before;
    // - else a stand-off load (missiles let go outside the sites' reach) expected to lose no more than that: only stand-off loads;
    // - else, expected to lose HeavyLossShare or less: twice the aircraft (MoreAircraftFactor), so the sites' channels and rounds are spread
    //   (the expected share at that size checked again);
    // - else the base is left alone this round (its next target tried), never a raid sent into a wall of SAMs.
    // (My call: no strike at the SAM site first. The AI's land-site strikes go through the Admiralty's site orders, not the commander.) Asked
    // only as a base strike is planned (a plan round), each answer once per base and round (the model's site profiles are cached).
    internal sealed partial class Commander
    {
        public const double LightLossShare = 0.15, HeavyLossShare = 0.4;
        public const int MoreAircraftFactor = 2;

        private BaseStrikes _defences;

        private BaseStrikes Defences => _defences ??= new BaseStrikes(_state, _catalog, null, _invasions, null);

        // What a base strike at `field` may fly: (stand-off loads only, how many aircraft); null to leave the base alone this round.
        // ((S3) By what its side knows only: the SAM sites its last look at the place saw (Invasions.Known: BaseSighting.StoredSeen, the
        // truth where its side has no fog), none known, none reckoned (as CommanderOdds). `from`: only those squadrons (a base commander's own).
        internal (bool StandOffOnly, int Count)? StrikePlanAgainst(SideView view, BaseDefinition field, Func<Squadron, bool> from = null)
        {
            List<(string Unit, BaseDefinition At)> known = KnownSamSites(view, field);
            // The side's squadrons at its fields with a strike load for targets ashore, the nearest first: the one the launch would most likely take.
            var candidates = new List<(Squadron Squadron, string Unit, LoadoutSpec Load, bool StandOff)>();
            foreach (Squadron squadron in _state.Squadrons.Where(s => s.SideId == view.SideId && (from == null || from(s)) && _state.Base(s.BaseId) is BaseDefinition home && _state.OwnerOf(home.id) == view.SideId)
                         .OrderBy(s => GeoPoint.DistanceNm(At(_state.Base(s.BaseId)), At(field))))
                foreach (string unit in squadron.Airframes.Where(a => a.Status == AirframeStatus.Ready).Select(a => a.UnitIni).Distinct())
                {
                    AircraftSpec spec = _catalog.Aircraft(unit);
                    foreach (LoadoutSpec load in spec?.LoadoutsIn(_state.Now.Year) ?? new List<LoadoutSpec>())
                        if (BaseStrikes.StrikeLoadout(load.Name) && load.Weapons.Any(w => w.Value > 0 && _catalog.Weapon(w.Key)?.Land == true)
                            && GeoPoint.DistanceNm(At(_state.Base(squadron.BaseId)), At(field)) <= spec.RangeNm(load) / 3 + BaseStrikes.ReleaseOf(load.Weapons, _catalog).Release)
                            candidates.Add((squadron, unit, load, BaseStrikes.ReleaseOf(load.Weapons, _catalog).Release > BaseStrikes.OverNm));
                    if (candidates.Count >= 6)
                        break;
                }
            if (candidates.Count == 0 || known.Count == 0)
                return (false, StrikeBaseFlight);
            double Share((Squadron Squadron, string Unit, LoadoutSpec Load, bool StandOff) c, int count) =>
                Defences.ExpectedLosses(field, At(_state.Base(c.Squadron.BaseId)), c.Unit, c.Load.Name, count, known) / count;
            var first = candidates[0];
            if (Share(first, StrikeBaseFlight) <= LightLossShare)
                return (false, StrikeBaseFlight);
            if (candidates.Where(c => c.StandOff).Any(c => Share(c, StrikeBaseFlight) <= LightLossShare))
                return (true, StrikeBaseFlight);
            int more = StrikeBaseFlight * MoreAircraftFactor;
            if (Share(first, more) <= HeavyLossShare)
                return (false, more);
            return null;
        }

        // The SAM sites of `field`'s place its side knows of: those its last look saw (StoredSeen), each at the field.
        internal List<(string Unit, BaseDefinition At)> KnownSamSites(SideView view, BaseDefinition field) =>
            _invasions?.Known(view.SideId, field) is BaseSighting seen
                ? seen.StoredSeen.Where(Invasions.SamSite).Select(u => (u, field)).ToList()
                : new List<(string Unit, BaseDefinition At)>();
    }
}
