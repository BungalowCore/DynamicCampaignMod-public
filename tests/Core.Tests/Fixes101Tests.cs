using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;

// (1.0.1, the players' reports of the first day after 1.0: package 1, battle side) The fixes that live in the game
// adapter are checked on their source (the game's assemblies aren't loaded here); those with a rule in Core or the mission writer, on it.
internal static class Fixes101Tests
{
    private static string GameSource => Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "Game");
    private static string Src(params string[] path) => File.ReadAllText(Path.Combine(new[] { GameSource }.Concat(path).ToArray())).Replace("\r\n", "\n");

    // (freeze, Jake285) A strike called back before any attack aircraft was up is finished, never sent to its Retreat state (whose way
    // out of AssembleAndDepart read the first attack aircraft of an empty list every physics step); the game's onExit guarded for an empty
    // list; and no strike is called back by setting _retreating anywhere but the one helper.
    public static void AStrikeCalledBackBeforeItsLaunchNeverFreezesTheBattle()
    {
        string air = Src("Battle", "BattleSession.AirOps.cs");
        Assert.True(air.Contains("private static void CallBack(AirStrike strike)") && air.Contains("strike.Finish();"), "the helper finishes an unlaunched strike");
        int sets = air.Split('\n').Count(l => l.Contains("._retreating = true;") && !l.TrimStart().StartsWith("//"));
        Assert.True(sets == 1, $"_retreating set only in CallBack ({sets} places)");
        foreach (string call in new[] { "CallBack(strike);", "CallBack(made.Strike);" })
            Assert.True(air.Contains(call), call);
        string patch = Src("Patches", "AssembleAndDepartPatch.cs");
        Assert.True(patch.Contains("[HarmonyPatch(typeof(AssembleAndDepart), nameof(AssembleAndDepart.onExit))]")
                    && patch.Contains("____airStrike._attackAircraft.Count > 0") && patch.Contains("____airStrike.CancelUnlimitedFuel();") && patch.Contains("return false;"),
                    "onExit skipped on an empty list, its unlimited fuel taken off");
    }

    // (allyai, Jake285) The allied unit's attackers are walked on a copy of the keys and checked with the pure rule: the read that writes
    // the time seen into the same dictionary (NoteAttackers) is never called inside the walk.
    public static void TheAlliedCommanderReadsItsAttackersWithoutWritingThem()
    {
        string salvo = Src("Battle", "BattleSession.Salvo.cs");
        int start = salvo.IndexOf("private static List<string> SelfDefenceAttackers(ObjectBase unit)", StringComparison.Ordinal);
        Assert.True(start >= 0, "SelfDefenceAttackers found");
        string body = salvo.Substring(start, salvo.IndexOf("\n        }\n", start, StringComparison.Ordinal) - start);
        Assert.True(body.Contains("seen.Keys.ToList()") && body.Contains("IsAttacker(unit, a)") && !body.Contains("AttackedBy("), "keys copied, the pure check inside");
        int pure = salvo.IndexOf("private static bool IsAttacker(ObjectBase unit, ObjectBase attacker)", StringComparison.Ordinal);
        Assert.True(pure >= 0 && !salvo.Substring(pure, salvo.IndexOf(";\n", pure, StringComparison.Ordinal) - pure).Contains("NoteAttackers"), "IsAttacker writes nothing");
    }

    // (reform, B27) An enemy group of ships starts headed along its way's first leg, its escorts on their stations round its leader on
    // that heading: nothing for the stations, which turn with the leader, to swing round when it takes its way.
    public static void AnEnemyGroupStartsOnItsFirstLegsHeading()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        TaskForce ours = AiInBattleTests.AtSea(sim, "Escort Flotilla 2", new GeoPoint(34.41, 129.76));
        TaskForce theirs = AiInBattleTests.AtSea(sim, "East Sea Fleet Destroyer Flotilla", new GeoPoint(35.16, 129.76));
        Engagement engagement = AiInBattleTests.Meet(sim, null, ours, theirs);
        BattlePlan plan = sim.Battles.Plan(engagement, AiInBattleTests.Deploy(ours));
        List<BattleUnit> group = plan.Units.Where(u => u.TaskForce == theirs && u.Kind == BattleUnitKind.Ship).OrderBy(u => u.ShipIndex).ToList();
        Assert.True(group.Count >= 2, $"(the flotilla's ships in the battle: {group.Count})");
        BattleUnit leader = group[0];
        Assert.True(leader.Waypoint is GeoPoint, "(its leader has a way)");
        double heading = GeoPoint.BearingDeg(leader.Position, leader.Waypoint.Value);
        double off = Math.Abs(((leader.HeadingDeg - heading) % 360 + 540) % 360 - 180);
        Assert.True(off < 0.5, $"its leader heads along its first leg ({leader.HeadingDeg:0.0} vs {heading:0.0})");
        foreach (BattleUnit escort in group.Skip(1).Where(u => !u.OffStation && u.Station.HasValue))
        {
            double nm = GeoPoint.DistanceNm(escort.Position, Formations.Place(leader.Position, leader.HeadingDeg, escort.Station.Value));
            Assert.True(nm < 0.01 && Math.Abs(escort.HeadingDeg - leader.HeadingDeg) < 1e-6, $"{escort.Hull?.Name}: on its station on that heading ({nm:0.00} nm off)");
        }
    }

    // (seal) The game side of the insertion: the raft put in astern of the boat that is in the ring, watched to the beach, lost before it
    // the insertion failed; the Deploy tab moves nothing in an insertion.
    public static void TheInsertionsRaftAndBoatAreWatchedAndLocked()
    {
        string seal = Src("Battle", "BattleSession.Seal.cs");
        Assert.True(seal.Contains("away._actionRelativePositionNM = -ahead.normalized * RaftAsternNm;") && seal.Contains("_sealRaft = away._actionUnits.FirstOrDefault("),
                    "astern of the boat, the raft noted");
        Assert.True(seal.Contains("WatchRaft(job);") && seal.Contains("job.TeamLost = true;"), "watched; lost: the team lost");
        // (On its way in, noted (a battle left so is no landing) and the way out that ends the battle shut; ashore, lost or the
        // watch failed: open again.)
        Assert.True(seal.Contains("job.RaftUnderway = (object)_sealRaft != null;") && seal.Split(new[] { "job.RaftUnderway = false;" }, StringSplitOptions.None).Length == 4
                    && seal.Contains("HoldWayOut(true);") && seal.Split(new[] { "HoldWayOut(false);" }, StringSplitOptions.None).Length == 4,
                    "the raft on its way noted, the way out shut until it is settled");
        // (Ashore by RaftWatch (stalled on the coast or long enough, never for ever); the watch failed: the way out opened only
        // with the team away and the run in not blown.)
        Assert.True(seal.Contains("_raftWatch = new RaftWatch();") && seal.Contains(".Ashore(MissionTime, toBeach)")
                    && seal.Contains("if (job.TeamAway && !job.Blown)\n                        try { HoldWayOut(false); }"),
                    "the raft's stall and the failed watch's way out");
        // (A Restart from the debrief: the abandoned attempt's flags cleared with the clock.)
        var job = new Insertion { TeamAway = true, Blown = true, TeamLost = true, RaftUnderway = true };
        job.Restart();
        Assert.True(!job.TeamAway && !job.Blown && !job.TeamLost && !job.RaftUnderway, "Restart clears what the battle came to");
        Assert.True(seal.Contains("_raftWatch = null;\n            // ((1.0.1 seal)") && seal.Contains("Plan?.Engagement?.Insertion?.Restart();"),
                    "ResetSeal (each scene load, a Restart from the debrief) clears them");
        string ui = File.ReadAllText(Path.Combine(GameSource, "..", "UI", "Contact", "DeploymentViewModel.cs")).Replace("\r\n", "\n");
        Assert.True(ui.Split(new[] { "if (Battles.DeployLocked(_engagement))\n                return;" }, StringSplitOptions.None).Length == 3
                    && ui.Contains("Battles.DeployLocked(engagement) ? 0 : Battles.DeployZoneNm(mover)"), "the group and its ships not moved, no zone drawn");
    }

    // (probe, Fredu's crash) What other mods left broken after a battle: a log warning a kind, naming its type, file and folder and saying
    // that mod is the cause; one message for all, naming the other mods; the game's or this mod's own not called another mod. Looked at
    // once back from a battle, before the map is built, never throwing.
    public static void BrokenObjectsAfterABattleNameTheMod()
    {
        var smoke = new BrokenKind { Type = "SmokeParticleLOD.EffectIdentity", Assembly = "SmokeParticleLOD.dll", Folder = @"C:\mods\Smoke Particle LOD", Count = 29 };
        Assert.True(BrokenObjects.LogLine(smoke) == @"Another mod left 29 broken SmokeParticleLOD.EffectIdentity components (SmokeParticleLOD.dll, folder C:\mods\Smoke Particle LOD); "
                    + "the game may crash now: that mod is the cause.", BrokenObjects.LogLine(smoke));
        Assert.True(BrokenObjects.Message(new[] { smoke }) == "Another mod (SmokeParticleLOD) left broken objects behind after the battle; the game may crash. Try without that mod.",
                    BrokenObjects.Message(new[] { smoke }));
        var hull = new BrokenKind { Type = "HullDamage.Marker", Assembly = "HullDamage.dll", Count = 1 };
        var game = new BrokenKind { Type = "SeaPower.Foo", Assembly = "Seapower-Scripts.dll", Count = 2, Game = true };
        Assert.True(BrokenObjects.Message(new[] { smoke, game, hull }).StartsWith("Other mods (SmokeParticleLOD, HullDamage) left broken objects"), "two mods named, not the game");
        Assert.True(BrokenObjects.LogLine(hull).Contains("1 broken HullDamage.Marker component (HullDamage.dll, folder not known)"), BrokenObjects.LogLine(hull));
        Assert.True(BrokenObjects.Message(new[] { game }).StartsWith("Broken objects were left behind") && BrokenObjects.LogLine(game).StartsWith("The game left"), "the game's own: not another mod");
        Assert.True(BrokenObjects.Message(new BrokenKind[0]) == null, "none: no message");
        // ((2c, S5) Each kind told once a session: the same leftovers at the next look not again, a new kind told alone.)
        var told = new HashSet<string>();
        Assert.True(BrokenObjects.NotTold(new[] { smoke, game }, told).Count == 2 && BrokenObjects.NotTold(new[] { smoke, game }, told).Count == 0
                    && BrokenObjects.NotTold(new[] { smoke, hull }, told).Single() == hull, "told once a session, a new kind alone");
        string session = Src("Session", "CampaignSession.cs"), watch = Src("Session", "BrokenObjectsWatch.cs");
        Assert.True(watch.Contains("List<BrokenKind> kinds = BrokenObjects.NotTold(Kinds(offset), Told);"), "the watch tells only those not told");
        int at = session.IndexOf("BrokenObjectsWatch.AfterBattle(Sim?.State);", StringComparison.Ordinal);
        Assert.True(at > 0 && at < session.IndexOf("CampaignViewModel.Initialise();", StringComparison.Ordinal) && session.Substring(at - 60, 60).Contains("if (center != null)"),
                    "back from a battle, before the map is built");
        Assert.True(watch.Contains("NativeCorruptionProbe.Scan(") && watch.Contains("catch (Exception e)") && watch.Contains("state.Tell(state.PlayerSideId, text"), "the game's probe, a message, never throwing");

        // ((1.0.1: players crashed on entering a battle too) The same look as the campaign hands over to a battle: the campaign map gone, before the mission
        // loader starts, once (not on a debrief's restart, which doesn't pass there); the same lines, worded "before the battle", never throwing.)
        Assert.True(BrokenObjects.LogLine(smoke, beforeBattle: true) == BrokenObjects.LogLine(smoke), "another mod's line the same");
        Assert.True(BrokenObjects.LogLine(game, beforeBattle: true).StartsWith("The game left 2 broken SeaPower.Foo components (Seapower-Scripts.dll, folder not known) before the battle;"),
                    BrokenObjects.LogLine(game, beforeBattle: true));
        Assert.True(BrokenObjects.Message(new[] { smoke }, beforeBattle: true) == "Another mod (SmokeParticleLOD) left broken objects behind as the battle began; the game may crash. Try without that mod.",
                    BrokenObjects.Message(new[] { smoke }, beforeBattle: true));
        string battle = Src("Battle", "BattleSession.cs");
        int before = battle.IndexOf("BrokenObjectsWatch.BeforeBattle(CampaignSession.Sim?.State);", StringComparison.Ordinal);
        Assert.True(before > battle.IndexOf("CampaignSession.LeaveForBattle()", StringComparison.Ordinal) && before < battle.IndexOf("MissionManager.DoLoad();", StringComparison.Ordinal)
                    && battle.Split(new[] { "BrokenObjectsWatch.BeforeBattle(" }, StringSplitOptions.None).Length == 2, "after leaving the map, before the mission loads, once");
        Assert.True(watch.Contains("Look(state, true);") && watch.Contains("dcm.before-battle") && watch.Split(new[] { "catch (Exception e)" }, StringSplitOptions.None).Length == 3,
                    "its own guard, never throwing");
    }

    // (fishing, Pyrrhic) Boats fishing together: a Loose formation the game puts on its stations at the start, each boat after the first
    // a station of its own abeam of the first (east, west, then further east), the first and a boat alone none; never two on one spot.
    public static void FishingBoatsTogetherStartOnStationsApart()
    {
        Assert.True(MissionWriter.FishingStationEastNm(0) > 0 && MissionWriter.FishingStationEastNm(1) < 0
                    && MissionWriter.FishingStationEastNm(2) > MissionWriter.FishingStationEastNm(0), "east, west, further east");
        CampaignSim sim = AiInBattleTests.Calm();
        TaskForce ours = AiInBattleTests.AtSea(sim, "Escort Flotilla 2", new GeoPoint(34.41, 129.76));
        TaskForce theirs = AiInBattleTests.AtSea(sim, "East Sea Fleet Destroyer Flotilla", new GeoPoint(35.16, 129.76));
        Engagement engagement = AiInBattleTests.Meet(sim, null, ours, theirs);
        BattlePlan plan = sim.Battles.Plan(engagement, AiInBattleTests.Deploy(ours));
        NeutralUnit model = plan.Neutrals.First(n => n.Kind == NeutralKind.Fishing || n.Kind == NeutralKind.Merchant);
        plan.Neutrals.RemoveAll(n => n.Kind == NeutralKind.Fishing || n.Kind == NeutralKind.Merchant);
        GeoPoint at = GeoPoint.Offset(engagement.Point, 90, 5);
        for (int k = 0; k < 4; k++)
            plan.Neutrals.Add(new NeutralUnit { Kind = NeutralKind.Fishing, UnitIni = model.UnitIni, Position = at, HeadingDeg = 234, Telegraph = 1, GroupId = k < 3 ? 9001 : 9002 });
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "fixes101-fishing");
        string path = MissionWriter.Write(plan, "Fishing", folder);
        try
        {
            List<string> lines = File.ReadAllLines(path).ToList();
            Assert.True(lines.Contains("Neutral_NumberOfFormations=1")
                        && lines.Contains("Neutral_Formation1=NeutralVessel1,NeutralVessel2,NeutralVessel3|Local|Fishing boats|Loose|1|OverrideSpawnPositions"),
                        "one Loose formation put on its stations: " + lines.FirstOrDefault(l => l.StartsWith("Neutral_Formation")));
            string Station(int n)
            {
                int start = lines.IndexOf($"[NeutralVessel{n}]");
                Assert.True(start >= 0, $"NeutralVessel{n} written");
                return lines.Skip(start + 1).TakeWhile(l => l.Length > 0).FirstOrDefault(l => l.StartsWith("StationPosition="));
            }
            Assert.True(Station(1) == null && Station(4) == null, "the first and a boat alone: no station");
            Assert.True(Station(2) == "StationPosition=5.51,0,0" && Station(3) == "StationPosition=-5.51,0,0", $"0.2 nm east and west ({Station(2)}, {Station(3)})");
            // (The stations the traffic chose on open water (SeaTraffic.Populate): another where its own was shallow, none where
            // none was open.)
            List<NeutralUnit> boats = plan.Neutrals.Where(n => n.GroupId == 9001).ToList();
            boats[1].StationEastNm = -0.4;
            boats[2].StationEastNm = 0;
            path = MissionWriter.Write(plan, "Fishing", folder);
            lines = File.ReadAllLines(path).ToList();
            Assert.True(Station(2) == "StationPosition=-11.02,0,0" && Station(3) == null, $"as chosen ({Station(2)}, {Station(3)})");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
