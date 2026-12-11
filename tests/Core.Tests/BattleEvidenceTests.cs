using System;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// After the first playtest: the bomb aim's range rings kept off the map when the game works out no reach (item 14), and the log line
// for a campaign ship sinking with no hit (item 15).
internal static class BattleEvidenceTests
{
    private static string Source(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src" }.Concat(parts).ToArray()));

    // (Item 14: "red lines" while aiming bombs at a land unit above the aircraft) A ring radius in degrees of latitude that is no number, infinite
    // or past half the globe is no ring (0); any true one passes as it is. The patch: on the game's private AttackingState.UpdateDisplayedRange,
    // found by name, its four rings put through AimRings.Sane by their own setters and the labels told again (NotifyRangeLabelBindings), in the
    // mod's battles only, off for the session with one log line if it throws; GameFacts names every member it reaches, so a renamed one shows as
    // MISSING in the log.
    public static void TheAimRingsKeepNoReachOffTheMap()
    {
        foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, 2e35, 181 })
            Assert.True(AimRings.Sane(bad) == 0, $"{bad}: no ring");
        foreach (double good in new[] { 0, 0.5, 22.5, 179, 180 })
            Assert.True(AimRings.Sane(good) == good, $"{good}: as it is");

        string patch = Source("Game", "Patches", "AimRingPatch.cs");
        // ((1.0.1, 106437cc: the game's types read once, the startup check took two minutes with other mods) Found by name through the
        // mod's one read of the game's types (Game/GameTypes.ByName), no longer AccessTools.TypeByName.)
        Assert.True(patch.Contains("[HarmonyPatch]") && patch.Contains("GameTypes.ByName(GameFacts.AttackingStateType)")
                    && patch.Contains("AccessTools.Method(t, \"UpdateDisplayedRange\")") && patch.Contains("\"NotifyRangeLabelBindings\"")
                    && patch.Contains("private static bool Prepare()") && patch.Contains("GameFacts.Has(GameFacts.AimRings)"), "found by name, made only with its members there");
        foreach (string ring in new[] { "MaxRangeInLat", "NoEscapeRangeInLat", "HorizonMaxRangeInLat", "HorizonMinRangeInLat" })
            Assert.True(patch.Contains($"\"{ring}\""), $"{ring} put right");
        Assert.True(patch.Contains("private static void Postfix(object __instance)") && patch.Contains("BattleSession.Active") && patch.Contains("AimRings.Sane(")
                    && patch.Contains("ring.SetValue(") && patch.Contains("_notify.Invoke(__instance, null)"), "after the game's, in the mod's battles: set by the setters, the labels told");
        Assert.True(patch.Contains("_failed = true;") && patch.Contains("Plugin.Log.LogWarning"), "off for the session with one log line if it throws");

