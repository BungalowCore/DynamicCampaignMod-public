using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework N5b) Ship and submarine land attack (Sim/BaseStrikes.Ships.cs):
// which missiles count (not the SS-N-19), the reach, at sea only, the salvo out of the magazines and the player's salvo sizes, its arrival
// through the base strikes' rules (SAM sites, stock with its window, depot output), the AI's sea strikes (its reserve of anti-ship missiles,
// one base strike a day), the fog, and a salvo in flight saved and loaded.
internal static class ShipStrikeTests
{
    // The test world with Yokosuka (blue) and Vladivostok (red) as depots; `sams`: the Soviets' SA-2 sites at their bases; nothing at sea.
    private static void InWorld(Action<CampaignSim> test, bool sams = false)
    {
        CampaignSim sim = TestWorld.NewSim(campaign =>
        {
            campaign.Base("yokosuka").depot = true;
            campaign.Base("vladivostok").depot = true;
            campaign.Base("tsoying").depot = true;
            campaign.ground.airDefence.Clear();
            if (sams)
                campaign.ground.airDefence["Soviet"] = new List<string> { "wp_sam_site_sa-2" };
        });
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        sim.Lanes.Update();
        test(sim);
    }

    // A group (`name`) put at sea `nm` off its port, holding, with `each` Tomahawks ("tlam": 675 nm, at least 40, Power 64) aboard each ship.
    private static TaskForce AtSea(CampaignSim sim, string name, int each, double nm = 30)
    {
        TaskForce group = sim.State.TaskForces.First(t => t.Name == name);
        GeoPoint port = group.PortId == null ? group.Position : sim.State.Position(sim.State.Definition.Base(group.PortId));
        group.PortId = null;
        group.DestinationPortId = null;
        group.Position = GeoPoint.Offset(port, 180, nm);
        group.Route.Clear();
        foreach (Hull ship in group.Ships)
            ship.Ammo["tlam"] = each;
        return group;
    }

    private static int Tlams(TaskForce group) => group.Ships.Sum(s => s.Ammo.TryGetValue("tlam", out int n) ? n : 0);

    private static double PlaceFuel(CampaignSim sim, string baseId) =>
        sim.Invasions.Place(sim.State.Definition.Base(baseId)).Sum(b => sim.State.StockOf(b.id).ShipFuelT + sim.State.StockOf(b.id).JetFuelT);

    private static void Fill(CampaignSim sim, string baseId)
    {
        foreach (BaseDefinition b in sim.Invasions.Place(sim.State.Definition.Base(baseId)))
        {
            sim.State.StockOf(b.id).Clear();
            sim.State.StockOf(b.id).Add(sim.State.TargetOf(b.id));
        }
    }

    // --- Which missiles, which bases ---------------------------------------------------------------------------

