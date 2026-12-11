using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // (Rework O2: firing reveals the shooter to the player's side only for now, the AI reacts in P; H5: a
    // submarine that fires land-attack missiles leaves a datum the enemy's ASW hunts from; a surface group's bearing known for about 6 h) When
    // an enemy group's missiles strike one of the player's bases on the campaign map (Sim/BaseStrikes.Arrive: the land-attack salvos a task
    // force or a submarine group fired, BaseStrikes.Fire, and a flight's stand-off missiles; anti-ship fire is a battle's), the
    // player's side gets a datum on the shooter, among its Reveals (SideIntel.Reveals), under the fog only:
    // - a submarine's (the salvo's class a submarine): its LAUNCH POINT, a circle round where it fired, its radius LaunchShare (a tenth) of the
    //   missiles' flight, between LaunchMinNm (5) and LaunchMaxNm (25): the farther they flew, the less exactly the track is backed out; its
    //   centre off the true launch point by a seeded offset of up to half the radius (the boat inside it, not at its centre);
    // - a surface group's: its BEARING, a cone from the struck base toward where it fired, Detection.DatumHalfAngleDeg each side, its axis off
    //   the true bearing by a seeded error (as a radar datum's: within DatumErrorShare of the half-angle), out to the weapon's range
    //   (the farthest it can have fired from; the launch distance if farther, a weapon saved before a data change);
    // - a flight's stand-off salvo (BaseStrikes.Release): its bearing too, a cone from the struck base toward where it let go,
    //   as a surface group's;
    // - each kept KeepHours (about 6 h) from the strike (LastSeen), fading out over them (Visibility), then dropped (Forget, Detection.Update).
    //   One a shooter a launch (its salvos of several weapons give one). Unidentified, no count; the group's or flight's id kept (MoverId) only
    //   to tell one reveal from another: nothing plans on them (the AI side, raids, battles: until package P), only the player's map draws them
    //   (ContactMarkers.Datums, UI/Map/DatumLayer).
    internal static class Reveals
    {
        public const double KeepHours = 6;
        public const double LaunchShare = 0.1, LaunchMinNm = 5, LaunchMaxNm = 25;

        // `salvo` (a group's, GroupId set, or a flight's, FlightId) struck `struck`, a base of `defender`'s: the player's side's reveal of its
        // shooter.
        public static void Shooter(CampaignState state, IUnitCatalog catalog, Salvo salvo, GeoPoint struck, string defender)
        {
            int shooter = salvo == null ? 0 : salvo.GroupId != 0 ? salvo.GroupId : salvo.FlightId;
            if (state == null || shooter == 0 || defender == null || defender == salvo.SideId || !state.Definition.fogOfWar || !state.IsPlayerSide(defender))
                return;
            SideIntel intel = state.IntelOf(defender);
            // (One a launch: the shooter's other salvos of the same launch strike in the same step or soon after.)
            if (intel.Reveals.Any(r => r.MoverId == shooter && r.FixTime == salvo.LaunchedAt))
                return;
            bool submarine = salvo.GroupId != 0 && salvo.UnitIni != null && catalog.IsSubmarine(salvo.UnitIni);
            double flown = GeoPoint.DistanceNm(salvo.LaunchedFrom, struck);
            var reveal = new Contact
            {
                MoverId = shooter, LastSeen = state.Now, FixTime = salvo.LaunchedAt, Count = 0, Identified = false, SideId = salvo.SideId,
                Kind = submarine ? ContactKind.Submarine : salvo.GroupId != 0 ? ContactKind.Surface : ContactKind.Air, Source = $"missiles on {state.Definition.bases.FirstOrDefault(b => b.id == salvo.BaseId)?.name ?? "our base"}",
            };
            if (submarine)
            {
                double radius = Math.Max(LaunchMinNm, Math.Min(LaunchMaxNm, LaunchShare * flown));
                reveal.DatumOf = DatumKind.LaunchPoint;
                reveal.DatumFrom = GeoPoint.Offset(salvo.LaunchedFrom, 360 * Unit(salvo.Id, 1), 0.5 * radius * Unit(salvo.Id, 2));
                reveal.DatumBearingDeg = 0;
                reveal.DatumInnerNm = 0;
                reveal.DatumOuterNm = radius;
                reveal.DatumHalfAngleDeg = 180;
                reveal.Position = reveal.DatumFrom;
            }
            else
            {
                double range = Math.Max(catalog.Weapon(salvo.Weapon)?.RangeNm ?? 0, flown);
                double axis = GeoPoint.BearingDeg(struck, salvo.LaunchedFrom) + (2 * Unit(salvo.Id, 3) - 1) * Detection.DatumErrorShare * Detection.DatumHalfAngleDeg;
                reveal.DatumOf = DatumKind.ShooterBearing;
                reveal.DatumFrom = struck;
                reveal.DatumBearingDeg = (axis % 360 + 360) % 360;
                reveal.DatumInnerNm = 0;
                reveal.DatumOuterNm = Math.Max(1, range);
                reveal.DatumHalfAngleDeg = Detection.DatumHalfAngleDeg;
                reveal.Position = GeoPoint.Offset(struck, reveal.DatumBearingDeg, reveal.DatumOuterNm / 2);
            }
            intel.Reveals.Add(reveal);
        }

        // How strongly a reveal is still shown: 1 when new, fading evenly to 0 KeepHours after the strike.
        public static double Visibility(Contact reveal, DateTime now) => Math.Max(0, Math.Min(1, 1 - (now - reveal.LastSeen).TotalHours / KeepHours));

        // Its reveals older than KeepHours dropped. ((Perf: the campaign map must never chug) Called each sweep for each side:
        // walked back to front, in order, no closure allocated.)
        public static void Forget(SideIntel intel, DateTime now)
        {
            List<Contact> reveals = intel.Reveals;
            for (int i = reveals.Count - 1; i >= 0; i--)
                if ((now - reveals[i].LastSeen).TotalHours > KeepHours)
                    reveals.RemoveAt(i);
        }

        // A seeded number in [0, 1) for a salvo's id and a draw (a fixed integer hash: the same in a loaded game).
        private static double Unit(int id, int draw)
        {
            unchecked
            {
                ulong x = (ulong)(uint)id * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)draw * 0xC2B2AE3D27D4EB4FUL;
                x ^= x >> 33;
                x *= 0xFF51AFD7ED558CCDUL;
                x ^= x >> 33;
                x *= 0xC4CEB9FE1A85EC53UL;
                x ^= x >> 33;
                return (x >> 11) * (1.0 / (1UL << 53));
            }
        }
    }
}
