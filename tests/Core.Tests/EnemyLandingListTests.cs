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

// (Rework P6, package A1) The game master's list of big landings and its
// distraction places in campaign.json ("enemyLandings", "enemyDistractions", "outposts"): checked at load (what can't be used left out with a
// note, never thrown), the four shipped campaigns' lists (P6) resolving on their bases, land cells, seas and lift,
// no big landing on a spared homeland, an older campaign with none, and the saved record and list state across a save.
internal static class EnemyLandingListTests
{
    private static readonly string[] Shipped = { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" };

    // East Asia 1985 copied to a temp folder with its lists changed by `edit`, loaded.
    private static CampaignDefinition LoadEdited(string id, Action<JObject> edit)
    {
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", $"p6a1_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        JObject json = JObject.Parse(TestPaths.CampaignForACopy(id));
        edit(json);
        string path = Path.Combine(folder, "campaign.json");
        File.WriteAllText(path, json.ToString());
        return CampaignDefinition.Load(path);
    }

    private static JObject Entry(string json) => JObject.Parse(json);

    // Checked at load: an entry that can't be used is logged in LoadNotes and left out, the rest kept in their order; a starting port that
    // is no port dropped from its entry; nothing thrown.
    public static void TheListLoadsAndSkipsBadEntries()
    {
        CampaignDefinition d = LoadEdited("east_asia_1985", j =>
        {
            var landings = (JArray)j["enemyLandings"];
            landings.Add(Entry("{\"side\": \"green\", \"name\": \"Nowhere side\", \"target\": \"guam\"}"));
            landings.Add(Entry("{\"side\": \"red\", \"name\": \"No base\", \"target\": \"atlantis\"}"));
            landings.Add(Entry("{\"side\": \"red\", \"name\": \"Neither\"}"));
            landings.Add(Entry("{\"side\": \"red\", \"name\": \"Pearl\", \"target\": \"pearl_harbor\"}"));
            landings.Add(Entry("{\"side\": \"red\", \"name\": \"Bad region\", \"beach\": {\"name\": \"B1\", \"region\": \"mars\", \"lat\": 33.65, \"lon\": 130.33}}"));
            landings.Add(Entry("{\"side\": \"red\", \"name\": \"Off region\", \"beach\": {\"name\": \"B2\", \"region\": \"kyushu\", \"lat\": 43.25, \"lon\": 141.3}}"));
            landings.Add(Entry("{\"side\": \"red\", \"name\": \"Bad once\", \"target\": \"kure\", \"once\": \"maybe\"}"));
            landings.Add(Entry("{\"side\": \"red\", \"name\": \"No opening\", \"target\": \"kure\", \"opening\": true}"));
            landings.Add(Entry("{\"side\": \"red\", \"name\": \"Kure\", \"target\": \"kure\", \"from\": [\"vladivostok\", \"knevichi\", \"atlantis\"]}"));
            var distractions = (JArray)j["enemyDistractions"];
            distractions.Add(Entry("{\"side\": \"red\", \"kind\": \"raid\", \"name\": \"Bad kind\", \"target\": \"wake\"}"));
            distractions.Add(Entry("{\"side\": \"red\", \"kind\": \"landing\", \"name\": \"A naval base\", \"target\": \"kure\"}"));
            distractions.Add(Entry("{\"side\": \"red\", \"kind\": \"landing\", \"name\": \"A depot\", \"target\": \"sydney\"}"));
            distractions.Add(Entry("{\"side\": \"red\", \"kind\": \"landing\", \"name\": \"Both\", \"target\": \"wake\", \"beach\": {\"name\": \"B3\", \"region\": \"korea\", \"lat\": 37.45, \"lon\": 129.17}}"));
            distractions.Add(Entry("{\"side\": \"red\", \"kind\": \"feint\", \"name\": \"No decoy\"}"));
            distractions.Add(Entry("{\"side\": \"red\", \"kind\": \"demonstration\", \"name\": \"No point\"}"));
            distractions.Add(Entry("{\"side\": \"red\", \"kind\": \"landing\", \"name\": \"Not spared\", \"target\": \"cairns\", \"homeland\": true}"));
            j["outposts"] = JObject.Parse("{\"green\": [\"guam\"], \"blue\": [\"vladivostok\"]}");
        });
        List<string> notes = d.LoadNotes;
        string all = string.Join(" | ", notes);
        foreach (string name in new[] { "Nowhere side", "No base", "Neither", "Pearl", "Bad region", "Off region", "Bad once", "No opening" })
            Assert.True(d.enemyLandings.All(e => e.name != name) && notes.Any(n => n.Contains($"\"{name}\"") && n.Contains("left out")), $"{name}: left out and told ({all})");
        foreach (string name in new[] { "Bad kind", "A naval base", "A depot", "Both", "No decoy", "No point", "Not spared" })
            Assert.True(d.enemyDistractions.All(e => e.name != name) && notes.Any(n => n.Contains($"\"{name}\"") && n.Contains("left out")), $"{name}: left out and told ({all})");
        Assert.True(notes.Any(n => n.Contains("\"notObjectiveFor\" red")) && notes.Any(n => n.Contains("no minor place")), $"the reasons said ({all})");
        // (The good entries kept, in their order: the shipped six and the opening, then Kure with its one real port.)
        EnemyLandingDefinition kure = d.enemyLandings.Single(e => e.name == "Kure");
        Assert.True(kure.from.SequenceEqual(new[] { "vladivostok" }) && notes.Count(n => n.Contains("\"Kure\"") && n.Contains("dropped")) == 2, $"its airfield and its unknown port dropped ({all})");
        List<EnemyLandingDefinition> list = EnemyLandingPlaces.List(d, "red");
        Assert.True(list.Count == 7 && list[0].name == "Hakata Bay" && list.Last().name == "Kure" && list.All(e => !e.opening), $"the list in its order: {string.Join(", ", list.Select(e => e.name))}");
        Assert.True(EnemyLandingPlaces.OpeningRetry(d, "red", "sasebo")?.from.First() == "vladivostok", "the opening's retry kept apart");
        Assert.True(!d.outposts.ContainsKey("green") && d.outposts["blue"].Count == 0 && !EnemyLandingPlaces.Spared(d, "blue") && notes.Any(n => n.Contains("vladivostok") && n.Contains("outposts")),
                    $"the outposts of an unknown side and another side's base left out ({all})");
    }

    // The four shipped campaigns' lists (P6): load with nothing left out; each target is a base of the side it lands
    // against at the start, or the lander's own for a counter-landing ("once": "his"); each beach finds a coastal cell of its region; each
    // starting port is a port of the lander's at the start, on the target's sea, within the 9 days' sail; a navy with lift (ground.lift) may go
    // to the target by its home waters; a distraction landing only on minor places; a demonstration's point at sea.
    public static void TheShippedListsResolve()
    {
        var expected = new Dictionary<string, (int List, int Openings, int Distractions)>
        {
            // ((1.0.3: both Rønne bases back in) Red Storm Rising's small NATO landing on Bornholm back with Rønne: 9.)
            ["east_asia_1985"] = (6, 1, 8), ["pacific_1985_red_tide"] = (7, 0, 8), ["atlantic_1972_hold_the_gap"] = (5, 2, 9), ["atlantic_1972_red_storm_rising"] = (7, 0, 9),
        };
        foreach (string id in Shipped)
        {
            CampaignSim sim = GameMasterWorlds.Start(id);
            CampaignState state = sim.State;
            CampaignDefinition d = state.Definition;
            NavGrid nav = GameMasterWorlds.Nav(id);
            Assert.True(d.LoadNotes.Count == 0, $"{id}: nothing left out ({string.Join(" | ", d.LoadNotes)})");
            string side = d.enemyLandings.Select(e => e.side).Distinct().Single();
            string defender = EnemyLandingPlaces.Defender(d, side);
            Assert.True(state.AiSides.ContainsKey(side) && state.PlayerSideId == defender, $"{id}: the lists are the AI side's ({side})");
            Assert.True(EnemyLandingPlaces.List(d, side).Count == expected[id].List && d.enemyLandings.Count(e => e.opening) == expected[id].Openings
                        && d.enemyDistractions.Count == expected[id].Distractions, $"{id}: the plan's lists");
            Assert.True(d.enemyDistractions.All(e => e.side == side), $"{id}: one side's");
            List<string> lifts = d.catalogue.Where(e => e.side == side && !e.aircraft && !e.ground && d.ground?.lift != null && d.ground.lift.TryGetValue(e.unit, out int n) && n > 0)
                .Select(e => e.unit).Distinct().ToList();
            Assert.True(lifts.Count > 0, $"{id}: {side} has landing ships");

            void Place(string what, string targetId, EnemyBeachDefinition beach, string once, List<string> from, bool lift, GeoPoint? point = null)
            {
                BaseDefinition target = targetId == null ? null : d.Base(targetId);
                GeoPoint at;
                if (point is GeoPoint given)
                    at = given;
                else if (target != null)
                {
                    at = state.Position(target);
                    string owner = target.side;
                    Assert.True(once == EnemyLandingDefinition.His ? owner == side : owner == defender, $"{id} {what}: {targetId} is {owner}'s at the start (once: {once ?? "-"})");
                    Assert.True(!target.IsObjectiveExemptFor(side), $"{id} {what}: never a notObjectiveFor base");
                }
                else
                    at = new GeoPoint(beach.lat, beach.lon);
                if (beach != null)
                {
                    LandCell cell = EnemyLandings.BeachCell(sim.Land, d, beach);
                    Assert.True(cell != null && cell.Coast, $"{id} {what}: the beach {beach.name} finds a coastal cell of {beach.region}");
                }
                Assert.True(from.Count > 0, $"{id} {what}: a starting port");
                foreach (string portId in from)
                {
                    BaseDefinition port = d.Base(portId);
                    Assert.True(port != null && port.kind != BaseKind.AirBase && port.side == side, $"{id} {what}: {portId} is a port of {side}'s at the start");
                    GeoPoint p = state.Position(port);
                    Assert.True(nav.SameSea(p, at), $"{id} {what}: {portId} on the target's sea");
                    double nm = GeoPoint.DistanceNm(p, at);
                    Assert.True(nm <= 18.0 * 24 * Commander.MaxConquestSailDays, $"{id} {what}: {portId} within {Commander.MaxConquestSailDays} days' sail ({nm:0} nm)");
                }
                if (lift)
                    Assert.True(lifts.Any(u => sim.AI.Cast.Home.Allows(side, sim.AI.Cast.Home.NationOfClass(side, u), at)),
                                $"{id} {what}: a navy with lift may go there (its home waters)");
            }

            foreach (EnemyLandingDefinition e in d.enemyLandings)
            {
                Assert.True(e.Refused == null, $"{id} {e.name}: refused ({e.Refused})");
                Place($"landing {e.name}", e.target, e.beach, e.opening ? null : e.once, e.from, true);
                if (e.target != null && e.beach != null)
                    Place($"landing {e.name}'s beach", null, e.beach, e.once, e.from, true);
            }
            foreach (EnemyDistractionDefinition e in d.enemyDistractions)
            {
                Assert.True(e.Refused == null, $"{id} {e.name}: refused ({e.Refused})");
                switch (e.kind)
                {
                    case EnemyDistractionDefinition.Landing:
                        Assert.True(e.target == null || EnemyLandingPlaces.MinorPlace(d, d.Base(e.target)), $"{id} {e.name}: a minor place only");
                        Place($"distraction {e.name}", e.target, e.beach, e.once, e.from, true);
                        break;
                    case EnemyDistractionDefinition.Feint:
                        Place($"feint {e.name}", e.target, null, e.once, e.from, true);
                        break;
                    default:
                        var point = new GeoPoint(e.point[0], e.point[1]);
                        Assert.True(nav.IsNavigable(point), $"{id} {e.name}: its point at sea");
                        Place($"demonstration {e.name}", null, null, null, e.from, false, point);
                        break;
                }
            }
        }
    }

    // (Small landings only) In Red Tide and Red Storm Rising his homeland is spared ("outposts" names his bases outside
    // it): no big landing on a base or beach inside his territories but an outpost; a distraction's small landing may go there, marked
    // "homeland". In East Asia and Hold the Gap nothing is spared.
    public static void NoBigLandingOnHisHomeland()
    {
        foreach (string id in new[] { "pacific_1985_red_tide", "atlantic_1972_red_storm_rising" })
        {
            CampaignDefinition d = CampaignDefinition.Load(TestPaths.Campaign(id));
            Assert.True(EnemyLandingPlaces.Spared(d, "red") && !EnemyLandingPlaces.Spared(d, "blue"), $"{id}: red's homeland spared");
            foreach (EnemyLandingDefinition e in d.enemyLandings)
                Assert.True(!EnemyLandingPlaces.Homeland(d, "red", d.Base(e.target)) && (e.beach == null || !EnemyLandingPlaces.Homeland(d, "red", e.beach.lat, e.beach.lon)),
                            $"{id} {e.name}: not on his homeland");
            Assert.True(d.enemyDistractions.Any(e => e.homeland), $"{id}: small landings on his homeland listed");
        }
        CampaignDefinition tide = LoadEdited("pacific_1985_red_tide", j =>
        {
            var landings = (JArray)j["enemyLandings"];
            landings.Add(Entry("{\"side\": \"blue\", \"name\": \"Vladivostok\", \"target\": \"vladivostok\", \"from\": [\"ominato\"]}"));
            landings.Add(Entry("{\"side\": \"blue\", \"name\": \"Sokol\", \"target\": \"sokol\", \"from\": [\"ominato\"]}"));
            ((JArray)j["enemyDistractions"]).Add(Entry("{\"side\": \"blue\", \"kind\": \"landing\", \"name\": \"Unmarked Magadan\", \"target\": \"magadan\", \"from\": [\"ominato\"]}"));
            ((JArray)j["enemyDistractions"]).Add(Entry("{\"side\": \"blue\", \"kind\": \"feint\", \"name\": \"Marked feint\", \"target\": \"vladivostok\", \"homeland\": true}"));
        });
        string all = string.Join(" | ", tide.LoadNotes);
        Assert.True(tide.enemyLandings.All(e => e.name != "Vladivostok") && tide.LoadNotes.Any(n => n.Contains("\"Vladivostok\"") && n.Contains("homeland")),
                    $"a big landing on Vladivostok left out ({all})");
        Assert.True(tide.enemyLandings.Any(e => e.name == "Sokol"), $"Korsakov's airfield is an outpost's ({all})");
        Assert.True(tide.enemyDistractions.All(e => e.name != "Unmarked Magadan" && e.name != "Marked feint"), $"a homeland place unmarked, a feint marked: left out ({all})");
        Assert.True(EnemyLandingPlaces.Homeland(tide, "red", tide.Base("vladivostok")) && !EnemyLandingPlaces.Homeland(tide, "red", tide.Base("cam_ranh"))
                    && EnemyLandingPlaces.Homeland(tide, "red", tide.Base("magadan")), "Vladivostok and Magadan his homeland, Cam Ranh an outpost");
        // (East Asia: nothing spared; a red landing on Japan's coast is no homeland question.)
        CampaignDefinition asia = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        Assert.True(!EnemyLandingPlaces.Spared(asia, "blue") && !EnemyLandingPlaces.Homeland(asia, "blue", asia.Base("yokosuka")), "East Asia spares nothing");
    }

    // An older campaign (no lists, or lists written as null) loads with empty lists and no notes; the tutorial has none (its game master is off).
    public static void AnOlderCampaignHasAnEmptyList()
    {
        CampaignDefinition fixture = CampaignDefinition.Load(TestPaths.Fixture);
        Assert.True(fixture.enemyLandings.Count == 0 && fixture.enemyDistractions.Count == 0 && fixture.outposts.Count == 0 && fixture.LoadNotes.Count == 0, "the test campaign: none");
        CampaignDefinition nulls = LoadEdited("east_asia_1985", j =>
        {
            j["enemyLandings"] = null;
            j["enemyDistractions"] = null;
            j["outposts"] = null;
        });
        Assert.True(nulls.enemyLandings.Count == 0 && nulls.enemyDistractions.Count == 0 && nulls.outposts.Count == 0 && EnemyLandingPlaces.List(nulls, "red").Count == 0
                    && EnemyLandingPlaces.OpeningRetry(nulls, "red", "sasebo") == null && nulls.LoadNotes.Count == 0, "written as null: none");
        CampaignDefinition tutorial = CampaignDefinition.Load(TestPaths.Campaign("black_sea_1985_tutorial"));
        Assert.True(tutorial.enemyLandings.Count == 0 && tutorial.enemyDistractions.Count == 0, "the tutorial: none");
    }

    // The record's new fields (beach, peak, moment) and the side's list state cross a save; an older save (none of them) loads with them
    // empty: the list from its first entry, no retries, nothing given up.
    public static void TheLandingListCrossesASave()
    {
        CampaignSim sim = GameMasterWorlds.EastAsia();
        CampaignState state = sim.State;
        SideAiState red = sim.AI.Memory("red");
        DateTime now = state.Now;
        red.Landings.Add(new EnemyLanding
        {
            Key = "red:landing:1", Kind = EnemyLanding.Retry, ListIndex = EnemyLanding.OpeningRetry, TargetId = "sasebo", Attempt = 2, PeakDue = now.AddDays(3),
            ShowAt = now.AddDays(2), DecidedAt = now, Outcome = EnemyLanding.GivenUp, Why = "beaten twice",
        });
        red.Landings.Add(new EnemyLanding { Key = "red:landing:2", Kind = EnemyLanding.Big, ListIndex = 0, CellId = "c1", BeachPoint = new GeoPoint(33.65, 130.33), DecidedAt = now });
        red.LandingList.Next = 3;
        red.LandingList.PassedOver.AddRange(new[] { 1, 2 });
        red.LandingList.GivenUp.Add("sasebo");
        red.LandingList.Retries.Add(new LandingRetry { FailedKey = "red:landing:2", CellId = "c1", ListIndex = 0, FailedAt = now, SettledSince = 1 });
        red.LandingList.OpeningsChecked = true;
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "p6a1" };
        string json = CampaignSave.Write(state, header);
        CampaignState loaded = CampaignSave.Read(json, state.Definition, out _, out string refused);
        Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json, $"round trip ({refused})");
        SideAiState back = loaded.AiSides["red"];
        EnemyLanding retry = back.Landings[0], beach = back.Landings[1];
        Assert.True(retry.Kind == EnemyLanding.Retry && retry.ListIndex == EnemyLanding.OpeningRetry && retry.Attempt == 2 && retry.PeakDue == now.AddDays(3) && retry.ShowAt == now.AddDays(2)
                    && retry.Outcome == EnemyLanding.GivenUp && retry.Place() == "sasebo", "the retry's record");
        Assert.True(beach.CellId == "c1" && beach.BeachPoint is GeoPoint p && Math.Abs(p.Lat - 33.65) < 1e-9 && beach.Place() == "cell:c1" && beach.ListIndex == 0, "the beach's record");
        LandingListState list = back.LandingList;
        Assert.True(list.Next == 3 && list.PassedOver.SequenceEqual(new[] { 1, 2 }) && list.GivenUp.SequenceEqual(new[] { "sasebo" }) && list.OpeningsChecked
                    && list.Retries.Single() is LandingRetry r && r.FailedKey == "red:landing:2" && r.CellId == "c1" && r.ListIndex == 0 && r.FailedAt == now && r.SettledSince == 1,
                    "the list's state");
        // (An older save: no list state, no new fields on the records.)
        JObject root = JObject.Parse(json);
        foreach (JProperty prop in root.Descendants().OfType<JProperty>().Where(x => x.Name == "LandingList").ToList())
            prop.Remove();
        foreach (JProperty prop in root.Descendants().OfType<JProperty>().Where(x => x.Name is "CellId" or "BeachPoint" or "PeakDue" or "ShowAt"
                                                                                       && x.Parent?.Parent?.Parent is JProperty { Name: "Landings" }).ToList())
            prop.Remove();
        string older = root.ToString(Newtonsoft.Json.Formatting.None);
        Assert.True(!older.Contains("\"LandingList\"") && !older.Contains("\"CellId\":\"c1\""), "(as an older save)");
        CampaignState old = CampaignSave.Read(older, state.Definition, out _, out refused);
        SideAiState oldRed = old?.AiSides["red"];
        Assert.True(oldRed != null && oldRed.LandingList != null && oldRed.LandingList.Next == 0 && oldRed.LandingList.PassedOver.Count == 0 && oldRed.LandingList.Retries.Count == 0
                    && oldRed.LandingList.GivenUp.Count == 0 && !oldRed.LandingList.OpeningsChecked, $"an older save: the list from its start ({refused})");
        Assert.True(oldRed.Landings[1].CellId == null && oldRed.Landings[1].BeachPoint == null && oldRed.Landings[0].PeakDue == default && oldRed.Landings[0].ShowAt == default,
                    "an older save's records: no beach, no peak, no moment");
    }
}