    // Land attack: a missile for targets ashore reaching 150 nm or more, not a SAM, never the SS-N-19 (anti-ship only, by id); the
    // game's TLAM-C and SS-N-3 count. A base in reach: within a missile's range of the group at sea, not inside its minimum; a group in port
    // refused (at sea only, both sides); refused otherwise, with why.
    public static void TheMenuOffersBasesInReach()
    {
        var catalog = new FixedCatalog();
        Assert.True(BaseStrikes.LandAttack(catalog.Weapon("tlam")) && !BaseStrikes.LandAttack(catalog.Weapon("ssm")) && !BaseStrikes.LandAttack(catalog.Weapon("sam"))
                    && !BaseStrikes.LandAttack(catalog.Weapon("shell")) && !BaseStrikes.LandAttack(catalog.Weapon("slam")), "the Tomahawk only");
        IUnitCatalog game = SnapshotCatalog.Load(1985);
        Assert.True(BaseStrikes.LandAttack(game.Weapon("usn_rgm-109c")) && BaseStrikes.LandAttack(game.Weapon("usn_ugm-109c")) && BaseStrikes.LandAttack(game.Weapon("wp_ss-n-3"))
                    && BaseStrikes.LandAttack(game.Weapon("wp_ss-n-3b")), "the game's TLAM-C and SS-N-3");
        Assert.True(game.Weapon("wp_ss-n-19") != null && !BaseStrikes.LandAttack(game.Weapon("wp_ss-n-19")) && !BaseStrikes.LandAttack(game.Weapon("plan_hy-2"))
                    && !BaseStrikes.LandAttack(game.Weapon("usn_rim-8")), "not the SS-N-19 (by id), the HY-2 nor Talos");
        InWorld(sim =>
        {
            TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
            BaseDefinition vladivostok = sim.State.Definition.Base("vladivostok"), camRanh = sim.State.Definition.Base("cam_ranh"), sasebo = sim.State.Definition.Base("sasebo");
            Assert.True(sim.Strikes.FireRefused(desron, vladivostok, 2)?.Contains("no land-attack missiles") == true, "none aboard: refused");
            foreach (Hull ship in desron.Ships)
                ship.Ammo["tlam"] = 8;
            Assert.True(sim.Strikes.FireRefused(desron, vladivostok, 2)?.Contains("in port") == true && sim.Missions.StrikeBase(desron, vladivostok, 2)?.Contains("in port") == true,
                        "in port: refused");
            AtSea(sim, "DESRON 15", 8);
            int load = Tlams(desron);
            Assert.True(sim.Strikes.LandAttackLoad(desron)["tlam"] == load && sim.Strikes.LandAttackReachNm(desron) == 675, $"its load ({load}) and reach");
            Assert.True(sim.Strikes.FireRefused(desron, vladivostok, 2) == null && sim.Strikes.LoadInReach(desron, vladivostok)["tlam"] == load, "Vladivostok (about 450 nm) in reach");
            Assert.True(sim.Strikes.FireRefused(desron, camRanh, 2)?.Contains("out of") == true, "Cam Ranh out of reach");
            Assert.True(sim.Strikes.FireRefused(desron, sasebo, 2)?.Contains("not the enemy's") == true, "our own base: refused");
            Assert.True(sim.Strikes.FireRefused(desron, vladivostok, load + 1)?.Contains("only") == true, "more than aboard: refused");
            desron.Position = GeoPoint.Offset(sim.State.Position(vladivostok), 180, 20);
            Assert.True(sim.Strikes.FireRefused(desron, vladivostok, 2)?.Contains("out of") == true, "inside its minimum: refused");
        });
    }

    // (A number only) The sizes offered: 1, 2, then by 2 to 8, by 4 to 16, by 8 beyond, the load last; 2 before
    // any choice (the load if smaller); a choice held to the load as it falls.
    public static void TheSalvoSizesAreNumbers()
    {
        Assert.True(BaseStrikes.SalvoSizes(1).SequenceEqual(new[] { 1 }) && BaseStrikes.SalvoSizes(4).SequenceEqual(new[] { 1, 2, 4 })
                    && BaseStrikes.SalvoSizes(7).SequenceEqual(new[] { 1, 2, 4, 6, 7 }) && BaseStrikes.SalvoSizes(8).SequenceEqual(new[] { 1, 2, 4, 6, 8 })
                    && BaseStrikes.SalvoSizes(32).SequenceEqual(new[] { 1, 2, 4, 6, 8, 12, 16, 24, 32 }), $"the sizes ({string.Join(",", BaseStrikes.SalvoSizes(32))})");
        Assert.True(BaseStrikes.ChosenSalvo(null, 8) == 2 && BaseStrikes.ChosenSalvo(null, 1) == 1, "2 before a choice, the load if smaller");
        Assert.True(BaseStrikes.ChosenSalvo(8, 8) == 8 && BaseStrikes.ChosenSalvo(8, 5) == 5 && BaseStrikes.ChosenSalvo(6, 20) == 6, "a choice kept, held to what is left");
    }

    // --- The salvo -----------------------------------------------------------------------------------------------