        string facts = Source("Game", "GameFacts.cs");
        Assert.True(facts.Contains("AttackingStateType = \"SeapowerUI.ViewModels.AttackingState\""), "the aim state's full name");
        foreach (string member in new[] { "UpdateDisplayedRange", "NotifyRangeLabelBindings", "MaxRangeInLat", "NoEscapeRangeInLat", "HorizonMaxRangeInLat", "HorizonMinRangeInLat" })
            Assert.True(facts.Contains($"Aiming(\"{member}\""), $"GameFacts names AttackingState.{member}");
    }

    // (Item 15: a Gearing capsized with no hit; the evidence line only) A ship counts as hit once its hull's weakest compartment
    // or its systems moved past HitShare since its first look (the least and the most seen, a repair in between undoing nothing); the line's
    // signs: aground or shallows, a ship close aboard, flooding carried in, a heavy sea, a keel watch turn; none of them said so. In the game:
    // the keel watch's pass looks first (every campaign ship, before the ships it steers), WatchSinkings writes once a ship, nothing ordered.
    public static void AShipSinkingWithNoHitIsLoggedWithItsSigns()
    {
        var whole = new SinkingEvidence.Watch(1, 0);
        whole.Saw(1, 0.002);
        Assert.True(!whole.Hit, "nothing moved past the share: no hit");
        var holed = new SinkingEvidence.Watch(1, 0);
        holed.Saw(0.7, 0);
        holed.Saw(0.9, 0);
        Assert.True(holed.Hit && holed.HullLeast == 0.7, "a hull breached, built back up after: hit");
        var shot = new SinkingEvidence.Watch(0.55, 0.45);
        shot.Saw(0.55, 0.5);
        Assert.True(shot.Hit, "systems damaged past what it came in with: hit");
        var carried = new SinkingEvidence.Watch(0.55, 0.45);
        carried.Saw(0.55, 0.45);
        Assert.True(!carried.Hit, "damage brought in alone: no hit");
        Assert.True(SinkingEvidence.Wrap(350) == -10 && SinkingEvidence.Wrap(75) == 75 && SinkingEvidence.Wrap(285) == -75 && SinkingEvidence.Wrap(180) == -180, "the game's angles");

        SinkingEvidence.Facts Calm() => new SinkingEvidence.Facts
        {
            Name = "TCG Gaziantep (red-12, usn_dd_gearing, Turkish Destroyer Flotilla)", Side = "ours", At = new GeoPoint(38.42, 27.14), Minutes = 42,
            Capsized = true, Roll = -74, Pitch = 2, PortFlooding = 10, StarboardFlooding = 30, WaterM = 60, Knots = 12,
            Nearest = "TCG Adatepe", NearestNm = 0.6, SeaState = 3, TimeCompression = 15, Carried = 0,
        };
        SinkingEvidence.Facts none = Calm();
        Assert.True(SinkingEvidence.Signs(none).Count == 0, string.Join("; ", SinkingEvidence.Signs(none)));
        string line = SinkingEvidence.Line(none);
        Assert.True(line == "Sinking with no hit: TCG Gaziantep (red-12, usn_dd_gearing, Turkish Destroyer Flotilla) (ours) at 38.420,27.140, 42 min in: capsized, "
                           + "roll -74°, pitch 2°, flooding port 10 %, starboard 30 % (the most in a compartment), 60 m of water under it, 12 kn, nearest ship TCG Adatepe 1111 m off, "
                           + "sea state 3, time x15, came in whole. Signs: none of the mod's (a bank, a hull, flooding brought in, a heavy sea).", line);

        SinkingEvidence.Facts aground = Calm();
        aground.WaterM = -2;
        SinkingEvidence.Facts shallow = Calm();
        shallow.WaterM = 8;
        SinkingEvidence.Facts aboard = Calm();
        aboard.NearestNm = 0.05;
        SinkingEvidence.Facts flooded = Calm();
        flooded.Carried = 0.6;
        SinkingEvidence.Facts heavy = Calm();
        heavy.SeaState = 7;
        SinkingEvidence.Facts turned = Calm();
        turned.KeelTurned = true;
        foreach (var (one, sign) in new[] { (aground, "aground (-2 m)"), (shallow, "shallows (8 m under it)"), (aboard, "close aboard TCG Adatepe (93 m)"),
                                            (flooded, "flooding carried in (22.5 % in every compartment)"), (heavy, "heavy sea (state 7)"), (turned, "turned off shallows by the keel watch") })
        {
            Assert.True(SinkingEvidence.Signs(one).SequenceEqual(new[] { sign }), $"{sign}: {string.Join("; ", SinkingEvidence.Signs(one))}");
            Assert.True(SinkingEvidence.Line(one).EndsWith($"Signs: {sign}."), SinkingEvidence.Line(one));
        }
        SinkingEvidence.Facts early = Calm();
        early.FirstLook = true;
        early.WaterM = null;
        early.NearestNm = null;
        early.SeaState = null;
        Assert.True(SinkingEvidence.Line(early).Contains("42 min in (sinking at the watch's first look):") && SinkingEvidence.Line(early).Contains("water under it unknown")
                    && SinkingEvidence.Line(early).Contains("no other ship") && SinkingEvidence.Line(early).Contains("sea state unknown"), SinkingEvidence.Line(early));
        Assert.True(SinkingEvidence.Line(flooded).Contains("came in 60 % damaged") || SinkingEvidence.Line(flooded).Contains("came in 60% damaged"), SinkingEvidence.Line(flooded));

        // The game's side: in the keel watch's pass, before the ships it steers are picked; every campaign Vessel, once each; a hit says nothing.
        string session = Source("Game", "Battle", "BattleSession.cs"), sinkings = Source("Game", "Battle", "BattleSession.Sinkings.cs");
        int keels = session.IndexOf("private static void WatchKeels()", StringComparison.Ordinal);
        string pass = session.Substring(keels, session.IndexOf("Func<GeoPoint, double> water = KeelWater(nav);", keels, StringComparison.Ordinal) - keels);
        Assert.True(pass.IndexOf("WatchSinkings(nav)", StringComparison.Ordinal) > 0 && pass.IndexOf("WatchSinkings(nav)", StringComparison.Ordinal) < pass.IndexOf("if (watched.Count == 0)", StringComparison.Ordinal)
                    && pass.Contains("GameFacts.Has(GameFacts.Sinkings)") && pass.Contains("Failed(SinkingPart, e)"), "in the keel watch's pass, before its own early return, guarded");
        Assert.True(session.Contains("KeelTurned.Add(tag);") && session.Contains("ResetSinkings();"), "the keel watch's turns noted, reset with it");
        Assert.True(sinkings.Contains("unit is Vessel vessel") && sinkings.Contains("NotCampaign(unit._campaignTag)") && sinkings.Contains("compartments._isSinking")
                    && sinkings.Contains("watch.Done = true;") && sinkings.Contains("if (!watch.Hit)") && sinkings.Contains("SinkingEvidence.Line("), "every campaign ship, once, only with no hit");
        Assert.True(!sinkings.Contains("setOrder") && !sinkings.Contains("CourseCommand") && !sinkings.Contains("Waypoint"), "nothing ordered");
        string facts = Source("Game", "GameFacts.cs");
        foreach (string member in new[] { "\"_isSinking\", Sinkings", "\"_capSized\", Sinkings", "\"_currentIntegrity\", Sinkings", "\"_overallDamage\", Sinkings" })
            Assert.True(facts.Contains(member), $"GameFacts names {member}");
    }
}
