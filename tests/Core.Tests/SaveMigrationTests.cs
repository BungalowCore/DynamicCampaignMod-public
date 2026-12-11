using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

// (1.0.1 package 7: a 1.0 save of Hold the Gap / Red Storm Rising must not be refused) A save made on the campaign's older map,
// with Rønne, Gdynia, Liepāja and Świnoujście, loads on the new one: those bases gone from it, their own rehomed as the new data has them, nothing
// left naming them, one line told, and it plays on. A save of East Asia with its Delta IIIs loads without them.
internal static class SaveMigrationTests
{
    // The three bases still gone as campaign.json had them before 1.0.1 package 7 (8e8b1eff). ((1.0.3) Both Rønne bases are back
    // in: Rønne is in campaign.json again, as 1.0 had it.)
    private static readonly string[] OldBases =
    {
        "{\"id\": \"liepaja\", \"name\": \"Liepāja\", \"side\": \"red\", \"nation\": \"Soviet\", \"kind\": \"NavalBase\", \"weight\": \"major\", \"lat\": 56.53, \"lon\": 21.0, \"income\": 4, \"homeland\": true}",
        "{\"id\": \"gdynia\", \"name\": \"Gdynia\", \"side\": \"red\", \"nation\": \"Poland\", \"kind\": \"NavalBase\", \"weight\": \"major\", \"lat\": 54.53, \"lon\": 18.55, \"income\": 6, \"homeland\": true}",
        "{\"id\": \"swinoujscie\", \"name\": \"Świnoujście\", \"side\": \"red\", \"nation\": \"Poland\", \"kind\": \"NavalBase\", \"weight\": \"major\", \"lat\": 53.91, \"lon\": 14.25, \"income\": 4, \"homeland\": true}",
    };

    // ((1.0.2) Two of the three airfields of those ports, as 1.0 had them (8e8b1eff), gone in 1.0.2; package 7 had served them from Copenhagen
    // and Kaliningrad. (1.0.3) Rønne Airport, the third, is in campaign.json again.)
    private static readonly string[] OldFields =
    {
        "{\"id\": \"peenemunde\", \"name\": \"Peenemünde\", \"side\": \"red\", \"nation\": \"DDR\", \"kind\": \"AirBase\", \"weight\": \"minor\", \"lat\": 54.16, \"lon\": 13.77, \"income\": 1, \"port\": \"swinoujscie\", \"homeland\": true, \"field\": {\"unit\": \"wp_airbase_3\", \"variant\": \"Variant7\", \"heading\": 130, \"lat\": 54.1495, \"lon\": 13.7815}}",
        "{\"id\": \"babie_doly\", \"name\": \"Babie Doły\", \"side\": \"red\", \"nation\": \"Poland\", \"kind\": \"AirBase\", \"weight\": \"minor\", \"lat\": 54.59, \"lon\": 18.52, \"income\": 1, \"port\": \"gdynia\", \"colocated\": true, \"homeland\": true, \"field\": {\"unit\": \"wp_airbase_3\", \"variant\": \"Variant4\", \"heading\": 140, \"lat\": 54.5833, \"lon\": 18.5167}}",
    };

    private static readonly string[] GoneFields = { "peenemunde", "babie_doly" };