    // A salvo of 5 comes out of the magazines, a round from each ship in turn; one salvo a weapon, flying from the group at the missile's
    // speed, the ships named; the launch told to our side; the group keeps its place and mission.
    public static void TheSalvoComesOutOfTheMagazines()
    {
        InWorld(sim =>
        {
            TaskForce desron = AtSea(sim, "DESRON 15", 3);
            int ships = desron.Ships.Count, before = Tlams(desron);
            GeoPoint where = desron.Position;
            BaseDefinition vladivostok = sim.State.Definition.Base("vladivostok");
            Assert.True(sim.Missions.StrikeBase(desron, vladivostok, 5) == null, "fired");
            Assert.True(Tlams(desron) == before - 5, $"5 out of its magazines ({before} → {Tlams(desron)})");
            Assert.True(desron.Ships.All(s => s.Ammo["tlam"] >= 3 - (5 + ships - 1) / ships), "spread over its ships");
            Salvo salvo = sim.State.Salvos.Single();
            Assert.True(salvo.Count == 5 && salvo.GroupId == desron.Id && salvo.Hulls.Count == Math.Min(5, ships) && salvo.SideId == "blue" && salvo.BaseId == "vladivostok"
                        && salvo.SpeedKnots == 550 && salvo.Aircraft == 0, "one salvo, the group's");
            Assert.True(sim.State.Messages.Any(m => m.SideId == "blue" && m.Text.StartsWith("DESRON 15: 5 ") && m.Text.Contains("launched at Vladivostok from")), "told");
            Assert.True(desron.AtSea && GeoPoint.DistanceNm(desron.Position, where) < 0.01, "it stays where it is");
        });
    }

    // --- Arrival -----------------------------------------------------------------------------------------------------

    // Over the base the salvo is resolved as a stand-off strike: its SAM sites fire at each missile, the warheads through are the weight
    // (Power 64 each): stock (10 % x min(1, w/1000)), the depot's output; a report "Missile strike on Vladivostok" to both sides.
    public static void TheSalvoArrivesThroughTheBaseStrikes()
    {
        InWorld(sim =>
        {
            BaseDefinition vladivostok = sim.State.Definition.Base("vladivostok");
            Fill(sim, "vladivostok");
            Assert.True(sim.Strikes.SamsOver(vladivostok) > 0, $"(SAM sites over it: {sim.Strikes.SamsOver(vladivostok)})");
            TaskForce desron = AtSea(sim, "DESRON 15", 8);
            int fired = Math.Min(16, Tlams(desron));
            double fuel = PlaceFuel(sim, "vladivostok");
            sim.Missions.StrikeBase(desron, vladivostok, fired);
            Salvo salvo = sim.State.Salvos.Single();
            for (int i = 0; i < 200 && sim.State.Salvos.Contains(salvo); i++)
                sim.Strikes.FlySalvos(0.1);
            Assert.True(!sim.State.Salvos.Contains(salvo), "arrived");
            BaseStrikeWindow window = sim.State.StrikesTaken.Values.Single();
            int through = (int)Math.Round(window.Weight / 64);
            Assert.True(through <= fired && Math.Abs(window.Weight - through * 64) < 1e-6, $"the weight: 64 a missile through ({through} of {fired})");
            BattleReport report = sim.State.Reports.Last();
            Assert.True(report.Strike.StartsWith("Missile strike on Vladivostok") && report.Strike.Contains($"{fired - through} of {fired} missiles shot down") && report.MissileStrike
                        && report.Where.Contains("(missile strike)"), $"the report: {report.Strike}");
            Assert.True(report.Sides.TryGetValue("blue", out SideResult blue) && blue.Lost.Count == 0 && blue.Present.Any(p => p.Contains("DESRON 15")), "our ships that fired in it, none lost");
            double share = DepotStrikes.StockShare(window.Weight);
            Assert.InRange(PlaceFuel(sim, "vladivostok"), fuel * (1 - share) - 0.01, fuel * (1 - share) + 0.01, $"{share:P1} of its stock destroyed");
            Assert.True(DepotStrikes.Counts(window.Weight) == (DepotStrikes.CutOf(sim.State, "vladivostok") > 0), "its output cut when it counts");
            Assert.True(sim.State.Messages.Any(m => m.SideId == "red" && m.Text.StartsWith("Missile strike on Vladivostok")), "told to the enemy");
            Assert.True(DepotStrikes.StruckLately(sim.State, "vladivostok"), "the AI's defence of it starts");
        }, sams: true);
    }

