using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.22 R4: Soviet "spy" ships with a set chance to spawn at the start of a battle based on the shipping
    // lanes, not in the shipyard, a possible spawn for immersion only; it doesn't count as an enemy
    // for leaving or "no enemy left", sinking it gives a small reward) A spy ship (an AGI: campaign.json "spyShips", the Okean
    // trawlers for Pacific 1985) may be shadowing a battle:
    // - at a battle's start (Battles.Plan), with ChanceAt: spyShips.chance on a shipping lane (traffic.lanes), falling evenly to
    //   none at spyShips.laneNm from the nearest (a quarter, then, on a lane; half that 30 nm off one; none 60 nm out), seeded by
    //   the contact (the screen and the battle agree), only when its side is the player's enemy there (the AI's);
    // - one of its units, under its side's flag, spyShips.minNm-maxNm from the battle, at sea, as near a lane as can be, clear of
    //   every ship in the battle (ClearNm), circling the battle slowly with its radars on (MissionWriter: its side's taskforce,
    //   a slow telegraph and, (0.23) for the game's random turns, legs of ours each on deep water: SeaTraffic.Wander);
    // - no campaign unit: no state, not in the Shipyard nor on the map, not in the auto-resolve odds (a neutral of the plan,
    //   BattlePlan.Neutrals, NeutralKind.Spy: what counts the units, BattleExit's "no enemy left" and leaving, the estimate,
    //   never sees it), tagged (its CampaignTag) so the battle's watch tells it apart (Game/Battle/BattleSession);
    // - sunk in a played battle: a small reward for the side that sank it, as a merchant's (Battles.SpiesSunk); it costs its own
    //   side nothing.
    internal static class SpyShips
    {
        public const double ClearNm = 5;
        // Its slow speed (the game's telegraph: 2, Ahead Slow) and its wandering: Turns legs of TurnLegMinNm-TurnLegMaxNm.
        public const int Telegraph = 2, Turns = 8;
        public const double TurnLegMinNm = 2, TurnLegMaxNm = 4;

        // The chance of one at a battle `laneNm` from the nearest shipping lane.
        public static double ChanceAt(SpyShipsDefinition spies, double laneNm) =>
            spies == null || double.IsInfinity(laneNm) ? 0 : spies.chance * Math.Max(0, 1 - laneNm / spies.laneNm);

        // The spy ship of a battle about to be fought, or null: its roll and place from `rng` (the contact's), `ships` the battle's
        // ships' starts. (0.23: the full fix of neutrals aground) Its start and its legs on deep water as a neutral's (SeaTraffic.
        // OpenAt, Wander), checked on the game's seabed round the battle when given (`depth`).
        public static NeutralUnit Spawn(CampaignState state, SeaTraffic traffic, NavGrid nav, Engagement engagement, IReadOnlyCollection<GeoPoint> ships, Random rng,
            Func<GeoPoint, double> depth = null)
        {
            SpyShipsDefinition spies = state.Definition.spyShips;
            if (spies == null || spies.units.Count == 0 || engagement.EnemySideId != spies.side || state.IsPlayerSide(spies.side))
                return null;
            double chance = ChanceAt(spies, traffic.LaneDistanceNm(engagement.Point));
            if (rng.NextDouble() >= chance)
                return null;
            FineWater fine = SeaTraffic.Water(nav, depth);
            GeoPoint? best = null;
            double bestLane = double.MaxValue;
            for (int i = 0; i < 80; i++)
            {
                GeoPoint p = GeoPoint.Offset(engagement.Point, rng.NextDouble() * 360, spies.minNm + rng.NextDouble() * (spies.maxNm - spies.minNm));
                if (ships.Any(s => GeoPoint.DistanceNm(s, p) < ClearNm) || !SeaTraffic.OpenAt(nav, fine, p))
                    continue;
                double lane = traffic.LaneDistanceNm(p);
                if (lane < bestLane)
                {
                    bestLane = lane;
                    best = p;
                }
            }
            if (best == null)
                return null;
            GeoPoint at = best.Value;
            // Round the battle, the contact on its beam.
            double heading = (GeoPoint.DistanceNm(at, engagement.Point) < 0.1 ? 0 : GeoPoint.BearingDeg(at, engagement.Point)) + (rng.NextDouble() < 0.5 ? 90 : -90);
            var spy = new NeutralUnit
            {
                Kind = NeutralKind.Spy,
                SideId = spies.side,
                Nation = spies.nation,
                UnitIni = spies.units[rng.Next(spies.units.Count)],
                Position = at,
                HeadingDeg = (heading + 360) % 360,
                Wander = true,
                Telegraph = Telegraph,
                Tag = TagOf(engagement),
            };
            // (Its legs, each clear; none: it stays where it is.)
            spy.Way = SeaTraffic.Wander(nav, fine, at, spy.HeadingDeg, Turns, SeaTraffic.WanderTurnDeg, TurnLegMinNm, TurnLegMaxNm, rng);
            if (spy.Way.Count > 0)
                spy.HeadingDeg = GeoPoint.BearingDeg(at, spy.Way[0]);
            else
                spy.Telegraph = 0;
            return spy;
        }

        // Its battle tag: apart from the campaign units' ("dcm<contact>-<n>", Battles.Plan).
        public static string TagOf(Engagement engagement) => $"dcm{engagement.Id}-spy";

        // What sinking one earns (Battles.SpiesSunk): a merchant's worth (Scoring.MerchantValue, MerchantShare of it), in points
        // and renown as a battle's (Scoring.PointShare, RenownShare; the human player's points Scoring.PlayerBattleShare of them).
        public static double Value => Scoring.MerchantValue * Scoring.MerchantShare;
        public static int PointsFor(bool player) => Scoring.BattlePoints(Value, victory: false, player);
        public static int Renown => (int)Math.Round(Scoring.RenownShare * Value);
    }
}
