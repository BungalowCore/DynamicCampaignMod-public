using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI package L4; a Soviet SAG vs a US carrier group test: the AI sent one fighter at a
    // time to intercept a helicopter inside the enemy's air defence; the log: four F/A-18s lost, "launches 1 usn_fa-18a for its CAP
    // (6 wanted, 5 up)" again and again, no intercept of the commander's on it.) The game's own fighters pick their air targets themselves
    // (the game's code, 0.8.6, AI.Update's auto-engage check every second or so): AutoAttackOpponentInRange puts every hostile its table holds
    // within its weapons' reach + 15 nm on the fighter's _objectsToDestroyList, MaintainAirDefence (the deck's) every hostile in its
    // defence zone on each CAP and interceptor's; the closest fighter then takes it, the others holding off (CloserEligibleShooterExists):
    // one fighter at a time, wherever the target is, into any SAM ring. The doctrine for the commanded side's CAP and interceptors:
    // - Refusal: an air contact its fighters don't go for on their own (nor on the commander's intercepts):
    //   - a low-value target: an ASW aircraft far from its ships and submarines (AirCommander.Threatens: none within AswThreatNm);
    //   - one inside the enemy's air defence as its side knows it: CapSamMarginNm outside the SAMs of every enemy force it holds
    //     (AirCommander.SamReach) and land SAM site, or inside a ring remembered after its losses there (NoFly); unless it is a raid on the
    //     fleet itself (within RaidOnFleetNm of its ships and decks: its own SAMs cover that ground too);
    // - Pairs: a fighter of the game's that takes a target on its own is joined by the nearest free one (Wingman); with none, it lets go;
    // - Losses: a fighter shot down (gone between two looks, destroyed: BattlePicture.AirLost) within its last known reach of a SAM ring makes that ring a
    //   no-fly ring for the battle, NoFlyGrowNm beyond where it fell (NoteLosses); its fighters are no longer fed into it.
    // Self-defence stays the game's: a fighter attacked fights back (the Game layer's filter, BattleSession.CapRules).
    internal static class CapEngagement
    {
        // A raid within RaidOnFleetNm of its ships or decks is always fought; a loss within NoFlyLossMarginNm of a ring's edge counts
        // against it (beyond LossNearDeckNm of its decks: an aircraft landing is no loss), the ring then NoFlyGrowNm beyond where it fell.
        public const double RaidOnFleetNm = 40, NoFlyLossMarginNm = 15, LossNearDeckNm = 25, NoFlyGrowNm = 10;
        // A wingman joins from within WingmanNm of its lead.
        public const double WingmanNm = 60;

        // Why its fighters leave `c` alone (null: they may go for it).
        public static string Refusal(BattlePicture picture, Doctrine d, AirMemory air, ContactPicture c)
        {
            if (!AirCommander.Threatens(picture, c))
                return $"an ASW aircraft more than {AirCommander.AswThreatNm:0} nm from its ships and submarines (low value: no fighter sent)";
            var own = new List<GeoPoint>(picture.Decks.Select(x => x.Position).Concat(picture.Groups.SelectMany(g => g.Units.Select(u => u.Position))));
            if (own.Count > 0 && own.Min(p => GeoPoint.DistanceNm(p, c.Position)) <= RaidOnFleetNm + 1e-9)
                return null;
            foreach (var (name, at, nm) in Rings(picture, d, air))
            {
                double off = GeoPoint.DistanceNm(at, c.Position);
                if (off < nm - 1e-9)
                    return $"inside {name}'s air defence ({off:0} nm from it, its ring {nm:0} nm with its margin)";
            }
            return null;
        }

        // The air contacts its fighters leave alone at this look, with why (by key, ordinal).
        public static List<(string Key, string Why)> Refused(BattlePicture picture, Doctrine d, AirMemory air) =>
            AirCommander.AirContacts(picture).Select(c => (c.Key, Why: Refusal(picture, d, air, c))).Where(r => r.Why != null)
                .GroupBy(r => r.Key).Select(g => g.First()).OrderBy(r => r.Key, StringComparer.Ordinal).ToList();

        // The enemy's air defence rings as its side knows them (its forces' SAMs and its land sites, CapSamMarginNm beyond), or the no-fly
        // ring its losses made, whichever is wider: (name, centre, radius).
        public static List<(string Name, GeoPoint At, double Nm)> Rings(BattlePicture picture, Doctrine d, AirMemory air)
        {
            var rings = new List<(string, GeoPoint, double)>();
            foreach (ContactPicture force in BattleOdds.Targets(picture, d).OrderBy(c => c.Key, StringComparer.Ordinal))
            {
                double sam = AirCommander.SamReach(picture, force);
                double nm = Math.Max(sam > 0 ? sam + AirCommander.CapSamMarginNm : 0, air.NoFly.TryGetValue(force.Key, out double fly) ? fly : 0);
                if (nm > 0)
                    rings.Add((force.Identified ? $"the {force.Name}" : "a surface contact", force.Position, nm));
            }
            foreach (ContactPicture site in picture.LandTracks.Where(l => l.AawReachNm > 0).OrderBy(l => l.Key, StringComparer.Ordinal))
                rings.Add(("a SAM site", site.Position, Math.Max(site.AawReachNm + AirCommander.CapSamMarginNm, air.NoFly.TryGetValue(site.Key, out double fly) ? fly : 0)));
            return rings;
        }

        // (Each look, before the refusals) Its fighters lost since the last look near a ring: that ring a no-fly ring from here, told once.
        public static void NoteLosses(BattlePicture picture, Doctrine d, AirMemory air, List<CommandOrder> orders)
        {
            var up = new HashSet<string>(picture.Aircraft.Select(a => a.Key));
            foreach (var (key, (at, fighter)) in air.FightersSeen.Where(e => !up.Contains(e.Key)).OrderBy(e => e.Key, StringComparer.Ordinal).ToList())
            {
                air.FightersSeen.Remove(key);
                // (Only one shot down (BattlePicture.AirLost: destroyed), never one landed or despawned; and none next to
                // its own decks, whatever got it there.)
                if (!fighter || !picture.AirLost.Contains(key) || picture.Decks.Any(x => GeoPoint.DistanceNm(x.Position, at) <= LossNearDeckNm))
                    continue;
                var forces = BattleOdds.Targets(picture, d).Select(c => (c.Key, Name: c.Identified ? $"the {c.Name}" : "a surface contact", c.Position, Nm: AirCommander.SamReach(picture, c)))
                    .Concat(picture.LandTracks.Where(l => l.AawReachNm > 0).Select(l => (l.Key, Name: "a SAM site", l.Position, Nm: l.AawReachNm)))
                    .Where(f => f.Nm > 0 && GeoPoint.DistanceNm(f.Position, at) <= Math.Max(f.Nm, air.NoFly.TryGetValue(f.Key, out double was) ? was : 0) + NoFlyLossMarginNm)
                    .OrderBy(f => GeoPoint.DistanceNm(f.Position, at)).ThenBy(f => f.Key, StringComparer.Ordinal).ToList();
                if (forces.Count == 0)
                    continue;
                var ring = forces[0];
                double fell = GeoPoint.DistanceNm(ring.Position, at);
                double before = air.NoFly.TryGetValue(ring.Key, out double old) ? old : ring.Nm + AirCommander.CapSamMarginNm;
                double now = Math.Max(before, fell + NoFlyGrowNm);
                air.NoFly[ring.Key] = now;
                orders.Add(new AirNote
                {
                    Text = $"a fighter lost {fell:0} nm from {ring.Name}: {d.Name}: its air defence a no-fly ring of {now:0} nm for its CAP and interceptors from here (no more fighters fed into it)",
                });
            }
            foreach (AircraftPicture a in picture.Aircraft)
                air.FightersSeen[a.Key] = (a.Position, a.Fighter);
        }

        // (The Game layer, at each half-second) The nearest free fighter to join `lead` on its target: of `free` (key, position), within
        // WingmanNm of the lead; null: none (the lead then lets go).
        public static string Wingman(GeoPoint lead, IEnumerable<(string Key, GeoPoint At)> free) =>
            free.Select(f => (f.Key, Nm: GeoPoint.DistanceNm(lead, f.At))).Where(f => f.Nm <= WingmanNm + 1e-9)
                .OrderBy(f => f.Nm).ThenBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Key).FirstOrDefault();
    }

    // (Package L4) The air contacts its CAP and interceptors leave alone at this look (CapEngagement.Refused), for the Game layer's filter of
    // the game's own engagements (BattleSession.CapRules); given at each look while any is refused, and once more with none.
    internal sealed class CapRulesOrder : CommandOrder
    {
        public readonly List<(string Key, string Why)> Refused = new List<(string, string)>();

        public CapRulesOrder() => GroupId = -1;

        public override string Describe() => Refused.Count == 0 ? "its CAP and interceptors free to engage what they meet"
            : $"its CAP and interceptors leave {Refused.Count} air contact(s) alone";
    }
}
