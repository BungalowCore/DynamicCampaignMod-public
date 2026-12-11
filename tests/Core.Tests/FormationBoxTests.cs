using System;
using System.Collections.Generic;
using System.IO;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// The Relative Positions box and the close-aboard log (ramming).
internal static class FormationBoxTests
{
    private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;

    private static string Source(string name) =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "Game", name));

    // The leader on 090: a station dead ahead lies east of it, one to starboard south. Unticked, they keep those places; ticked again, their old numbers.
    public static void TheBoxLeavesTheFormationWhereItStands()
    {
        var (x, z) = FormationBox.Converted(0, 10, 90, nowRelative: false);
        Assert.True(Near(x, 10) && Near(z, 0), $"ahead, heading 090: east ({x:0.00}, {z:0.00})");
        (x, z) = FormationBox.Converted(10, 0, 90, nowRelative: false);
        Assert.True(Near(x, 0) && Near(z, -10), $"starboard, heading 090: south ({x:0.00}, {z:0.00})");
        foreach (double heading in new[] { 0.0, 37, 180, 271 })
        {
            var (e, n) = FormationBox.Converted(3, -7, heading, nowRelative: false);
            var (bx, bz) = FormationBox.Converted(e, n, heading, nowRelative: true);
            Assert.True(Near(bx, 3) && Near(bz, -7), $"heading {heading}: there and back ({bx:0.00}, {bz:0.00})");
        }
    }

    // The game's half, which can't run here: once per real change, the escorts only, and never a station that has its own rule.
    public static void TheBoxRetasksOnlyOnAChange()
    {
        string patch = Source(Path.Combine("Patches", "RelativePositionsPatch.cs"));
        Assert.True(patch.Contains("value == __state") && patch.Contains("BattleSession.RelativePositionsChanged(__instance, value)"), "only on a change");
        string stations = Source(Path.Combine("Battle", "BattleSession.Stations.cs"));
        int at = stations.IndexOf("internal static void RelativePositionsChanged", StringComparison.Ordinal);
        Assert.True(at >= 0, "(the battle's half)");
        string body = stations.Substring(at, Math.Min(1300, stations.Length - at));
        Assert.True(body.Contains("!_loadDone") && body.Contains("formation.LeaderStation") && body.Contains("Globals._playerTaskforce") && body.Contains("station == lead")
                    && body.Contains("rotationOverride.enabled") && body.Contains("IsAirUnit")
                    && body.Contains("UnitActsIndependently") && body.Contains("formation.ChangeStationPosition(") && body.Contains("FormationBox.Converted("), body);
    }

    public static void ShipsCloseAboardAreToldOncePerPair()
    {
        var log = new CloseAboard();
        GeoPoint a = new GeoPoint(20, 130);
        var ships = new Dictionary<string, GeoPoint> { ["b"] = GeoPoint.Offset(a, 90, 0.05), ["a"] = a, ["c"] = GeoPoint.Offset(a, 90, 1) };
        List<(string A, string B, double Nm)> first = log.NewPairs(ships);
        Assert.True(first.Count == 1 && first[0].A == "a" && first[0].B == "b" && Math.Abs(first[0].Nm - 0.05) < 0.005, $"the near pair ({first.Count})");
        Assert.True(log.NewPairs(ships).Count == 0, "once a battle");
    }
}
