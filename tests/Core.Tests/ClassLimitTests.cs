using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;

// Rework A, item A4 "historical class caps + hull names": a ship class's catalogue "limit" caps the side's
// ships of it, afloat (its entry's flag, no named stand-in) and on order, for the player and the AI; variants of one class share a
// "pool"'s total; a sunk ship frees its slot. New ships take their class's next historical name (hull_names.json), never one afloat or
// given before, then "Class N". Each shipped campaign starts within its caps, its start counts as the history has them.
internal static class ClassLimitTests
{
    private const string Knox = "usn_ff_knox_84", Perry = "usn_ffg_oliver_hazard_perry", Krivak = "wp_skr_krivak2";

    // The test campaign, blue's Knox capped at `knoxes` (it opens with three), red's Krivak II at `krivaks`; Yokosuka and Vladivostok
    // yards; red's task forces taken off unless `redShips` (its free escorts, the floor, come at once without them).
    private static CampaignSim World(int? knoxes, int? krivaks = null, bool redShips = true, Action<CampaignDefinition> more = null)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.ranks["blue"] = new List<RankDefinition> { new RankDefinition { name = "Captain", renown = 0 } };
            c.ranks["red"] = new List<RankDefinition> { new RankDefinition { name = "Kapitan", renown = 0 } };
            c.catalogue.Add(new CatalogueEntry { unit = Knox, side = "blue", nation = "US", tier = 0, limit = knoxes });
            c.catalogue.Add(new CatalogueEntry { unit = Krivak, side = "red", nation = "Soviet", tier = 0, limit = krivaks });
            c.Base("yokosuka").depot = true;
            c.yards["US"] = "yokosuka";
            c.Base("vladivostok").depot = true;
            c.yards["Soviet"] = "vladivostok";
            more?.Invoke(c);
        });
        if (!redShips)
            sim.State.TaskForces.RemoveAll(t => t.SideId == "red");
        sim.State.Points["blue"] = 100000;
        sim.Shipyards.Threatened = (side, at) => false;
        return sim;
    }

    private static CatalogueEntry Entry(CampaignSim sim, string unit) => sim.State.Definition.catalogue.First(e => e.unit == unit);

    private static List<Hull> Afloat(CampaignSim sim, string side, string unit) =>
        sim.State.TaskForces.Where(t => t.SideId == side).SelectMany(t => t.Ships).Where(s => s.UnitIni == unit).ToList();

    private static TaskForce Group(CampaignSim sim, string side) => sim.State.TaskForces.First(t => t.SideId == side && t.Convoy == null);

    // The player: with three Knoxes afloat and a limit of four, one more is ordered; the next is refused with the reason ("All 4
    // Knox-class ... in service."), no points taken; the shipyard's count says 4 of 4.
    public static void TheLimitBlocksThePlayer()
    {
        CampaignSim sim = World(knoxes: 4);
        CatalogueEntry knox = Entry(sim, Knox);
        Assert.True(Afloat(sim, "blue", Knox).Count == 3 && ClassLimits.InService(sim.State, sim.Catalog, knox) == 3, "three Knoxes at the start");
        Assert.True(sim.Shipyards.Order(knox) == null, "a fourth ordered");
        int points = sim.State.PointsOf("blue");
        string refused = sim.Shipyards.Order(knox);
        Assert.True(refused != null && refused.StartsWith("All 4 ") && refused.EndsWith(" in service.") && sim.State.PointsOf("blue") == points
                    && sim.State.BuildOrders.Count(o => o.UnitIni == Knox) == 1, $"the fifth refused ({refused}), nothing paid");
        var tally = new ClassLimits.Tally(sim.State, sim.Catalog, "blue");
        Assert.True(tally.AfloatOf(knox) == 3 && tally.OrderedOf(knox) == 1 && tally.Full(knox), "3 afloat and 1 on order: at the limit");
        // (No limit: as before.)
        CampaignSim free = World(knoxes: null);
        for (int i = 0; i < 3; i++)
            Assert.True(free.Shipyards.Order(Entry(free, Knox)) == null, "no limit: ordered");
    }

    // A pool: the Perry short hull and the Knox (standing in for the long hull here) share 4: three Knoxes and one Perry fill it, both
    // entries refused; the pool's total stands on each.
    public static void APoolIsShared()
    {
        CampaignSim sim = World(knoxes: 4, more: c =>
        {
            c.catalogue.First(e => e.unit == Knox).pool = "frigates";
            c.catalogue.Add(new CatalogueEntry { unit = Perry, side = "blue", nation = "US", tier = 0, limit = 4, pool = "frigates" });
        });
        CatalogueEntry knox = Entry(sim, Knox), perry = Entry(sim, Perry);
        Assert.True(ClassLimits.UnitsOf(sim.State.Definition, perry).OrderBy(u => u).SequenceEqual(new[] { Knox, Perry }.OrderBy(u => u)), "the pool's classes");
        Assert.True(ClassLimits.InService(sim.State, sim.Catalog, perry) == 3, "the Knoxes count for the Perry too");
        Assert.True(sim.Shipyards.Order(perry) == null, "one Perry ordered");
        Assert.True(sim.Shipyards.Order(perry) != null && sim.Shipyards.Order(knox) is string why && why.Contains("its 2 variants together"), "both refused, the pool full");
        // ("poolAlso": a start-only member outside the catalogue counts too.)
        CampaignSim also = World(knoxes: 4, more: c =>
        {
            c.catalogue.First(e => e.unit == Knox).pool = "frigates";
            c.catalogue.First(e => e.unit == Knox).poolAlso = new List<string> { "usn_ddg_adams_late" };
        });
        Assert.True(ClassLimits.InService(also.State, also.Catalog, Entry(also, Knox)) == 4, "the start's Adams counted in the pool (poolAlso)");
    }

    // Only the entry's flag and no named stand-in: a Knox campaign.json "standIns" names ("Midway CV-41"), one flying Japan's flag, are
    // not Knoxes; one renamed (a real hull the game lacks, of our list, or named by campaign.json as its navy wrote it) is.
    public static void StandInsDontCount()
    {
        CampaignSim sim = World(knoxes: 5);
        sim.State.Definition.hullNames = new HullNamesDefinition { classes = { [Knox] = new HullNamesDefinition.ClassNames { nation = "US", names = { "Knox FF-1052", "Gray FF-1054" } } } };
        sim.State.Definition.standIns.Add($"{Knox} named Midway CV-41");
        CatalogueEntry knox = Entry(sim, Knox);
        TaskForce group = Group(sim, "blue");
        group.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = Knox, Name = "Midway CV-41", Renamed = true });
        group.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = Knox, Name = "Yamagumo DD-113", Nation = "Japan" });
        Assert.True(ClassLimits.InService(sim.State, sim.Catalog, knox) == 3, $"the stand-ins not counted ({ClassLimits.InService(sim.State, sim.Catalog, knox)})");
        Assert.True(HullNames.StandIn(sim.State.Definition, group.Ships[group.Ships.Count - 2]), "Midway on a Knox hull: a stand-in");
        group.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = Knox, Name = "Gray FF-1054", Renamed = true });
        group.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = Knox, Name = "Hepburn DE-1055", Renamed = true });
        Assert.True(ClassLimits.InService(sim.State, sim.Catalog, knox) == 5 && ClassLimits.Full(sim.State, sim.Catalog, knox), "Gray and Hepburn, renamed real hulls: Knoxes");
    }

    // A sunk ship frees its slot: at the limit, one Knox lost, one more can be ordered.
    public static void ASunkShipFreesItsSlot()
    {
        CampaignSim sim = World(knoxes: 3);
        CatalogueEntry knox = Entry(sim, Knox);
        Assert.True(sim.Shipyards.Order(knox) != null, "at the limit");
        TaskForce group = sim.State.TaskForces.First(t => t.SideId == "blue" && t.Ships.Any(s => s.UnitIni == Knox));
        group.Ships.Remove(group.Ships.First(s => s.UnitIni == Knox));
        Assert.True(sim.Shipyards.Order(knox) == null, "one sunk: one more");
    }

    // Names: a class with a list takes its names in order, the game's (its variant) first, then ours (the Default under that name,
    // Renamed); never one afloat, nor one given before (sunk); the list run out, the class's name and a number.
    public static void NamesAreTakenInOrderThenClassN()
    {
        CampaignSim sim = World(knoxes: null);
        sim.State.Definition.hullNames = new HullNamesDefinition
        {
            classes = { [Knox] = new HullNamesDefinition.ClassNames { nation = "US", names = { "Knox FF-1052", "Roark FF-1053", "Gray FF-1054", "Hepburn FF-1055" } } },
        };
        // (Blue's three Knoxes away: a fresh class.)
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue"))
            t.Ships.RemoveAll(s => s.UnitIni == Knox);
        sim.State.HullNamesGiven.Clear();
        Hull Built()
        {
            var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = Knox };
            Shipyards.NameHull(sim.State, sim.Catalog, hull, "blue");
            Group(sim, "blue").Ships.Add(hull);
            return hull;
        }
        Hull knox = Built(), roark = Built(), gray = Built();
        Assert.True(knox.Name == "Knox FF-1052" && knox.Variant == "Variant1" && !knox.Renamed
                    && roark.Name == "Roark FF-1053" && roark.Variant == "Variant2" && !roark.Renamed, "the game's names first, on their variants");
        Assert.True(gray.Name == "Gray FF-1054" && gray.Variant == null && gray.Renamed && !HullNames.StandIn(sim.State.Definition, gray), "then ours, renamed, no stand-in");
        // (A preview, the shipyard's: the next name, not taken.)
        var preview = new Hull { UnitIni = Knox };
        Shipyards.NameHull(sim.State, sim.Catalog, preview, "blue", preview: true);
        Assert.True(preview.Name == "Hepburn FF-1055" && !sim.State.HullNamesGiven.Contains(HullNames.Key("blue", Knox, "Hepburn FF-1055")), "a preview takes none");
        // Gray sunk: never given again.
        Group(sim, "blue").Ships.Remove(gray);
        Hull hepburn = Built(), next = Built(), after = Built();
        string type = sim.Catalog.DisplayName(Knox);
        Assert.True(hepburn.Name == "Hepburn FF-1055" && next.Name == type && after.Name == type + " 2", $"then the class's name ({hepburn.Name}, {next.Name}, {after.Name})");
        // (A hull of another flag takes none of the list's names.)
        var japanese = new Hull { Id = sim.State.NextShipId(), UnitIni = Knox, Nation = "Japan" };
        Assert.True(HullNames.ListFor(sim.State, sim.Catalog, "blue", japanese) == null, "another flag: no list");
    }

    // Each shipped campaign starts within its caps (none over; an older save over one keeps its ships), and its start's counts (its
    // entry's flag, no stand-ins) are docs/caps/caps.csv's ("at_start"): Midway not a Kitty Hawk, Shirane and Kurama not
    // Harunas, an ally's ship on a US or Soviet class not one of them. Every pool's entries carry the same limit. Every class's list
    // names are distinct, none of the game's unused ones (the Prj 1124M boats in 1985).
    public static void EachCampaignStartsWithinItsCaps()
    {
        string caps = Path.Combine(Path.GetDirectoryName(TestPaths.Fixture), "..", "..", "..", "docs", "caps", "caps.csv");
        var rows = File.ReadLines(caps).Skip(1).Select(l => l.Split(',')).Select(p => (Campaign: p[0], Side: p[1], Unit: p[2], Limit: int.Parse(p[5]), AtStart: int.Parse(p[6]))).ToList();
        foreach (var (id, year) in new[] { ("east_asia_1985", 1985), ("pacific_1985_red_tide", 1985), ("atlantic_1972_hold_the_gap", 1972) })
        {
            CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Campaign(id));
            var catalog = new HistoricalStartTests.GameHulls(year);
            // (The campaign as it opens: a sim, whose depots form their convoys, each with a free frigate. They are not
            // counted (convoy escorts never count) and take generic names, none of the lists'.)
            Heightmap heights = Heightmap.Load(campaign.bounds, TestPaths.Heightmap);
            if (campaign.straits != null)
                heights = heights.Carve(campaign.straits);
            var sim = new CampaignSim(StateFactory.Create(campaign, catalog), new NavGrid(heights, campaign.bounds), catalog);
            CampaignState state = sim.State;
            // ((Rework N2) No standing fleets any more: a named convoy formed at each depot, as Admiralty orders will.)
            foreach (BaseDefinition depot in state.Definition.bases.Where(state.IsDepot).ToList())
                if (Supply.Destinations(state, state.OwnerOf(depot.id)).FirstOrDefault() is BaseDefinition to)
                    sim.Supply.Sail(state.OwnerOf(depot.id), depot, to, new BaseStock());
            List<Hull> escorts = state.TaskForces.Where(t => t.Convoy != null).SelectMany(t => t.Ships).Where(s => s.Id != 0 && s.Name.Contains(" escort)")).ToList();
            Assert.True(escorts.Count > 0 && escorts.All(e => e.Variant == null && !e.Renamed && !state.HullNamesGiven.Contains(HullNames.Key(state.TaskForces.First(t => t.Ships.Contains(e)).SideId, e.UnitIni, e.Name))),
                        $"{id}: {escorts.Count} convoy escorts, generically named ({escorts.FirstOrDefault()?.Name})");
            Assert.True(campaign.hullNames != null && campaign.hullNames.year == year, $"{id}: its hull names of {year}");
            var problems = new List<string>();
            foreach (var row in rows.Where(r => r.Campaign == id))
            {
                CatalogueEntry entry = campaign.catalogue.Single(e => e.unit == row.Unit && e.side == row.Side);
                var tally = new ClassLimits.Tally(state, catalog, row.Side);
                if (entry.Limit != row.Limit)
                    problems.Add($"{row.Unit} limit {entry.Limit}, not {row.Limit}");                if (tally.InServiceOf(entry) > row.Limit)
                    problems.Add($"{row.Unit} {tally.InServiceOf(entry)} over {row.Limit}");
                // (Per class, not per pool: caps.csv's at_start.)
                int own = new ClassLimits.Tally(state, catalog, row.Side).AfloatOf(new CatalogueEntry { unit = row.Unit, side = row.Side, nation = entry.nation });
                if (own != row.AtStart)
                    problems.Add($"{row.Side} {row.Unit} {own} at the start, not {row.AtStart}");
            }
            Assert.True(problems.Count == 0, $"{id}: {string.Join("; ", problems)}");
            Assert.True(campaign.catalogue.All(e => e.max == 0), $"{id}: no old \"max\" left");
        }
        CampaignDefinition pacific = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        List<string> grishas = pacific.hullNames.For("wp_mpk_grisha3", "Soviet");
        Assert.True(grishas.Count == 26 && !grishas.Contains("MPK-44"), "Grisha III 1985: the 26 real hulls, no Prj 1124M");
    }

    // A start's Grisha IIIs (1985) sail under the real hulls' names (the list), not the game's Prj 1124M ones; the names given at the
    // start are remembered.
    public static void TheStartTakesTheListsToo()
    {
        CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var catalog = new HistoricalStartTests.GameHulls();
        CampaignState state = StateFactory.Create(campaign, catalog);
        List<string> list = campaign.hullNames.For("wp_mpk_grisha3", "Soviet");
        List<Hull> grishas = state.TaskForces.Where(t => t.SideId == "red").SelectMany(t => t.Ships).Where(s => s.UnitIni == "wp_mpk_grisha3").ToList();
        Assert.True(grishas.Count > 0 && grishas.All(g => list.Contains(g.Name)) && grishas.Select(g => g.Name).Distinct().Count() == grishas.Count,
                    $"the list's names, each once: {string.Join(", ", grishas.Select(g => g.Name))}");
        Assert.True(grishas.All(g => state.HullNamesGiven.Contains(HullNames.Key("red", g.UnitIni, g.Name))), "remembered as given");
    }

    // A campaign.json of the test campaign changed by `edit`, with an optional hull_names.json; the load's refusal, or null.
    private static string Refused(Action<JObject> edit, string hullNames = null)
    {
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", $"limits_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        JObject json = JObject.Parse(File.ReadAllText(TestPaths.Fixture));
        edit(json);
        File.WriteAllText(Path.Combine(folder, "campaign.json"), json.ToString());
        if (hullNames != null)
            File.WriteAllText(Path.Combine(folder, CampaignDefinition.HullNamesFile), hullNames);
        try
        {
            CampaignDefinition.Load(Path.Combine(folder, "campaign.json"));
            return null;
        }
        catch (InvalidDataException e)
        {
            return e.Message;
        }
    }

    private static JObject Ship(string unit, string side, string nation, string extra) =>
        JObject.Parse($"{{\"unit\": \"{unit}\", \"side\": \"{side}\", \"nation\": \"{nation}\", \"tier\": 0{extra}}}");

    // Validated at load: a limit 0 or more, a ship class's only, not with the old "max"; a pool only with a limit, its
    // entries' limits equal; hull_names.json of the campaign's year, its names given and distinct.
    public static void LimitsAndNamesAreValidatedAtLoad()
    {
        void Catalogue(JObject j, params JObject[] entries)
        {
            var list = (JArray)j["catalogue"] ?? new JArray();
            foreach (JObject e in entries)
                list.Add(e);
            j["catalogue"] = list;
        }
        Assert.True(Refused(j => Catalogue(j, Ship(Knox, "blue", "US", ", \"limit\": 3, \"pool\": \"f\""), Ship(Perry, "blue", "US", ", \"limit\": 3, \"pool\": \"f\""))) == null, "a good pool loads");
        Assert.True(Refused(j => Catalogue(j, Ship(Knox, "blue", "US", ", \"limit\": -1"))) is string below && below.Contains("below 0"), "a limit below 0");
        Assert.True(Refused(j => Catalogue(j, Ship(Knox, "blue", "US", ", \"limit\": 2, \"max\": 3"))) is string both && both.Contains("\"max\""), "limit and max");
        Assert.True(Refused(j => Catalogue(j, Ship("usaf_f-15c", "blue", "US", ", \"aircraft\": true, \"limit\": 2"))) is string air && air.Contains("only a ship class"), "an aircraft's limit");
        Assert.True(Refused(j => Catalogue(j, Ship(Knox, "blue", "US", ", \"pool\": \"f\""))) is string bare && bare.Contains("without a \"limit\""), "a pool without a limit");
        Assert.True(Refused(j => Catalogue(j, Ship(Knox, "blue", "US", ", \"limit\": 3, \"pool\": \"f\""), Ship(Perry, "blue", "US", ", \"limit\": 4, \"pool\": \"f\""))) is string uneven
                    && uneven.Contains("different"), "a pool's limits differ");
        Assert.True(Refused(j => Catalogue(j, Ship(Knox, "blue", "US", ", \"limit\": 3, \"pool\": \"f\", \"poolAlso\": [\"" + Perry + "\"]"), Ship(Perry, "blue", "US", ", \"limit\": 3"))) is string listed
                    && listed.Contains("poolAlso"), "poolAlso naming a catalogue entry");
        Assert.True(Refused(j => j["standIns"] = new JArray("usn_ff_knox_84 named Nobody FF-1")) is string stand && stand.Contains("standIns"), "a stand-in no force names");
        // (The old "max" alone: read as the limit, for an older or a third party's campaign.)
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", $"limits_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        JObject old = JObject.Parse(File.ReadAllText(TestPaths.Fixture));
        Catalogue(old, Ship(Knox, "blue", "US", ", \"max\": 3"));
        File.WriteAllText(Path.Combine(folder, "campaign.json"), old.ToString());
        Assert.True(CampaignDefinition.Load(Path.Combine(folder, "campaign.json")).catalogue.Last().Limit == 3, "an old max read as the limit");

        string Names(int year, string names) => $"{{\"year\": {year}, \"classes\": {{\"{Knox}\": {{\"nation\": \"US\", \"names\": [{names}]}}}}}}";
        Assert.True(Refused(j => { }, Names(1985, "\"Knox FF-1052\", \"Roark FF-1053\"")) == null, "good names load");
        Assert.True(Refused(j => { }, Names(1972, "\"Knox FF-1052\"")) is string year && year.Contains("year"), "another year's names");
        Assert.True(Refused(j => { }, Names(1985, "\"Knox FF-1052\", \"Knox FF-1052\"")) is string twice && twice.Contains("twice"), "a name twice");
        Assert.True(Refused(j => { }, Names(1985, "")) is string none && none.Contains("names"), "no names");
        Assert.True(Refused(j => { }, Names(1985, "\"Knox FF-1052\"").Replace("\"US\"", "\"Narnia\"")) is string flag && flag.Contains("nation"), "a nation not the campaign's");
    }
}