    // Two salvos of 16 (1,024 each, no SAM site) within a day: 10 % of the stock in all, as two air strikes.
    public static void ShipSalvosShareTheStrikeWindow()
    {
        InWorld(sim =>
        {
            BaseDefinition vladivostok = sim.State.Definition.Base("vladivostok");
            Fill(sim, "vladivostok");
            TaskForce desron = AtSea(sim, "DESRON 15", 40);
            double fuel = PlaceFuel(sim, "vladivostok");
            for (int k = 0; k < 2; k++)
            {
                sim.Missions.StrikeBase(desron, vladivostok, 16);
                foreach (Salvo s in sim.State.Salvos.ToList())
                    sim.Strikes.Arrive(s);
                Assert.InRange(PlaceFuel(sim, "vladivostok"), fuel * 0.9 - 0.01, fuel * 0.9 + 0.01, $"salvo {k + 1}: 10 % in all");
                sim.State.Now = sim.State.Now.AddHours(2);
            }
        });
    }

    // --- The AI ----------------------------------------------------------------------------------------------------------

    private static void PlanNow(CampaignSim sim, SideAiState red, bool newDay = true)
    {
        if (newDay)
            DailyStrikeTests.AnyTimeToday(sim);
        red.LastBaseStrike = DateTime.MinValue;
        red.NextPlan = sim.State.Now;
        sim.Advance(sim.State.Now.AddMinutes(1));
    }

    // With no aircraft of its own to fly a base strike, the AI fires a group's land-attack missiles (at sea) at the player's depot (half
    // those in reach), as its day's base strike, remembered for the base's respite; none fired at it again while they fly; none from port.
    public static void TheAiStrikesFromTheSea()
    {
        InWorld(sim =>
        {
            SideAiState red = BaseDefenceTests.Red(sim);
            sim.State.Squadrons.RemoveAll(s => s.SideId == "red");
            TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
            foreach (Hull ship in frunze.Ships)
                ship.Ammo["tlam"] = 4;
            PlanNow(sim, red);
            Assert.True(!sim.State.Salvos.Any(s => s.SideId == "red"), "in port: none fired");
            AtSea(sim, "Frunze Group", 4);
            int load = Tlams(frunze);
            PlanNow(sim, red);
            Salvo salvo = sim.State.Salvos.FirstOrDefault(s => s.SideId == "red");
            Assert.True(salvo != null && salvo.GroupId == frunze.Id && sim.State.Definition.Base(salvo.BaseId).depot && sim.State.OwnerOf(salvo.BaseId) == "blue",
                        $"a salvo at our depot ({salvo?.BaseId}, {salvo?.Count})");
            Assert.True(salvo.Count == Math.Max(Commander.SeaStrikeLeast, BaseStrikes.UsualSalvo(load)) && Tlams(frunze) == load - salvo.Count, "half its missiles in reach, out of its magazines");
            Assert.True(red.StruckBases.ContainsKey(salvo.BaseId) && red.LastBaseStrikeDepot, "remembered as its base strike");
            red.StruckBases.Clear();
            red.LastBaseStrikeDepot = false;
            PlanNow(sim, red);
            Assert.True(sim.State.Salvos.Count(s => s.SideId == "red" && s.BaseId == salvo.BaseId) == 1, "not again while its missiles fly");
        });
    }

