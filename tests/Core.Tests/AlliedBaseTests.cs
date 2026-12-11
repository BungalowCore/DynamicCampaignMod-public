using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.5, package B, rule sheet item 4: strike what closes on the base. Before, a base on Hold or Defend never struck
// an enemy group beyond 300 nm, even one sailing straight at it. Now it strikes a group that is closing on it from as far as its aircraft
// reach; what counts as coming at it: its planned route passes within 300 nm of the base)
// AI/BaseCommand.ComingAtField, each test with the rule switched off beside it (Commander.ComingStrikes) where the old rule answers
// differently. And rule sheet item 6, a base running dry is told (below).
internal static class AlliedBaseTests
{
    // The B-52s' anti-ship loadout (BaseCommandTests'): 2 "asm" each.
    private static LoadoutSpec[] AntiShip(string unitIni) => unitIni.Contains("b-52")
        ? new[] { new LoadoutSpec { Name = "AntiShip", ReadyUpMinutes = 30, CoolDownMinutes = 180, RangeFactor = 1, Weapons = { ["asm"] = 2 }, FuelKg = 20000 } }
        : new LoadoutSpec[0];

    // The tests' world, red asleep and nothing of red's at sea; the B-52s armed for ships at Andersen, their range 6,000 nm (2,000 nm out).
    private static CampaignSim World(bool fog = false)
    {
        var catalog = new FixedCatalog
        {
            EditAircraft = s =>
            {
                if (s.IniName.Contains("b-52"))
                    s.CruiseRangeNm = 6000;
            },
        };
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = fog, catalog);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        sim.Weather.Sample = (p, utc) => default;
        Logistics.AddAircraftStores(sim.State.StockOf("andersen"), sim.Catalog, sim.Catalog.Aircraft("usaf_b-52g"), 6);
        sim.State.Command.Sync(sim.State);
        return sim;
    }

    private static void Run(Action test)
    {
        FixedCatalog.ExtraLoadouts = AntiShip;
        Commander.ComingStrikes = true;
        try
        {
            test();
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
            Commander.ComingStrikes = true;
        }
    }

    private static GeoPoint At(CampaignSim sim, string baseId) => sim.State.Position(sim.State.Definition.Base(baseId));

    private static string Andersen(CampaignSim sim) => sim.State.Definition.Base("andersen").name;

    private static CommandNode Base(CampaignSim sim, string baseId, Stance stance)
    {
        CommandTree tree = sim.State.Command;
        CommandNode node = tree.NodeOfBase(baseId);
        tree.Set(node, Automation.Automatic);
        node.Steering.Stance = stance;
        tree.Sync(sim.State);
        return node;
    }

    private static void Put(CampaignSim sim, TaskForce t, GeoPoint at)
    {
        if (!t.AtSea)
            sim.Orders.Sortie(t);
        t.Position = at;
        t.Route.Clear();
        t.LeavingPortUntil = default;
    }

    // Frunze Group `nm` north of Andersen (open ocean, far beyond Hold's 300 nm).
    private static GeoPoint North(CampaignSim sim, double nm, double bearing = 0) => GeoPoint.Offset(At(sim, "andersen"), bearing, nm);

    private static List<AirMissionTask> Air(CampaignSim sim, AirMission mission) =>
        sim.State.Command.Memory?.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == mission).ToList() ?? new List<AirMissionTask>();

    private static string Tasks(CampaignSim sim) =>
        string.Join(", ", sim.State.Command.Memory?.Tasks.Select(t => t.Describe(sim.State)) ?? Enumerable.Empty<string>());

    // Its strike flown and its aircraft home and ready, `hours` on (no step taken).
    private static void BackAndReady(CampaignSim sim, double hours)
    {
        foreach (PendingFlight p in sim.State.PendingFlights.ToList())
            sim.Air.Cancel(p);
        sim.State.Command.Memory.Tasks.RemoveAll(t => t is AirMissionTask);
        foreach (Airframe a in sim.State.Squadrons.Where(s => s.SideId == "blue").SelectMany(s => s.Airframes))
        {
            a.Status = AirframeStatus.Ready;
            a.Until = default;
        }
        sim.State.Now = sim.State.Now.AddHours(hours);
    }

    // `group` put at `at` with a planned route through `route` (its waypoints; none: holding).
    private static void Routed(CampaignSim sim, TaskForce group, GeoPoint at, params GeoPoint[] route)
    {
        Put(sim, group, at);
        foreach (GeoPoint p in route)
            group.Route.Add(new RoutePoint { Point = p, IsWaypoint = true });
    }

    // A route from 500 nm north of Andersen passing 100 nm east of it on its way 500 nm south.
    private static GeoPoint[] PassingAt100(CampaignSim sim) => new[] { GeoPoint.Offset(At(sim, "andersen"), 90, 100), GeoPoint.Offset(At(sim, "andersen"), 180, 500) };

    // --- Rule 1: strike what comes at the base ------------------------------------------------------------------

    // Andersen on Hold, Frunze 500 nm north, its route passing 100 nm from Andersen, in the B-52s' reach: struck at the first look, said in
    // the existing strike line, its Doing saying why. The rule off: none (beyond 300 nm, Hold).
    public static void HoldStrikesAGroupWhoseRoutePassesTheField() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.ComingStrikes = rule;
            CampaignSim sim = World();
            CommandNode node = Base(sim, "andersen", Stance.Hold);
            TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
            Routed(sim, frunze, North(sim, 500), PassingAt100(sim));
            int from = sim.State.Messages.Count;
            sim.AI.CommandNow();
            List<AirMissionTask> strikes = Air(sim, AirMission.Strike).Where(t => t.TargetId == frunze.Id).ToList();
            Assert.True(rule ? strikes.Count == 1 && sim.State.Squadron(strikes[0].SquadronId).BaseId == "andersen" && strikes[0].Count >= Commander.StrikeLeast : strikes.Count == 0,
                        $"rule {(rule ? "on: struck at 500 nm" : "off: nothing beyond 300 nm")} ({Tasks(sim)})");
            if (!rule)
                continue;
            List<string> lines = sim.State.Messages.Skip(from).Select(m => m.Text).Where(t => t.Contains("air strike on")).ToList();
            Assert.True(lines.Count == 1 && lines[0].StartsWith(Andersen(sim) + " (") && lines[0].EndsWith("): air strike on Frunze Group."), $"the existing line: {string.Join(" | ", lines)}");
            Assert.True(node.Doing == $"strike on Frunze Group: coming at {Andersen(sim)}", $"its Doing: {node.Doing}");
        }
    });

    // Andersen on Defend, each case in its own world, Frunze 500 nm north: its route passing 100 nm from Andersen: struck; its route passing
    // 250 nm east of it on its way elsewhere (south-east, 700 nm): struck; its route staying 480 nm or more clear (an arc 520 nm out): not;
    // holding there (no route): not; as a convoy on the passing route: not; red's submarines on it: not. The rule off: Defend strikes none.
    public static void DefendStrikesOnlyWhatComesAtIt() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.ComingStrikes = rule;
            foreach (string kind in new[] { "route 100 nm", "on its way elsewhere", "route clear", "holding", "convoy", "submarines" })
            {
                CampaignSim sim = World();
                Base(sim, "andersen", Stance.Defend);
                TaskForce group = sim.State.TaskForces.First(t => t.Name == (kind == "submarines" ? "Sovgavan Submarine Brigade" : "Frunze Group"));
                if (kind == "convoy")
                    group.Convoy = new Convoy { FromBaseId = "sokol", ToBaseId = "sokol", Ships = group.Ships.Count };
                GeoPoint a = At(sim, "andersen");
                switch (kind)
                {
                    case "on its way elsewhere":
                        Routed(sim, group, North(sim, 500), GeoPoint.Offset(a, 90, 250), GeoPoint.Offset(a, 150, 700));
                        break;
                    case "route clear":
                        Routed(sim, group, North(sim, 520), GeoPoint.Offset(a, 45, 520), GeoPoint.Offset(a, 90, 520));
                        break;
                    case "holding":
                        Routed(sim, group, North(sim, 500));
                        break;
                    default:
                        Routed(sim, group, North(sim, 500), PassingAt100(sim));
                        break;
                }
                sim.AI.CommandNow();
                bool struck = Air(sim, AirMission.Strike).Any(t => t.TargetId == group.Id), spotted = Air(sim, AirMission.Spot).Any(t => t.TargetId == group.Id);
                bool expected = rule && (kind == "route 100 nm" || kind == "on its way elsewhere");
                Assert.True(struck == expected && !spotted, $"rule {(rule ? "on" : "off")}, {kind}: {(expected ? "struck" : "nothing")} ({Tasks(sim)})");
            }
        }
    });

    // The same on Hold: a group holding 500 nm out (no route), or with its route staying 480 nm clear: not struck (as before).
    public static void HoldLeavesAGroupThatIsNotComing() => Run(() =>
    {
        foreach (bool holding in new[] { true, false })
        {
            CampaignSim sim = World();
            Base(sim, "andersen", Stance.Hold);
            TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
            GeoPoint a = At(sim, "andersen");
            if (holding)
                Routed(sim, frunze, North(sim, 500));
            else
                Routed(sim, frunze, North(sim, 520), GeoPoint.Offset(a, 45, 520), GeoPoint.Offset(a, 90, 520));
            sim.AI.CommandNow();
            Assert.True(!Air(sim, AirMission.Strike).Any() && !Air(sim, AirMission.Spot).Any(), $"{(holding ? "holding" : "route clear")}: nothing ({Tasks(sim)})");
        }
    });

    // The 24 h wait per target stays: struck at 500 nm; 7 h on, ready again and still coming (480 nm): not again; 25 h after the strike
    // (460 nm): again.
    public static void TheDaysWaitStays() => Run(() =>
    {
        CampaignSim sim = World();
        Base(sim, "andersen", Stance.Hold);
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        Routed(sim, frunze, North(sim, 500), PassingAt100(sim));
        sim.AI.CommandNow();
        Assert.True(Air(sim, AirMission.Strike).Count(t => t.TargetId == frunze.Id) == 1, $"(struck: {Tasks(sim)})");
        BackAndReady(sim, 7);
        Routed(sim, frunze, North(sim, 480), PassingAt100(sim));
        sim.AI.CommandNow();
        Assert.True(Air(sim, AirMission.Strike).Count == 0, $"7 h on: not again ({Tasks(sim)})");
        BackAndReady(sim, 18);
        Routed(sim, frunze, North(sim, 460), PassingAt100(sim));
        sim.AI.CommandNow();
        Assert.True(Air(sim, AirMission.Strike).Count(t => t.TargetId == frunze.Id) == 1, $"25 h on: again ({Tasks(sim)})");
    });

    // Under the fog, Frunze coming and not held by his side: no raid before a spotter holds it (a spotter goes first), and no text names it;
    // once a spotter of ours holds it (no contact of his side), the raid flies: "air strike on an enemy group." and the Doing "strike on an
    // enemy group: coming at Andersen AFB". The rule off: neither spotter nor raid.
    public static void AnUnheldGroupIsSpottedFirstAndNamedNowhere() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.ComingStrikes = rule;
            // (Atsugi's P-3Cs moved to Andersen with a reconnaissance loadout: a spotter there.)
            FixedCatalog.ExtraLoadouts = u => u.Contains("p-3")
                ? new[] { new LoadoutSpec { Name = "Recon", ReadyUpMinutes = 30, CoolDownMinutes = 120, RangeFactor = 1, FuelKg = 10000 } }
                : AntiShip(u);
            CampaignSim sim = World(fog: true);
            CommandTree tree = sim.State.Command;
            foreach (Squadron s in sim.State.Squadrons.Where(s => s.BaseId == "atsugi"))
                s.BaseId = "andersen";
            CommandNode node = Base(sim, "andersen", Stance.Hold);
            TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
            int from = sim.State.Messages.Count;
            Routed(sim, frunze, North(sim, 360), PassingAt100(sim));
            sim.State.IntelOf("blue").Contacts.Clear();
            sim.State.IntelOf("blue").Spotted.Remove(frunze.Id);
            sim.AI.CommandNow();
            Assert.True(Air(sim, AirMission.Strike).Count == 0, $"rule {(rule ? "on" : "off")}: no raid at a group nobody holds ({Tasks(sim)})");
            int spotters = Air(sim, AirMission.Spot).Count(t => t.TargetId == frunze.Id);
            Console.WriteLine($"    UNHELD rule {(rule ? "on" : "off")}: spotters at Frunze {spotters}; Andersen's Doing \"{node.Doing}\"; {Tasks(sim)}");
            Assert.True(spotters == (rule ? 1 : 0), $"rule {(rule ? "on: a spotter first" : "off: no spotter either")} ({spotters})");
            sim.State.Command.Memory.Tasks.RemoveAll(t => t is AirMissionTask { Mission: AirMission.Spot });
            sim.State.Now = sim.State.Now.AddMinutes(30);
            Routed(sim, frunze, North(sim, 340), PassingAt100(sim));
            sim.State.IntelOf("blue").Contacts.Clear();
            sim.State.IntelOf("blue").Spotted[frunze.Id] = sim.State.Now;
            sim.AI.CommandNow();
            Assert.True(!sim.State.IntelOf("blue").Contacts.ContainsKey(frunze.Id), "(still not held by his side)");
            Assert.True(Air(sim, AirMission.Strike).Count(t => t.TargetId == frunze.Id) == (rule ? 1 : 0), $"rule {(rule ? "on: held by a spotter, struck" : "off: none")} ({Tasks(sim)})");
            var names = new List<string> { frunze.Name };
            names.AddRange(frunze.Ships.Select(s => s.Name).Where(n => !string.IsNullOrEmpty(n)));
            List<string> texts = sim.State.Messages.Skip(from).Where(m => m.SideId == "blue").Select(m => m.Text).Concat(tree.Nodes.Select(n => n.Doing ?? "")).ToList();
            List<string> leaks = texts.Where(t => names.Any(n => t.Contains(n))).ToList();
            Assert.True(leaks.Count == 0, $"named nowhere ({string.Join(" | ", leaks)})");
            if (rule)
            {
                Assert.True(sim.State.Messages.Skip(from).Count(m => m.Text == $"{Andersen(sim)} ({Commanders.TitleOr(sim.State, node)}): air strike on an enemy group.") == 1,
                            $"the line: {string.Join(" | ", sim.State.Messages.Skip(from).Select(m => m.Text).Where(t => t.Contains("strike")))}");
                Assert.True(node.Doing == $"strike on an enemy group: coming at {Andersen(sim)}", $"its Doing: {node.Doing}");
            }
        }
    });

    // A base he runs himself (Andersen on direct control): nothing of it flies at a group coming at it.
    public static void HisOwnBaseIsUntouchedByTheStrikes() => Run(() =>
    {
        CampaignSim sim = World();
        CommandNode node = sim.State.Command.NodeOfBase("andersen");
        Assert.True(!sim.State.Command.Automatic(node), "(Andersen his own)");
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        Routed(sim, frunze, North(sim, 500), PassingAt100(sim));
        sim.AI.CommandNow();
        Assert.True(Air(sim, AirMission.Strike).Count == 0 && sim.State.PendingFlights.Count == 0, $"nothing of Andersen's ({Tasks(sim)})");
    });

    // Nothing of rule 1 is saved: a group coming at Andersen, the game saved and loaded before its look: struck after the load (its route
    // read back with the group).
    public static void AComingGroupIsStruckAfterALoad() => Run(() =>
    {
        CampaignSim sim = World();
        Base(sim, "andersen", Stance.Hold);
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        Routed(sim, frunze, North(sim, 500), PassingAt100(sim));
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "B4", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null && CampaignSave.Write(loaded, header) == saved, $"read and saved again the same ({refused})");
        var again = new CampaignSim(loaded, TestWorld.Nav, sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        again.State.Command.Sync(again.State);
        TaskForce there = again.State.TaskForces.First(t => t.Id == frunze.Id);
        Assert.True(there.Route.Count == 2, $"(its route read back: {there.Route.Count})");
        again.AI.CommandNow();
        Assert.True(Air(again, AirMission.Strike).Count(t => t.TargetId == frunze.Id) == 1, $"struck after the load ({Tasks(again)})");
    });

    // The enemy's side apart: red awake, one of blue's groups sailing at Vladivostok for three hours; red's air tasks and its side's lines the
    // same with the rule on and off (the rule lives in the player's base commanders' round only: BaseCommand.CommandAir).
    public static void TheEnemysStrikesAreUnchanged() => Run(() =>
    {
        var seen = new List<string>();
        foreach (bool rule in new[] { true, false })
        {
            Commander.ComingStrikes = rule;
            CampaignSim sim = TestWorld.NewSim();
            sim.Weather.Sample = (p, utc) => default;
            TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
            Put(sim, desron, GeoPoint.Offset(At(sim, "vladivostok"), 150, 500));
            var log = new List<string>();
            for (int i = 0; i < 6; i++)
            {
                Put(sim, desron, GeoPoint.Offset(At(sim, "vladivostok"), 150, 500 - 40 * i));
                sim.State.PendingEngagement = null;
                sim.Advance(sim.State.Now.AddMinutes(30));
                log.Add(string.Join(";", sim.AI.Memory("red").Tasks.OfType<AirMissionTask>().Select(t => $"{t.Mission}:{t.TargetId}:{t.SquadronId}:{t.Count}")));
            }
            log.AddRange(sim.State.Messages.Where(m => m.SideId == "red").Select(m => m.Text));
            seen.Add(string.Join("\n", log));
        }
        Assert.True(seen[0] == seen[1], $"red the same with the rule on and off:\n{seen[0]}\n---\n{seen[1]}");
    });

    // --- Rule 2: a base running dry is told (rule sheet item 6) ---------------------------------------------------

    private static void RunDry(Action test)
    {
        FixedCatalog.ExtraLoadouts = AntiShip;
        Commander.AlliedRunningDry = true;
        try
        {
            test();
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
            Commander.AlliedRunningDry = true;
        }
    }

    // A weapon class's key in a base's stock (BaseCommandTests.AamFloor's way).
    private static string ClassOf(CampaignSim sim, string weapon) => SupplyClasses.ByClass(sim.Catalog, new Dictionary<string, int> { [weapon] = 1 }).Keys.Single();

    private static List<SideMessage> Said(CampaignSim sim, int from, string what) =>
        sim.State.Messages.Skip(from).Where(m => m.SideId == "blue" && m.Text.Contains(what)).ToList();

    // Kadena outside his post (his post Andersen, Career's way: a node of his), its F-15s and the B-52s moved there: its air-to-air missiles
    // gone, "Kadena AB (<its commander>): out of air-to-air weapons: it can't fly those missions until restocked." said to him once, a routine
    // line, no stop, opening Kadena; then its anti-ship missiles gone: its own line once. The rule off: neither (its Doing only, as before).
    public static void ABaseOutsideHisPostRunningDryIsToldOnceEachCause() => RunDry(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.AlliedRunningDry = rule;
            CampaignSim sim = World();
            CommandTree tree = sim.State.Command;
            sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing").BaseId = "kadena";
            Logistics.AddAircraftStores(sim.State.StockOf("kadena"), sim.Catalog, sim.Catalog.Aircraft("usaf_b-52g"), 6);
            tree.PlayerNodeId = tree.NodeOfBase("andersen").Id;
            tree.Sync(sim.State);
            CommandNode node = tree.NodeOfBase("kadena");
            Assert.True(tree.HasPost && !tree.Inside(node) && tree.Automatic(node) && tree.HandlerOf(node) != null, "(Kadena outside his post, its commander's)");
            string head = $"{sim.State.Definition.Base("kadena").name} ({Commanders.TitleOr(sim.State, node)}): ";
            int from = sim.State.Messages.Count;
            BaseStock stock = sim.State.StockOf("kadena");
            stock.Ammo[ClassOf(sim, "aam")] = 0;
            sim.AI.CommandNow();
            sim.State.Now = sim.State.Now.AddMinutes(30);
            sim.AI.CommandNow();
            List<SideMessage> aam = Said(sim, from, "out of air-to-air weapons");
            Assert.True(rule ? aam.Count == 1 && aam[0].Text == head + "out of air-to-air weapons: it can't fly those missions until restocked." && aam[0].Level == MessageLevel.Routine
                               && aam[0].Stop == FastForwardStop.None && aam[0].BaseId == "kadena"
                             : aam.Count == 0,
                        $"rule {(rule ? "on: one routine line" : "off: silent")} ({string.Join(" | ", aam.Select(m => $"{m.Text} [{m.Level}, {m.Stop}]"))}); Doing \"{node.Doing}\"");
            Assert.True(node.Doing?.Contains("out of air-to-air weapons") == true && node.Doing.Contains("(reported to "), $"its Doing as before: {node.Doing}");
            stock.Ammo[ClassOf(sim, "asm")] = 0;
            sim.State.Now = sim.State.Now.AddMinutes(30);
            sim.AI.CommandNow();
            sim.State.Now = sim.State.Now.AddMinutes(30);
            sim.AI.CommandNow();
            List<SideMessage> asm = Said(sim, from, "out of anti-ship weapons");
            Assert.True(rule ? asm.Count == 1 && asm[0].Text == head + "out of anti-ship weapons: it can't fly those missions until restocked." : asm.Count == 0,
                        $"the second cause: {(rule ? "its own line once" : "silent")} ({string.Join(" | ", asm.Select(m => m.Text))})");
            Assert.True(Said(sim, from, "out of air-to-air weapons").Count == (rule ? 1 : 0), "the first not said again");
        }
    });

    // His stocks at the reserve at a base outside his post: the reserve's notice says its commander keeps it (he cannot set it there), once.
    public static void TheReserveOutsideHisPostIsItsCommanders() => RunDry(() =>
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        tree.PlayerNodeId = tree.NodeOfBase("andersen").Id;
        tree.Sync(sim.State);
        CommandNode node = tree.NodeOfBase("kadena");
        string cls = ClassOf(sim, "aam");
        sim.State.StockOf("kadena").Ammo[cls] = (int)Math.Ceiling(BaseOrders.DefaultReserve * sim.State.TargetOf("kadena").AmmoOf(cls));
        int from = sim.State.Messages.Count;
        sim.AI.CommandNow();
        sim.State.Now = sim.State.Now.AddMinutes(30);
        sim.AI.CommandNow();
        List<SideMessage> told = Said(sim, from, "can't fly air-to-air missions");
        string expected = $"{sim.State.Definition.Base("kadena").name} ({Commanders.TitleOr(sim.State, node)}): can't fly air-to-air missions: its stocks are down to the reserve its commander keeps ({node.Reserve * 100:0} %).";
        Assert.True(told.Count == 1 && told[0].Text == expected && told[0].Level == MessageLevel.Routine, $"once, its commander's reserve ({string.Join(" | ", told.Select(m => m.Text))})");
    });

    // A base he handles himself (no post, no sector between: Theatre Commander's base on Automatic): as today, one notice, no stop, no line more.
    public static void ABaseHeHandlesIsToldAsBefore() => RunDry(() =>
    {
        CampaignSim sim = World();
        CommandNode node = Base(sim, "kadena", Stance.Hold);
        Assert.True(sim.State.Command.HandlerOf(node) == null, "(he handles it)");
        int from = sim.State.Messages.Count;
        sim.State.StockOf("kadena").Ammo[ClassOf(sim, "aam")] = 0;
        sim.AI.CommandNow();
        sim.State.Now = sim.State.Now.AddMinutes(30);
        sim.AI.CommandNow();
        List<SideMessage> aam = Said(sim, from, "out of air-to-air weapons");
        Assert.True(aam.Count == 1 && aam[0].Level == MessageLevel.Notice && aam[0].Stop == FastForwardStop.None && aam[0].Text.StartsWith("Kadena AB (commander): "),
                    $"one notice as before ({string.Join(" | ", aam.Select(m => $"{m.Text} [{m.Level}]"))})");
    });

    // Kadena on Automatic with no enemy near: its priority by the old rule; its stock at 20 % of what it should hold: High; lifted to 35 %:
    // still High (raised for its stock, until 40 %); at 45 %: back to the old rule's. The rule off: the old rule's at 20 % too. A base he
    // runs himself (Andersen, his Medium) and one whose priority he set (Kadena, Low): never touched.
    public static void ALowBaseGoesHighAndBack() => RunDry(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.AlliedRunningDry = rule;
            CampaignSim sim = World();
            Base(sim, "kadena", Stance.Hold);
            sim.AI.CommandNow();
            SupplyPriority old = sim.State.PriorityOf("kadena");
            Assert.True(old != SupplyPriority.High, $"(no enemy near: {old})");
            BaseStock target = Logistics.TargetFor(sim.State, "kadena");
            void Fill(double share)
            {
                BaseStock stock = sim.State.StockOf("kadena");
                foreach (string key in stock.Ammo.Keys.ToList())
                    stock.Ammo[key] = 0;
                stock.ShipFuelT = stock.JetFuelT = 0;
                stock.Add(target, share);
                sim.State.Now = sim.State.Now.AddMinutes(30);
                sim.AI.CommandNow();
            }
            Fill(0.2);
            Assert.True(sim.State.PriorityOf("kadena") == (rule ? SupplyPriority.High : old), $"rule {(rule ? "on" : "off")}, 20 %: {sim.State.PriorityOf("kadena")} ({AwayReport.Levels(sim.State, "kadena")})");
            if (!rule)
                continue;
            Assert.True(Math.Abs(sim.Flow.LimitsOf("kadena").Weapons - 1) < 1e-9, "all asked");
            Fill(0.35);
            Assert.True(sim.State.PriorityOf("kadena") == SupplyPriority.High, $"35 %: still High ({AwayReport.Levels(sim.State, "kadena")})");
            Fill(0.45);
            Assert.True(sim.State.PriorityOf("kadena") == old, $"45 %: back to {old} ({sim.State.PriorityOf("kadena")}, {AwayReport.Levels(sim.State, "kadena")})");
            // His own setting kept.
            BaseOrders.PlayerSetsPriority(sim.State, sim.Flow, "kadena", SupplyPriority.Low);
            Fill(0.1);
            Assert.True(sim.State.PriorityOf("kadena") == SupplyPriority.Low, $"his Low kept at 10 % ({sim.State.PriorityOf("kadena")})");
            CommandNode andersen = sim.State.Command.NodeOfBase("andersen");
            Assert.True(!sim.State.Command.Automatic(andersen), "(Andersen his own)");
            sim.State.SupplyPriorities["andersen"] = SupplyPriority.Medium;
            BaseStock ours = sim.State.StockOf("andersen");
            foreach (string key in ours.Ammo.Keys.ToList())
                ours.Ammo[key] = 0;
            ours.ShipFuelT = ours.JetFuelT = 0;
            sim.State.Now = sim.State.Now.AddMinutes(30);
            sim.AI.CommandNow();
            Assert.True(sim.State.PriorityOf("andersen") == SupplyPriority.Medium && !andersen.RaisedForStock, "Andersen, his own and empty: his Medium kept");
        }
    });

    // Kadena with its weapons and no jet fuel: one line, "out of jet fuel: it can't fly until restocked.",
    // and no weapons line (before: one for each kind it flies, untrue); once. Outside his post a routine line; one he handles, the notice.
    public static void OutOfJetFuelIsToldAsFuelOnce() => RunDry(() =>
    {
        foreach (bool outside in new[] { true, false })
        {
            CampaignSim sim = World();
            CommandTree tree = sim.State.Command;
            sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing").BaseId = "kadena";
            Logistics.AddAircraftStores(sim.State.StockOf("kadena"), sim.Catalog, sim.Catalog.Aircraft("usaf_b-52g"), 6);
            if (outside)
            {
                tree.PlayerNodeId = tree.NodeOfBase("andersen").Id;
                tree.Sync(sim.State);
            }
            else
                Base(sim, "kadena", Stance.Hold);
            CommandNode node = tree.NodeOfBase("kadena");
            sim.State.StockOf("kadena").JetFuelT = 0;
            int from = sim.State.Messages.Count;
            for (int i = 0; i < 3; i++)
            {
                sim.State.Now = sim.State.Now.AddMinutes(30);
                sim.AI.CommandNow();
            }
            string who = outside ? Commanders.TitleOr(sim.State, node) : "commander";
            List<SideMessage> fuel = Said(sim, from, "out of jet fuel");
            List<SideMessage> weapons = sim.State.Messages.Skip(from).Where(m => m.SideId == "blue" && m.Text.Contains(" weapons: it can't fly")).ToList();
            Assert.True(fuel.Count == 1 && fuel[0].Text == $"{sim.State.Definition.Base("kadena").name} ({who}): out of jet fuel: it can't fly until restocked."
                        && fuel[0].Level == (outside ? MessageLevel.Routine : MessageLevel.Notice) && fuel[0].Stop == FastForwardStop.None,
                        $"{(outside ? "outside" : "his")}: one fuel line ({string.Join(" | ", fuel.Select(m => $"{m.Text} [{m.Level}]"))})");
            Assert.True(weapons.Count == 0, $"no weapons line ({string.Join(" | ", weapons.Select(m => m.Text))})");
            Assert.True(node.OutTold.Contains(Commander.JetFuelCause), "marked");
            sim.State.StockOf("kadena").JetFuelT = Logistics.TargetFor(sim.State, "kadena").JetFuelT;
            sim.State.Now = sim.State.Now.AddMinutes(30);
            sim.AI.CommandNow();
            Assert.True(!node.OutTold.Contains(Commander.JetFuelCause), "refuelled: the mark gone");
        }
    });

    // A base that should hold jet and ship fuel, weapons and ship fuel full, jet fuel at 10 %: its fuel by
    // the report's measure (both together) above 30 %, yet High for its jet fuel. And an air base (Kadena): its jet fuel alone.
    public static void EmptyJetTanksRaiseThePriority() => RunDry(() =>
    {
        void Full(CampaignSim s, string id)
        {
            BaseStock t = Logistics.TargetFor(s.State, id), st = s.State.StockOf(id);
            foreach (string key in t.Ammo.Keys)
                st.Ammo[key] = Math.Max(st.AmmoOf(key), t.AmmoOf(key));
            st.ShipFuelT = Math.Max(st.ShipFuelT, t.ShipFuelT);
            st.JetFuelT = t.JetFuelT * 0.1;
        }
        // (The tests' world has no port or naval base that should hold jet fuel: the "both" branch is read, not run here.)
        CampaignSim air = World();
        Base(air, "kadena", Stance.Hold);
        Assert.True(air.State.Definition.Base("kadena").kind == BaseKind.AirBase, "(Kadena an air base)");
        Full(air, "kadena");
        air.State.StockOf("kadena").ShipFuelT = 5000;
        Assert.True(AwayReport.Levels(air.State, "kadena").Fuel >= AwayReport.LowStock && AwayReport.Levels(air.State, "kadena").Weapons >= AwayReport.LowStock,
                    $"(the report's measure, ship fuel counted, above 30 %: {AwayReport.Levels(air.State, "kadena")})");
        air.AI.CommandNow();
        Assert.True(air.State.PriorityOf("kadena") == SupplyPriority.High, $"Kadena, jet fuel 10 %, 5,000 t of ship fuel: High ({air.State.PriorityOf("kadena")})");
    });

    // The raise read back from a save: Kadena raised at 20 %, saved and loaded, lifted to 35 %: still High.
    public static void TheRaiseSurvivesASave() => RunDry(() =>
    {
        CampaignSim sim = World();
        CommandNode node = Base(sim, "kadena", Stance.Hold);
        BaseStock stock = sim.State.StockOf("kadena");
        BaseStock target = Logistics.TargetFor(sim.State, "kadena");
        foreach (string key in stock.Ammo.Keys.ToList())
            stock.Ammo[key] = 0;
        stock.ShipFuelT = stock.JetFuelT = 0;
        stock.Add(target, 0.2);
        sim.AI.CommandNow();
        Assert.True(node.RaisedForStock && sim.State.PriorityOf("kadena") == SupplyPriority.High, "(raised)");
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "B4", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null && CampaignSave.Write(loaded, header) == saved, $"read and saved again the same ({refused})");
        var again = new CampaignSim(loaded, TestWorld.Nav, sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        again.State.Command.Sync(again.State);
        Assert.True(again.State.Command.NodeOfBase("kadena").RaisedForStock, "the raise read back");
        BaseStock back = again.State.StockOf("kadena");
        foreach (string key in back.Ammo.Keys.ToList())
            back.Ammo[key] = 0;
        back.ShipFuelT = back.JetFuelT = 0;
        back.Add(target, 0.35);
        again.State.Now = again.State.Now.AddMinutes(30);
        again.AI.CommandNow();
        Assert.True(again.State.PriorityOf("kadena") == SupplyPriority.High, $"35 % after the load: still High ({again.State.PriorityOf("kadena")})");
    });

    // The enemy apart: Sokol emptied, red awake for an hour; red's own priorities the same with the rule on and off (its rule, Commander.
    // Prioritise, is not this one).
    public static void TheEnemysPrioritiesAreUnchanged() => RunDry(() =>
    {
        var seen = new List<string>();
        foreach (bool rule in new[] { true, false })
        {
            Commander.AlliedRunningDry = rule;
            CampaignSim sim = TestWorld.NewSim();
            sim.Weather.Sample = (p, utc) => default;
            BaseStock sokol = sim.State.StockOf("sokol");
            foreach (string key in sokol.Ammo.Keys.ToList())
                sokol.Ammo[key] = 0;
            sokol.ShipFuelT = sokol.JetFuelT = 0;
            for (int i = 0; i < 2; i++)
            {
                sim.State.PendingEngagement = null;
                sim.Advance(sim.State.Now.AddMinutes(30));
            }
            seen.Add(string.Join(", ", sim.AI.Memory("red").SupplyPriorities.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key} {p.Value}")));
        }
        Assert.True(seen[0] == seen[1] && seen[0].Length > 0, $"red the same:\n{seen[0]}\n---\n{seen[1]}");
    });

    // WHO PAYS (printed): East Asia 1985 at its start (its own stocks and merchant pool, no aircraft, nothing at sea), two
    // bases fed by the same depot: the first at 20 % of what it should hold, on Medium as before or on High as the rule sets it (its asks to
    // 100 %); what the second (Medium, as if his own) is given a day by the flow and delivered over three days, and what all the side's
    // other bases get. Printed, no bound.
    public static void WhoPaysForAHighBase()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var nav = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var lines = new List<string>();
        string first = null, second = null;
        foreach (bool high in new[] { false, true })
        {
            var catalog = new FixedCatalog();
            var sim = new CampaignSim(StateFactory.Create(definition, catalog), nav, catalog);
            sim.State.Squadrons.Clear();
            sim.State.TaskForces.RemoveAll(t => t.AtSea);
            sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
            sim.Lanes.Update();
            if (first == null)
            {
                var pair = sim.Flow.FlowOf("blue").Rows.Where(r => !r.Lane.TopUp).GroupBy(r => r.From.id).Where(g => g.Count() >= 2)
                    .OrderBy(g => g.Key, StringComparer.Ordinal).First().OrderBy(r => r.To.id, StringComparer.Ordinal).Take(2).ToList();
                first = pair[0].To.id;
                second = pair[1].To.id;
            }
            BaseStock a = sim.State.StockOf(first), target = Logistics.TargetFor(sim.State, first);
            foreach (string key in a.Ammo.Keys.ToList())
                a.Ammo[key] = 0;
            a.ShipFuelT = a.JetFuelT = 0;
            a.Add(target, 0.2);
            SupplyPriority p = high ? SupplyPriority.High : SupplyPriority.Medium;
            sim.State.SupplyPriorities[first] = p;
            sim.State.SupplyPriorities[second] = SupplyPriority.Medium;
            sim.Flow.SetLimits(first, BaseOrders.SliderFor(p), BaseOrders.SliderFor(p));
            sim.Flow.Invalidate();
            SideFlow flow = sim.Flow.FlowOf("blue");
            LaneFlowRow rowA = flow.Rows.First(r => r.To.id == first), rowB = flow.Rows.First(r => r.To.id == second);
            var delivered = new Dictionary<string, double>();
            sim.Flow.Delivered += (lane, got, tonnes) => delivered[lane.ToId] = (delivered.TryGetValue(lane.ToId, out double t) ? t : 0) + tonnes;
            for (int i = 0; i < 3 * 24; i++)
            {
                sim.State.PendingEngagement = null;
                sim.Advance(sim.State.Now.AddHours(1));
            }
            double others = delivered.Where(d => d.Key != first && d.Key != second).Sum(d => d.Value);
            lines.Add($"{sim.State.Base(first).name} on {p}: its capacity {rowA.CapacityT:0.0} t a day (asks {rowA.AskT:0.0}); {sim.State.Base(second).name} (Medium) {rowB.CapacityT:0.0} t a day (asks {rowB.AskT:0.0}); "
                      + $"pool {flow.TonnageT:0} t against demand {flow.Rows.Sum(r => r.DemandT):0} t; delivered in 3 days: {sim.State.Base(first).name} {(delivered.TryGetValue(first, out double da) ? da : 0):0} t, "
                      + $"{sim.State.Base(second).name} {(delivered.TryGetValue(second, out double db) ? db : 0):0} t, the side's other bases {others:0} t");
        }
        foreach (string line in lines)
            Console.WriteLine("    WHO PAYS " + line);
    }
}

