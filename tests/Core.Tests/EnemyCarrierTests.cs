using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;

// 0.23, a player on 0.22.1: "the carrier groups only launch helicopters". The Minsk's
// Yak-38s flew only a close air patrol that never met the player's F/A-18s, and never struck: the game's strike waits for as
// many aircraft as the target's air defences call for, more than a Kiev has. Partial strikes are allowed now; and a Moskva,
// which carries helicopters only, no longer leads a group with a Kiev in it (the game flies a CVS's aircraft only when it leads).
internal static class EnemyCarrierTests
{
    // DESRON 15 against the Frunze Group made [Moskva, Kiev (the Minsk, Variant2), Udaloy], 60 nm apart at sea, in contact: the
    // test catalogue with its aviation cruisers (FixedCatalog.AviationCruisers).
    internal static (CampaignSim Sim, Engagement Contact, Deployment Deployment, TaskForce Group, Hull Kiev, Hull Moskva) Battle()
    {
        CampaignSim sim = TestWorld.NewSim(catalog: new FixedCatalog { AviationCruisers = true });
        sim.State.Definition.fogOfWar = false;
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        GeoPoint at = new GeoPoint(25, 135);
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15"), frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        foreach (TaskForce t in new[] { desron, frunze })
        {
            sim.Orders.Sortie(t);
            t.Route.Clear();
        }
        desron.Position = at;
        frunze.Position = GeoPoint.Offset(at, 90, 60);
        Hull moskva = frunze.Ships[0], kiev = frunze.Ships[1];
        moskva.UnitIni = "wp_pkr_moskva";
        kiev.UnitIni = "wp_takr_kiev";
        kiev.Variant = "Variant2";
        kiev.Name = "Minsk";
        frunze.Ships.RemoveAt(3);
        Assert.True(frunze.Ships.Select(s => s.UnitIni).SequenceEqual(new[] { "wp_pkr_moskva", "wp_takr_kiev", "wp_bpk_udaloy" }), "(the group)");
        Engagement contact = sim.Battles.Detect();
        Assert.True(contact != null && contact.Contacts.Contains(frunze), "(the contact)");
        var deployment = new Deployment();
        deployment.TaskForces.Add(desron);
        return (sim, contact, deployment, frunze, kiev, moskva);
    }

    // The mission's lines, and each unit's section by its type.
    private static (string[] Lines, Func<string, string> Section, Func<string, string> Header) Mission(CampaignSim sim, BattlePlan plan, string folder)
    {
        string[] lines = File.ReadAllLines(MissionWriter.Write(plan, "Kiev", folder, new MissionWriterTests.Stores { Catalog = sim.Catalog }));
        Func<string, int> start = type => Array.FindIndex(lines, l => l == $"Type={type}");
        Func<string, string> section = type => string.Join("\n", lines.Skip(start(type)).TakeWhile(l => l.Length > 0));
        Func<string, string> header = type => lines[start(type) - 1].Trim('[', ']');
        return (lines, section, header);
    }

    // (The Moskva leading fixed) The CVS whose air group has fixed-wing aircraft leads its group in battle: the Kiev, not the
    // Moskva that comes first (before 0.23 the first CVS led, and the Kiev's Yak-38s stayed aboard), written first in its formation.
    // A group with a CVS of helicopters only is led by it, as before (HotfixTests.EnemyCarriersLeadTheirGroupInBattle).
    public static void AKievLeadsItsGroupBeforeAMoskva()
    {
        var (sim, contact, deployment, frunze, kiev, moskva) = Battle();
        Assert.True(sim.Battles.BattleOrder(frunze)[0] == kiev, "the Kiev first");
        BattlePlan plan = sim.Battles.Plan(contact, deployment);
        List<BattleUnit> group = plan.Units.Where(u => u.TaskForce == frunze).OrderBy(u => u.ShipIndex).ToList();
        Assert.True(group.Count == 3 && group[0].Hull == kiev && group[0].UnitIni == "wp_takr_kiev", $"the plan's group starts with the Kiev: {string.Join(", ", group.Select(u => u.UnitIni))}");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "kiev-leads");
        try
        {
            var (lines, _, header) = Mission(sim, plan, folder);
            string formation = lines.First(l => l.StartsWith("Taskforce2_Formation") && l.Contains(header("wp_pkr_moskva")));
            Assert.True(formation.Split('=')[1].Split('|')[0].Split(',')[0] == header("wp_takr_kiev"), $"the Kiev's section first in its formation: {formation}");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        moskva.UnitIni = "wp_bpk_kara";
        kiev.UnitIni = "wp_pkr_moskva";
        Assert.True(sim.Battles.BattleOrder(frunze)[0] == kiev, "a Moskva alone among its escorts still leads");
    }

