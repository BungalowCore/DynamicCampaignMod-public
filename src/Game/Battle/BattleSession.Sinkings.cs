using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // --- Ships sinking with no hit (a Gearing could capsize with no hit; Core/Sim/SinkingEvidence) ---------------------
        // Evidence only, for the next battles' log; it orders nothing. In the keel watch's pass (WatchKeels, every KeelWatch.LookSeconds), each
        // campaign surface ship of either side: its hull's weakest compartment and its systems' damage at its first look kept, the least and the
        // most seen since (SinkingEvidence.Watch); the first look that finds it sinking (its compartments' own flag, Compartments._isSinking: a
        // roll past 70°, the pitch and flooding rule, or a hit's) with no hit recorded writes one line ("Sinking with no hit: ..."); a ship that
        // sank from a hit says nothing here. One sinking at its very first look is written too, said so (spawned into trouble). Nothing per frame:
        // one walk of the units list every 15 s, a few figures per ship, a Watch made once a ship a battle.
        private static readonly Dictionary<ObjectBase, SinkingEvidence.Watch> SinkWatches = new Dictionary<ObjectBase, SinkingEvidence.Watch>();
        // The ships the keel watch has turned off shallows in this battle (Keel), by tag, for the line.
        private static readonly HashSet<string> KeelTurned = new HashSet<string>();

        private static void ResetSinkings()
        {
            SinkWatches.Clear();
            KeelTurned.Clear();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchSinkings(NavGrid nav)
        {
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
            {
                if (!(unit is Vessel vessel) || string.IsNullOrEmpty(unit._campaignTag) || NotCampaign(unit._campaignTag))
                    continue;
                Compartments compartments = vessel._compartments;
                if (compartments?._portCompartments == null || compartments._starboardCompartments == null)
                    continue;
                bool first = !SinkWatches.TryGetValue(unit, out SinkingEvidence.Watch watch);
                if (!first && watch.Done)
                    continue;
                double hull = WeakestCompartment(compartments), systems = unit._totalDamagePoints < 0.1f ? 0 : unit._overallDamage / unit._totalDamagePoints;
                if (first)
                    SinkWatches[unit] = watch = new SinkingEvidence.Watch(hull, systems);
                else
                    watch.Saw(hull, systems);
                if (!compartments._isSinking)
                    continue;
                watch.Done = true;
                if (!watch.Hit)
                    Plugin.Log.LogWarning(SinkingEvidence.Line(SinkingFacts(nav, vessel, compartments, first)));
            }
        }

        // The weakest of a hull's flooding compartments: its share of its integrity (0-1; 1 with none read).
        private static double WeakestCompartment(Compartments compartments) =>
            Math.Min(WeakestOf(compartments._portCompartments), WeakestOf(compartments._starboardCompartments));

        private static double WeakestOf(FloodingCompartment[] side)
        {
            double least = 1;
            foreach (FloodingCompartment compartment in side)
                if (compartment != null && compartment._maxIntegrity > 0)
                    least = Math.Min(least, compartment._currentIntegrity / compartment._maxIntegrity);
            return least;
        }

        // The most water in one compartment of a side, in percent of what it can take.
        private static double MostFlooding(FloodingCompartment[] side)
        {
            double most = 0;
            foreach (FloodingCompartment compartment in side)
                if (compartment != null && compartment._maxFlooding > 0)
                    most = Math.Max(most, 100 * compartment._currentFlooding / compartment._maxFlooding);
            return most;
        }

        // What the line says of a ship found sinking (once a ship a battle: the lookups here are not per look).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static SinkingEvidence.Facts SinkingFacts(NavGrid nav, Vessel ship, Compartments compartments, bool first)
        {
            string tag = ship._campaignTag;
            BattleUnit planned = Plan.Units.FirstOrDefault(u => u.Tag == tag);
            GeoPoint at = PointOf(ship);
            Vector3 angles = ship.transform.localEulerAngles;
            // The nearest other ship afloat, any.
            ObjectBase nearest = null;
            double nearestNm = double.MaxValue;
            foreach (ObjectBase other in Singleton<ObjectsManager>.Instance._listOfAllUnits)
            {
                if (!(other is Vessel) || ReferenceEquals(other, ship) || other.IsDestroyed
                    || other._obp?._unitRoles != null && other._obp._unitRoles.Contains(ObjectBaseParameters.UnitRoles.LifeRaft))
                    continue;
                double nm = GeoPoint.DistanceNm(at, PointOf(other));
                if (nm < nearestNm)
                {
                    nearestNm = nm;
                    nearest = other;
                }
            }
            // (The game's terrain, else the seabed round the battle, else the campaign's heightmap: the keel watch's water.)
            double water = KeelWater(nav)(at);
            return new SinkingEvidence.Facts
            {
                Name = $"{planned?.Hull?.Name ?? ship.getUIDAndName()} ({tag}, {ship._obp?._objectIniName}, {planned?.GroupName})",
                Side = Enemy(ship._taskforce) ? "enemy" : ship._taskforce == Globals._playerTaskforce ? "ours" : "neutral",
                At = at,
                Minutes = BattleHours() * 60,
                FirstLook = first,
                Capsized = compartments._capSized,
                Roll = SinkingEvidence.Wrap(angles.z),
                Pitch = SinkingEvidence.Wrap(angles.x),
                PortFlooding = MostFlooding(compartments._portCompartments),
                StarboardFlooding = MostFlooding(compartments._starboardCompartments),
                WaterM = water,
                Knots = ship._velocityInKnots,
                Nearest = nearest?.getUIDAndName(),
                NearestNm = nearest != null ? nearestNm : (double?)null,
                SeaState = Plan.Weather?.SeaState,
                TimeCompression = GameTime.TimeCompression,
                Carried = planned?.Hull?.Damage ?? 0,
                KeelTurned = KeelTurned.Contains(tag) || KeelHolds.ContainsKey(tag),
            };
        }
    }
}
