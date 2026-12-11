using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.5, package B, rule sheet item 1: met in strength: fighters scramble at first sight, as many as the raid has
// aircraft, from every allied airfield and carrier in reach; one line says who went; if nobody can fly, the line says so and why.) A raid on a
// base his commanders run (Commander.MeetRaidOnBase), next to what stays as it was: a raid on a group at sea, a base he runs himself, the enemy.
internal static class AlliedRaidTests
{
    private static CampaignSim World(bool fog = false)
    {
        CampaignSim sim = fog ? TestWorld.NewSim(d => d.fogOfWar = true) : TestWorld.NewSim();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        return sim;
    }

    private static CommandNode Automate(CampaignSim sim, string baseId)
    {
        CommandTree tree = sim.State.Command;
        CommandNode node = tree.NodeOfBase(baseId);
        tree.Set(node, Automation.Automatic);
        tree.Sync(sim.State);
        return node;
    }

    private static GeoPoint At(CampaignSim sim, string baseId) => sim.State.Position(sim.State.Definition.Base(baseId));

    private static List<AirMissionTask> Intercepts(CampaignSim sim, Flight raid) =>
        sim.State.Command.Memory?.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Intercept && t.TargetId == raid.Id).ToList() ?? new List<AirMissionTask>();

    private static string FromBase(CampaignSim sim, AirMissionTask t) => sim.State.Squadron(t.SquadronId)?.BaseId;

    // The commanders' lines on raids (the scramble or the "no fighters" line), and any left of the old promise.
    private static List<SideMessage> Lines(CampaignSim sim) =>
        sim.State.Messages.Where(m => m.SideId == "blue" && (m.Text.Contains("fighters on an intelligence report") || m.Text.Contains(" fighters at the raid on ")
                                                             || m.Text.Contains("no fighters to meet"))).ToList();

    private static bool OldPromise(CampaignSim sim) => sim.State.Messages.Any(m => m.Text.Contains("its commanders meet it"));

    // A red flight of `count` Su-15s up at `where`, holding; with `on`, a strike at that base of ours (its mission, as a base strike's).
    private static Flight Raid(CampaignSim sim, GeoPoint where, int count, string on = null)
    {
        Squadron regiment = sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment");
        sim.Air.Launch(sim.Air.Prepare(regiment, "wp_su-15", "AirToAir", count, "Raid 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(20));
        Flight raid = sim.State.Flights.First(f => f.SideId == "red" && f.Name == "Raid 1");
        raid.Position = where;
        raid.Route.Clear();
        if (on != null)
            raid.Mission = new GroupMission { Kind = MissionKind.StrikeBase, BaseId = on, Point = At(sim, on) };
        sim.State.Command.Memory?.RaidSeen.Remove(raid.Id);
        sim.State.Command.Memory?.RaidClosing.Remove(raid.Id);
        return raid;
    }

    // One sweep of the commanders' sensors between their rounds, the raid put at `at`.
    private static void Look(CampaignSim sim, Flight raid, GeoPoint at)
    {
        raid.Position = at;
        sim.State.Now = sim.State.Now.AddMinutes(Commander.ReactEveryMinutes);
        SideAiState ai = sim.State.Command.Memory ??= new SideAiState { SideId = "blue" };
        ai.NextPlan = sim.State.Now.AddHours(1);
        ai.NextReact = sim.State.Now;
        sim.AI.UpdateCommand();
    }

    // Only `ready` of a squadron's aircraft ready, the rest in maintenance.
    private static void ReadyOnly(CampaignSim sim, string squadron, int ready)
    {
        foreach (Airframe a in sim.State.Squadrons.First(s => s.Name == squadron).Airframes.Skip(ready))
        {
            a.Status = AirframeStatus.Maintenance;
            a.Until = DateTime.MaxValue;
        }
    }

    // Misawa (4 F-4Es ready) and Chitose (12 F-4EJs) run by their commanders; a raid of 8 on Misawa, 150 nm out.
    private static (CampaignSim Sim, Flight Raid, GeoPoint At) EightOnMisawa(bool fog = false)
    {
        CampaignSim sim = World(fog);
        ReadyOnly(sim, "432nd TFW", 4);
        GeoPoint at = GeoPoint.Offset(At(sim, "misawa"), 90, 150);
        Flight raid = Raid(sim, at, 8, on: "misawa");
        Automate(sim, "misawa");
        Automate(sim, "chitose");
        return (sim, raid, at);
    }

    // A raid of 8 on Misawa is met at the commanders' first sight of it by 8 fighters: Misawa's 4 ready, Chitose's 4 more (nearest first); one
    // line names both fields and the true number; no old promise.
    public static void RaidOfEightMetAtFirstSightFromTwoFields()
    {
        var (sim, raid, at) = EightOnMisawa();
        Look(sim, raid, at);
        List<AirMissionTask> sent = Intercepts(sim, raid);
        Assert.True(sent.Sum(t => t.Count) == 8, $"8 fighters at the raid of 8 at first sight ({string.Join(", ", sent.Select(t => $"{FromBase(sim, t)} {t.Count}"))})");
        Assert.True(sent.Where(t => FromBase(sim, t) == "misawa").Sum(t => t.Count) == 4 && sent.Where(t => FromBase(sim, t) == "chitose").Sum(t => t.Count) == 4,
                    "Misawa's 4 ready, Chitose's 4 more");
        List<SideMessage> lines = Lines(sim);
        Assert.True(lines.Count == 1 && lines[0].Text == "Misawa AB and Chitose AB scramble 8 fighters at the raid on Misawa AB." && lines[0].Level == MessageLevel.Routine,
                    $"one line: {string.Join(" | ", lines.Select(l => l.Text))}");
        Assert.True(!OldPromise(sim) && sim.State.AlertRaidsMet.Contains(raid.Id), "no old promise; the raid met for the alert lines");
    }

    // Fewer go than the raid has: the same line with the true number. Misawa 2 ready, Chitose's F-4EJs grounded too but for 2: 4 at a raid of 8.
    public static void FewerThanTheRaidGivesTheTrueNumber()
    {
        var (sim, raid, at) = EightOnMisawa();
        ReadyOnly(sim, "432nd TFW", 2);
        ReadyOnly(sim, "2nd Air Wing", 2);
        Look(sim, raid, at);
        Assert.True(Intercepts(sim, raid).Sum(t => t.Count) == 4, $"4 of 8 ({Intercepts(sim, raid).Sum(t => t.Count)})");
        Assert.True(Lines(sim).Select(l => l.Text).SequenceEqual(new[] { "Misawa AB and Chitose AB scramble 4 fighters at the raid on Misawa AB." }),
                    string.Join(" | ", Lines(sim).Select(l => l.Text)));
    }

    // Nobody can fly: the "no fighters" line with the true reason, never the old promise: Kadena's F-15s all in maintenance ("none ready"); its
    // missiles gone ("out of air-to-air weapons"); its jet fuel gone ("out of jet fuel"); Andersen with no aircraft and no field run by its
    // commanders in reach ("none in reach").
    public static void NoFightersSaysWhy()
    {
        string Said(Action<CampaignSim> spoil, string baseId = "kadena")
        {
            CampaignSim sim = World();
            spoil(sim);
            GeoPoint at = GeoPoint.Offset(At(sim, baseId), 0, 200);
            Flight raid = Raid(sim, at, 6, on: baseId);
            Automate(sim, baseId);
            Look(sim, raid, at);
            Assert.True(Intercepts(sim, raid).Count == 0 && !sim.State.AlertRaidsMet.Contains(raid.Id) && !OldPromise(sim),
                        $"nothing flies at {baseId}, no promise ({string.Join(", ", Intercepts(sim, raid).Select(t => $"{FromBase(sim, t)} {t.UnitIni} {t.Count}"))}; met {sim.State.AlertRaidsMet.Contains(raid.Id)}; {string.Join(" | ", Lines(sim).Select(l => l.Text))})");
            return string.Join(" | ", Lines(sim).Select(l => l.Text));
        }
        string none = Said(sim => ReadyOnly(sim, "18th TFW", 0));
        Assert.True(none == "Kadena AB: no fighters to meet the raid (none ready).", none);
        string aam = Said(sim => sim.State.StockOf("kadena").Ammo.Clear());
        Assert.True(aam == "Kadena AB: no fighters to meet the raid (out of air-to-air weapons).", aam);
        string fuel = Said(sim => sim.State.StockOf("kadena").JetFuelT = 0);
        Assert.True(fuel == "Kadena AB: no fighters to meet the raid (out of jet fuel).", fuel);
        // ((The test catalog gives every type an air-to-air loadout, the B-52s too: they are sent to Clark, Andersen left with no aircraft.)
        string far = Said(sim => sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing").BaseId = "clark", "andersen");
        Assert.True(far == "Andersen AFB: no fighters to meet the raid (none in reach).", far);
        // (The other causes: its runway out, its field closed by the weather, every F-15 already up on a flight.)
        string runway = Said(sim => sim.State.RunwayDamagedUntil["kadena"] = sim.State.Now.AddDays(1));
        Assert.True(runway == "Kadena AB: no fighters to meet the raid (runway out).", runway);
        string weather = Said(sim => sim.State.WeatherClosesField = id => id == "kadena");
        Assert.True(weather == "Kadena AB: no fighters to meet the raid (field closed by the weather).", weather);
        string up = Said(sim =>
        {
            sim.Air.Launch(sim.Air.Prepare(sim.State.Squadrons.First(s => s.Name == "18th TFW"), "usaf_f-15c", "AirToAir", 12, "Own 1", launchWhenReady: true, out _));
            sim.Advance(sim.State.Now.AddMinutes(20));
        });
        Assert.True(up == "Kadena AB: no fighters to meet the raid (all already in the air).", up);
    }

    // ("No fighters" said once; fighters ready later (and a save between): the scramble line once, then nothing
    // more. At most two lines a raid.)
    public static void NoFightersThenAScrambleIsTold()
    {
        CampaignSim sim = World();
        ReadyOnly(sim, "18th TFW", 0);
        GeoPoint at = GeoPoint.Offset(At(sim, "kadena"), 0, 200);
        Flight raid = Raid(sim, at, 4, on: "kadena");
        Automate(sim, "kadena");
        Look(sim, raid, at);
        Look(sim, raid, GeoPoint.Offset(At(sim, "kadena"), 0, 190));
        Assert.True(Lines(sim).Select(l => l.Text).SequenceEqual(new[] { "Kadena AB: no fighters to meet the raid (none ready)." }), string.Join(" | ", Lines(sim).Select(l => l.Text)));
        CampaignSim again = Reloaded(sim);
        Assert.True(again.State.Command.Memory.RaidsUnmetTold.Contains(raid.Id) && !again.State.Command.Memory.RaidsTold.Contains(raid.Id), "the mark read back");
        foreach (Airframe a in again.State.Squadrons.First(s => s.Name == "18th TFW").Airframes)
        {
            a.Status = AirframeStatus.Ready;
            a.Until = default;
        }
        Flight back = again.State.Flights.First(f => f.Id == raid.Id);
        for (int i = 0; i < 3; i++)
            Look(again, back, GeoPoint.Offset(At(again, "kadena"), 0, 180 - 10 * i));
        Assert.True(Lines(again).Select(l => l.Text).SequenceEqual(new[] { "Kadena AB: no fighters to meet the raid (none ready).", "Kadena AB scrambles 4 fighters at the raid on Kadena AB." }),
                    string.Join(" | ", Lines(again).Select(l => l.Text)));
    }

    private static CampaignSim Reloaded(CampaignSim sim)
    {
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "B1", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"read ({refused})");
        var again = new CampaignSim(loaded, TestWorld.Nav, sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        again.State.Command.Sync(again.State);
        return again;
    }

    // (Theatre Commander, a raid on an Automatic base: the raid notice (an Alert with its stop, as ever) gives no
    // "Send fighters" once its commanders met it; with nobody able to fly, it still does.)
    public static void TheRaidNoticeDropsSendFightersOnceMet()
    {
        var (sim, raid, at) = EightOnMisawa();
        Look(sim, raid, at);
        sim.Strikes.WarnRaids();
        SideMessage notice = sim.State.Messages.Last(m => m.SideId == "blue" && m.Text.StartsWith("Raid inbound"));
        Assert.True(notice.Level == MessageLevel.Alert && notice.Stop == FastForwardStop.RaidInbound && notice.Raid && !notice.Text.Contains("Send fighters")
                    && notice.Text.Contains("SAM site"), notice.Text);
        // ((B2 step 0) With SAM sites at Misawa (the US list's Nike Hercules, stored again): "Its N SAM sites fire over it (...).", no longer
        // "Over it its N SAM sites fire (...)." (The unidentified form, "Its N SAM sites fire over it.", is built the same way without the bracket.)
        CampaignSim sams = TestWorld.NewSim(d => d.ground.airDefence["US"] = new List<string> { "usa_sam_site_nike_hercules" });
        sams.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sams.AI.Memory("red").NextPlan = sams.AI.Memory("red").NextReact = DateTime.MaxValue;
        BaseDefenceTests.Reseed(sams, "misawa");
        ReadyOnly(sams, "432nd TFW", 4);
        GeoPoint from = GeoPoint.Offset(At(sams, "misawa"), 90, 150);
        Flight inbound = Raid(sams, from, 4, on: "misawa");
        Automate(sams, "misawa");
        Look(sams, inbound, from);
        sams.Strikes.WarnRaids();
        SideMessage warned = sams.State.Messages.LastOrDefault(m => m.SideId == "blue" && m.Text.StartsWith("Raid inbound"));
        Assert.True(warned != null && sams.State.AlertRaidsMet.Contains(inbound.Id) && !warned.Text.Contains("Over it")
                    && System.Text.RegularExpressions.Regex.IsMatch(warned.Text, @"\. Its \d+ SAM sites? fires? over it \(.+\)\.$"), warned?.Text ?? "(no notice)");
        int line = sim.State.Messages.FindIndex(m => m.Text.StartsWith("Misawa AB and Chitose AB scramble 8 fighters"));
        Assert.True(line >= 0 && line < sim.State.Messages.IndexOf(notice), "(the scramble line first, as in a step: AI.Update before WarnRaids)");

        CampaignSim dry = World();
        ReadyOnly(dry, "432nd TFW", 0);
        GeoPoint off = GeoPoint.Offset(At(dry, "misawa"), 90, 150);
        Flight unmet = Raid(dry, off, 8, on: "misawa");
        Automate(dry, "misawa");
        Look(dry, unmet, off);
        dry.Strikes.WarnRaids();
        SideMessage alert = dry.State.Messages.Last(m => m.SideId == "blue" && m.Text.StartsWith("Raid inbound"));
        Assert.True(alert.Level == MessageLevel.Alert && alert.Stop == FastForwardStop.RaidInbound && alert.Text.Contains("Send fighters to meet them")
                    && Lines(dry).Count == 1 && Lines(dry)[0].Text == "Misawa AB: no fighters to meet the raid (none ready).", $"{alert.Text} / {string.Join(" | ", Lines(dry).Select(l => l.Text))}");
    }

    // (A carrier as a source: Misawa's fighters all down, Kitty Hawk at sea near it on Automatic: her fighters go
    // off her deck, the line naming her by her hull.)
    public static void ACarrierScramblesAtARaidOnABase()
    {
        var catalog = new CarrierAirTests.DeckCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog), TestWorld.Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        ReadyOnly(sim, "432nd TFW", 0);
        GeoPoint at = GeoPoint.Offset(At(sim, "misawa"), 90, 150);
        Flight raid = Raid(sim, at, 4, on: "misawa");
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        sim.Orders.Sortie(group);
        group.Position = GeoPoint.Offset(At(sim, "misawa"), 90, 100);
        group.Route.Clear();
        group.LeavingPortUntil = default;
        Hull hawk = group.Ships.First(s => s.UnitIni == "usn_cv_kitty_hawk");
        CommandTree tree = sim.State.Command;
        tree.Set(tree.NodeOf(group.Id), Automation.Automatic);
        Automate(sim, "misawa");
        Look(sim, raid, at);
        List<AirMissionTask> sent = Intercepts(sim, raid);
        Assert.True(sent.Count == 1 && sent[0].CarrierHullId == hawk.Id && sent[0].Count == 4, $"4 off her deck ({string.Join(", ", sent.Select(t => $"{t.CarrierHullId} {t.UnitIni} {t.Count}"))})");
        Assert.True(Lines(sim).Select(l => l.Text).SequenceEqual(new[] { $"{hawk.Name} scrambles 4 fighters at the raid on Misawa AB." }), string.Join(" | ", Lines(sim).Select(l => l.Text)));
    }

    // (Misawa's post vacant (no source): a raid on it is met by Chitose under the same rule, the line naming
    // Misawa as the base attacked.)
    public static void AVacantBaseIsDefendedByItsNeighbours()
    {
        var (sim, raid, at) = EightOnMisawa();
        CommandNode misawa = sim.State.Command.NodeOfBase("misawa");
        Assert.True(Commanders.Relieve(sim.State, misawa) == null && Commanders.Vacant(sim.State, misawa), "(Misawa vacant)");
        Look(sim, raid, at);
        List<AirMissionTask> sent = Intercepts(sim, raid);
        Assert.True(sent.All(t => FromBase(sim, t) == "chitose") && sent.Sum(t => t.Count) == 8, $"8 from Chitose ({string.Join(", ", sent.Select(t => $"{FromBase(sim, t)} {t.Count}"))})");
        Assert.True(Lines(sim).Select(l => l.Text).SequenceEqual(new[] { "Chitose AB scrambles 8 fighters at the raid on Misawa AB." }), string.Join(" | ", Lines(sim).Select(l => l.Text)));
    }

    // One line a raid over several sweeps, whether fighters went or not.
    public static void OneLineARaidOverSweeps()
    {
        var (sim, raid, at) = EightOnMisawa();
        for (int i = 0; i < 4; i++)
            Look(sim, raid, GeoPoint.Offset(At(sim, "misawa"), 90, 150 - 20 * i));
        Assert.True(Lines(sim).Count == 1 && Intercepts(sim, raid).Sum(t => t.Count) == 8, $"one line, 8 fighters ({Lines(sim).Count}, {Intercepts(sim, raid).Sum(t => t.Count)})");

        CampaignSim dry = World();
        ReadyOnly(dry, "18th TFW", 0);
        GeoPoint off = GeoPoint.Offset(At(dry, "kadena"), 0, 200);
        Flight unmet = Raid(dry, off, 6, on: "kadena");
        Automate(dry, "kadena");
        for (int i = 0; i < 4; i++)
            Look(dry, unmet, GeoPoint.Offset(At(dry, "kadena"), 0, 200 - 20 * i));
        Assert.True(Lines(dry).Count == 1 && !OldPromise(dry), $"one 'no fighters' line ({Lines(dry).Count})");
    }

    // A raid his side holds no contact on: the line gives no number, and points at the base, not at the raid.
    public static void AnUnseenRaidIsAnIntelligenceReport()
    {
        var (sim, raid, at) = EightOnMisawa(fog: true);
        sim.State.IntelOf("blue").Contacts.Clear();
        Look(sim, raid, at);
        Assert.True(Intercepts(sim, raid).Sum(t => t.Count) == 8, $"met in strength all the same ({Intercepts(sim, raid).Sum(t => t.Count)})");
        List<SideMessage> lines = Lines(sim);
        Assert.True(lines.Count == 1 && lines[0].Text == "Misawa AB and Chitose AB scramble fighters on an intelligence report of a raid on Misawa AB.",
                    string.Join(" | ", lines.Select(l => l.Text)));
        Assert.True(lines[0].Where is GeoPoint p && GeoPoint.DistanceNm(p, At(sim, "misawa")) < 1, "pointing at the base");
        Assert.True(!sim.State.IntelOf("blue").Contacts.ContainsKey(raid.Id), "his side's contacts untouched");
    }

    // A raid closing on a group of ours at sea, far from any base: as before, nothing on a single sighting, then at most MaxInterceptors (4) at
    // a raid of 8, and no line.
    public static void ARaidOnAGroupAtSeaKeepsTheOldRule()
    {
        CampaignSim sim = World();
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(group);
        group.Position = GeoPoint.Offset(At(sim, "kadena"), 0, 300);
        group.Route.Clear();
        group.LeavingPortUntil = default;
        Flight raid = Raid(sim, GeoPoint.Offset(group.Position, 90, 200), 8);
        Automate(sim, "kadena");
        Look(sim, raid, GeoPoint.Offset(group.Position, 90, 200));
        Assert.True(Intercepts(sim, raid).Count == 0, "not on a single sighting");
        Look(sim, raid, GeoPoint.Offset(group.Position, 90, 170));
        List<AirMissionTask> sent = Intercepts(sim, raid);
        Assert.True(sent.Count == 1 && sent[0].Count == Commander.MaxInterceptors && FromBase(sim, sent[0]) == "kadena", $"4 from Kadena ({string.Join(", ", sent.Select(t => t.Count))})");
        Assert.True(Lines(sim).Count == 0, "no line for a raid on a group");
    }

    // A base he runs himself (Misawa on direct control) is never flown by the rule: a raid on it is not met at first sight, nothing of Misawa's
    // flies, no line; Chitose's commander meets it as before (closing, two sweeps, at most 4).
    public static void HisOwnBaseIsUntouched()
    {
        CampaignSim sim = World();
        GeoPoint at = GeoPoint.Offset(At(sim, "misawa"), 90, 100);
        Flight raid = Raid(sim, at, 8, on: "misawa");
        Automate(sim, "chitose");
        Assert.True(!sim.State.Command.Automatic(sim.State.Command.NodeOfBase("misawa")), "(Misawa his own)");
        Look(sim, raid, at);
        Assert.True(Intercepts(sim, raid).Count == 0 && Lines(sim).Count == 0, "not met at first sight, no line");
        Look(sim, raid, GeoPoint.Offset(At(sim, "misawa"), 90, 80));
        List<AirMissionTask> sent = Intercepts(sim, raid);
        Assert.True(sent.All(t => FromBase(sim, t) == "chitose") && sent.Sum(t => t.Count) <= Commander.MaxInterceptors && Lines(sim).Count == 0,
                    $"Chitose's as before, nothing of Misawa's ({string.Join(", ", sent.Select(t => $"{FromBase(sim, t)} {t.Count}"))})");
    }

    // The enemy's interceptions are as they were: a blue strike of 8 F-15s at Knevichi, its Su-15s moved there: nothing on a single sighting,
    // then MaxInterceptors (4) of them, never 8.
    public static void TheEnemyMeetsRaidsAsBefore()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment").BaseId = "knevichi";
        sim.Air.Launch(sim.Air.Prepare(sim.State.Squadrons.First(s => s.Name == "18th TFW"), "usaf_f-15c", "AirToAir", 8, "Eagle 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(20));
        Flight eagles = sim.State.Flights.First(f => f.SideId == "blue" && f.Name == "Eagle 1");
        eagles.Route.Clear();
        eagles.Mission = new GroupMission { Kind = MissionKind.StrikeBase, BaseId = "knevichi", Point = At(sim, "knevichi") };
        SideAiState red = sim.AI.Memory("red");
        red.RaidSeen.Remove(eagles.Id);
        red.RaidClosing.Remove(eagles.Id);
        void LookRed(double nm)
        {
            eagles.Position = GeoPoint.Offset(At(sim, "knevichi"), 180, nm);
            sim.State.Now = sim.State.Now.AddMinutes(Commander.ReactEveryMinutes);
            red.NextPlan = sim.State.Now.AddHours(1);
            red.NextReact = sim.State.Now;
            sim.AI.Update();
        }
        LookRed(200);
        Assert.True(!red.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Intercept && t.TargetId == eagles.Id), "not on a single sighting");
        LookRed(170);
        List<AirMissionTask> sent = red.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Intercept && t.TargetId == eagles.Id).ToList();
        Assert.True(sent.Count == 1 && sent[0].Count == Commander.MaxInterceptors, $"4 Su-15s at the strike of 8 ({string.Join(", ", sent.Select(t => t.Count))})");
        Assert.True(red.RaidsTold.Count == 0, "the enemy tells nobody");
    }

    // A save between the scramble and the meeting: the interceptions and the line's mark read back; the next sweep sends no more and says
    // nothing again.
    public static void SaveBetweenTheScrambleAndTheMeeting()
    {
        var (sim, raid, at) = EightOnMisawa();
        Look(sim, raid, at);
        Assert.True(Intercepts(sim, raid).Sum(t => t.Count) == 8 && Lines(sim).Count == 1, "(scrambled, told)");
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "B1", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"read ({refused})");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
        var again = new CampaignSim(loaded, TestWorld.Nav, sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        again.State.Command.Sync(again.State);
        Flight back = again.State.Flights.First(f => f.Id == raid.Id);
        Assert.True(again.State.Command.Memory.RaidsTold.Contains(raid.Id) && again.State.AlertRaidsMet.Contains(raid.Id), "the marks read back");
        Look(again, back, GeoPoint.Offset(At(again, "misawa"), 90, 130));
        Assert.True(Intercepts(again, back).Sum(t => t.Count) == 8 && Lines(again).Count == 1, $"no more sent, nothing said again ({Intercepts(again, back).Sum(t => t.Count)}, {Lines(again).Count})");
    }
}