    // (Partial strikes allowed) An enemy Kiev with its whole wing flies it as the game's own Hormuz_tarawa.ini has its
    // airfield's: CustomAirGroup=True, its variant's lines (the Minsk's Squadron3) and AllowPartialAirstrikes=True, so that its
    // strike goes with the Yak-38s it has (before 0.23 a whole wing wrote nothing: the game's own, all or nothing). Short of
    // Yak-38s, the same with what it has. Not the Moskva (helicopters only), and never the player's ships.
    public static void AnEnemyKievStrikesWithWhatItHas()
    {
        var (sim, contact, deployment, _, kiev, _) = Battle();
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "kiev-strikes");
        try
        {
            var (lines, section, _) = Mission(sim, sim.Battles.Plan(contact, deployment), folder);
            string minsk = section("wp_takr_kiev");
            Assert.True(minsk.Contains("CustomAirGroup=True") && minsk.Contains("wp_yak-38=Squadron3,16") && minsk.Contains("wp_ka-27=Squadron3,16")
                        && minsk.Contains("wp_ka-25ts=Squadron3,2") && minsk.Contains("AllowPartialAirstrikes=True"), minsk);
            Assert.True(!minsk.Contains("FlightDeck_"), "its magazine left to the game (none counted)");
            string moskva = section("wp_pkr_moskva");
            // ((0.25, package I: every deck's wing with its ship's crew) The Moskva's wing written whole for her crews
            // (Trained, the Soviets'), no partial strikes (helicopters only).)
            Assert.True(moskva.Contains("CustomAirGroup=True") && moskva.Split('\n').Where(l => l.StartsWith("wp_") && l.Contains("=Squadron")).All(l => l.EndsWith(",Trained"))
                        && !moskva.Contains("AllowPartialAirstrikes"), $"the Moskva: her class's wing, her crews: {moskva}");
            Assert.True(lines.Count(l => l == "AllowPartialAirstrikes=True") == 1, "only the enemy's Kiev");

            ShipSpec spec = sim.Catalog.Ship(kiev.UnitIni);
            CarrierWings.Lose(spec, kiev, "wp_yak-38", 6);
            minsk = Mission(sim, sim.Battles.Plan(contact, deployment), folder).Section("wp_takr_kiev");
            Assert.True(minsk.Contains("wp_yak-38=Squadron3,10") && minsk.Contains("AllowPartialAirstrikes=True"), $"short of Yak-38s: those it has: {minsk}");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    // (Logged at the exit by type, carrier and airborne or on deck) The enemy's aircraft that aren't campaign units, by
    // carrier and type, those in flight and those on its deck apart: a CAP that never met us, or Yak-38s waiting for a launch point.
    public static void TheExitLogsEnemyAircraftByCarrier()
    {
        var aircraft = new List<(string, string, bool)>
        {
            ("Minsk", "wp_yak-38", true), ("Minsk", "wp_ka-27", true), ("Minsk", "wp_yak-38", false), ("Udaloy", "wp_ka-27", false),
            ("Minsk", "wp_yak-38", true), ("Minsk", "wp_yak-38", false),
        };
        string line = BattleExit.AircraftByCarrier(aircraft);
        Assert.True(line == "Minsk: 2 wp_yak-38 airborne, 2 on deck; 1 wp_ka-27 airborne / Udaloy: 1 wp_ka-27 on deck", line);
        Assert.True(BattleExit.AircraftByCarrier(new List<(string, string, bool)>()) == null, "none: no line");
    }

    // The Guide (In depth > Battles) says what an enemy Kiev does in battle, and when its Yak-38s don't fly.
    public static void TheGuideSaysWhatAKievDoes()
    {
        // ((The Guide's rewrite, tactical rules) With the battle AI on, a Kiev's patrol is its doctrine's: none until
        // it knows of us, then 2 Yak-38s 25 nm out; the old "close air patrol" was the game's own. Its lead of the group and its strikes cut as detail.)
        string guide = GuideText.Code();
        Assert.True(guide.Contains("An enemy Kiev flies no patrol until it knows of you, then 2 Yak-38s 25 nm out, meeting raids 60 nm off"), "its patrol");
        Assert.True(guide.Contains("none at night"), "the night");
    }
}