    // Hold the Gap's map as a 1.0 save (ports and airfields, Rønne's two among them, as now) had it, or (ports false) as the builds after package 7
    // did (1.0.1: the airfields only, served from Copenhagen and Kaliningrad; Rønne gone, its airfield served from Copenhagen).
    private static CampaignDefinition OldGap(bool ports = true)
    {
        CampaignDefinition old = CampaignDefinition.Load(TestPaths.Campaign("atlantic_1972_hold_the_gap"));
        var settings = new JsonSerializerSettings { Converters = { new StringEnumConverter() } };
        foreach (string json in (ports ? OldBases : new string[0]).Concat(OldFields))
            old.bases.Add(JsonConvert.DeserializeObject<BaseDefinition>(json, settings));
        old.removedBases = new Dictionary<string, string>();
        if (ports)
        {
            old.forces.First(f => f.name == "14th Submarine Squadron").@base = "liepaja";
            old.forces.First(f => f.name == "3rd Ship Flotilla").@base = "gdynia";
        }
        else
        {
            old.bases.RemoveAll(b => b.id == "bornholm");
            old.Base("peenemunde").port = old.Base("ronne_field").port = "copenhagen";
            old.Base("babie_doly").port = "kaliningrad";
            old.Base("babie_doly").colocated = old.Base("ronne_field").colocated = false;
        }
        // (Their squadrons as 1.0 and 1.0.1 had them: the DDR's MiG-21s at Peenemünde, the Polish ones at Babie Doły.)
        old.forces.Add(JsonConvert.DeserializeObject<ForceDefinition>(
            "{\"name\": \"Volksmarine Fighters\", \"side\": \"red\", \"base\": \"peenemunde\", \"type\": \"Air\", \"nation\": \"DDR\", \"units\": [\"wp_mig-21 x2\"]}", settings));
        ForceDefinition polish = old.forces.First(f => f.name == "Polish Coastal Fighters");
        polish.@base = "babie_doly";
        polish.units = new List<string> { "wp_mig-21 x2", "wp_lim-6 x2" };
        return old;
    }

    // The old save's MiG-21s of the two squadrons: (Polish, DDR).
    private static (int Polish, int Ddr) MigsOf(CampaignState before) =>
        (before.Squadrons.Single(s => s.Name == "Polish Coastal Fighters").Airframes.Count(a => a.UnitIni == "wp_mig-21"),
         before.Squadrons.Single(s => s.Name == "Volksmarine Fighters").Airframes.Count(a => a.UnitIni == "wp_mig-21"));

    // ((1.0.2) The Volksmarine Fighters folded into the Polish Coastal Fighters at `field`: one red MiG-21 squadron
    // there holding both's, the DDR's keeping their own flag (and livery); none at Ämari.
    private static void Folded(CampaignState after, string field, (int Polish, int Ddr) migs)
    {
        Squadron polish = after.Squadrons.Single(s => s.Name == "Polish Coastal Fighters");
        Assert.True(polish.BaseId == field && after.Squadrons.All(s => s.Name != "Volksmarine Fighters"), $"the DDR's squadron folded into the Polish one at {field} (at {polish.BaseId})");
        Assert.True(after.Squadrons.Count(s => s.SideId == "red" && s.BaseId == field && s.Airframes.Any(a => a.UnitIni == "wp_mig-21")) == 1, $"one MiG-21 squadron at {field}");
        var mig21s = polish.Airframes.Where(a => a.UnitIni == "wp_mig-21").ToList();
        Assert.True(mig21s.Count == migs.Polish + migs.Ddr && mig21s.Count(a => SquadronRule.NationOf(after, polish, a) == "DDR") == migs.Ddr
                    && polish.Nation == "Poland", $"{mig21s.Count} MiG-21s ({migs.Polish} Polish + {migs.Ddr} DDR), the DDR's keep their flag");
        Assert.True(after.Squadrons.All(s => s.BaseId != "amari"), "Ämari stands empty");
    }

