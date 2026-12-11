using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;

// 0.24.3, "Battle air": the AI side's airfields run the game's deck AI in a played battle, the
// player's stay off, and what the AI's fields launch is settled after the battle as the player's are; an enemy carrier whose side
// holds no contact on our groups sends a search pair taken from its air wing.
internal static class BattleAirTests
{
    // (The game's airbase AI on, enemy only) A field runs the deck AI when it is the AI side's; MissionWriter writes
    // FlightDeckAIDisabled for the player's only.
    public static void OnlyTheAiSidesFieldsRunTheirDeckAi()
    {
        var (sim, plan, _, _) = AirfieldsInBattleTests.World();
        sim.Battles.PlaceFields(plan);
        List<BattleUnit> fields = plan.Units.Where(u => u.Kind == BattleUnitKind.Field).ToList();
        Assert.True(fields.Any(f => f.SideId == "blue") && fields.Any(f => f.SideId == "red"), "fields of both sides");
        Assert.True(fields.All(f => BattleFields.DeckAiOn(f, f.SideId == "blue") == (f.SideId == "red")), "the AI side's fields on, the player's off");
        Assert.True(!BattleFields.DeckAiOn(plan.Units.First(u => u.Kind != BattleUnitKind.Field), false), "not a unit that is no field");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "deck-ai");
        try
        {
            var ini = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Fields", folder, new MissionWriterTests.Stores()));
            foreach (BattleUnit field in fields)
            {
                var keys = ini.First(s => s.Value.TryGetValue("CampaignTag", out string t) && t == field.Tag).Value;
                Assert.True(keys.ContainsKey("FlightDeckAIDisabled") == (field.SideId == "blue"), $"{field.GroupName} ({field.SideId}): the deck AI {(keys.ContainsKey("FlightDeckAIDisabled") ? "off" : "on")}");
                Assert.True(keys["CustomAirGroup"] == "True" && field.ParkedIds.Count > 0, $"{field.GroupName}: its parked aircraft written for either side");
            }
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    // (The mod counts after the battle what was lost, what came back, what landed elsewhere) The AI's field launches like the
    // player's: aircraft launched from Knevichi (red; 4 launches, one of them an aircraft landed back and launched again, 1 read lost)
    // leave its squadron (the lost one) and go to maintenance (those that flew and came back: 4 - 1 again - 1 lost), what the launches
    // took comes off the enemy's stock; an aircraft of the type that landed on another field of the same side is credited to the
    // field short of it (DeckTally), the other side's surplus nothing to it.
    public static void AnEnemyFieldsLaunchesAreSettledAfterTheBattle()
    {
        var (sim, plan, _, _) = AirfieldsInBattleTests.World();
        sim.Battles.PlaceFields(plan);
        BattleUnit knevichi = plan.Units.First(u => u.Kind == BattleUnitKind.Field && u.BaseId == "knevichi");
        Squadron backfires = sim.State.Squadrons.First(s => s.BaseId == "knevichi");
        List<int> parked = knevichi.ParkedIds["wp_tu-22m2"].ToList();
        Assert.True(parked.Count >= 4, $"Knevichi parks its Backfires ({parked.Count})");
        var use = new FieldUse();
        for (int i = 0; i < 3; i++)
            use.Sortie(sim.Catalog, "wp_tu-22m2", "AirToAir");
        use.Sortie(sim.Catalog, "wp_tu-22m2", "AirToAir", again: true);
        double fuel = sim.State.StockOf("knevichi").JetFuelT;
        sim.Battles.Apply(plan, new HashSet<string>(), 1, airWingLost: new List<(string, string, string)> { ("red", knevichi.Tag, "wp_tu-22m2") },
                          fieldUsed: new Dictionary<string, FieldUse> { [knevichi.Tag] = use });
        List<Airframe> left = backfires.Airframes.Where(a => parked.Contains(a.Id)).ToList();
        Assert.True(left.Count == parked.Count - 1, $"the one lost is off its squadron ({left.Count} of {parked.Count} left)");
        Assert.True(left.Count(a => a.Status == AirframeStatus.Maintenance) == 2, $"4 launches, 1 again, 1 lost: 2 in maintenance ({left.Count(a => a.Status == AirframeStatus.Maintenance)})");
        Assert.True(sim.State.StockOf("knevichi").JetFuelT < fuel, $"the launches drawn from the enemy's stock ({fuel - sim.State.StockOf("knevichi").JetFuelT:0.#} t)");

        var tallies = new List<DeckTally>
        {
            new DeckTally { HostTag = "knevichi", SideId = "red", Type = "wp_tu-22m2", Came = 8, Have = 5 },
            new DeckTally { HostTag = "sokol", SideId = "red", Type = "wp_tu-22m2", Came = 4, Have = 6 },
            new DeckTally { HostTag = "misawa", SideId = "blue", Type = "wp_tu-22m2", Came = 0, Have = 9 },
        };
        int lost = DeckTally.Losses(tallies).Count(l => l.HostTag == "knevichi");
        Assert.True(lost == 1, $"3 short at Knevichi, 2 landed at Sokol credited, the other side's none: {lost} lost");
    }

    // (Enemy carriers: search only) The aircraft a carrier's search pair is made of: an AEW aircraft first, then a patrol aircraft
    // (MPA) or a reconnaissance loadout, else fighters; fixed-wing only; up to two of the type with the most aboard.
    public static void ASearchPairIsPickedFromTheWing()
    {
        var catalog = new FixedCatalog();
        var hull = new Hull { UnitIni = "usn_cv_test", Name = "Test CV-1" };
        ShipSpec Carrier(params (string, int)[] wing)
        {
            var spec = new ShipSpec { IniName = "usn_cv_test" };
            spec.Roles.Add("Carrier");
            spec.AirGroup = wing.ToList();
            return spec;
        }
        var fighters = CarrierSearch.Pick(catalog, Carrier(("usn_f-14", 12), ("wp_ka-27", 16)), hull);
        Assert.True(fighters == ("usn_f-14", "AirToAir", 2), $"fighters when nothing else is able, a pair of them ({fighters})");
        var patrol = CarrierSearch.Pick(catalog, Carrier(("usn_f-14", 12), ("usn_p-3c", 3)), hull);
        Assert.True(patrol == ("usn_p-3c", "ASW", 2), $"a patrol aircraft before the fighters ({patrol})");
        Assert.True(CarrierSearch.Pick(catalog, Carrier(("wp_ka-27", 16), ("wp_ka-25ts", 2)), hull) == null, "helicopters never");
        Assert.True(CarrierSearch.Pick(catalog, Carrier(("sov_yak-38", 1)), hull) == ("sov_yak-38", "AirToAir", 1), "a lone aircraft goes alone");
        FixedCatalog.ExtraLoadouts = u => u.Contains("e-2") ? new[] { new LoadoutSpec { Name = "AEW", ReadyUpMinutes = 30, CoolDownMinutes = 60, RangeFactor = 1, FuelKg = 6000 } } : new LoadoutSpec[0];
        try
        {
            var aew = CarrierSearch.Pick(catalog, Carrier(("usn_f-14", 12), ("usn_p-3c", 3), ("usn_e-2c", 4)), hull);
            Assert.True(aew == ("usn_e-2c", "AEW", 2), $"an AEW aircraft first ({aew})");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
        // The way: out as far as the belief, at most 35 % of the range, at least 30 nm; back to the carrier.
        GeoPoint at = new GeoPoint(25, 135);
        List<GeoPoint> way = CarrierSearch.Way(at, GeoPoint.Offset(at, 90, 200), 1000);
        Assert.True(way.Count == 2 && Math.Abs(GeoPoint.DistanceNm(at, way[0]) - 200) < 0.5 && GeoPoint.DistanceNm(way[1], at) < 1e-6, "out to the belief and back");
        Assert.True(Math.Abs(GeoPoint.DistanceNm(at, CarrierSearch.Way(at, GeoPoint.Offset(at, 90, 900), 1000)[0]) - 350) < 0.5, "no farther than 35 % of the range");
        Assert.True(Math.Abs(GeoPoint.DistanceNm(at, CarrierSearch.Way(at, at, 1000)[0]) - 30) < 0.5, "at least a 30 nm leg");
    }

    // (Enemy carriers keep searching) A new pair every 45 minutes of battle while its side holds no contact on
    // our groups, each on another bearing off the believed one: the start's on it, then 40 degrees to one side, 40 to the other, 80, -80;
    // picked from what the deck holds now (by type), out as far as the belief allows and back.
    public static void ACarrierSearchesAgainEvery45MinutesOnAnotherBearing()
    {
        Assert.True(Enumerable.Range(0, 6).Select(CarrierSearch.FanDeg).SequenceEqual(new double[] { 0, 40, -40, 80, -80, 120 }), "the fan: 0, +40, -40, +80, -80, +120");
        Assert.True(!CarrierSearch.Due(44.9, contactHeld: false) && CarrierSearch.Due(45, contactHeld: false) && CarrierSearch.Due(300, contactHeld: false), "due from 45 minutes");
        Assert.True(!CarrierSearch.Due(300, contactHeld: true) && !CarrierSearch.Due(0, contactHeld: true), "never while a contact is held");
        var catalog = new FixedCatalog();
        var onDeck = CarrierSearch.Pick(catalog, new[] { ("usn_f-14", 12), ("wp_ka-27", 16) });
        Assert.True(onDeck == ("usn_f-14", "AirToAir", 2), $"from what the deck holds: a pair of the fighters ({onDeck})");
        Assert.True(CarrierSearch.Pick(catalog, new[] { ("usn_f-14", 0), ("wp_ka-27", 16) }) == null, "none aboard able: none (the game is not asked)");
        GeoPoint at = new GeoPoint(25, 135), believed = GeoPoint.Offset(at, 90, 200);
        for (int pair = 0; pair < 4; pair++)
        {
            List<GeoPoint> way = CarrierSearch.Way(at, believed, 1000, CarrierSearch.FanDeg(pair));
            double bearing = GeoPoint.BearingDeg(at, way[0]), wanted = 90 + CarrierSearch.FanDeg(pair);
            Assert.True(Math.Abs(((bearing - wanted) % 360 + 540) % 360 - 180) < 0.5 && Math.Abs(GeoPoint.DistanceNm(at, way[0]) - 200) < 0.5 && GeoPoint.DistanceNm(way[1], at) < 1e-6,
                        $"pair {pair + 1}: out 200 nm on {wanted:0}, back to the carrier ({bearing:0})");
        }
    }

    // (Enemy carriers: search only, the searchers taken from the wing and counted like other deck aircraft) The enemy Kiev (the Minsk) with no
    // contact of its side on DESRON 15 sends two Yak-38s from its wing: planned with its start, a way out and back, and written
    // airborne at the carrier (Type, LoadoutVariant, HomeBase its section, no CampaignTag, the way and 20,000 ft) with the Minsk's
    // Yak-38 line cut by two, a group of two in a vic, and counted in the taskforce's aircraft. The Moskva (helicopters) sends none.
    // A contact held, or the fog off: none.
    public static void AnEnemyCarrierWithNoContactSendsASearchPair()
    {
        var (sim, contact, deployment, frunze, kiev, _) = EnemyCarrierTests.Battle();
        sim.State.Definition.fogOfWar = true;
        TaskForce desron = deployment.TaskForces[0];
        BattlePlan plan = sim.Battles.Plan(contact, deployment);
        BattleUnit minsk = plan.Units.First(u => u.Hull == kiev);
        Assert.True(plan.Searches.Count == 1 && plan.Searches[0].CarrierTag == minsk.Tag, $"one pair, the Kiev's ({plan.Searches.Count})");
        WingSearch search = plan.Searches[0];
        Assert.True(search.UnitIni == "wp_yak-38" && search.Loadout == "AirToAir" && search.Count == 2 && search.SideId == "red", $"two Yak-38s ({search.UnitIni} {search.Count})");
        Assert.True(GeoPoint.DistanceNm(search.Position, minsk.Position) < 1e-6 && search.Way.Count == 2 && GeoPoint.DistanceNm(search.Way[1], minsk.Position) < 1e-6
                    && GeoPoint.DistanceNm(search.Way[0], minsk.Position) >= CarrierSearch.LeastOutNm - 0.5, "from the carrier, out and back");
        // ((Package L2: no true position) Its side never saw us: out toward our nearest base or a sea lane in its reach (campaign data), not
        // toward where we are; the belief kept for the pairs that follow.)
        var yak = sim.Catalog.Aircraft("wp_yak-38");
        var (expected, why) = CarrierSearch.BelievedWithoutIntel(sim.State, "blue", minsk.Position, yak.RangeNm(yak.Loadout("AirToAir")) * CarrierSearch.OutFraction, contact.Point);
        Assert.True(GeoPoint.DistanceNm(search.Believed, expected) < 1e-6 && !why.Contains("battle"), $"toward our bases or lanes ({why}), not our start");
        Assert.True(Math.Abs(GeoPoint.BearingDeg(minsk.Position, search.Way[0]) - GeoPoint.BearingDeg(minsk.Position, expected)) < 1, "out on that bearing");
        Assert.True(plan.AiNotes.Any(n => n.Contains("search pair") && n.Contains("wp_yak-38")), $"the plan notes it for the log ({string.Join(" | ", plan.AiNotes)})");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "carrier-search");
        try
        {
            string path = MissionWriter.Write(plan, "Search", folder, new MissionWriterTests.Stores { Catalog = sim.Catalog });
            var ini = AirfieldsInBattleTests.Ini(path);
            string carrier = ini.First(s => s.Value.TryGetValue("Type", out string t) && t == "wp_takr_kiev").Key;
            var deck = ini[carrier];
            // ((0.25, package I) Its squadrons' crews the Soviet carrier's own: Trained.)
            Assert.True(deck["wp_yak-38"] == "Squadron3,14,Trained" && deck["wp_ka-27"] == "Squadron3,16,Trained" && deck["CustomAirGroup"] == "True", $"the wing less the pair: {deck["wp_yak-38"]}");
            List<KeyValuePair<string, Dictionary<string, string>>> pair = ini.Where(s => s.Key.StartsWith("Taskforce2Aircraft") && s.Value.TryGetValue("HomeBase", out string h) && h == carrier
                                                                                         && !s.Value.ContainsKey("CampaignTag")).ToList();
            Assert.True(pair.Count == 2 && pair.All(a => a.Value["Type"] == "wp_yak-38" && a.Value["LoadoutVariant"] == "AirToAir" && a.Value["Waypoints"].Split('|').Length == 2
                                                        && a.Value["GeoPosition"].EndsWith(",20000")), $"two Yak-38s airborne, home on the carrier, no tag ({pair.Count})");
            int campaign = plan.Units.Count(u => u.SideId == "red" && u.Kind == BattleUnitKind.Aircraft);
            Assert.True(int.Parse(ini["Mission"]["NumberOfTaskforce2Aircraft"]) == campaign + 2, "counted in the taskforce's aircraft");
            string members = string.Join(",", pair.Select(s => s.Key));
            Assert.True(ini["Mission"].Where(m => m.Key.StartsWith("Taskforce2_Formation")).Any(m => m.Value.StartsWith(members + "|") && m.Value.Contains("|Vic|")), $"flying as a pair in a vic ({members})");
            foreach (string line in File.ReadAllLines(path).Where(l => l.Contains("=")))
                Assert.True(IniText.AsGameReads(line) == line, $"read whole: {line}");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }

        // A contact held on DESRON 15, fresh: none sent.
        var intel = sim.State.IntelOf("red");
        intel.Contacts[desron.Id] = new Contact { MoverId = desron.Id, Position = desron.Position, LastSeen = sim.State.Now, Kind = ContactKind.Surface, Identified = true };
        BattlePlan heldPlan = sim.Battles.Plan(contact, deployment);
        Assert.True(heldPlan.Searches.Count == 1 && !heldPlan.Searches[0].Written && heldPlan.Searches[0].Count == 0,
            "a contact held: no pair written, the plan kept for when it is lost");

        // An old one: sent to where it was last seen.
        GeoPoint last = GeoPoint.Offset(desron.Position, 20, 15);
        intel.Contacts[desron.Id] = new Contact { MoverId = desron.Id, Position = last, LastSeen = sim.State.Now.AddHours(-30), Kind = ContactKind.Surface };
        plan = sim.Battles.Plan(contact, deployment);
        Assert.True(plan.Searches.Count == 1 && GeoPoint.DistanceNm(plan.Searches[0].Way[0], last) < 0.5, "an old contact: out to where it was seen");

        intel.Contacts.Clear();
        sim.State.Definition.fogOfWar = false;
        Assert.True(sim.Battles.Plan(contact, deployment).Searches.Count == 0, "the fog off: the AI knows where we are, nothing to search for");
    }
}
