using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;

// A base's real defences: stored at the war's start, standing in played battles from the fields, killed by strikes,
// bought by whoever commands the base, gone with the base.
internal static class BaseDefencesTests
{
    private const string Hawk = Invasions.HawkLauncher;

    private static readonly DefenceOffer Nike = new DefenceOffer { unit = "usa_sam_site_nike_hercules", name = "Nike Hercules", tier = "long" };
    private static readonly DefenceOffer HawkOffer = new DefenceOffer { unit = Hawk, name = "Hawk battery", tier = "hawk" };
    private static readonly DefenceOffer Radar = new DefenceOffer { unit = "usa_radar_tps-43", name = "AN/TPS-43", tier = "radar" };
    private static readonly DefenceOffer Vulcan = new DefenceOffer { unit = "usa_aaa_vulcan", name = "M163 Vulcan", tier = "aa" };
    private static readonly DefenceOffer Howitzer = new DefenceOffer { unit = "usa_spa_m110a1", name = "M110 203 mm", tier = "coastal" };

    // The base defence world, with the US's catalogue.
    private static CampaignSim World()
    {
        CampaignSim sim = BaseDefenceTests.World();
        sim.State.Definition.ground.defences["US"] = new List<DefenceOffer> { Nike, HawkOffer, Radar, Vulcan, Howitzer };
        sim.State.Points["blue"] = 5000;
        return sim;
    }

    private static BaseDefinition B(CampaignSim sim, string id) => sim.State.Definition.Base(id);

    private static string Key(CampaignSim sim, string id) => sim.Invasions.PlaceKey(B(sim, id));

    private static BaseDefender Add(CampaignSim sim, string baseId, string unit, bool bought = true)
    {
        var d = new BaseDefender { Id = sim.State.NextDefenderId(), SideId = sim.State.OwnerOf(baseId), UnitIni = unit, Kind = Invasions.KindOf(unit), Bought = bought };
        string key = Key(sim, baseId);
        if (!sim.State.Defenders.ContainsKey(key))
            sim.State.Defenders[key] = new List<BaseDefender>();
        sim.State.Defenders[key].Add(d);
        return d;
    }

    private static void Fill(CampaignSim sim, string baseId, string unit, int upTo)
    {
        while (sim.Invasions.PlacesUsed(B(sim, baseId)) < upTo)
            Add(sim, baseId, unit);
    }

    // --- Stored -----------------------------------------------------------------------------------------------------

    // Each place's automatic set is stored once at the start, on both sides, batteries first, each with its own id; troops are not; then fixed, whatever the stocks do.
    public static void TheAutomaticSetIsStoredAtTheStartThenFixed()
    {
        CampaignSim sim = World();
        Assert.True(sim.State.DefendersSeeded, "seeded for a new campaign");
        BaseDefinition sasebo = B(sim, "sasebo"), zhoushan = B(sim, "zhoushan");
        BaseDefenceTests.Stock(sim, "sasebo", 1);
        IReadOnlyList<BaseDefender> stored = sim.Invasions.StoredAt(sasebo);
        Assert.True(stored.Count == 6 && stored.Take(4).All(d => d.IsBattery && !d.Bought) && stored.Skip(4).All(d => d.Kind == DefenderKind.Sam && d.SideId == "blue"), $"4 batteries, 2 SAM sites ({stored.Count})");
        Assert.True(stored.Select(d => d.Id).Distinct().Count() == 6 && sim.Invasions.DefendersOf(sasebo).Count == 9 && sim.Invasions.DefendersOf(sasebo).Skip(6).Contains("usa_mbt_m60"), "each its own id; the troops come after them, not stored");
        Assert.True(sim.Invasions.StoredAt(zhoushan).Count > 0 && sim.Invasions.StoredAt(zhoushan).All(d => d.SideId == "red"), "the enemy's too");
        BaseStock stock = sim.State.StockOf("sasebo");
        stock.Clear();
        Assert.True(sim.Invasions.BatteriesOf(sasebo).Count == 4, "its batteries don't follow its stocks now");
    }

    // A place's store goes by its main base: an airfield beside a port shares it, and is listed once.
    public static void AnAirfieldBesideAPortSharesItsStore()
    {
        CampaignSim sim = World();
        BaseDefinition longtian = B(sim, "longtian"), fuzhou = B(sim, "fuzhou");
        Assert.True(sim.Invasions.PlaceKey(longtian) == "fuzhou" && sim.Invasions.StoredAt(longtian) == sim.Invasions.StoredAt(fuzhou) && !sim.State.Defenders.ContainsKey("longtian"), "one store, under the port");
    }