    public static void AnOlderMapsSaveLoadsOnTheNewOne()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1972);
        CampaignDefinition old = OldGap();
        CampaignState before = StateFactory.Create(old, catalog);
        foreach (string id in new[] { "liepaja", "gdynia", "swinoujscie", "bornholm" })
            Assert.True(before.BaseOwner.ContainsKey(id), $"(the old save holds {id})");
        string[] gone = new[] { "liepaja", "gdynia", "swinoujscie" }.Concat(GoneFields).ToArray();
        // (The groups as the side forms them: the hulls homed at Gdynia and Liepāja, by id.)
        var polish = before.TaskForces.SelectMany(t => t.Ships).Where(h => h.HomeId == "gdynia").Select(h => h.Id).ToList();
        var boats = before.TaskForces.SelectMany(t => t.Ships).Where(h => h.HomeId == "liepaja").Select(h => h.Id).ToList();
        Assert.True(polish.Count > 0 && boats.Count > 0, $"(hulls homed at Gdynia {polish.Count}, at Liepāja {boats.Count})");
        // (Something aimed at a removed base in it: an AI task at Gdynia.)
        before.AiSides.Values.First().Tasks.Add(new DynamicCampaignMod.Core.AI.AirMissionTask { Id = before.NextId(), Mission = DynamicCampaignMod.Core.AI.AirMission.StrikeBase, BaseId = "gdynia" });
        // (A blue flight in the air on a strike at Świnoujście (Rønne until 1.0.3 put it back): cancelled and home,
        // not turned on Kaliningrad; a red group sailing on a patrol at Gdynia: its mission dropped, the group kept.)
        Squadron wing = before.Squadrons.First(s => s.SideId == "blue" && s.Airframes.Count > 0 && old.Base(s.BaseId) != null);
        var raid = new Flight
        {
            Id = before.NextId(), Name = "Raid 1", SideId = "blue", Nation = wing.Nation, SquadronId = wing.Id, UnitIni = wing.Airframes[0].UnitIni, Position = new DynamicCampaignMod.Core.Geo.GeoPoint(54.5, 13.5),
            SpeedKnots = 450, FuelNm = 600, MaxFuelNm = 1200, Mission = new GroupMission { Kind = MissionKind.StrikeBase, BaseId = "swinoujscie", Point = new DynamicCampaignMod.Core.Geo.GeoPoint(53.91, 14.25) },
        };
        raid.Airframes.Add(wing.Airframes[0]);
        raid.Route.Add(new RoutePoint { Point = raid.Mission.Point });
        before.Flights.Add(raid);
        TaskForce sailing = before.TaskForces.First(t => t.SideId == "red" && t.Ships.Count > 0 && t.Ships.All(h => h.HomeId != "gdynia" && h.HomeId != "liepaja"));
        sailing.Mission = new GroupMission { Kind = MissionKind.Patrol, BaseId = "gdynia", Point = new DynamicCampaignMod.Core.Geo.GeoPoint(54.53, 18.55) };
        int sailingShips = sailing.Ships.Count;
        string json = CampaignSave.Write(before, new CampaignSave.Header { CampaignId = old.Id, CampaignName = old.name });

        CampaignDefinition now = CampaignDefinition.Load(TestPaths.Campaign("atlantic_1972_hold_the_gap"));
        CampaignState after = CampaignSave.Read(json, now, out _, out string refused);
        Assert.True(after != null, $"read on the new map ({refused})");
        Assert.True(after.BaseOwner.ContainsKey("bornholm") && after.BaseOwner.ContainsKey("ronne_field"), "Rønne and its airfield kept (on the map again)");
        Assert.True(gone.All(id => !after.BaseOwner.ContainsKey(id) && !after.Stocks.ContainsKey(id) && !after.Defenders.ContainsKey(id)), "no ownership, stock or defenders of a removed base");
        // ((1.0.2) The airfields' squadrons where the new data has them: one MiG-21 squadron at Chkalovsk.)
        Assert.True(after.Squadrons.All(s => !gone.Contains(s.BaseId)), "no squadron at a removed base");
        Folded(after, "chkalovsk", MigsOf(before));
        var hulls = after.TaskForces.SelectMany(t => t.Ships).ToDictionary(h => h.Id);
        Assert.True(polish.All(id => hulls[id].HomeId == "kaliningrad") && boats.All(id => hulls[id].HomeId == "kaliningrad"), "Gdynia's and Liepāja's hulls homed at Kaliningrad");
        Assert.True(after.TaskForces.Where(t => t.Ships.Any(h => polish.Contains(h.Id)) && t.PortId != null).All(t => t.PortId == "kaliningrad"), "a group in port there now in port at Kaliningrad");
        Assert.True(after.TaskForces.All(t => !gone.Contains(t.PortId) && !gone.Contains(t.DestinationPortId) && !gone.Contains(t.SailedFrom) && t.Ships.All(h => !gone.Contains(h.HomeId))),
                    "no group or hull names one");
        Assert.True(after.AiSides.Values.SelectMany(ai => ai.Tasks).OfType<DynamicCampaignMod.Core.AI.AirMissionTask>().All(t => !gone.Contains(t.BaseId)), "the task at Gdynia cancelled");
        Assert.True(after.Messages.Any(m => m.Text.StartsWith("This save is of an older map of the campaign") && m.Text.Contains("Gdynia")), "told once");
        Flight raidAfter = after.Flights.Single(f => f.Name == "Raid 1");
        Assert.True(raidAfter.Mission == null && raidAfter.Returning && raidAfter.LandingBaseId == after.Squadron(raidAfter.SquadronId).BaseId,
                    $"the strike on Świnoujście cancelled, the flight home, not at Kaliningrad (mission at {raidAfter.Mission?.BaseId}, returning {raidAfter.Returning}, to {raidAfter.LandingBaseId})");
        TaskForce sailingAfter = after.TaskForces.Single(t => t.Id == sailing.Id);
        Assert.True(sailingAfter.Mission == null && sailingAfter.Ships.Count == sailingShips, "the group's mission at Gdynia dropped, the group kept");
        var sim = new CampaignSim(after, new DynamicCampaignMod.Core.Geo.NavGrid(DynamicCampaignMod.Core.Geo.Heightmap.Load(now.bounds, TestPaths.Heightmap).Carve(now.straits), now.bounds), catalog);
        sim.Advance(after.Now.AddHours(2));
        Assert.True(after.BaseOwner.Keys.All(id => now.Base(id) != null), "it plays on: every base held one of the map's");
    }

    // ((1.0.2) Rønne Airport, Babie Doły and Peenemünde gone) A save of the map in between (the ports gone, the airfields not: the pre-release builds after
    // package 7), airfield to airfield: the squadrons at the new field, the DDR's folded into the Polish one (merged at Chkalovsk), a
    // flight on its way home to Peenemünde bound for Chkalovsk and the Polish squadron (not left with nowhere to land), and, Chkalovsk lost, the
    // Polish fighters at red's nearest airfield, not a port, the DDR's folded into them there.
    public static void AnAirfieldsSquadronsGoWhereTheNewDataHasThem()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1972);
        CampaignDefinition old = OldGap(ports: false);
        CampaignState before = StateFactory.Create(old, catalog);
        Squadron ddr = before.Squadrons.Single(s => s.Name == "Volksmarine Fighters");
        Assert.True(ddr.BaseId == "peenemunde" && before.Squadrons.Single(s => s.Name == "Polish Coastal Fighters").BaseId == "babie_doly", "(the old save's fighters at their fields)");
        var home = new Flight
        {
            Id = before.NextId(), Name = "Homebound 1", SideId = "red", Nation = "DDR", SquadronId = ddr.Id, UnitIni = ddr.Airframes[0].UnitIni, Position = new DynamicCampaignMod.Core.Geo.GeoPoint(54.6, 14.5),
            SpeedKnots = 450, FuelNm = 600, MaxFuelNm = 1200, Returning = true, LandingBaseId = "peenemunde",
        };
        home.Airframes.Add(ddr.Airframes[0]);
        home.Route.Add(new RoutePoint { Point = new DynamicCampaignMod.Core.Geo.GeoPoint(54.16, 13.77) });
        before.Flights.Add(home);
        string json = CampaignSave.Write(before, new CampaignSave.Header { CampaignId = old.Id, CampaignName = old.name });

        CampaignDefinition now = CampaignDefinition.Load(TestPaths.Campaign("atlantic_1972_hold_the_gap"));
        CampaignState after = CampaignSave.Read(json, now, out _, out string refused);
        Assert.True(after != null, $"read on the new map ({refused})");
        Assert.True(GoneFields.All(id => !after.BaseOwner.ContainsKey(id) && now.Base(id) == null), "the two airfields gone");
        Folded(after, "chkalovsk", MigsOf(before));
        Flight homeAfter = after.Flights.Single(f => f.Name == "Homebound 1");
        Squadron polishAfter = after.Squadrons.Single(s => s.Name == "Polish Coastal Fighters");
        Assert.True(homeAfter.Returning && homeAfter.LandingBaseId == "chkalovsk" && homeAfter.SquadronId == polishAfter.Id,
                    $"the flight bound home lands at Chkalovsk, into the Polish squadron (to {homeAfter.LandingBaseId}, squadron {homeAfter.SquadronId})");
        Assert.True(after.Messages.Any(m => m.Text.StartsWith("This save is of an older map of the campaign") && m.Text.Contains("Peenemünde")), "told once");
        var sim = new CampaignSim(after, new DynamicCampaignMod.Core.Geo.NavGrid(DynamicCampaignMod.Core.Geo.Heightmap.Load(now.bounds, TestPaths.Heightmap).Carve(now.straits), now.bounds), catalog);
        sim.Advance(after.Now.AddHours(2));
        Assert.True(after.BaseOwner.Keys.All(id => now.Base(id) != null), "it plays on: every base held one of the map's");
        // ((1.0.3) Rønne, gone from this map, back on the new one: red's, as a new campaign has it, with its stocks.)
        Assert.True(after.OwnerOf("bornholm") == "red" && after.OwnerOf("ronne_field") == "red" && after.Stocks.ContainsKey("bornholm"), "Rønne back, red's");

        // Chkalovsk lost to blue in the save: the Polish fighters at red's nearest airfield.
        before.BaseOwner["chkalovsk"] = "blue";
        CampaignState lost = CampaignSave.Read(CampaignSave.Write(before, new CampaignSave.Header { CampaignId = old.Id, CampaignName = old.name }), now, out _, out refused);
        string field = lost?.Squadrons.Single(s => s.Name == "Polish Coastal Fighters").BaseId;
        Assert.True(field != null && now.Base(field)?.kind == BaseKind.AirBase && lost.OwnerOf(field) == "red", $"Chkalovsk lost: the Polish fighters at a red airfield ({field}; {refused})");
        Assert.True(lost.Squadrons.All(s => s.Name != "Volksmarine Fighters")
                    && lost.Squadrons.Count(s => s.SideId == "red" && s.BaseId == field && s.Airframes.Any(a => a.UnitIni == "wp_mig-21")) == 1, $"the DDR's folded into them at {field}");
    }

    // ((1.0.3) A save of 1.0.2's map (no Rønne, no Rønne Airport) of either 1972 campaign: both back
    // as a new campaign has them (Hold the Gap's red, Red Storm Rising's blue), the airfield served from Rønne again, one line told; nothing
    // migrated away (they are out of "removedBases").
    public static void ASaveWithoutRonneGetsBothBack()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1972);
        foreach (var (folder, side) in new[] { ("atlantic_1972_hold_the_gap", "red"), ("atlantic_1972_red_storm_rising", "blue") })
        {
            CampaignDefinition now = CampaignDefinition.Load(TestPaths.Campaign(folder));
            Assert.True(now.Base("bornholm")?.side == side && now.Base("ronne_field")?.port == "bornholm" && now.ColocatedAirfield(now.Base("bornholm"))?.id == "ronne_field"
                        && !now.removedBases.ContainsKey("bornholm") && !now.removedBases.ContainsKey("ronne_field"), $"{folder}: Rønne and its airfield on the map, {side}'s");
            CampaignDefinition old = CampaignDefinition.Load(TestPaths.Campaign(folder));
            old.bases.RemoveAll(b => b.id == "bornholm" || b.id == "ronne_field");
            old.enemyDistractions.RemoveAll(d => d.target == "bornholm");
            CampaignState before = StateFactory.Create(old, catalog);
            string json = CampaignSave.Write(before, new CampaignSave.Header { CampaignId = old.Id, CampaignName = old.name });
            CampaignState after = CampaignSave.Read(json, now, out _, out string refused);
            Assert.True(after != null && after.Messages.All(m => !m.Text.StartsWith("This save is of an older map")), $"{folder}: read, nothing migrated ({refused})");
            var sim = new CampaignSim(after, new DynamicCampaignMod.Core.Geo.NavGrid(DynamicCampaignMod.Core.Geo.Heightmap.Load(now.bounds, TestPaths.Heightmap).Carve(now.straits), now.bounds), catalog);
            Assert.True(after.OwnerOf("bornholm") == side && after.OwnerOf("ronne_field") == side && after.Stocks.ContainsKey("bornholm") && after.Stocks.ContainsKey("ronne_field"),
                        $"{folder}: both back, {side}'s ({after.OwnerOf("bornholm")}, {after.OwnerOf("ronne_field")})");
            Assert.True(after.Messages.Any(m => m.Text.StartsWith("New on the campaign's map since this save") && m.Text.Contains("Rønne Airport")), $"{folder}: told");
            sim.Advance(after.Now.AddHours(2));
        }
    }

    // ((1.0.3) Nothing left at a
    // removed base: in a 1.0 save where blue has taken Peenemünde, his squadron and his battalions ashore there go to a blue airfield (the
    // battalions were dropped before), red's battalions ashore at Gdynia to Kaliningrad; a division of the land war marching to sail from
    // Świnoujście, one at sea for Gdynia, a troop convoy for Liepāja and a division it landed there sail from and for Kaliningrad; a land-war
    // warning for Gdynia goes.
    public static void NothingIsLeftAtARemovedBase()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1972);
        CampaignDefinition old = OldGap();
        CampaignState before = StateFactory.Create(old, catalog);
        before.SetOwner("peenemunde", "blue");
        Squadron wing = before.Squadrons.First(s => s.SideId == "blue" && s.Airframes.Count > 0);
        wing.BaseId = "peenemunde";
        var ours = new[] { 0.8, 1.0 }.Select((strength, i) => new GroundUnit
        {
            Id = before.NextId(), Name = $"Marine Battalion {i + 1}", SideId = "blue", Nation = "US", TemplateId = "marines", Strength = strength, MaxStrength = 1, BaseId = "peenemunde",
        }).ToList();
        var theirs = new GroundUnit { Id = before.NextId(), Name = "Polish Battalion", SideId = "red", Nation = "Poland", TemplateId = "infantry", Strength = 1, MaxStrength = 1, BaseId = "gdynia" };
        before.GroundUnits.AddRange(ours);
        before.GroundUnits.Add(theirs);
        var marching = new DivisionState { Id = before.Fronts.NewDivisionId(), Name = "Marching Division", SideId = "red", Nation = "Poland", Type = "infantry", CellId = "0,0", Strength = 100, Organisation = 50, SailFrom = "swinoujscie", SailTo = "copenhagen" };
        before.Fronts.Divisions.Add(marching);
        var sailing = new DivisionVoyage { Division = new DivisionState { Id = before.Fronts.NewDivisionId(), Name = "Sailing Division", SideId = "red", Nation = "Poland", Type = "infantry", Strength = 100 }, FromBaseId = "kiel", ToBaseId = "gdynia" };
        before.Fronts.Voyages.Add(sailing);
        var pool = new FrontReinforcementState { Convoyed = true };
        pool.Underway.Add(new TroopConvoyRecord { GroupId = before.TaskForces.First(t => t.SideId == "red").Id, Unit = "Convoyed Division", Type = "infantry", ToBaseId = "liepaja", Lift = true });
        pool.Credits.Add(new TroopCredit { Unit = "Landed Division", Type = "infantry", Share = 1, BaseId = "liepaja" });
        before.Fronts.Reinforcements["test/pool"] = pool;
        before.Fronts.Threats.Add(new BaseThreat { BaseId = "gdynia", SideId = "red", CellId = "0,0" });
        string json = CampaignSave.Write(before, new CampaignSave.Header { CampaignId = old.Id, CampaignName = old.name });

        CampaignDefinition now = CampaignDefinition.Load(TestPaths.Campaign("atlantic_1972_hold_the_gap"));
        CampaignState after = CampaignSave.Read(json, now, out _, out string refused);
        Assert.True(after != null, $"read on the new map ({refused})");
        string[] gone = new[] { "liepaja", "gdynia", "swinoujscie" }.Concat(GoneFields).ToArray();
        var oursAfter = after.GroundUnits.Where(g => g.SideId == "blue" && g.Name.StartsWith("Marine Battalion")).ToList();
        Assert.True(oursAfter.Count == 2 && oursAfter.Select(g => g.Strength).OrderBy(s => s).SequenceEqual(new[] { 0.8, 1.0 }), $"his battalions kept, at their strength ({oursAfter.Count})");
        string field = oursAfter[0].BaseId;
        Assert.True(oursAfter.All(g => g.BaseId == field && !g.Embarked) && now.Base(field)?.kind == BaseKind.AirBase && after.OwnerOf(field) == "blue",
                    $"ashore at a blue airfield ({field}, {after.OwnerOf(field)})");
        Squadron wingAfter = after.Squadrons.Single(s => s.Id == wing.Id || s.Airframes.Any(a => a.Id == wing.Airframes[0].Id));
        Assert.True(after.OwnerOf(wingAfter.BaseId) == "blue" && now.Base(wingAfter.BaseId)?.kind == BaseKind.AirBase, $"his squadron at a blue airfield ({wingAfter.BaseId})");
        Assert.True(after.GroundUnits.Single(g => g.Name == "Polish Battalion").BaseId == "kaliningrad", "red's battalion at Gdynia ashore at Kaliningrad");
        Assert.True(after.GroundUnits.All(g => !gone.Contains(g.BaseId)), "no battalion at a removed base");
        DivisionState marchingAfter = after.Fronts.Divisions.Single(d => d.Name == "Marching Division");
        DivisionVoyage sailingAfter = after.Fronts.Voyages.Single(v => v.Division.Name == "Sailing Division");
        FrontReinforcementState poolAfter = after.Fronts.Reinforcements["test/pool"];
        Assert.True(marchingAfter.SailFrom == "kaliningrad" && marchingAfter.SailTo == "copenhagen", $"the marching division sails from Kaliningrad ({marchingAfter.SailFrom} for {marchingAfter.SailTo})");
        Assert.True(sailingAfter.FromBaseId == "kiel" && sailingAfter.ToBaseId == "kaliningrad", $"the division at sea for Kaliningrad ({sailingAfter.ToBaseId})");
        Assert.True(poolAfter.Underway.Single().ToBaseId == "kaliningrad" && poolAfter.Credits.Single().BaseId == "kaliningrad", "the troop convoy and its landed division at Kaliningrad");
        Assert.True(after.Fronts.Threats.All(t => !gone.Contains(t.BaseId)), "no warning for a removed base");
    }

    // East Asia's Delta IIIs, gone from the campaign: an older save loads without their group (removedUnits).
    public static void AnOlderSavesDeltasAreTakenOff()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        CampaignDefinition now = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        CampaignState state = StateFactory.Create(now, catalog);
        TaskForce deltas = state.TaskForces.First(t => t.SideId == "red" && t.Ships.Count > 0 && t.AtSea);
        deltas.Ships.Clear();
        deltas.Ships.Add(new Hull { Id = state.NextShipId(), UnitIni = "wp_ssbn_delta3", Name = "K-211" });
        deltas.Name = "Okhotsk SSBN Patrol";
        // (Saved with a contact waiting on the Deltas and a blue group: the Deltas out of it.)
        TaskForce blue = state.TaskForces.First(t => t.SideId == "blue" && t.Ships.Count > 0);
        state.PendingEngagement = new Engagement { Id = state.NextId(), Point = deltas.Position, PlayerSideId = "blue", EnemySideId = "red" };
        state.PendingEngagement.Contacts.Add(blue);
        state.PendingEngagement.Contacts.Add(deltas);
        string json = CampaignSave.Write(state, new CampaignSave.Header { CampaignId = now.Id, CampaignName = now.name });
        CampaignState after = CampaignSave.Read(json, now, out _, out string refused);
        Assert.True(after != null && after.TaskForces.All(t => t.Ships.All(h => h.UnitIni != "wp_ssbn_delta3")) && after.TaskForces.All(t => t.Name != "Okhotsk SSBN Patrol"),
                    $"no Delta III left ({refused})");
        Assert.True(after.PendingEngagement != null && after.PendingEngagement.Contacts.Count == 1 && after.PendingEngagement.Contacts.All(m => m is TaskForce t && after.TaskForces.Contains(t)),
                    $"the contact waiting holds no group taken off ({string.Join(", ", after.PendingEngagement?.Contacts.Select(m => m.Name) ?? new string[0])})");

        // A contact of the Deltas alone: no contact left.
        state.PendingEngagement.Contacts.Remove(blue);
        CampaignState alone = CampaignSave.Read(CampaignSave.Write(state, new CampaignSave.Header { CampaignId = now.Id, CampaignName = now.name }), now, out _, out _);
        Assert.True(alone != null && alone.PendingEngagement == null, "a contact of the Deltas alone dropped");
    }
}