    // The AI fires an anti-ship-capable missile (the SS-N-3 of the game's Kyndas and Krestas) at a base only
    // above half the group's full load of it, 2 at least above that line; the player freely.
    public static void TheAiKeepsHalfItsAntiShipMissilesForShips()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        IUnitCatalog catalog = SnapshotCatalog.Load(definition.start.Year);
        var nav = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog), nav, catalog);
        TaskForce group = sim.State.TaskForces.First(t => t.SideId == "red" && t.Ships.Any(s => s.Ammo.Any(e => e.Value > 0 && BaseStrikes.LandAttack(catalog.Weapon(e.Key)) && catalog.Weapon(e.Key).Asuw)));
        string weapon = group.Ships.SelectMany(s => s.Ammo).First(e => e.Value > 0 && BaseStrikes.LandAttack(catalog.Weapon(e.Key))).Key;
        int full = group.Ships.Sum(s => Logistics.FullLoad(catalog.Ship(s.UnitIni), s).TryGetValue(weapon, out int n) ? n : 0);
        BaseDefinition target = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "blue").OrderBy(b => b.id, StringComparer.Ordinal).First();
        group.PortId = null;
        group.Position = GeoPoint.Offset(sim.State.Position(target), 0, 120);
        void SetAboard(int n)
        {
            foreach (Hull s in group.Ships)
                s.Ammo.Remove(weapon);
            Hull first = group.Ships.First(s => Logistics.FullLoad(catalog.Ship(s.UnitIni), s).ContainsKey(weapon));
            first.Ammo[weapon] = n;
        }
        int reserve = (int)Math.Ceiling(full / 2.0);
        SetAboard(full);
        Assert.True(full >= 4 && sim.Strikes.AiAllowance(group, target).TryGetValue(weapon, out int spare) && spare == full - reserve,
                    $"full ({full} {catalog.AmmoName(weapon)}): {full - reserve} to spare");
        SetAboard(reserve + 1);
        Assert.True(!sim.Strikes.AiAllowance(group, target).ContainsKey(weapon), "1 above the line: none");
        Assert.True(sim.Strikes.Fire(group, target, 4, out _, sim.Strikes.AiAllowance(group, target)) != null, "the AI's fire refused");
        SetAboard(reserve + 1);
        group.SideId = "blue";
        BaseDefinition red = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "red").OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), group.Position)).First();
        group.Position = GeoPoint.Offset(sim.State.Position(red), 0, 120);
        Assert.True(sim.Strikes.Fire(group, red, reserve + 1, out _) == null, "the player's: freely, every round");
    }

    // One base strike a day, by air or from the sea: after an air base strike today no sea strike; after a sea strike no air one;
    // two groups in reach don't both fire the same day.
    public static void SeaStrikesCountInTheDayslimit()
    {
        InWorld(sim =>
        {
            SideAiState red = BaseDefenceTests.Red(sim);
            // (No aircraft of its own at first: its Tu-16s held back, put at Longtian later.)
            Squadron badgers = sim.State.Squadrons.First(s => s.Name == "Cam Ranh Air Group");
            sim.State.Squadrons.RemoveAll(s => s.SideId == "red");
            TaskForce frunze = AtSea(sim, "Frunze Group", 4), minsk = AtSea(sim, "Minsk Group", 4, nm: 40);
            // An air base strike flown today: no sea strike.
            DailyStrikeTests.AnyTimeToday(sim);
            red.StrikesToday[Commander.BaseStrike].Flown = 1;
            PlanNow(sim, red, newDay: false);
            Assert.True(!sim.State.Salvos.Any(s => s.SideId == "red"), "an air base strike today: no sea strike");
            // A new day: one group fires, the other doesn't, even planned again the same day.
            PlanNow(sim, red);
            Assert.True(sim.State.Salvos.Where(s => s.SideId == "red").Select(s => s.GroupId).Distinct().Count() == 1, "one sea strike");
            red.StruckBases.Clear();
            red.LastBaseStrikeDepot = false;
            PlanNow(sim, red, newDay: false);
            Assert.True(sim.State.Salvos.Where(s => s.SideId == "red").Select(s => s.GroupId).Distinct().Count() == 1, "the other group in reach doesn't fire the same day");
            // Its bombers now in reach of our depot at Tsoying: no air base strike that day either.
            badgers.BaseId = "longtian";
            sim.State.Squadrons.Add(badgers);
            sim.State.StockOf("longtian").Add("bomb", 500);
            sim.State.StockOf("longtian").JetFuelT += 1000;
            red.StruckBases.Clear();
            PlanNow(sim, red, newDay: false);
            Assert.True(!red.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.StrikeBase), "a sea strike today: no air base strike");
            // (Control: the next day its bombers strike.)
            red.StruckBases.Clear();
            PlanNow(sim, red);
            Assert.True(red.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.StrikeBase) || sim.State.Salvos.Count(s => s.SideId == "red") > 1, "(the next day, a base strike again)");
        });
    }

    // --- Fog -------------------------------------------------------------------------------------------------------------------

    // Under the fog an enemy group's salvo tells the player nothing of the group: not shown until its missiles are seen, and the strike's
    // report (its present and lost lines), messages and the campaign log name the missiles and the distance they came from, never the group.
    public static void TheFogHidesTheLaunchingGroup()
    {
        InWorld(sim =>
        {
            sim.State.Definition.fogOfWar = true;
            TaskForce frunze = AtSea(sim, "Frunze Group", 4);
            BaseDefinition yokosuka = sim.State.Definition.Base("yokosuka");
            Assert.True(sim.Strikes.Fire(frunze, yokosuka, 8, out _) == null, "(fired)");
            Salvo salvo = sim.State.Salvos.Single();
            Assert.True(!SalvoView.Known(sim.State, salvo) && SalvoView.Of(sim.State, sim.Catalog, salvo) == null, "not known until seen");
            Assert.True(!sim.State.Messages.Any(m => m.SideId == "blue" && m.Text.Contains(frunze.Name)), "the launch not told to us");
            sim.Strikes.Arrive(salvo);
            Assert.True(!sim.State.Messages.Any(m => m.SideId == "blue" && m.Text.Contains(frunze.Name)) && sim.State.Messages.Any(m => m.SideId == "blue" && m.Text.StartsWith("Missile strike on Yokosuka")),
                        "the strike told, the group not named");
            BattleReport report = sim.State.Reports.Last();
            string lines = string.Join(" | ", report.Sides.Values.SelectMany(s => s.Present.Concat(s.Lost)));
            Assert.True(report.MissileStrike && !lines.Contains(frunze.Name) && !lines.Contains(sim.Catalog.DisplayName(frunze.Ships[0].UnitIni)), $"the report doesn't show it ({lines})");
            string log = string.Join(" | ", sim.State.Log.Losses.Concat(sim.State.Log.Kills).Select(e => $"{e.Name} {e.Class} {e.Unit} {e.Place} {e.Event} {e.Credit}"));
            Assert.True(!log.Contains(frunze.Name), $"nor the log ({log})");
            Assert.True(sim.State.Messages.Any(m => m.SideId == "red" && m.Text.StartsWith($"{frunze.Name}: Missile strike on Yokosuka")), "the attacker told its own");
            // ((Audit L43) Our copy and our report: not how far off they were fired, nor the missile, never identified; the attacker's both.)
            string weapon = sim.Catalog.AmmoName(salvo.Weapon);
            SideMessage ours = sim.State.Messages.Last(m => m.SideId == "blue" && m.Text.StartsWith("Missile strike on Yokosuka"));
            Assert.True(!ours.Text.Contains("launched from") && !ours.Text.Contains(weapon) && !report.Strike.Contains("launched from") && ours.Text.Contains("missiles shot down"),
                        $"our copy hides the distance and the weapon ({ours.Text})");
            Assert.True(sim.State.Messages.Any(m => m.SideId == "red" && m.Text.Contains($"{weapon} launched from")), "the attacker's names both");
        });
    }

    // --- The save --------------------------------------------------------------------------------------------------------------

    // A group's salvo in flight saves and loads (its group and ships: fields with defaults, no format change), and lands after the load.
    public static void ASalvoInFlightSavesAndLoads()
    {
        InWorld(sim =>
        {
            TaskForce desron = AtSea(sim, "DESRON 15", 2);
            sim.Missions.StrikeBase(desron, sim.State.Definition.Base("vladivostok"), 3);
            Salvo salvo = sim.State.Salvos.Single();
            var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Salvo", CampaignTime = sim.State.Now };
            string saved = CampaignSave.Write(sim.State, header);
            CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
            Assert.True(loaded != null && refused == null, $"loaded ({refused})");
            Salvo back = loaded.Salvos.Single();
            Assert.True(back.GroupId == desron.Id && back.Hulls.SequenceEqual(salvo.Hulls) && back.Count == 3 && back.Weapon == "tlam", "its group and ships");
            Assert.True(CampaignSave.Write(loaded, header) == saved && CampaignSave.FormatVersion == 6, "saved again the same; no format change (6 since rework P1)");
            var resumed = new CampaignSim(loaded, sim.Nav, sim.Catalog);
            for (int i = 0; i < 200 && loaded.Salvos.Count > 0; i++)
                resumed.Strikes.FlySalvos(0.1);
            Assert.True(loaded.Salvos.Count == 0 && loaded.Reports.Last().Strike?.StartsWith("Missile strike on Vladivostok") == true, "it lands after the load");
        });
    }

    // --- Which ships, and the probe ----------------------------------------------------------------------------------------------

    // (The N5b report) Each playable campaign at its start with the game's units of its year: the ships that carry land-attack missiles, their
    // load. And one typical salvo of each type on a depot (the weight, the stock lost, the output cut). Printed.
    public static void ProbeShipsAndSalvos()
    {
        foreach (string folder in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(folder));
            IUnitCatalog catalog = SnapshotCatalog.Load(definition.start.Year);
            CampaignState state = StateFactory.Create(definition, catalog);
            Console.WriteLine($"    {folder}:");
            var byClass = state.TaskForces.SelectMany(t => t.Ships.Select(s => (Group: t, Ship: s)))
                .Select(x => (x.Group, x.Ship, Load: x.Ship.Ammo.Where(e => e.Value > 0 && BaseStrikes.LandAttack(catalog.Weapon(e.Key))).ToList()))
                .Where(x => x.Load.Count > 0).ToList();
            if (byClass.Count == 0)
                Console.WriteLine("      none");
            foreach (var g in byClass.GroupBy(x => (x.Group.SideId, x.Ship.UnitIni)).OrderBy(g => g.Key.SideId).ThenBy(g => g.Key.UnitIni))
                Console.WriteLine($"      {g.Key.SideId,-5} {catalog.DisplayName(g.Key.UnitIni),-34} x{g.Count()}  "
                                  + string.Join(", ", g.First().Load.Select(e => $"{e.Value} {catalog.AmmoName(e.Key)} ({e.Key})")) + $"  ({string.Join(", ", g.Select(x => x.Ship.Name).Take(5))})");
        }
        CampaignDefinition pacific = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        IUnitCatalog units = SnapshotCatalog.Load(pacific.start.Year);
        CampaignState start = StateFactory.Create(pacific, units);
        double stockT = new[] { "vladivostok" }.Concat(pacific.bases.Where(b => b.port == "vladivostok").Select(b => b.id)).Sum(id => DepotStrikes.TonnesOf(units, start.StockOf(id)));
        Console.WriteLine($"    Vladivostok (Pacific 1985 start) holds {stockT:N0} t with its place");
        foreach (var (what, weapon, count) in new[] { ("4 UGM-109C (half an SSN's 8)", "usn_ugm-109c", 4), ("8 UGM-109C (an SSN)", "usn_ugm-109c", 8),
                                                      ("16 UGM-109C (two SSNs)", "usn_ugm-109c", 16), ("2 SS-N-3 (a Kresta I's spare)", "wp_ss-n-3b", 2),
                                                      ("4 SS-N-3 (a Kynda's spare)", "wp_ss-n-3b", 4), ("8 SS-N-3 (an Echo II, player)", "wp_ss-n-3", 8) })
        {
            WeaponSpec spec = units.Weapon(weapon);
            double w = count * spec.Power, share = DepotStrikes.StockShare(w);
            Console.WriteLine($"      {what,-34} weight {w,5:0}  stock {share,6:P1} = {share * stockT,7:N0} t  output {(DepotStrikes.Counts(w) ? $"−{DepotStrikes.CutPerStrike:P0}" : "none")}");
        }
    }
}
