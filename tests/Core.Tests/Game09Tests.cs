using System;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// (Game 0.9 port, package 2) The pure pieces of what the game's update to 0.9 changed under the mod: the main guns' kill chance the game
// no longer gives, and the edge of the battle's map on a flight's way home. (The CAP stations' fan: BattleL4Tests.)
internal static class Game09Tests
{
    // The eleven main-gun shells the game took `KillProbability` from keep the figure they had in 0.8.7, so the auto-resolve still fires
    // them at aircraft and missiles and the ratings still rate them by it; a figure the game gives wins; a shell that never had one has none.
    public static void MainGunsKeepTheirKillChance()
    {
        Assert.True(GunKills.Of("usn_cal_127mm", 0) == 0.015 && GunKills.Of("usn_cal_76mm", 0) == 0.0065 && GunKills.Of("wp_cal_130mm", 0) == 0.01
                    && GunKills.Of("wp_cal_100mm", 0) == 0.01 && GunKills.Of("rn_cal_114mm", 0) == 0.02 && GunKills.Of("usn_cal_5in38", 0) == 0.005,
                    "a main gun's shell with no figure from the game: the one it had in 0.8.7");
        Assert.True(GunKills.Of("usn_cal_35mm", 0) == 0.001, "(game 0.9.3) the GDF's 35 mm, which lost it in 0.9.3: the 0.001 it had through 0.9.2");
        Assert.True(Math.Abs(SnapshotCatalog.Load(1985).Weapon("usn_cal_35mm").GunKill - 0.001) < 1e-6
                    && Math.Abs(SnapshotCatalog.Load(1972).Weapon("usn_cal_35mm").GunKill - 0.001) < 1e-6,
                    "(game 0.9.3) and the catalogue reads it so from the game's files: the GDF site keeps its gun air defence");
        Assert.True(GunKills.Of("USN_CAL_127MM", 0) == 0.015, "whatever the case of its file's name");
        Assert.True(GunKills.Of("usn_cal_127mm", 0.03) == 0.03 && GunKills.Of("usn_cal_20mm", 0.04) == 0.04, "the game's own figure, when it gives one");
        Assert.True(GunKills.Of("usn_cal_406mm", 0) == 0 && GunKills.Of("wp_cal_30mm", 0) == 0 && GunKills.Of(null, 0) == 0 && GunKills.Of("", -1) == 0,
                    "a shell that never had one: none (not fired at aircraft or missiles by the auto-resolve, as before)");
    }

    // A flight going home beyond the battle's map is asked about the point EdgeNm on towards its way home: at the edge when that point
    // lies outside the game's play area (BattleSession.AtMapEdge asks the game).
    public static void TheEdgeProbeIsAFewMilesOnTowardsHome()
    {
        var at = new GeoPoint(33, 129.5);
        var home = new GeoPoint(33, 136);
        GeoPoint probe = BattleFuel.EdgeProbe(at, home);
        Assert.True(Math.Abs(GeoPoint.DistanceNm(at, probe) - BattleFuel.EdgeNm) < 0.01, $"{BattleFuel.EdgeNm} nm on ({GeoPoint.DistanceNm(at, probe):0.00})");
        Assert.True(Math.Abs(GeoPoint.BearingDeg(at, probe) - GeoPoint.BearingDeg(at, home)) < 0.01 && probe.Lon > at.Lon, "towards its way home");
        Assert.True(GeoPoint.DistanceNm(probe, home) < GeoPoint.DistanceNm(at, home), "nearer home than the flight is");
    }
}