    // A state whose places were never seeded (DefendersSeeded false, no Defenders) is seeded once as the sim opens it, from today's derivation
    // less the land units down lately; those are off the list unless troops. ((Rework P1) It was a format 4 save's, whose migration went with
    // the saves from before the enemy rework, refused now; the seeding as the sim opens such a state (Invasions.SeedAfterLoad) stays.)
    public static void AnUnseededStateIsSeededOnceLessItsLosses()
    {
        CampaignSim sim = World();
        BaseDefenceTests.Stock(sim, "zhoushan", 1);
        DateTime until = sim.State.Now.AddHours(10);
        sim.State.LandUnitsLost.Add(new LandUnitLoss { BaseId = "zhoushan", UnitIni = "pla_hy-2_launcher", Until = until });
        sim.State.LandUnitsLost.Add(new LandUnitLoss { BaseId = "zhoushan", UnitIni = "pla_lt_type_63", Until = until });
        string json = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name });
        JObject root = JObject.Parse(json);
        ((JObject)root["State"]).Remove("Defenders");
        ((JObject)root["State"]).Remove("DefendersSeeded");
        CampaignState state = CampaignSave.Read(root.ToString(), sim.State.Definition, out _, out string refused);
        Assert.True(state != null, $"read ({refused})");
        Assert.True(!state.DefendersSeeded && state.Defenders.Count == 0, "not seeded yet");
        var loaded = new CampaignSim(state, TestWorld.Nav, sim.Catalog);
        BaseDefinition zhoushan = state.Definition.Base("zhoushan");
        Assert.True(state.DefendersSeeded && loaded.Invasions.BatteriesOf(zhoushan).Count == 3 && loaded.Invasions.StoredAt(zhoushan).Count == 5, $"the one down isn't stored ({loaded.Invasions.StoredAt(zhoushan).Count})");
        Assert.True(state.LandUnitsLost.Count == 1 && state.LandUnitsLost[0].UnitIni == "pla_lt_type_63", "only the troops' loss is left, for 48 h");
        Assert.True(loaded.Invasions.DefendersOf(zhoushan).Count == 5 + 3 - 1, "the troop still down");
        int seeded = state.Defenders.Values.Sum(l => l.Count);
        loaded.Invasions.SeedAfterLoad();
        Assert.True(state.Defenders.Values.Sum(l => l.Count) == seeded, "once only");
    }

    // Every reader goes through the store: a battery and a SAM site gone are gone for the landing, the capture and the text alike.
    public static void EveryReaderGoesThroughTheStore()
    {
        CampaignSim sim = World();
        BaseDefenceTests.Stock(sim, "fuzhou", 1);
        BaseDefinition fuzhou = B(sim, "fuzhou");
        int assault = sim.Invasions.AssaultDefenders(fuzhou).Count, left = sim.Invasions.LandUnitsLeft(fuzhou);
        string before = sim.Invasions.DescribeAshore(fuzhou);
        Assert.True(before.StartsWith("4 anti-ship batteries, 1 SAM site"), before);
        sim.State.Defenders["fuzhou"].RemoveAll(d => d.Kind == DefenderKind.Sam);
        sim.State.Defenders["fuzhou"].RemoveAt(0);
        Assert.True(sim.Invasions.AssaultDefenders(fuzhou).Count == assault - 2 && sim.Invasions.LandUnitsLeft(fuzhou) == left - 2, "the assault's and the capture's count");
        Assert.True(sim.Invasions.DescribeAshore(fuzhou).StartsWith("3 anti-ship batteries, 0 SAM sites"), sim.Invasions.DescribeAshore(fuzhou));
        Assert.True(sim.Invasions.DescribeDefenceTypes(fuzhou).StartsWith("3 anti-ship batteries ("), sim.Invasions.DescribeDefenceTypes(fuzhou));
        Assert.True(sim.Strikes.SamSitesOver(fuzhou).All(s => s.At != fuzhou), "its SAM sites over it gone");
    }

    // A rated SAM is a launcher: radars and fire-control units fire at nothing; SA-10, SA-11, SA-13 reach their own.
    public static void RadarsFireAtNothingAndSamsReachTheirOwn()
    {
        foreach (string unit in new[] { "usa_mim-23_fcr", "usa_mim-23_radar", "wp_sa-6_straightflush", "wp_sa-4_pathand", "wp_sa-11_radar", "wp_sa-5_squarepair", "wp_sa-10_flaplid", "usa_radar_tps-43", "wp_p-18_radar" })
            Assert.True(Invasions.LandRating(unit) == (0, 0) && !Invasions.SamSite(unit) && Invasions.KindOf(unit) == DefenderKind.Radar, unit);
        Assert.True(Invasions.SamSite(Hawk) && Invasions.SamRangeNm(Hawk) == 20, "Hawk's launcher a SAM site, 20 nm");
        Assert.True(Invasions.SamRangeNm("wp_sam_site_sa-10") == 40 && Invasions.SamRangeNm("wp_sa-11_launcher") == 19 && Invasions.SamRangeNm("wp_sa-13_launcher") == 3, "their own reach");
    }

    // --- Battles ------------------------------------------------------------------------------------------------------

    private static (BattlePlan Plan, Engagement Engagement) Battle(CampaignSim sim, string nearBase, double nm)
    {
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        BaseDefenceTests.Out(sim, desron, nearBase, nm);
        var engagement = new Engagement { Id = 7001, Point = desron.Position, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now, Ranges = ContactRanges.OpenSea };
        engagement.Contacts.Add(desron);
        return (sim.Battles.Plan(engagement, new Deployment { TaskForces = { desron } }), engagement);
    }

    // A field placed in a battle the player fights stands its stored units, troops only within 25 nm, a place never twice; the auto-resolve's plan hasn't them.
    public static void AFieldInABattleBringsItsStoredUnits()
    {
        CampaignSim sim = World();
        BaseDefenceTests.Stock(sim, "fuzhou", 1);
        var (plan, _) = Battle(sim, "fuzhou", 15);
        BaseDefinition cck = sim.State.Definition.bases.First(b => b.name == "Ching Chuan Kang AB");
        Assert.True(plan.Units.All(u => u.BaseId != cck.id), "not in the plan as made (auto-resolve keeps 25 nm)");
        int near = plan.Units.Count(u => u.Kind == BattleUnitKind.Land && u.BaseId == "fuzhou");
        sim.Battles.PlaceFields(plan);
        List<BattleUnit> stands = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.BaseId == cck.id).ToList();
        int stored = sim.Invasions.StoredAt(cck).Count;
        Assert.True(stored > 0 && stands.Count == stored && stands.All(u => u.DefenderId != 0 && !sim.Nav.IsWater(u.Position)), $"its {stored} stored units on land ({stands.Count})");
        Assert.True(stands.Select(u => u.Tag).Distinct().Count() == stands.Count, "each its own tag");
        Assert.True(plan.Units.Count(u => u.Kind == BattleUnitKind.Land && u.BaseId == "fuzhou") == near, "the place within 25 nm not stood twice");
    }

    // ((1.0.1 d2-portdef: only the ground installations within 100 nm spawn) A port with no field beside it: its stored units stand in a battle
    // played 60 nm off (beyond 25 nm, where only the near battle stood them), on land, under their ids, no troops; 130 nm off, none; the auto-resolve's plan has none.
    public static void APortsStoreStandsWithin100Nm()
    {
        foreach (double nm in new[] { 60.0, 130.0 })
        {
            CampaignSim sim = World();
            BaseDefinition port = sim.State.Definition.bases.First(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == "red" && sim.State.Definition.ColocatedAirfield(b) == null
                                                                         && sim.Invasions.StoredAt(b).Count > 0);
            var (plan, engagement) = Battle(sim, port.id, nm);
            Assert.True(plan.Units.All(u => u.BaseId != port.id), $"{port.id} {nm} nm: none in the plan as made (auto-resolve)");
            // ((2c) Fields and ports together, nearest first: the nearest places fill the 60-unit cap first.)
            List<BaseDefinition> fields = BattleFields.InReach(sim.State, engagement);
            List<BaseDefinition> sources = sim.Battles.DefenceSources(engagement, fields);
            List<double> nms = sources.Select(b => GeoPoint.DistanceNm(fields.Contains(b) ? BattleFields.PlaceOf(b) : sim.State.Position(b), engagement.Point)).ToList();
            Assert.True(nms.Zip(nms.Skip(1), (a, b) => a <= b).All(x => x) && sources.Contains(port) == (nm <= Battles.PortDefencesNm)
                        && fields.All(sources.Contains), $"{port.id} {nm} nm: nearest first ({string.Join(", ", sources.Select((b, i) => $"{b.id} {nms[i]:0}"))})");
            sim.Battles.PlaceFields(plan);
            List<BattleUnit> stands = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.BaseId == port.id).ToList();
            int stored = sim.Invasions.StoredAt(port).Count;
            if (nm <= Battles.PortDefencesNm)
                Assert.True(stands.Count == stored && stands.All(u => u.FromField && u.DefenderId != 0 && !sim.Nav.IsWater(u.Position)), $"{port.id} {nm} nm: its {stored} stored units on land ({stands.Count})");
            else
                Assert.True(stands.Count == 0, $"{port.id} {nm} nm: none ({stands.Count})");
        }
    }

    // ((Anti-ship batteries stood at Sokol AB, 37 nm inland of Korsakov; the far battle only, port and field more than 16 nm apart) A battle
    // 100 nm south of Korsakov, beyond 25 nm of both bases, that brings Sokol's field: the place's anti-ship batteries and its coastal gun stand round the port, its SAM sites, AA gun
    // and radar round the field; every stored unit once, in the store's order, under its own id; the contact line names the port for the batteries, with its own distance (fog off,
    // and from a sighting with fog on). With more than the battle's cap in the store, each one stands or is reported left out. Qingdao and Liuting, 12 nm apart: all round the field,
    // as before. The near battle at Korsakov: all round the port, as before.
    public static void AFarFieldsBatteriesStandAtItsPort()
    {
        // (The frozen test campaign with the pairs as both Pacific campaigns have them: Sokol AB Korsakov's field, marked colocated, 37 nm off; Liuting Qingdao's, 12 nm off.)
        CampaignDefinition real = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        Assert.True(real.ColocatedPort(real.Base("sokol"))?.id == "korsakov" && real.ColocatedPort(real.Base("liuting"))?.id == "qingdao", "(the campaign's pairs)");
        // (Printed: the pairs the rule touches in each campaign.)
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising", "black_sea_1985_tutorial" })
        {
            CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Campaign(id));
            Console.WriteLine($"    {id}: " + string.Join(", ", campaign.bases.Where(b => campaign.ColocatedPort(b) != null)
                .Select(b => (Field: b, Port: campaign.ColocatedPort(b), Nm: GeoPoint.DistanceNm(BattleFields.PlaceOf(b), new GeoPoint(campaign.ColocatedPort(b).lat, campaign.ColocatedPort(b).lon))))
                .Where(x => x.Nm > Battles.DefenceSplitNm).OrderByDescending(x => x.Nm).Select(x => $"{x.Field.name}/{x.Port.name} {x.Nm:0.0}")));
        }
        CampaignSim World()
        {
            CampaignSim made = TestWorld.NewSim(campaign =>
            {
                campaign.ground.garrisons["China"] = new List<string> { "pla_hy-2_launcher", "pla_hy-1_launcher" };
                campaign.ground.garrisons["Soviet"] = new List<string> { "wp_asc_rubezh", "wp_asc_redut" };
                campaign.ground.airDefence["China"] = new List<string> { "wp_sam_site_sa-2" };
                campaign.ground.airDefence["Soviet"] = new List<string> { "wp_sam_site_sa-3", "wp_sa-8_launcher" };
                campaign.ground.troops["China"] = new List<string> { "pla_lt_type_63", "pla_aaa_type65", "pla_apc_type63" };
                campaign.ground.troops["Soviet"] = new List<string> { "wp_mbt_t-72a", "wp_zsu-57", "wp_lt_pt-76" };
                campaign.Base("sokol").port = "korsakov";
                campaign.Base("sokol").colocated = true;
                campaign.Base("liuting").port = "qingdao";
            });
            made.State.TaskForces.RemoveAll(t => t.AtSea);
            return made;
        }
        CampaignSim sim = World();
        BaseDefenceTests.Stock(sim, "korsakov", 1);
        BaseDefinition korsakov = B(sim, "korsakov"), sokol = B(sim, "sokol");
        GeoPoint port = sim.State.Position(korsakov), field = BattleFields.PlaceOf(sokol);
        Assert.True(GeoPoint.DistanceNm(port, field) > Battles.DefenceSplitNm && sim.Invasions.PlaceKey(sokol) == "korsakov", "(one place, port and field more than 16 nm apart)");
        Add(sim, "korsakov", "usa_spa_m110a1");
        Add(sim, "korsakov", "wp_zsu-57");
        Add(sim, "korsakov", "wp_p-18_radar");
        List<BaseDefender> stored = sim.Invasions.StoredAt(sokol).ToList();
        bool Battery(string unit) => Invasions.KindOf(unit) == DefenderKind.AntiShip || Invasions.KindOf(unit) == DefenderKind.CoastalGun;
        Assert.True(stored.Count(d => d.IsBattery) >= 2 && stored.Any(d => d.Kind == DefenderKind.CoastalGun) && stored.Any(d => d.Kind == DefenderKind.Sam) && stored.Any(d => d.Kind == DefenderKind.AaGun)
                    && stored.Any(d => d.Kind == DefenderKind.Radar), $"(the store has every kind: {string.Join(", ", stored.Select(d => d.Kind))})");
        var (plan, engagement) = Battle(sim, "korsakov", 100);
        Assert.True(GeoPoint.DistanceNm(engagement.Point, port) > Invasions.BattleDefencesNm && GeoPoint.DistanceNm(engagement.Point, field) > Invasions.BattleDefencesNm, "(beyond 25 nm of both)");
        sim.Battles.PlaceFields(plan);
        List<BattleUnit> far = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.FromField && u.BaseId == "sokol").ToList();
        Assert.True(far.Select(u => u.DefenderId).SequenceEqual(stored.Select(d => d.Id)) && far.Select(u => u.UnitIni).SequenceEqual(stored.Select(d => d.UnitIni)),
                    $"every stored unit once, in the store's order, under its id ({far.Count} for {stored.Count})");
        Assert.True(far.Where(u => Battery(u.UnitIni)).All(u => GeoPoint.DistanceNm(u.Position, port) <= Battles.LandSpotNm + 0.5),
                    $"the batteries and the coastal gun round the port ({string.Join(", ", far.Where(u => Battery(u.UnitIni)).Select(u => $"{GeoPoint.DistanceNm(u.Position, port):0.0}"))} nm)");
        Assert.True(far.Where(u => !Battery(u.UnitIni)).All(u => GeoPoint.DistanceNm(u.Position, field) <= Battles.LandSpotNm + 0.5),
                    $"the SAM sites, the AA gun and the radar round the field ({string.Join(", ", far.Where(u => !Battery(u.UnitIni)).Select(u => $"{GeoPoint.DistanceNm(u.Position, field):0.0}"))} nm)");
        Assert.True(far.All(u => !sim.Nav.IsWater(u.Position)) && far.Select(u => u.Tag).Distinct().Count() == far.Count
                    && !far.Where((u, i) => far.Skip(i + 1).Any(o => GeoPoint.DistanceNm(u.Position, o.Position) < 0.05)).Any(), "each on land, on its own spot");
        Assert.True(!plan.LandUnitsLeftOut.Any(x => x.StartsWith("Sokol AB")), "none left out");
        var (theirs, _) = sim.Battles.DefencesAshore(engagement, "blue");
        Assert.True(theirs != null && System.Text.RegularExpressions.Regex.IsMatch(theirs, @"Korsakov's defences, \d+ nm off \([^)]*anti-ship batter[^)]*\)[^)]*coastal gun\), and Sokol AB's, \d+ nm off \([^)]*SAM site")
                    && !System.Text.RegularExpressions.Regex.IsMatch(theirs, @"Sokol AB's, \d+ nm off \([^S]*anti-ship"), theirs);
        Console.WriteLine($"    {theirs}");
        sim.State.Definition.fogOfWar = true;
        Assert.True(sim.Battles.DefencesAshore(engagement, "blue").Theirs == null, "(fog on, no sighting: not named)");
        sim.State.IntelOf("blue").Bases[sim.Invasions.PlaceKey(sokol)] = sim.Invasions.Survey(sokol);
        string seen = sim.Battles.DefencesAshore(engagement, "blue").Theirs;
        Assert.True(seen != null && seen.Contains("Korsakov's defences") && seen.Contains("and Sokol AB's"), $"from a sighting: {seen}");
        sim.State.Definition.fogOfWar = false;

        // Past the battle's cap: each stored unit stands or is reported, none twice.
        for (int i = 0; i < 70; i++)
            Add(sim, "korsakov", "wp_p-18_radar");
        stored = sim.Invasions.StoredAt(sokol).ToList();
        var (crowded, _) = Battle(sim, "korsakov", 100);
        sim.Battles.PlaceFields(crowded);
        List<BattleUnit> stood = crowded.Units.Where(u => u.Kind == BattleUnitKind.Land && u.FromField && u.BaseId == "sokol").ToList();
        int left = crowded.LandUnitsLeftOut.Count(x => x.StartsWith("Sokol AB: "));
        Assert.True(left > 0 && stood.Count + left == stored.Count && stood.Select(u => u.DefenderId).Distinct().Count() == stood.Count, $"{stood.Count} stand, {left} left out, of {stored.Count}");
        Assert.True(stood.Where(u => Battery(u.UnitIni)).All(u => GeoPoint.DistanceNm(u.Position, port) <= Battles.LandSpotNm + 0.5) && stood.Count(u => Battery(u.UnitIni)) == stored.Count(d => d.IsBattery),
                    "the batteries, first in the store, all at the port");

        // A pair closer than 16 nm: all round the field, as before.
        CampaignSim other = World();
        BaseDefenceTests.Stock(other, "qingdao", 1);
        BaseDefinition liuting = B(other, "liuting");
        Assert.True(other.Invasions.PlaceKey(liuting) == "qingdao" && GeoPoint.DistanceNm(other.State.Position(B(other, "qingdao")), BattleFields.PlaceOf(liuting)) <= Battles.DefenceSplitNm, "(Qingdao and Liuting: 12 nm)");
        var (near, nearEngagement) = Battle(other, "qingdao", 100);
        other.Battles.PlaceFields(near);
        List<BattleUnit> together = near.Units.Where(u => u.Kind == BattleUnitKind.Land && u.FromField && u.BaseId == "liuting").ToList();
        Assert.True(together.Any(u => Battery(u.UnitIni)) && together.All(u => GeoPoint.DistanceNm(u.Position, BattleFields.PlaceOf(liuting)) <= Battles.LandSpotNm + 0.5),
                    $"Liuting: all {together.Count} round the field");
        string line = other.Battles.DefencesAshore(nearEngagement, "blue").Theirs;
        Assert.True(line != null && line.Contains("Qingdao-Liuting AB's defences") && !line.Contains("Qingdao's"), line);

        // The near battle: all round the place's first base, as before.
        CampaignSim close = World();
        BaseDefenceTests.Stock(close, "korsakov", 1);
        var (atPort, _) = Battle(close, "korsakov", 15);
        close.Battles.PlaceFields(atPort);
        List<BattleUnit> all = atPort.Units.Where(u => u.Kind == BattleUnitKind.Land && u.SideId == "red" && u.DefenderId != 0 && (u.BaseId == "korsakov" || u.BaseId == "sokol")).ToList();
        Assert.True(all.Count == close.Invasions.StoredAt(B(close, "korsakov")).Count && all.All(u => !u.FromField && GeoPoint.DistanceNm(u.Position, close.State.Position(B(close, "korsakov"))) <= Battles.LandSpotNm + 0.5),
                    $"within 25 nm of the port: all {all.Count} round it");
    }

    // At most 60 land units: the nearest place first, what is left out named on the contact line and logged.
    public static void AtMostSixtyLandUnits()
    {
        CampaignSim sim = World();
        var (plan, engagement) = Battle(sim, "fuzhou", 15);
        BaseDefinition cck = sim.State.Definition.bases.First(b => b.name == "Ching Chuan Kang AB");
        for (int i = 0; i < 70; i++)
            Add(sim, cck.id, "usa_radar_tps-43");
        var (_, ours) = sim.Battles.DefencesAshore(engagement, "blue");
        Assert.True(ours != null && ours.Contains("Left out, no room for them: Ching Chuan Kang AB's"), ours);
        sim.Battles.PlaceFields(plan);
        Assert.True(plan.Units.Count(u => u.Kind == BattleUnitKind.Land) <= Battles.MostLandUnits, $"{plan.Units.Count(u => u.Kind == BattleUnitKind.Land)} land units");
        Assert.True(plan.LandUnitsLeftOut.Count > 0, "those left out logged");
    }

    // An enemy field beyond 25 nm is named only where we have a sighting, by that sighting; and a contact near one names its own.
    public static void AnEnemyFieldIsNamedOnlyWhereSeen()
    {
        CampaignSim sim = World();
        sim.State.Definition.fogOfWar = true;
        BaseDefinition longtian = B(sim, "longtian");
        GeoPoint point = GeoPoint.Offset(sim.State.Position(longtian), 45, 120);
        var engagement = new Engagement { Id = 7002, Point = point, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now, Ranges = ContactRanges.OpenSea };
        var (none, _) = sim.Battles.DefencesAshore(engagement, "blue");
        Assert.True(none == null || !none.Contains("Longtian"), $"unseen: {none}");
        sim.Invasions.NoteDefences(engagement);
        Assert.True(sim.Invasions.Known("blue", longtian) == null, "and not marked as seen by the contact");
        sim.State.IntelOf("blue").Bases[sim.Invasions.PlaceKey(longtian)] = sim.Invasions.Survey(longtian);
        var (seen, _) = sim.Battles.DefencesAshore(engagement, "blue");
        // (Fuzhou and Longtian are 16.2 nm apart: the battery by the port, the SAM site by the field, each named with its distance.)
        Assert.True(seen != null && seen.Contains("Fuzhou's defences, 113 nm off (1 anti-ship battery") && seen.Contains("Longtian AB's, 120 nm off (1 SAM site") && !seen.Contains("ground unit"), $"seen: {seen}");
    }

    // A Hawk battery is one purchase, one place, one SAM site: its parts within reach of its radar, moved together, lost with its guidance radar or last launcher, once.
    public static void AHawkBatteryIsOneUnit()
    {
        CampaignSim sim = World();
        BaseDefinition sasebo = B(sim, "sasebo");
        sim.State.Defenders["sasebo"].Clear();
        BaseDefender battery = Add(sim, "sasebo", Hawk);
        Assert.True(sim.Invasions.PlacesUsed(sasebo) == 1 && sim.Invasions.SamSitesAt(sasebo) == 1 && sim.Strikes.SamsOver(sasebo) >= 1, "one place, one SAM site");
        var (plan, _) = Battle(sim, "sasebo", 10);
        List<BattleUnit> parts = plan.Units.Where(u => u.DefenderId == battery.Id).ToList();
        BattleUnit fcr = parts.Single(u => u.UnitIni == Invasions.HawkGuidance);
        Assert.True(parts.Count == 5 && parts.Count(u => u.UnitIni == Hawk) == 3 && parts.Count(u => u.UnitIni == Invasions.HawkSearch) == 1, $"3 launchers and two radars ({parts.Count})");
        Assert.True(parts.All(u => GeoPoint.DistanceNm(u.Position, fcr.Position) <= 0.5), "every launcher within the radar's 0.5 nm");
        Assert.True(parts.Count(u => !u.Part) == 1 && parts.First().UnitIni == Hawk, "one unit stands for it");
        var bystander = new HashSet<string> { parts.First(u => u.UnitIni == Hawk).Tag };
        sim.Battles.Apply(plan, bystander, 1);
        BattleReport hit = sim.State.Reports.Last();
        Assert.True(sim.State.Defenders["sasebo"].Any(d => d.Id == battery.Id) && sim.State.LandUnitsLost.Count == 0, "a launcher lost: the battery stands");
        Assert.True(hit.Sides["blue"].Lost.Count == 0, $"and nothing is told lost ({string.Join(", ", hit.Sides["blue"].Lost)})");
        Assert.True(hit.Sides["blue"].Present.Any(p => p.Contains("Sasebo defences") && p.Contains($"{1 + sim.Invasions.TroopsAt(sasebo).Count} land unit")), $"one battery present: {string.Join(", ", hit.Sides["blue"].Present)}");

        var (again, _) = Battle(sim, "sasebo", 10);
        parts = again.Units.Where(u => u.DefenderId == battery.Id).ToList();
        double value = Scoring.ValueOf(sim.Catalog, parts[0]);
        sim.Battles.Apply(again, new HashSet<string> { parts.Single(u => u.UnitIni == Invasions.HawkGuidance).Tag }, 1);
        BattleReport gone = sim.State.Reports.Last();
        Assert.True(sim.State.Defenders["sasebo"].All(d => d.Id != battery.Id) && sim.State.LandUnitsLost.Count == 0, "its guidance radar lost: gone, no 48 h, nothing back");
        Assert.True(gone.Sides["blue"].Lost.Count == 1 && gone.Sides["red"].ValueDestroyed > 0 && gone.Sides["red"].ValueDestroyed <= value + 1e-6, $"one battery lost, worth one ({gone.Sides["blue"].Lost.Count}, {gone.Sides["red"].ValueDestroyed} of {value})");
        Assert.True(sim.State.Log.Losses.Where(e => e.Unit == "Sasebo defences").Sum(e => e.Count) == 1, $"one line of one in the campaign's log ({sim.State.Log.Losses.Where(e => e.Unit == "Sasebo defences").Sum(e => e.Count)})");
    }

    // A place two fields share (Reykjavik's once; here two of Fuzhou's) stands its store once: every row one unit, destroyed then gone; the contact line and the cap count it once.
    public static void TwoFieldsOfOnePortStandItsStoreOnce()
    {
        CampaignSim sim = TestWorld.NewSim(campaign =>
        {
            campaign.ground.garrisons["China"] = new List<string> { "pla_hy-2_launcher" };
            campaign.ground.airDefence["China"] = new List<string> { "wp_sam_site_sa-2" };
            campaign.ground.troops["China"] = new List<string> { "pla_lt_type_63" };
            foreach (string field in new[] { "longtian", "liuting" })
            {
                campaign.Base(field).port = "fuzhou";
                campaign.Base(field).colocated = true;
            }
        });
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        BaseDefinition fuzhou = sim.State.Definition.Base("fuzhou");
        int stored = sim.Invasions.StoredAt(fuzhou).Count;
        Assert.True(stored > 0 && sim.Battles.DefendingBases(new Engagement { Id = 7003, Point = sim.State.Position(fuzhou), PlayerSideId = "blue", EnemySideId = "red", Ranges = ContactRanges.OpenSea }).Count == 2, "(two entries, one store)");
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        BaseDefenceTests.Out(sim, desron, "fuzhou", 15);
        var engagement = new Engagement { Id = 7004, Point = desron.Position, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now, Ranges = ContactRanges.OpenSea };
        BattlePlan plan = sim.Battles.Plan(engagement, new Deployment { TaskForces = { desron } });
        List<BattleUnit> land = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.SideId == "red").ToList();
        Assert.True(land.Count(u => u.DefenderId != 0) == stored && land.Where(u => u.DefenderId != 0).GroupBy(u => u.DefenderId).All(g => g.Count() == 1), $"each row one unit ({land.Count(u => u.DefenderId != 0)} for {stored})");
        var (theirs, _) = sim.Battles.DefencesAshore(engagement, "blue");
        Assert.True(theirs != null && System.Text.RegularExpressions.Regex.Matches(theirs, "SAM site").Count == 1, theirs);
        sim.Battles.Apply(plan, new HashSet<string>(land.Select(u => u.Tag)), 1);
        Assert.True(sim.Invasions.StoredAt(fuzhou).Count == 0 && sim.Invasions.LandUnitsLeft(fuzhou) <= land.Count(u => u.DefenderId == 0), $"gone with them ({sim.Invasions.StoredAt(fuzhou).Count} stored, {sim.Invasions.LandUnitsLeft(fuzhou)} left)");
    }

    // A field's batteries stood from far off hold no battle open: its Redut 200 nm off, nothing else of the enemy left, the enemy is gone; within ReachNm it still counts.
    public static void AFarFieldHoldsNoBattleOpen()
    {
        CampaignSim sim = World();
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        BaseDefenceTests.Out(sim, desron, "longtian", 200);
        var engagement = new Engagement { Id = 7005, Point = desron.Position, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now, Ranges = ContactRanges.OpenSea };
        BattlePlan plan = sim.Battles.Plan(engagement, new Deployment { TaskForces = { desron } });
        sim.Battles.PlaceFields(plan);
        BattleUnit battery = plan.Units.First(u => u.Kind == BattleUnitKind.Land && u.DefenderId != 0 && u.SideId == "red" && Invasions.LandRating(u.UnitIni).Asuw > 0);
        Assert.True(battery.FromField, "(stood by the field)");
        battery.LandMissileNm = 248;
        var alive = plan.Units.Where(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Ship).ToDictionary(u => u.Tag, u => u.Position);
        alive[battery.Tag] = battery.Position;
        Assert.True(!BattleExit.Threat(battery, battery.Position, plan.Units.Where(u => u.SideId == "blue"), alive), "no threat from 200 nm");
        Assert.True(BattleExit.EnemyGone(plan, alive, new HashSet<string>()), "the enemy is gone");
        BattleUnit ship = plan.Units.First(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Ship);
        alive[ship.Tag] = GeoPoint.Offset(battery.Position, 45, 30);
        Assert.True(BattleExit.Threat(battery, battery.Position, new[] { ship }, alive), "within its 40 nm it still counts");
        battery.FromField = false;
        alive[ship.Tag] = GeoPoint.Offset(battery.Position, 45, 200);
        Assert.True(BattleExit.Threat(battery, battery.Position, new[] { ship }, alive), "(a battery that stands near the contact keeps its own reach)");
    }

    // A game with no purchases has what it had: the store of every place of all five campaigns is the old derivation of its first base, in its nation.
    public static void TheStoreIsWhatTheOldDerivationGave()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising", "black_sea_1985_tutorial" })
        {
            CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Campaign(id));
            CampaignState state = StateFactory.Create(campaign, new FixedCatalog());
            var seen = new HashSet<string>();
            foreach (BaseDefinition b in campaign.bases)
            {
                BaseDefinition main = campaign.ColocatedPort(b) ?? b;
                if (!seen.Add(main.id) || state.OwnerOf(main.id) == null || state.OwnerOf(b.id) != state.OwnerOf(main.id))
                    continue;
                List<string> wanted = Invasions.First(state, campaign.ground.garrisons, b, Invasions.Batteries(state, b))
                    .Concat(Invasions.First(state, campaign.ground.airDefence, b, Invasions.GarrisonOf(state, b).AirDefence)).ToList();
                List<string> stored = Invasions.StoredAt(state, b).Select(d => d.UnitIni).ToList();
                Assert.True(wanted.OrderBy(u => u, StringComparer.Ordinal).SequenceEqual(stored.OrderBy(u => u, StringComparer.Ordinal)), $"{id} {b.name}: {string.Join(", ", stored)} against {string.Join(", ", wanted)}");
            }
        }
    }

    // Troops aren't counted against the limit: the free places of a fully stocked base, its troops still standing and wanting land.
    public static void TroopsDontCountAgainstTheLimit()
    {
        CampaignSim sim = World();
        BaseDefinition sasebo = B(sim, "sasebo");
        BaseDefenceTests.Stock(sim, "sasebo", 1);
        Assert.True(sim.Invasions.PlacesUsed(sasebo) == 6 && Invasions.LimitsOf(BaseKind.NavalBase, false).Places - sim.Invasions.PlacesUsed(sasebo) == 6, $"a naval base: 6 free ({sim.Invasions.PlacesUsed(sasebo)} used)");
        Assert.True(sim.Invasions.TroopsAt(sasebo).Count == 3 && sim.Invasions.DefendersOf(sasebo).Count == 9, "its troops still stand");
        Assert.True(Invasions.MostDefenders(sim.State.Definition, sasebo) == 12 + 3, "and want land");
    }

    // What the assault's line leaves out, the nation's name in the anti-ship note, the base's line.
    public static void TheTextsReadRight()
    {
        CampaignSim sim = World();
        BaseDefenceTests.Stock(sim, "fuzhou", 1);
        BaseDefinition fuzhou = B(sim, "fuzhou");
        string line = sim.Invasions.DescribeAshore(fuzhou);
        Assert.True(!line.Contains("radar") && !line.Contains("anti-aircraft"), line);
        Add(sim, "fuzhou", "wp_p-18_radar");
        line = sim.Invasions.DescribeAshore(fuzhou);
        Assert.True(line.Contains("1 radar") && !line.Contains("0 anti-aircraft"), line);
        BaseDefinition sasebo = B(sim, "sasebo");
        Assert.True(sim.Invasions.NoAntiShipNote(sasebo) == "the game has none for the United States", sim.Invasions.NoAntiShipNote(sasebo));
        Add(sim, "sasebo", "usa_radar_tps-43");
        Add(sim, "sasebo", Hawk);
        string base_ = sim.Invasions.DefencesLine(sasebo);
        Assert.True(base_.Contains("Hawk") && !base_.Contains("Hawk battery") && !base_.Contains(" and ") && base_.EndsWith("ground units. Air sight 250 nm."), base_);
    }

    // A battery all or none: a launcher alone isn't lost, its guidance radar or last launcher is the whole of it.
    public static void AHawkIsLostWholeOrNotAtAll()
    {
        CampaignSim sim = World();
        var plan = new BattlePlan { Engagement = new Engagement { Id = 7006, PlayerSideId = "blue", EnemySideId = "red" } };
        for (int i = 0; i < 5; i++)
            plan.Units.Add(new BattleUnit { Tag = $"h{i}", Kind = BattleUnitKind.Land, SideId = "blue", UnitIni = i < 3 ? Hawk : i == 3 ? Invasions.HawkGuidance : Invasions.HawkSearch, DefenderId = 77, Part = i > 0, BaseId = "sasebo" });
        Assert.True(Invasions.WholeBatteries(plan, new HashSet<string> { "h1" }).Count == 0, "a launcher alone: none of it lost");
        Assert.True(Invasions.WholeBatteries(plan, new HashSet<string> { "h3" }).Count == 5, "its guidance radar: all of it");
        Assert.True(Invasions.WholeBatteries(plan, new HashSet<string> { "h0", "h1", "h2" }).Count == 5, "its last launcher: all of it");
        // What the groups fought on cost, as the report counts it (the left-under-fire message).
        var result = new BattleExit.Result();
        result.Destroyed.Add("h3");
        typeof(BattleExit).GetMethod("CountLosses", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { plan, sim.Catalog, result, new HashSet<string>(), 0 });
        Assert.True(result.OursLost.Land == 1, $"one loss, not five ({result.OursLost.Land})");
        var hit = new BattleExit.Result();
        hit.Destroyed.Add("h1");
        typeof(BattleExit).GetMethod("CountLosses", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { plan, sim.Catalog, hit, new HashSet<string>(), 0 });
        Assert.True(hit.OursLost.Land == 0, $"a launcher alone, none ({hit.OursLost.Land})");
    }

    // Fog on: a field's defences beyond the contact line's reach are in the report only from a sighting or destroyed.
    public static void AnUnseenFarFieldStaysOutOfTheReport()
    {
        CampaignSim sim = World();
        sim.State.Definition.fogOfWar = true;
        BaseDefinition longtian = B(sim, "longtian");
        var (plan, _) = Battle(sim, "longtian", 200);
        sim.Battles.PlaceFields(plan);
        List<BattleUnit> far = plan.Units.Where(u => u.FromField && u.SideId == "red" && u.BaseId == "longtian").ToList();
        Assert.True(far.Count > 0, "(the far field's units)");
        Func<BattleUnit, Scoring.Sight> sight = Scoring.SightOf(sim.State, plan, new HashSet<string>());
        Assert.True(far.All(u => sight(u) == Scoring.Sight.Unseen), "unseen, no sighting");
        Assert.True(Scoring.SightOf(sim.State, plan, new HashSet<string> { far[0].Tag })(far[0]) == Scoring.Sight.Identified, "destroyed: known");
        sim.State.IntelOf("blue").Bases[sim.Invasions.PlaceKey(longtian)] = sim.Invasions.Survey(longtian);
        Assert.True(far.All(u => Scoring.SightOf(sim.State, plan, new HashSet<string>())(u) == Scoring.Sight.Identified), "known from a sighting");
        sim.State.IntelOf("blue").Bases.Clear();
        sim.Battles.Apply(plan, new HashSet<string>(), 1);
        BattleReport report = sim.State.Reports.Last();
        Assert.True(report.Sides["red"].Present.All(p => !p.Contains("Longtian")), $"the report hides it: {string.Join(", ", report.Sides["red"].Present)}");
    }

    // Our far land isn't ours for the battle's end: an enemy near our field and far from the fleet is gone, and the no-enemy prompt doesn't wait for it; the fleet sunk, nothing of ours is left.
    public static void OurFarFieldIsNotOursForTheEnd()
    {
        CampaignSim sim = World();
        var (plan, _) = Battle(sim, "fuzhou", 15);
        sim.Battles.PlaceFields(plan);
        BattleUnit far = plan.Units.First(u => u.FromField && u.SideId == "blue");
        BattleUnit ship = plan.Units.First(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Ship);
        double bearing = GeoPoint.BearingDeg(ship.Position, far.Position);
        GeoPoint there = GeoPoint.Offset(far.Position, bearing, 60);
        var enemy = new BattleUnit { Tag = "enemy-far", SideId = "red", UnitIni = ship.UnitIni, Kind = BattleUnitKind.Ship, Position = GeoPoint.Offset(ship.Position, bearing, 50), GroupId = 424242, GroupName = "Enemy" };
        plan.Units.Add(enemy);
        var alive = new Dictionary<string, GeoPoint> { [ship.Tag] = ship.Position, [far.Tag] = far.Position, [enemy.Tag] = there };
        Assert.True(GeoPoint.DistanceNm(ship.Position, there) > BattleExit.GoneNm && GeoPoint.DistanceNm(far.Position, there) < BattleExit.GoneNm, "(far from the fleet, near the field)");
        Assert.True(BattleExit.EnemyGone(plan, alive, new HashSet<string>()), "gone: our field's land doesn't hold it");
        Assert.True(!BattleExit.AircraftAbout(plan, alive, new List<GeoPoint> { there }), "the no-enemy prompt doesn't wait for one near our field");
        Assert.True(BattleExit.Closest(plan, alive) > BattleExit.GoneNm, $"nearest counted from the fleet ({BattleExit.Closest(plan, alive)})");
        var oursGone = new HashSet<string>(plan.Units.Where(u => u.SideId == "blue" && BattleExit.Fights(u) && !u.FromField).Select(u => u.Tag));
        BattleExit.LeaveVerdict verdict = BattleExit.Verdict(plan, new BattleExit.Readback { Hours = 1, Alive = new Dictionary<string, GeoPoint> { [far.Tag] = far.Position, [enemy.Tag] = there }, Destroyed = oursGone });
        Assert.True(verdict.Free && verdict.NothingOfOurs && !verdict.EnemyGone, "the fleet sunk: nothing of ours is left");
    }

    // The left-under-fire line gives no range to a far field's defence the contact line hides.
    public static void TheSettledLineDoesNotNameAFarDefence()
    {
        var plan = new BattlePlan { Engagement = new Engagement { Id = 7007, PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.Add(new BattleUnit { Tag = "far", SideId = "red", Kind = BattleUnitKind.Land, UnitIni = "wp_asc_redut", FromField = true });
        plan.Units.Add(new BattleUnit { Tag = "near", SideId = "red", Kind = BattleUnitKind.Land, UnitIni = "wp_asc_redut" });
        var verdict = new BattleExit.LeaveVerdict();
        verdict.Groups.Add(new BattleExit.Group { EnemyTag = "far", Nm = 30 });
        Assert.True(!BattleExit.SettledText(plan, verdict, 1, new HashSet<string>()).Contains("30 nm"), BattleExit.SettledText(plan, verdict, 1, new HashSet<string>()));
        verdict.Groups[0].EnemyTag = "near";
        Assert.True(BattleExit.SettledText(plan, verdict, 1, new HashSet<string>()).Contains("30 nm"), BattleExit.SettledText(plan, verdict, 1, new HashSet<string>()));
    }

    // A place split with its field listed first: the port's holder is in the battle, so its store stands within 25 nm; each side's part its own entry. An older save's split seeds by the holder's own base.
    public static void ASplitPlaceFieldFirstStandsThePortsStore()
    {
        CampaignSim sim = TestWorld.NewSim(campaign =>
        {
            campaign.ground.garrisons["China"] = new List<string> { "pla_hy-2_launcher" };
            campaign.ground.garrisons["US"] = new List<string> { "usa_spa_m110a1" };
            campaign.ground.airDefence["China"] = new List<string> { "wp_sam_site_sa-2" };
            campaign.ground.airDefence["US"] = new List<string> { "usa_sam_site_nike_hercules" };
            BaseDefinition field = campaign.Base("longtian");
            field.port = "fuzhou";
            field.colocated = true;
            campaign.bases.Remove(field);
            campaign.bases.Insert(0, field);
        });
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        BaseDefinition fuzhou = B(sim, "fuzhou");
        int stored = sim.Invasions.StoredAt(fuzhou).Count;
        sim.State.BaseOwner["longtian"] = "blue";
        var (plan, engagement) = Battle(sim, "fuzhou", 15);
        Assert.True(sim.Battles.DefendingBases(engagement).Select(b => b.id).OrderBy(s => s, StringComparer.Ordinal).SequenceEqual(new[] { "fuzhou", "longtian" }), string.Join(", ", sim.Battles.DefendingBases(engagement).Select(b => b.id)));
        Assert.True(stored > 0 && plan.Units.Count(u => u.DefenderId != 0 && u.BaseId == "fuzhou") == stored, $"its {stored} stored stand ({plan.Units.Count(u => u.DefenderId != 0 && u.BaseId == "fuzhou")})");
        sim.State.Defenders.Remove("fuzhou");
        Invasions.SeedPlace(sim.State, fuzhou);
        Assert.True(sim.Invasions.StoredAt(fuzhou).Count > 0 && sim.Invasions.StoredAt(fuzhou).All(d => !d.UnitIni.StartsWith("usa_", StringComparison.Ordinal)), string.Join(", ", sim.Invasions.StoredAt(fuzhou).Select(d => d.UnitIni)));
    }

    // The cap across the near places too, nearest first; the rest named on the contact line and logged.
    public static void TheCapHoldsAcrossTheNearPlaces()
    {
        CampaignSim sim = TestWorld.NewSim(campaign =>
        {
            campaign.ground.airDefence["China"] = new List<string> { "wp_sam_site_sa-2" };
            BaseDefinition liuting = campaign.Base("liuting"), fuzhou = campaign.Base("fuzhou");
            liuting.lat = fuzhou.lat + 0.2;
            liuting.lon = fuzhou.lon;
        });
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        BaseDefinition near = B(sim, "fuzhou"), next = B(sim, "liuting");
        for (int i = 0; i < 70; i++)
        {
            Add(sim, "fuzhou", "wp_p-18_radar");
            Add(sim, "liuting", "wp_p-18_radar");
        }
        GeoPoint point = sim.State.Position(near);
        var engagement = new Engagement { Id = 7008, Point = point, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now, Ranges = ContactRanges.OpenSea };
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        BaseDefenceTests.Out(sim, desron, "fuzhou", 15);
        BattlePlan plan = sim.Battles.Plan(engagement, new Deployment { TaskForces = { desron } });
        int land = plan.Units.Count(u => u.Kind == BattleUnitKind.Land);
        Assert.True(land <= Battles.MostLandUnits && land > 0, $"{land} land units");
        Assert.True(plan.Units.Count(u => u.Kind == BattleUnitKind.Land && u.BaseId == "liuting") == 0 && plan.LandUnitsLeftOut.Any(s => s.StartsWith(next.name, StringComparison.Ordinal)), "the nearest place first");
        var (theirs, _) = sim.Battles.DefencesAshore(engagement, "blue");
        Assert.True(theirs != null && theirs.Contains($"Left out, no room for them: ") && theirs.Contains(next.name), theirs);
    }

    // Off a field its parts go as one: the spot found clears all of them.
    public static void AHawkMovesOffAFieldTogether()
    {
        CampaignSim sim = World();
        var (plan, _) = Battle(sim, "kadena", 40);
        BaseDefinition kadena = B(sim, "kadena");
        sim.State.Defenders[sim.Invasions.PlaceKey(kadena)].Clear();
        BaseDefender battery = Add(sim, "kadena", Hawk);
        sim.Battles.PlaceFields(plan);
        List<BattleUnit> parts = plan.Units.Where(u => u.DefenderId == battery.Id).ToList();
        BattleUnit field = plan.Units.First(u => u.Kind == BattleUnitKind.Field && u.BaseId == "kadena");
        Assert.True(parts.Count == 5 && parts.All(u => !BattleFields.OnField(field, u.Position)), "none on the runway");
        Assert.True(parts.All(u => GeoPoint.DistanceNm(u.Position, parts[0].Position) <= 0.5), "all still together");
    }

    // --- Strikes ------------------------------------------------------------------------------------------------------

    private static Flight Raiders(CampaignSim sim, string baseId, int bombs)
    {
        Squadron wing = sim.State.Squadrons.First(s => s.SideId == "blue" && s.Airframes.Count > 0);
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = "Raid", SideId = "blue", Nation = "US", SquadronId = wing.Id, UnitIni = wing.Airframes[0].UnitIni, LoadoutName = "StrikeHeavy",
            Position = sim.State.Position(B(sim, baseId)), SpeedKnots = 450, FuelNm = 1200, MaxFuelNm = 1200,
        };
        Airframe airframe = wing.Airframes[0];
        airframe.Status = AirframeStatus.Airborne;
        flight.Airframes.Add(airframe);
        flight.Weapons["bomb"] = bombs;
        sim.State.Flights.Add(flight);
        return flight;
    }

    private static CampaignSim Struck(out BaseDefinition target, int radars, double roll)
    {
        FixedCatalog.ExtraLoadouts = FixedCatalog.HeavyStrike;
        CampaignSim sim = World();
        sim.State.Defenders.Clear();
        target = B(sim, "fuzhou");
        for (int i = 0; i < radars; i++)
            Add(sim, "fuzhou", "wp_p-18_radar");
        BaseStrikes.Window(sim.State, target).DefenderRoll = roll;
        return sim;
    }

    private static double PowerOfBomb(CampaignSim sim) => sim.Catalog.Weapon("bomb").Power;

    // 1 per 1,000 warhead weight, the rest a chance; one strike or four alike (the window's whole weight); never troops, never a loss for 48 h; said in the report.
    public static void AStrikeKillsByWeightAndSplittingGainsNothing()
    {
        try
        {
            CampaignSim one = Struck(out BaseDefinition target, 20, 0.4);
            int bombs = (int)Math.Ceiling(2688 / PowerOfBomb(one));
            double weight = bombs * PowerOfBomb(one);
            int expected = (int)Math.Floor(weight / BaseStrikes.DefenderKillWeight + 0.4);
            string done = one.Strikes.Strike(Raiders(one, "fuzhou", bombs), target);
            Assert.True(one.Invasions.StoredAt(target).Count == 20 - expected, $"{expected} of 20 gone ({one.Invasions.StoredAt(target).Count} left)");
            Assert.True(one.State.LandUnitsLost.Count == 0, "no 48 h: gone for good");
            Assert.True(done.Contains($"{expected} radars") && done.Contains(" destroyed") && !done.Contains("little damage"), done);

            CampaignSim split = Struck(out target, 20, 0.4);
            for (int i = 0; i < 4; i++)
                split.Strikes.Strike(Raiders(split, "fuzhou", bombs / 4 + (i < bombs % 4 ? 1 : 0)), target);
            Assert.True(split.Invasions.StoredAt(target).Count == 20 - expected, $"split in four: {split.Invasions.StoredAt(target).Count} left");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // Only the aimed place's own: its neighbour's SAM sites fire over it, and aren't hit.
    public static void OnlyTheAimedPlaceLoses()
    {
        try
        {
            CampaignSim sim = Struck(out BaseDefinition target, 0, 0.99);
            BaseDefinition zhoushan = B(sim, "zhoushan");
            BaseDefender near = Add(sim, "fuzhou", "wp_p-18_radar");
            sim.State.BaseOwner["zhoushan"] = "red";
            Add(sim, "zhoushan", "usa_sam_site_nike_hercules");
            sim.Strikes.Strike(Raiders(sim, "fuzhou", (int)Math.Ceiling(1500 / PowerOfBomb(sim))), target);
            Assert.True(sim.Invasions.StoredAt(target).All(d => d.Id != near.Id), "its own radar gone");
            Assert.True(sim.Invasions.StoredAt(zhoushan).Count == 1, "its neighbour's untouched");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // A salvo of the enemy's kills as the player's bombs do, and says so to the player.
    public static void AnEnemySalvoKillsToo()
    {
        CampaignSim sim = World();
        sim.State.Defenders.Clear();
        BaseDefinition sasebo = B(sim, "sasebo");
        for (int i = 0; i < 5; i++)
            Add(sim, "sasebo", "usa_radar_tps-43");
        BaseStrikes.Window(sim.State, sasebo).DefenderRoll = 0;
        GeoPoint at = sim.State.Position(sasebo);
        var salvo = new Salvo { Id = sim.State.NextId(), Name = "Raid", SideId = "red", Nation = "China", Position = at, SpeedKnots = 500, Weapon = "tlam", Count = 32, BaseId = "sasebo", LaunchedAt = sim.State.Now, LaunchedFrom = at, UnitIni = "wp_tu-16", Aircraft = 1 };
        sim.State.Salvos.Add(salvo);
        string done = sim.Strikes.Arrive(salvo);
        double weight = 32 * sim.Catalog.Weapon("tlam").Power;
        int expected = (int)Math.Floor(weight / BaseStrikes.DefenderKillWeight);
        Assert.True(expected >= 1 && sim.Invasions.StoredAt(sasebo).Count == 5 - expected, $"{expected} gone: {sim.Invasions.StoredAt(sasebo).Count} left: {done}");
        Assert.True(done.Contains("radar") && !done.Contains("little damage"), done);
    }

    // --- Buying -------------------------------------------------------------------------------------------------------

    // Paid at the order, built in its days, into the store on arriving, BOUGHT; prices and days as set.
    public static void ABoughtDefenceArrivesInItsDays()
    {
        CampaignSim sim = World();
        BaseDefinition sasebo = B(sim, "sasebo");
        sim.State.Defenders["sasebo"].Clear();
        int points = sim.State.PointsOf("blue");
        Assert.True(sim.Invasions.BuyDefence(sasebo, Nike) == null, "ordered");
        Assert.True(sim.State.PointsOf("blue") == points - 40 && sim.State.BuildOrders.Count(o => o.Defence) == 1 && sim.Invasions.StoredAt(sasebo).Count == 0, "paid now, not there yet");
        Assert.True(!sim.Shipyards.OrdersOf("blue").Any(o => o.Defence), "not the shipyard's");
        sim.State.Now = sim.State.Now.AddDays(2.9);
        sim.Shipyards.Update();
        Assert.True(sim.Invasions.StoredAt(sasebo).Count == 0, "not yet");
        sim.State.Now = sim.State.Now.AddDays(0.2);
        sim.Shipyards.Update();
        Assert.True(sim.Invasions.StoredAt(sasebo).Count == 1 && sim.Invasions.StoredAt(sasebo)[0].Bought && sim.State.BuildOrders.Count(o => o.Defence) == 0, "arrived");
        Assert.True(Invasions.PriceOf("hawk") == (60, 4) && Invasions.PriceOf("long") == (40, 3) && Invasions.PriceOf("antiship") == (40, 3) && Invasions.PriceOf("short") == (20, 2)
                    && Invasions.PriceOf("radar") == (15, 2) && Invasions.PriceOf("aa") == (10, 1) && Invasions.PriceOf("coastal") == (15, 1.5), "the set prices");
    }

    // Full places, SAM sites, no land, short of points: refused with the panel's words, orders on the way counted.
    public static void TheLimitsRefuse()
    {
        CampaignSim sim = World();
        BaseDefinition sasebo = B(sim, "sasebo");
        Assert.True(Invasions.LimitsOf(BaseKind.NavalBase, false) == (12, 5) && Invasions.LimitsOf(BaseKind.Port, false) == (8, 3) && Invasions.LimitsOf(BaseKind.AirBase, false) == (8, 4) && Invasions.LimitsOf(BaseKind.Port, true) == (16, 6), "the set limits");
        sim.State.Defenders["sasebo"].Clear();
        for (int i = 0; i < 5; i++)
            Add(sim, "sasebo", "usa_sam_site_nike_hercules");
        Assert.True(sim.Invasions.DefenceRefused(sasebo, Nike) == "SAM sites full (5 of 5)", sim.Invasions.DefenceRefused(sasebo, Nike));
        Assert.True(sim.Invasions.DefenceRefused(sasebo, Radar) == null, "a radar still");
        Fill(sim, "sasebo", "usa_radar_tps-43", 11);
        Assert.True(sim.Invasions.BuyDefence(sasebo, Vulcan) == null, "the last place, ordered");
        Assert.True(sim.Invasions.DefenceRefused(sasebo, Howitzer) == "Naval base full" && sim.Invasions.BuyDefence(sasebo, Howitzer) == "Naval base full", "the order counts");
        sim.State.BuildOrders.RemoveAll(o => o.Defence);
        sim.State.Points["blue"] = 5;
        Assert.True(sim.Invasions.DefenceRefused(sasebo, Vulcan) == "5 points short", sim.Invasions.DefenceRefused(sasebo, Vulcan));
        Assert.True(sim.Invasions.BuyDefence(sasebo, new DefenceOffer { unit = "x", name = "x", tier = "aa" }) != null, "only what's on sale");
    }

    // No land round it: refused past its land spots.
    public static void NoRoomAshoreRefuses()
    {
        CampaignSim sim = World();
        BaseDefinition atoll = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "blue" && sim.Battles.LandRoom(b) > 0);
        System.Reflection.FieldInfo room = typeof(Battles).GetField("_landRoom", BindingFlags.NonPublic | BindingFlags.Instance);
        var known = (Dictionary<string, int>)room.GetValue(sim.Battles);
        known[sim.Invasions.PlaceKey(atoll)] = sim.Invasions.PlacesUsed(atoll) + sim.Invasions.TroopsAt(atoll).Count;
        Assert.True(sim.Invasions.DefenceRefused(atoll, Radar) == "No room ashore", sim.Invasions.DefenceRefused(atoll, Radar));
    }

    // In Career, a post with the base inside it buys, with the player's points; any other sees it read-only.
    public static void ACareerPostBuysOnlyInsideItsCommand()
    {
        CampaignSim sim = World();
        sim.State.Mode = CampaignMode.Career;
        BaseDefinition sasebo = B(sim, "sasebo");
        CommandTree tree = sim.State.Command;
        List<CommandNode> sectors = tree.Fleets.SelectMany(f => tree.SectorsOf(f)).OrderBy(n => n.Id).ToList();
        foreach (CommandNode sector in sectors)
        {
            tree.PlayerNodeId = sector.Id;
            if (Career.CommandsBase(sim.State, "sasebo"))
                break;
        }
        Assert.True(Career.CommandsBase(sim.State, "sasebo") && !Career.MayBuy(sim.State), "(a post below the theatre's commanding it)");
        Assert.True(sim.Invasions.BuyingClosed(sasebo) == null && sim.Invasions.BuyDefence(sasebo, Radar) == null, "it buys");
        // (A Captain's post: one task force, no base inside it.)
        tree.Sync(sim.State);
        tree.PlayerNodeId = tree.NodeOf(sim.State.TaskForces.First(t => t.SideId == "blue").Id).Id;
        Assert.True(!Career.CommandsBase(sim.State, "sasebo") && sim.Invasions.DefenceRefused(sasebo, Radar).Contains("outside your command") && sim.Invasions.BuyDefence(sasebo, Radar) != null, "another post doesn't");
    }

    // --- Capture ------------------------------------------------------------------------------------------------------

    // A base that falls: the loser's units and those on order are gone, the taker has its troops only; retaken, nothing comes back.
    public static void ABaseThatFallsLosesItsStore()
    {
        CampaignSim sim = World();
        BaseDefinition sasebo = B(sim, "sasebo");
        Assert.True(sim.Invasions.BuyDefence(sasebo, Radar) == null && sim.Invasions.StoredAt(sasebo).Count > 0, "(a store and an order)");
        sim.Invasions.Capture(sasebo, "red", new List<GroundUnit>());
        Assert.True(sim.Invasions.StoredAt(sasebo).Count == 0 && sim.State.BuildOrders.All(o => !o.Defence) && sim.Invasions.DefendersOf(sasebo).Count == sim.Invasions.GarrisonOf(sasebo).Troops, $"troops only ({sim.Invasions.DefendersOf(sasebo).Count})");
        sim.Invasions.Capture(sasebo, "blue", new List<GroundUnit>());
        Assert.True(sim.Invasions.StoredAt(sasebo).Count == 0, "retaken: nothing back by itself");
    }

    // A front taking only a place's airfield splits it: the store stands with the side holding its main base, and the field has only troops and buys nothing.
    public static void ASplitPlaceKeepsItsStoreWithItsMainBase()
    {
        CampaignSim sim = World();
        BaseDefinition fuzhou = B(sim, "fuzhou"), longtian = B(sim, "longtian");
        int store = sim.Invasions.StoredAt(fuzhou).Count;
        Assert.True(store > 0, "(a store)");
        sim.Invasions.Capture(longtian, "blue", new List<GroundUnit>(), new Invasions.FrontFall { Place = new List<BaseDefinition> { longtian }, FrontName = "test" });
        Assert.True(sim.State.OwnerOf("longtian") == "blue" && sim.State.OwnerOf("fuzhou") == "red", "(split)");
        Assert.True(sim.Invasions.StoredAt(fuzhou).Count == store && sim.Invasions.StoredAt(longtian).Count == 0, "the store with the port; none at the field");
        Assert.True(sim.Invasions.BuyingClosed(longtian)?.Contains("Fuzhou") == true, sim.Invasions.BuyingClosed(longtian));
        sim.Invasions.Capture(fuzhou, "blue", new List<GroundUnit>(), new Invasions.FrontFall { Place = new List<BaseDefinition> { fuzhou }, FrontName = "test" });
        Assert.True(sim.Invasions.StoredAt(fuzhou).Count == 0, "the port falls: the store with it");
    }

    // --- Radars -------------------------------------------------------------------------------------------------------

    private static double SightOf(CampaignSim sim, BaseDefinition b)
    {
        MethodInfo sensors = typeof(Detection).GetMethod("Sensors", BindingFlags.NonPublic | BindingFlags.Instance);
        var list = (System.Collections.IEnumerable)sensors.Invoke(sim.Detection, new object[] { "blue", new List<Mover>(), null, null });
        foreach (object sensor in list)
            if ((string)sensor.GetType().GetField("Name").GetValue(sensor) == b.name)
                return ((SensorProfile)sensor.GetType().GetField("Profile").GetValue(sensor)).AirNm;
        return -1;
    }

    // A standing radar sees air out to 250 nm instead of 200; its radar site struck still wins, 50 nm.
    public static void ARadarAddsToTheAirSight()
    {
        CampaignSim sim = World();
        BaseDefinition sasebo = B(sim, "sasebo");
        Assert.True(sim.Invasions.AirSightNm(sasebo) == 200 && SightOf(sim, sasebo) == 200, "200 without");
        Add(sim, "sasebo", "usa_radar_tps-43");
        Assert.True(sim.Invasions.AirSightNm(sasebo) == 250 && SightOf(sim, sasebo) == 250, "250 with one standing");
        Assert.True(sim.Invasions.DefencesLine(sasebo).Contains("1 radar") && sim.Invasions.DefencesLine(sasebo).EndsWith("Air sight 250 nm."), sim.Invasions.DefencesLine(sasebo));
        sim.State.LandSiteEffects.Add(new LandSiteEffect { Kind = LandTargetKind.EarlyWarningRadar, BaseId = "sasebo", SideId = "blue", Until = sim.State.Now.AddHours(48) });
        Assert.True(sim.Invasions.AirSightNm(sasebo) == LandSites.RadarAirNm && SightOf(sim, sasebo) == LandSites.RadarAirNm, "its radar site struck: 50");
    }

    // --- Catalogue ----------------------------------------------------------------------------------------------------

    // Every campaign's list: the game's units, valid tiers, no support or scenery unit on sale, each nation's own years, no anti-ship for the West.
    public static void TheCatalogueIsTheGamesAndFitsTheYear()
    {
        string landUnits = Path.Combine(TestPaths.Units, "land_units");
        var tiers = new HashSet<string> { "long", "hawk", "short", "radar", "aa", "coastal", "antiship" };
        string[] support = { "usa_mim-23_fcr", "usa_mim-23_radar", "wp_sa-4_launcher", "wp_sa-6_launcher", "wp_sa-5_launcher", "wp_sa-10_tel", "nato_ewr_station", "nato_large_ewr_station", "us_cobra_dane_ewr" };
        string[] after1972 = { "wp_sam_site_sa-10", "wp_sam_site_sa-11", "wp_sa-11_launcher", "jsdf_sam_type81", "wp_asc_rubezh", "pla_hy-4_launcher", "usa_radar_tps-63", "wp_p-19_radar" };
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising", "black_sea_1985_tutorial" })
        {
            CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Campaign(id));
            Assert.True(campaign.ground.defences.Count > 0, $"{id}: a list");
            foreach (var nation in campaign.ground.defences)
                foreach (DefenceOffer offer in nation.Value)
                {
                    Assert.True(File.Exists(Path.Combine(landUnits, offer.unit + ".ini")), $"{id} {nation.Key}: {offer.unit} is the game's");
                    Assert.True(tiers.Contains(offer.tier) && !string.IsNullOrEmpty(offer.name), $"{id} {nation.Key}: {offer.unit} {offer.tier}");
                    Assert.True(!support.Contains(offer.unit), $"{id} {nation.Key}: {offer.unit} isn't sold");
                    Assert.True(offer.tier != "antiship" || !new[] { "US", "Japan", "Australia", "UK", "Canada" }.Contains(nation.Key), $"{id}: the game has none for {nation.Key}");
                    Assert.True(offer.tier != "hawk" || offer.unit == Hawk, $"{id}: {offer.unit}");
                    Assert.True(campaign.start.Year >= 1980 || !after1972.Contains(offer.unit), $"{id} {nation.Key}: {offer.unit} after its year");
                    Assert.True(Invasions.KindOf(offer.unit) == (offer.tier == "radar" ? DefenderKind.Radar : offer.tier == "aa" ? DefenderKind.AaGun : offer.tier == "coastal" ? DefenderKind.CoastalGun : offer.tier == "antiship" ? DefenderKind.AntiShip : DefenderKind.Sam),
                                $"{id} {nation.Key}: {offer.unit} rated as its tier");
                }
        }
    }
}