// (B4) Rule 1's measurement on the real maps, apart so that the filter "AlliedBaseTests" leaves this slow run out.
internal static class AlliedBaseMeasureTests
{
    // One of the three real campaigns at its start for `side`: the fog on, the enemy awake, every fleet, sector, task force and base of his side
    // on Automatic, no weather.
    internal static CampaignSim RealStart(string id, string side)
    {
        CampaignDefinition d = CampaignDefinition.Load(TestPaths.Campaign(id));
        d.fogOfWar = true;
        IUnitCatalog catalog = RatingsTests.CatalogOf(d.start.Year < 1980 ? 1972 : 1985);
        var sim = new CampaignSim(StateFactory.Create(d, catalog, new StartOptions { PlayerSideId = side }), RhythmTests.Nav(id), catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.Sectors ??= SectorMap.For(d);
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        foreach (CommandNode n in tree.Nodes.Where(n => n.Level is CommandLevel.Fleet or CommandLevel.Sector or CommandLevel.TaskForce or CommandLevel.Base).ToList())
            tree.Set(n, Automation.Automatic);
        tree.Sync(sim.State);
        return sim;
    }

    // ((B4) WHY NO ALLIED FIELD STRIKES A SHIP GROUP (printed, no bound). The three real
    // campaigns, three days as MeasureComingStrikesOnTheRealMaps: at every field look (each field of his on Automatic with squadrons, each
    // half-hour round) and for each enemy surface warship group within its anti-ship reach or 300 nm, the first thing that stops a strike at
    // it (Commander.StrikeWhy, Strike's gates in its order, then the raid's launch, then the spotter's), counted per campaign and per field;
    // the fields' anti-ship aircraft and stock at the start; the enemy warship groups that came within 300 nm of any of his fields.
    // (Slow. Filter: AlliedBaseMeasureTests.Diagnose.)
    public static void DiagnoseWhyFieldsStrikeNoShips()
    {
        var output = new List<string>();
        try
        {
            foreach (var (id, side) in new[] { ("east_asia_1985", "blue"), ("pacific_1985_red_tide", "red"), ("atlantic_1972_hold_the_gap", "blue") })
            {
                CampaignSim sim = RealStart(id, side);
                CampaignState state = sim.State;
                IUnitCatalog catalog = sim.Catalog;
                output.Add($"== {id} ({side}) ==");
                // The fields' anti-ship aircraft and stock at the start.
                var fields = state.Definition.bases.Where(b => state.OwnerOf(b.id) == side && state.Squadrons.Any(s => s.BaseId == b.id && s.SideId == side)).OrderBy(b => b.name, StringComparer.Ordinal).ToList();
                output.Add("  At the start, each field of his with squadrons: its anti-ship capable types (aircraft) and how many of them its stock above the reserve arms with that type's longest-reaching anti-ship loadout");
                foreach (BaseDefinition b in fields)
                {
                    var parts = new List<string>();
                    foreach (var type in state.Squadrons.Where(s => s.BaseId == b.id && s.SideId == side).SelectMany(s => s.Airframes).GroupBy(a => a.UnitIni).OrderBy(g => g.Key, StringComparer.Ordinal))
                    {
                        AircraftSpec spec = catalog.Aircraft(type.Key);
                        LoadoutSpec best = spec == null ? null : AirRoles.Pick(spec.LoadoutsIn(state.Now.Year), AirRole.AntiShip, catalog, null);
                        if (best == null)
                            continue;
                        parts.Add($"{type.Key} x{type.Count()} ({best.Name}, radius {spec.RangeNm(best) / 3:0} nm, arms {Logistics.CanArm(BaseOrders.Usable(state, b.id), catalog, best, type.Count())})");
                    }
                    output.Add($"    {b.name}: {(parts.Count == 0 ? "no anti-ship capable aircraft" : string.Join("; ", parts))}");
                }
                var causes = new SortedDictionary<string, int>(StringComparer.Ordinal);
                var byField = new SortedDictionary<string, SortedDictionary<string, int>>(StringComparer.Ordinal);
                var looks = new HashSet<(DateTime, string)>();
                Commander.StrikeWhy = (at, baseId, groupId, nm, why) =>
                {
                    looks.Add((at, baseId));
                    string key = why.StartsWith("g: not spotted; spotter: ") || why.StartsWith("g: not spotted; the raid") || why.StartsWith("c: ") || why.StartsWith("b: ") ? Shorten(why) : why;
                    causes[key] = (causes.TryGetValue(key, out int c) ? c : 0) + 1;
                    string field = state.Base(baseId)?.name ?? baseId;
                    if (!byField.TryGetValue(field, out var f))
                        byField[field] = f = new SortedDictionary<string, int>(StringComparer.Ordinal);
                    f[key] = (f.TryGetValue(key, out int fc) ? fc : 0) + 1;
                };
                Commander.FieldStrikes = new List<(DateTime, string, int, double, bool)>();
                var came = new HashSet<int>();
                DateTime until = state.Now.AddDays(3);
                while (state.Now < until)
                {
                    sim.Advance(state.Now.AddMinutes(30));
                    if (state.PendingEngagement != null)
                        TestWorld.Pass(sim);
                    foreach (TaskForce e in state.TaskForces.Where(t => t.SideId != side && t.AtSea && t.Convoy == null && t.Ships.Count > 0 && !t.Ships.All(h => catalog.IsSubmarine(h.UnitIni))))
                        if (fields.Any(b => state.OwnerOf(b.id) == side && GeoPoint.DistanceNm(e.Position, state.Position(b)) <= Commander.ThreatNm))
                            came.Add(e.Id);
                }
                int total = causes.Values.Sum();
                int launched = Commander.FieldStrikes.Count(s => s.BaseId != null);
                output.Add($"  Field looks with a group in question: {looks.Count}; (look, group) cases: {total}; field strikes at ship groups launched: {launched}; enemy warship groups within 300 nm of any of his fields in the 3 days: {came.Count}");
                output.Add("  The first thing that stops a strike, all fields:");
                foreach (var c in causes.OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal))
                    output.Add($"    {c.Value,6}  {c.Key}");
                output.Add("  Per field:");
                foreach (var f in byField)
                    output.Add($"    {f.Key}: {string.Join("; ", f.Value.OrderByDescending(c => c.Value).Select(c => $"{c.Key} {c.Value}"))}");
            }
        }
        finally
        {
            Commander.StrikeWhy = null;
            Commander.FieldStrikes = null;
        }
        foreach (string line in output)
            Console.WriteLine("    " + line);
    }

