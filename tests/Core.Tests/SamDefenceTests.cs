using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// 1.0.1 package 7, SAMs "real" (each site fires as its system does (radar channels, rounds, reload, the game's Pk, min/max
// range and altitude, shoot-shoot), stand-off shooters inside its range engaged, the AI estimates losses before raiding): the defence model
// (Sim/BaseStrikes.Defence) on the game's own unit files (the 1985 snapshot).
internal static class SamDefenceTests
{
    private static readonly SnapshotCatalog Game = SnapshotCatalog.Load(1985);

    // Each site's profile from its file: its SAM, its guidance channels (at least one), its ready rounds on its launchers within its magazine,
    // its min and max range; the profiles cached (the same object asked twice).
    public static void ASitesProfileIsItsFiles()
    {
        foreach (string unit in new[] { "wp_sam_site_sa-2", "wp_sam_site_sa-3", "usa_sam_site_nike_hercules", "wp_sam_site_sa-5" })
        {
            BaseStrikes.SamProfile p = BaseStrikes.Profile(Game, unit);
            Assert.True(p != null && p.Spec != null && p.Spec.Missile && p.Spec.Aaw, $"{unit}: its SAM ({p?.Sam})");
            Assert.True(p.Channels >= 1 && p.Ready >= 1 && (p.Magazine == 0 || p.Ready <= p.Magazine) && p.MaxNm > p.MinNm && p.MaxNm == p.Spec.RangeNm,
                        $"{unit}: {p.Sam} ch {p.Channels} ready {p.Ready} magazine {p.Magazine} {p.MinNm}-{p.MaxNm} nm");
            Assert.True(ReferenceEquals(p, BaseStrikes.Profile(Game, unit)), $"{unit}: cached");
            Console.WriteLine($"    {unit}: {p.Sam} ch {p.Channels} ready {p.Ready} magazine {p.Magazine} reload {p.ReloadS} s, {p.MinNm}-{p.MaxNm} nm, floor {p.Spec.MinAttackFt} ft");
        }
    }

    // The game's altitude term: a sea-skimming Harpoon (its file's height) under the Nike's floor is not engaged (below half its floor), a SAM made for
    // low flyers engages it; against an aircraft high up the Nike's chance is the auto-resolve's, at most MaxPk.
    public static void ASeaSkimmerUnderAHighFloorIsUntouched()
    {
        WeaponSpec harpoon = Game.Weapon("usn_rgm-84a");
        BaseStrikes.SamProfile nike = BaseStrikes.Profile(Game, "usa_sam_site_nike_hercules");
        Assert.True(harpoon.AltitudeFt > 0 && nike.Spec.MinAttackFt > harpoon.AltitudeFt, $"(the Harpoon at {harpoon.AltitudeFt} ft, the Nike's floor {nike.Spec.MinAttackFt} ft)");
        double pkNike = BaseStrikes.PkAtMissile(nike, harpoon);
        Assert.True(pkNike == 0, $"the Nike leaves it alone: {pkNike}");
        var low = new[] { "wp_sam_site_sa-3", "wp_sam_site_sa-11", "wp_sam_site_sa-10" }.Select(u => BaseStrikes.Profile(Game, u)).Where(p => p != null).ToList();
        Assert.True(low.Any(p => BaseStrikes.PkAtMissile(p, harpoon) > pkNike), $"a lower-floor SAM engages it better than the Nike ({pkNike:0.000}: "
                                                                                 + string.Join(", ", low.Select(p => $"{p.Sam} {BaseStrikes.PkAtMissile(p, harpoon):0.000}")) + ")");
        Console.WriteLine($"    a Harpoon A at {harpoon.AltitudeFt} ft: Nike {pkNike:0.000}, " + string.Join(", ", low.Select(p => $"{p.Sam} {BaseStrikes.PkAtMissile(p, harpoon):0.000}")));
        double high = BaseStrikes.PkAtAircraft(nike, Game, null, null, BaseStrikes.BomberAltitudeFt);
        Assert.True(high > 0 && high <= WeaponExchange.MaxPk, $"a bomber high up: {high:0.000}");
    }

    // The envelope: a raider coming in low is engaged only below the radar horizon (1.23 x (sqrt 50 + sqrt 500) nm, some 36 nm), high up over
    // the whole reach; a stand-off shooter letting go outside the reach is never engaged.
    public static void TheEnvelopeIsReachHorizonAndRelease()
    {
        BaseStrikes.SamProfile sa5 = BaseStrikes.Profile(Game, "wp_sam_site_sa-5");
        var site = new GeoPoint(45, 135);
        GeoPoint from = GeoPoint.Offset(site, 90, 400);
        double low = BaseStrikes.WindowNm(sa5, site, site, from, BaseStrikes.OverNm, BaseStrikes.StrikeAltitudeFt);
        double high = BaseStrikes.WindowNm(sa5, site, site, from, BaseStrikes.OverNm, BaseStrikes.BomberAltitudeFt);
        double horizon = BaseStrikes.RadarHorizonNm(BaseStrikes.StrikeAltitudeFt);
        Assert.True(Math.Abs(horizon - 1.23 * (Math.Sqrt(50) + Math.Sqrt(500))) < 1e-9, "the horizon");
        Assert.True(low <= horizon + 1 && high > low && high <= sa5.MaxNm + 1, $"low {low} nm (horizon {horizon:0.0}), high {high} nm (reach {sa5.MaxNm})");
        Assert.True(BaseStrikes.WindowNm(sa5, site, site, from, sa5.MaxNm + 10, BaseStrikes.StandOffAltitudeFt) == 0, "a release outside its reach: never engaged");
        var (engagements, shots) = BaseStrikes.Fire(sa5, high, 450);
        Assert.True(engagements >= Math.Round(sa5.Channels) / 2 && shots <= 2 * engagements && shots >= 1 && (sa5.Magazine == 0 || shots <= sa5.Magazine), $"{engagements} engagements, {shots} shots");
    }

    // The raid under fire: shoot-shoot round the raid, within the shots; the expected value without dice, the dice about it.
    public static void TheRaidIsEngagedRoundByRound()
    {
        var p = new BaseStrikes.SamProfile { Channels = 1 };
        var fires = new List<BaseStrikes.SiteFire> { new BaseStrikes.SiteFire { Profile = p, Engagements = 4, Shots = 8, Pk = 0.5 } };
        BaseStrikes.Resolve(fires, 4, null, out double expected);
        Assert.True(Math.Abs(expected - 4 * 0.75) < 1e-9, $"four engagements of two shots at 0.5, one at each of four: {expected}");
        BaseStrikes.Resolve(new List<BaseStrikes.SiteFire> { new BaseStrikes.SiteFire { Profile = p, Engagements = 4, Shots = 3, Pk = 0.5 } }, 4, null, out double fewShots);
        Assert.True(Math.Abs(fewShots - (0.75 + 0.5)) < 1e-9, $"three rounds: two at one, one at the next: {fewShots}");
        int downed = 0;
        for (int seed = 0; seed < 400; seed++)
            downed += BaseStrikes.Resolve(fires, 4, new Random(seed), out _).Count(d => d);
        Assert.True(Math.Abs(downed / 400.0 - expected) < 0.35, $"the dice about the expected: {downed / 400.0:0.00} of {expected}");
    }
}