    // A cause without its varying figures (a distance, a store's count), so that like counts with like; the figures kept for the stores.
    private static string Shorten(string why)
    {
        if (why.Contains("b: out of reach"))
            return why.Substring(0, why.IndexOf("b: out of reach", StringComparison.Ordinal)) + "b: out of reach" + (why.StartsWith("g:") ? ")" : "");
        int c = why.IndexOf("c: short of ", StringComparison.Ordinal);
        if (c >= 0)
        {
            // Keep the store names, not how many.
            string stores = why.Substring(c + "c: short of ".Length);
            string names = string.Join(", ", stores.Replace(" above the reserve", "").Replace(")", "").Split(',').Select(s => s.Trim().Split(' ')[0] == "jet" ? "jet fuel" : s.Trim().Split(' ')[0]));
            return why.Substring(0, c) + "c: short of " + names + (why.EndsWith(")") ? ")" : "");
        }
        return why;
    }

    // THE MEASUREMENT (printed, no bound): East Asia 1985 for blue, Pacific 1985 Red Tide for red, Hold the Gap for blue, as
    // AlliedCapitalTests.OnTheRealMapsCapitalGroupsGoToSea runs them (the fog on, the enemy awake, every fleet, sector and task force of his side
    // on Automatic, three days of the full loop), with the rule on and off: the strikes his fields' commanders flew at groups, how many beyond
    // 300 nm, the farthest, how many as coming at the field, and of those beyond 300 nm how many came within 300 nm of that field within the
    // next 24 h (really coming); and the (field, group) pairs the look first found coming beyond 300 nm, likewise followed. (Slow: six runs of
    // three days. Filter: AlliedBaseMeasureTests.Measure.)
    public static void MeasureComingStrikesOnTheRealMaps()
    {
        var table = new List<string>();
        try
        {
            foreach (var (id, side) in new[] { ("east_asia_1985", "blue"), ("pacific_1985_red_tide", "red"), ("atlantic_1972_hold_the_gap", "blue") })
                foreach (bool rule in new[] { true, false })
                {
                    Commander.ComingStrikes = rule;
                    Commander.FieldStrikes = new List<(DateTime, string, int, double, bool)>();
                    Commander.FieldComing = new List<(DateTime, string, int, double)>();
                    CampaignSim sim = RealStart(id, side);
                    CampaignState state = sim.State;
                    CommandTree tree = state.Command;
                    int fieldsRun = tree.Nodes.Count(n => n.Level == CommandLevel.Base && tree.Automatic(n) && state.Squadrons.Any(s => s.BaseId == n.BaseId && s.SideId == side));
                    int fieldsAll = tree.Nodes.Count(n => n.Level == CommandLevel.Base && state.Squadrons.Any(s => s.BaseId == n.BaseId && s.SideId == side));
                    // Each strike beyond 300 nm: its field, its target, when; the nearest the target came to the field within 24 h after.
                    var far = new List<(DateTime At, string BaseId, int TargetId, double Nm, bool Coming, double Nearest)>();
                    // And each (field, group) first found coming beyond 300 nm, likewise followed for 24 h.
                    var flags = new Dictionary<(string, int), (DateTime At, double Nm, double Nearest)>();
                    int flagRead = 0;
                    var spotters = new HashSet<(int, int)>();
                    DateTime until = state.Now.AddDays(3);
                    int read = 0;
                    while (state.Now < until)
                    {
                        sim.Advance(state.Now.AddMinutes(30));
                        if (state.PendingEngagement != null)
                            TestWorld.Pass(sim);
                        for (; read < Commander.FieldStrikes.Count; read++)
                        {
                            var s = Commander.FieldStrikes[read];
                            if (s.BaseId != null && s.Nm > Commander.ThreatNm)
                                far.Add((s.At, s.BaseId, s.TargetId, s.Nm, s.Coming, s.Nm));
                        }
                        for (int i = 0; i < far.Count; i++)
                        {
                            var f = far[i];
                            if ((state.Now - f.At).TotalHours > 24 || !(state.Mover(f.TargetId) is TaskForce target) || !(state.Base(f.BaseId) is BaseDefinition b))
                                continue;
                            far[i] = (f.At, f.BaseId, f.TargetId, f.Nm, f.Coming, Math.Min(f.Nearest, GeoPoint.DistanceNm(target.Position, state.Position(b))));
                        }
                        for (; flagRead < Commander.FieldComing.Count; flagRead++)
                        {
                            var c = Commander.FieldComing[flagRead];
                            if (c.Nm > Commander.ThreatNm && !flags.ContainsKey((c.BaseId, c.TargetId)))
                                flags[(c.BaseId, c.TargetId)] = (c.At, c.Nm, c.Nm);
                        }
                        foreach (AirMissionTask t in tree.Memory?.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Spot && t.SquadronId != 0) ?? Enumerable.Empty<AirMissionTask>())
                            spotters.Add((t.Id, t.TargetId));
                        foreach (var key in flags.Keys.ToList())
                        {
                            var f = flags[key];
                            if ((state.Now - f.At).TotalHours <= 24 && state.Mover(key.Item2) is TaskForce target && state.Base(key.Item1) is BaseDefinition b)
                                flags[key] = (f.At, f.Nm, Math.Min(f.Nearest, GeoPoint.DistanceNm(target.Position, state.Position(b))));
                        }
                    }
                    int looks = Commander.FieldComing.Count, looksFar = Commander.FieldComing.Count(x => x.Nm > Commander.ThreatNm);
                    table.Add($"{id} ({side}), rule {(rule ? "on " : "off")}: looks finding a group coming at a field {looks} (beyond 300 nm {looksFar}); (field, group) pairs first found coming beyond 300 nm {flags.Count}, "
                              + $"farthest {(flags.Count == 0 ? 0 : flags.Values.Max(v => v.Nm)):0} nm, of them within 300 nm of that field within 24 h {flags.Values.Count(v => v.Nearest <= Commander.ThreatNm)}; "
                              + $"field spotters sent {spotters.Count}, at a group found coming {spotters.Count(s => flags.Keys.Any(k => k.Item2 == s.Item2))}");
                    foreach (var f in flags.OrderBy(f => f.Value.At))
                        table.Add($"      coming {f.Value.At:dd HH:mm} {state.Base(f.Key.Item1)?.name} - {(state.Mover(f.Key.Item2) as TaskForce)?.Name ?? f.Key.Item2.ToString()} {f.Value.Nm:0} nm, nearest in 24 h {f.Value.Nearest:0} nm");
                    foreach (string text in state.Messages.Where(m => m.SideId == side && m.Text.Contains("): air strike on")).Select(m => m.Text))
                        table.Add($"      line: {text}");
                    var fields = Commander.FieldStrikes.Where(s => s.BaseId != null).ToList();
                    int came = far.Count(f => f.Nearest <= Commander.ThreatNm);
                    table.Add($"{id} ({side}), rule {(rule ? "on " : "off")}: fields with squadrons on Automatic {fieldsRun} of {fieldsAll}; strike lines {state.Messages.Count(m => m.SideId == side && m.Text.Contains("): air strike on"))}; field strikes at groups {fields.Count} (carriers' {Commander.FieldStrikes.Count - fields.Count}); beyond 300 nm {far.Count}, "
                              + $"of them as coming {far.Count(f => f.Coming)}; farthest {(fields.Count == 0 ? 0 : fields.Max(s => s.Nm)):0} nm; beyond 300 nm and within 300 nm of the field within 24 h {came} of {far.Count}");
                    foreach (var f in far)
                        table.Add($"      {f.At:dd HH:mm} {state.Base(f.BaseId)?.name} at {(state.Mover(f.TargetId) as TaskForce)?.Name ?? f.TargetId.ToString()} {f.Nm:0} nm{(f.Coming ? " (coming)" : "")}, nearest in 24 h {f.Nearest:0} nm");
                }
        }
        finally
        {
            Commander.ComingStrikes = true;
            Commander.FieldStrikes = null;
            Commander.FieldComing = null;
        }
        foreach (string line in table)
            Console.WriteLine("    " + line);
    }
}
