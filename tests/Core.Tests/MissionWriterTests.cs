using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;

// (0.22) The battle's mission as the game reads it back (Game/Battle/MissionWriter, compiled into these tests; the game's
// line rule ported in Core/Data/IniText): every line whole, whatever the briefing says; formations with their control mode
// written, whatever a group is called; a unit the game doesn't have left out.
internal static class MissionWriterTests
{
    // Ships of every type known but `missing`; no stores to deplete; air wings and flight decks as `Catalog`'s carriers have
    // them now (as the game's UnitCatalog: CarrierWings), none without one.
    internal sealed class Stores : MissionWriter.IShipStores
    {
        public string Missing;
        public IUnitCatalog Catalog;
        public string Loadout(string unitIni, string loadout) => null;
        public IEnumerable<(string WeaponSystem, string Key, string Value)> Depleted(string unitIni, string loadout, IReadOnlyDictionary<string, int> aboard, ShipFit fit) =>
            Enumerable.Empty<(string, string, string)>();
        public IReadOnlyDictionary<string, string> AirWing(string unitIni, Hull hull, bool whole = false, IReadOnlyCollection<ParkedReady> ready = null) =>
            Catalog == null ? null : CarrierWings.Lines(Catalog.Ship(unitIni), hull, whole, ready);
        // (0.25, package I) A test's own air groups for other ships (none by default: the test catalogue gives them none).
        public Func<string, ShipSpec> Specs;
        public IReadOnlyDictionary<string, string> ShipAirGroup(string unitIni, Hull hull, string variant) =>
            Catalog == null ? null : CarrierWings.ShipLines(Specs?.Invoke(unitIni) ?? Catalog.Ship(unitIni), hull, variant);
        public bool PartialStrikes(string unitIni, Hull hull) => Catalog != null && CarrierWings.FliesJets(Catalog, Catalog.Ship(unitIni), hull);
        public IEnumerable<(string Key, string Value)> FlightDeck(string unitIni, Hull hull, IReadOnlyCollection<ParkedReady> ready = null) =>
            Catalog == null ? Enumerable.Empty<(string, string)>() : CarrierWings.DeckKeys(Catalog.Ship(unitIni), hull, ready == null ? null : CarrierWings.ReadyLoad(Catalog, ready));
        public bool Known(string unitIni) => unitIni != Missing;
    }

    public static void TheGameReadsTheMissionWhole()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(1));
        TaskForce tarawa = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
        TaskForce eastSea = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        sim.Orders.Sortie(tarawa);
        // A name that is one of the game's formation control modes, and one with the ini's marks.
        tarawa.Name = "Local Defence Group";
        eastSea.Name = "Flotilla #2; East // Sea";
        var engagement = new Engagement { Id = 5001, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
        var deployment = new Deployment();
        deployment.TaskForces.Add(tarawa);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        plan.Briefing = ContactBriefing.Of(sim, engagement, deployment);
        plan.Briefings.Add("Admiralty order: Hold the line; the convoy # 3 comes first // whatever it costs.");
        BattleUnit lost = plan.Units.First(u => u.TaskForce == eastSea);
        var stores = new Stores { Missing = lost.UnitIni };
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "battles");
        var leftOut = new List<string>();
        string path = MissionWriter.Write(plan, "Battle; off Okinawa", folder, stores, leftOut);
        try
        {
            string[] lines = File.ReadAllLines(path);
            foreach (string line in lines.Where(l => l.Contains("=")))
                Assert.True(IniText.AsGameReads(line) == line, $"read whole: {line}");
            string description = lines.First(l => l.StartsWith("Description="));
            Assert.True(description.Contains("Hold the line, the convoy No.  3 comes first / / whatever it costs."), description);
            List<string> formations = lines.Where(l => l.Contains("_Formation") && l.Contains("|")).ToList();
            Assert.True(formations.Count > 0 && formations.All(l => l.Split('=')[1].Split('|')[1] == "Local"), $"every formation's control mode written: {string.Join(" / ", formations)}");
            Assert.True(formations.Any(l => l.Contains("|Local|Local Defence Group|Loose|")), "its name in its place after it");
            int lostType = plan.Units.Count(u => u.UnitIni == lost.UnitIni);
            Assert.True(leftOut.Count == lostType && !lines.Any(l => l == $"Type={lost.UnitIni}"), $"the unit the game hasn't left out ({leftOut.Count})");
            int vessels = int.Parse(lines.First(l => l.StartsWith("NumberOfTaskforce2Vessels=")).Split('=')[1]);
            Assert.True(vessels == plan.Units.Count(u => u.SideId == "red" && u.Kind == BattleUnitKind.Ship && u.UnitIni != lost.UnitIni), "and not counted");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // (0.22: aircraft lost on carriers stay lost; ordnance drawn from the carrier's magazine) A carrier short of aircraft
    // flies those it has (CustomAirGroup, its lines cut down; a type with none left has no line), with its magazine as it is
    // (FlightDeck_AmmoCapacity and its categories); a whole one is left to the game.
    public static void CarriersFlyWhatTheyHave()
    {
        CampaignSim sim = CarrierWingTests.Sim();
        Hull hawk = CarrierWingTests.KittyHawk(sim);
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        sim.Orders.Sortie(group);
        var engagement = new Engagement { Id = 5002, Point = GeoPoint.Offset(group.Position, 90, 40), PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "wings");
        try
        {
            string Section(BattlePlan plan)
            {
                string[] lines = File.ReadAllLines(MissionWriter.Write(plan, "Wings", folder, new Stores { Catalog = sim.Catalog }));
                int start = Array.FindIndex(lines, l => l == "Type=usn_cv_kitty_hawk");
                return string.Join("\n", lines.Skip(start).TakeWhile(l => l.Length > 0));
            }
            string whole = Section(sim.Battles.Plan(engagement, deployment));
            // ((0.25, package I) Whole, her wing written all the same, for her crews: the class's lines, its magazine the
            // game's own (full).)
            Assert.True(whole.Contains("CustomAirGroup=True") && whole.Contains("usn_f-14a=Squadron") && whole.Split('\n').Where(l => l.StartsWith("usn_") && l.Contains("=Squadron"))
                            .All(l => l.EndsWith(",Seasoned")) && !whole.Contains("FlightDeck_"), $"whole: her class's lines, her crews: {whole}");
            CarrierWings.Lose(spec, hawk, "usn_f-14a", 22);
            CarrierWings.Lose(spec, hawk, "usn_a-7e", 10);
            CarrierWings.Draw(spec, hawk, new WingDraw { Points = 2000, Stores = { ["Harpoon"] = 4 } });
            string shortOf = Section(sim.Battles.Plan(engagement, deployment));
            Assert.True(shortOf.Contains("CustomAirGroup=True") && shortOf.Contains("usn_f-14a=Squadron1,2") && !shortOf.Contains("usn_a-7e="), shortOf);
            // ((0.25, package I: based on the carrier's skill) Her squadrons' crews hers: the US Navy's
            // Seasoned, Ultra once she has fought 8 battles; every squadron of every line.)
            Assert.True(shortOf.Contains("usn_f-14a=Squadron1,2,Seasoned") && shortOf.Split('\n').Where(l => l.StartsWith("usn_") && l.Contains("=Squadron"))
                            .All(l => l.Substring(l.IndexOf('=') + 1).Split('|').All(p => p.EndsWith(",Seasoned"))), $"her wing's crews hers: {shortOf}");
            hawk.Battles = 8;
            Assert.True(Section(sim.Battles.Plan(engagement, deployment)).Contains("usn_f-14a=Squadron1,2,Ultra") && Section(sim.Battles.Plan(engagement, deployment)).Contains("CrewSkill=Ultra"),
                        "a carrier of 8 battles: she and her wing Ultra");
            hawk.Battles = 0;
            Assert.True(AirWings.WithCrew("Squadron1,12|Squadron9,12,Green", "Veterans") == "Squadron1,12,Veterans|Squadron9,12,Veterans" && AirWings.WithCrew("", "Ultra") == ""
                        && AirWings.Valid(AirWings.WithCrew("Squadron1,12", "Seasoned")) && AirWings.Count(AirWings.WithCrew("Squadron1,12|Squadron2,3", "Seasoned")) == 15,
                        "a line's crews set, a skill there replaced, an empty line kept, still valid and counted");
            Assert.True(shortOf.Contains("FlightDeck_AmmoCapacity=18000/20000") && shortOf.Contains("FlightDeck_NumberOfAccountableAmmunitionCategories=1")
                        && shortOf.Contains("FlightDeck_AccountableAmmunitionCategory_1=Harpoon,12/16"), shortOf);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    // A waypoint as the mission writes it (x,height,z from the map centre: minutes of longitude and latitude) back to its place.
    private static GeoPoint Place(string point, GeoPoint center)
    {
        string[] xyz = point.Split('/')[0].Split(',');
        double x = double.Parse(xyz[0], System.Globalization.CultureInfo.InvariantCulture), z = double.Parse(xyz[2], System.Globalization.CultureInfo.InvariantCulture);
        return new GeoPoint(center.Lat + z / 60, center.Lon + x / 60);
    }

    // A gameplay anchor as the mission writes it (GeoPoint=lat,lon, the game's longitude) back to its place.
    private static GeoPoint Anchor(Dictionary<string, string> section)
    {
        string[] at = section["GeoPoint"].Split(',');
        return new GeoPoint(double.Parse(at[0], System.Globalization.CultureInfo.InvariantCulture), double.Parse(at[1], System.Globalization.CultureInfo.InvariantCulture));
    }

    // `way`, each point at `telegraph` (null: none set), and nothing after it.
    private static bool Sails(string points, List<GeoPoint> way, GeoPoint center, int? telegraph = null)
    {
        string[] written = points.Split('|');
        bool At(string point, GeoPoint p, int? speed) =>
            GeoPoint.DistanceNm(Place(point, center), p) < 0.01 && (speed == null ? !point.Contains("/") : point.EndsWith($"/SetTelegraph,{speed}"));
        return written.Length == way.Count && Enumerable.Range(0, way.Count).All(i => At(written[i], way[i], telegraph));
    }

    // (0.23, the AI's battle orders) The AI's battle orders sailed whole: DESRON 15 off
    // Okinawa's west coast met by the Frunze Group sent after it from east of the island (a submarine with it), the East Sea Fleet's
    // destroyers on station and the North Sea Fleet's going home. The Frunze Group's leader sails its whole way round the island to
    // where DESRON 15 starts (several points) at Ahead Full, its ships' radars on, and takes up its search box once within its LoopNm
    // of the way's end: a trigger (UnitsInTheArea there, the area not drawn) whose waypoints are the box alone, round and round
    // ("Loop"), so the way isn't sailed again; its way ends on its last point (where the game's loiter takes over, should that
    // trigger never fire). Each ship
    // after it in its formation has a trigger of its own, should it lead there with those before it sunk: the box, restarted at
    // Ahead Full; the first to fire disables the rest. Its submarine the same on its own, at Ahead Half on every point (else the
    // game's sprint and drift sets its speed), its radars left alone. The station group starts on its racetrack: its own waypoints,
    // round and round, no trigger. The group going home sails its way out, no loop, and (0.23) once the AI knows of us, its ships
    // go at flank speed on it: its trigger sets their speed and leaves their way alone (not the game's retreat, a straight leg), its
    // anchor at the way's end. "Loop" nowhere else; escorts follow; the triggers counted. Held where its way ends, with holds'
    // triggers, a merchant's scatter disables its own.
    public static void TheAisWaysAreWrittenWhole()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        GeoPoint offOkinawa = new GeoPoint(26.3, 127.55);
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", offOkinawa);
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", new GeoPoint(26.5, 128.5));
        TaskForce station = AiInBattleTests.AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(offOkinawa, 300, 60));
        TaskForce home = AiInBattleTests.AtSea(sim, "North Sea Fleet Destroyer Flotilla", GeoPoint.Offset(offOkinawa, 250, 70));
        frunze.Ships[3].UnitIni = "wp_ss_test";
        AiInBattleTests.Tasked(sim, frunze, new DynamicCampaignMod.Core.AI.InterceptTask { TargetId = desron.Id });
        AiInBattleTests.Tasked(sim, station, new DynamicCampaignMod.Core.AI.StationTask { Point = station.Position });
        AiInBattleTests.Tasked(sim, home, new DynamicCampaignMod.Core.AI.ReturnTask());
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, frunze), AiInBattleTests.Deploy(desron));
        GeoPoint center = plan.Engagement.Point;
        BattleUnit attacker = AiInBattleTests.LeaderOf(plan, frunze), boat = plan.Units.Single(u => u.TaskForce == frunze && u.Kind == BattleUnitKind.Submarine);
        BattleUnit holder = AiInBattleTests.LeaderOf(plan, station), leaving = AiInBattleTests.LeaderOf(plan, home);
        Assert.True(attacker.Intent == BattleIntent.Attack && attacker.Path.Count >= 3 && attacker.Loop?.Count == 4 && holder.Intent == BattleIntent.Hold && holder.Path.Count == 0
                    && holder.Loop?.Count == 2 && leaving.Intent == BattleIntent.Withdraw && leaving.Loop == null && leaving.Path.Count >= 1 && boat.Path.Count >= 1,
                    $"(attacking round Okinawa: {attacker.Path.Count} points; on station, going home)");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "ways");
        try
        {
            string path = MissionWriter.Write(plan, "Ways", folder, new Stores());
            foreach (string line in File.ReadAllLines(path).Where(l => l.Contains("=")))
                Assert.True(IniText.AsGameReads(line) == line, $"read whole: {line}");
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(path);
            string SectionOf(BattleUnit unit) => ini.First(s => s.Value.TryGetValue("CampaignTag", out string t) && t == unit.Tag).Key;
            Dictionary<string, string> Keys(BattleUnit unit) => ini[SectionOf(unit)];
            List<Dictionary<string, string>> triggers = ini.Where(s => s.Key.StartsWith("Trigger")).Select(s => s.Value).ToList();
            List<Dictionary<string, string>> Holds(BattleUnit unit) =>
                triggers.Where(t => t.TryGetValue("Action_UnitWaypoints", out _) && t["Action_Units"] == SectionOf(unit)).ToList();

            Assert.True(Sails(Keys(attacker)["Waypoints"], attacker.Path, center) && Keys(attacker)["Telegraph"] == "4",
                        $"the attacker sails its whole way at Ahead Full, ending on its last point: {Keys(attacker)["Waypoints"]}");
            Assert.True(plan.Units.Where(u => u.TaskForce == frunze && u.Kind == BattleUnitKind.Ship).All(u => Keys(u).TryGetValue("RadarsActive", out string on) && on == "True")
                        && !Keys(boat).ContainsKey("RadarsActive"), "its ships' radars on, its submarine's left alone");
            foreach (BattleUnit unit in new[] { attacker, boat })
            {
                List<Dictionary<string, string>> hold = Holds(unit);
                Assert.True(hold.Count == 1, $"{unit.UnitIni}: one trigger to take up its box ({hold.Count})");
                Dictionary<string, string> t = hold[0];
                string loop = t["Action_UnitWaypoints"];
                string radius = unit.LoopNm.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                Assert.True(t["Condition_Condition1_Type"] == "UnitsInTheArea" && t["Condition_Condition1_Units"] == SectionOf(unit) && t["Condition_Condition1_AreaRadiusNM"] == radius
                            && unit.LoopNm >= BattleOrders.MinLoopNm && unit.LoopNm <= BattleOrders.OnLoopNm
                            && t["Condition_Condition1_AreaDisplaySide"] == "None" && GeoPoint.DistanceNm(Place(t["Condition_Condition1_PositionNM"], center), unit.Path[unit.Path.Count - 1]) < 0.01
                            && t["ConditionsCompleted"] == "<Condition1>", $"{unit.UnitIni}: within its {radius} nm of its way's end, the area not drawn");
                Assert.True(loop.EndsWith("|Loop") && Sails(loop.Substring(0, loop.Length - "|Loop".Length), unit.Loop, center, unit == boat ? 2 : (int?)null),
                            $"{unit.UnitIni}: then its box alone, round and round (the boat's speed on every point): {loop}");
            }
            Assert.True(Keys(boat)["Telegraph"] == "2" && Sails(Keys(boat)["Waypoints"], boat.Path, center, 2),
                        $"the submarine its own way, at Ahead Half on every point: {Keys(boat)["Waypoints"]}");

            // Each ship after the leader, in its formation's order: its own trigger, should it lead at the way's end with every ship
            // before it sunk; the box restarted at Ahead Full; the first to fire disabling those after it.
            List<BattleUnit> ships = plan.Units.Where(u => u.TaskForce == frunze && u.Kind == BattleUnitKind.Ship).ToList();
            List<string> formation = ini["Mission"].Where(k => k.Key.StartsWith("Taskforce2_Formation")).Select(k => k.Value.Split('|')[0])
                .Single(m => m.Split(',').Contains(SectionOf(attacker))).Split(',').ToList();
            Assert.True(ships.Count >= 3 && formation.SequenceEqual(ships.Select(SectionOf)), $"(the leader first, then its ships, as its formation: {string.Join(",", formation)})");
            List<string> chain = ships.Select(s => ini.Single(t => t.Key.StartsWith("Trigger") && t.Value.TryGetValue("Action_UnitWaypoints", out _)
                                                                  && t.Value["Action_Units"] == SectionOf(s)).Key).ToList();
            string[] restarted = ini[chain[0]]["Action_UnitWaypoints"].Split('|');
            restarted[0] += "/SetTelegraph,4";
            for (int k = 0; k < ships.Count; k++)
            {
                Dictionary<string, string> t = ini[chain[k]];
                Assert.True(chain[k] == $"Trigger{int.Parse(chain[0].Substring("Trigger".Length)) + k}", $"ship {k + 1}: the triggers in a row ({chain[k]})");
                Assert.True(t.TryGetValue("Action_DisableTriggers", out string later) ? later == string.Join(",", chain.Skip(k + 1)) : k == ships.Count - 1,
                            $"ship {k + 1}: disables those after it ({later})");
                if (k == 0)
                    continue;
                Assert.True(t["Condition_Condition1_Type"] == "UnitsInTheArea" && t["Condition_Condition1_Units"] == SectionOf(ships[k])
                            && t["Condition_Condition1_PositionNM"] == ini[chain[0]]["Condition_Condition1_PositionNM"]
                            && t["Condition_Condition1_AreaRadiusNM"] == ini[chain[0]]["Condition_Condition1_AreaRadiusNM"]
                            && t["Condition_Condition2_Type"] == "UnitDestroyed" && t["Condition_Condition2_Units"] == string.Join(",", ships.Take(k).Select(SectionOf))
                            && !t.ContainsKey("Condition_Condition2_MinimumUnits") && t["ConditionsCompleted"] == "<Condition1> AND <Condition2>"
                            && t["Name"] == $"Frunze Group takes up its search, ship {k + 1} leading",
                            $"ship {k + 1}: at the way's end once every ship before it is sunk");
                Assert.True(t["Action_UnitWaypoints"] == string.Join("|", restarted), $"ship {k + 1}: the box, restarted at Ahead Full: {t["Action_UnitWaypoints"]}");
            }
            string racetrack = Keys(holder)["Waypoints"];
            Assert.True(racetrack.EndsWith("|Loop") && Sails(racetrack.Substring(0, racetrack.Length - "|Loop".Length), holder.Loop, center) && Holds(holder).Count == 0
                        && Keys(holder)["Telegraph"] == "3", $"on station: its racetrack, round and round, no trigger: {racetrack}");
            Assert.True(Sails(Keys(leaving)["Waypoints"], leaving.Path, center) && Holds(leaving).Count == 0 && !Keys(leaving).ContainsKey("RadarsActive"),
                        $"going home: its way out, no loop: {Keys(leaving)["Waypoints"]}");
            List<string> loops = File.ReadAllLines(path).Where(l => l.Contains("Loop")).ToList();
            Assert.True(loops.Count == ships.Count + 2 && loops.Count(l => l.StartsWith("Action_UnitWaypoints=")) == ships.Count + 1 && loops.Count(l => l.StartsWith("Waypoints=")) == 1,
                        $"Loop only in the triggers and the racetrack it starts on: {string.Join(" / ", loops)}");
            Assert.True(plan.Units.Where(u => u.TaskForce != null && u.ShipIndex > 0 && u.Kind == BattleUnitKind.Ship).All(u => !Keys(u).ContainsKey("Waypoints")), "escorts follow");
            int count = int.Parse(ini["Mission"]["NumberOfTriggers"]);
            Assert.True(count == triggers.Count && Enumerable.Range(1, count).All(i => ini.ContainsKey($"Trigger{i}"))
                        && triggers.Count(t => t["Name"].EndsWith(MissionWriter.Withdrawing)) == 1 && triggers.Count(t => t["Name"].EndsWith("takes up its search")) == 2
                        && triggers.Count(t => t["Name"].Contains(" takes up its ")) == ships.Count + 1,
                        $"the triggers counted, Trigger1 to Trigger{count}: the withdrawal, the group's searches and the boat's");
            Assert.True(triggers.Where(t => t.ContainsKey("Action_DisableTriggers")).All(t => t["Name"].StartsWith("Frunze Group takes up")), "(no runner with a hold)");
            // (0.23) Going home, once the AI knows of us: at flank speed on the way it sails, for the anchor at its end.
            List<string> homeShips = plan.Units.Where(u => u.TaskForce == home && u.Kind == BattleUnitKind.Ship).Select(SectionOf).ToList();
            Dictionary<string, string> withdraws = triggers.Single(t => t["Name"].EndsWith(MissionWriter.Withdrawing));
            Assert.True(withdraws["Name"] == "North Sea Fleet Destroyer Flotilla withdraws" && withdraws["Action_Units"].Split(',').SequenceEqual(homeShips)
                        && withdraws["Action_UnitTelegraph"] == "5" && !withdraws.ContainsKey("Action_UnitWaypoints") && !triggers.Any(t => t.ContainsKey("Action_UnitsRetreat")),
                        $"going home: its ships at flank speed on their way, not the game's straight retreat ({withdraws["Action_Units"]})");
            Assert.True(ini["GameplayAnchors"]["NumberOfAnchors"] == "1" && ini["GameplayAnchors"]["Anchor1"] == "RetreatPoint_Red_1"
                        && GeoPoint.DistanceNm(Anchor(ini["RetreatPoint_Red_1"]), leaving.Path[leaving.Path.Count - 1]) < 0.01 && ini["RetreatPoint_Red_1"]["Side"] == "Red",
                        $"its anchor where its way ends ({ini["RetreatPoint_Red_1"]["GeoPoint"]})");

            // The group going home held where its way ends (no deep way out): a merchant scattering disables its own hold's trigger.
            leaving.Loop = BattleOrders.HoldLoop(TestWorld.Nav, leaving.Path[leaving.Path.Count - 1], 0);
            leaving.FleeWay = new List<GeoPoint> { GeoPoint.Offset(leaving.Position, 180, 50) };
            ini = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Ways", folder, new Stores()));
            Dictionary<string, string> scatter = ini.Where(s => s.Key.StartsWith("Trigger")).Select(s => s.Value).Single(t => t["Name"].EndsWith(" scatters"));
            string own = scatter.TryGetValue("Action_DisableTriggers", out string o) ? o : "";
            Assert.True(scatter["Action_Units"] == SectionOf(leaving)
                        && own == ini.Single(s => s.Key.StartsWith("Trigger") && s.Value.TryGetValue("Action_UnitWaypoints", out string w) && w.EndsWith("|Loop")
                                                  && s.Value["Action_Units"] == SectionOf(leaving)).Key,
                        $"scattering, its own hold's trigger disabled ({own})");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    // (0.23: ships should not run aground in the first place) Two enemy groups going home either side of DESRON 15
    // and a convoy south of it, in open sea. Each group that runs has a trigger of its own, "<group> withdraws", all on the same
    // conditions (the AI knows of us, a weapon coming at it, or one of the runners hit, every group's): its ships at flank speed, their
    // way left alone (no waypoints: they have sailed it from the start; not the game's retreat, a straight leg for the nearest anchor).
    // The convoy's merchants scatter on their deep ways, every point written; (0.24.1, B2) its escort keeps its station and fights, with
    // no trigger of its own. An anchor per running group, at its own way's end. The triggers counted.
    public static void EachRunningGroupRunsOnItsOwnWay()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        // ((0.24.3) The scatter is switched off in the game; its code tested with it on.)
        sim.Battles.ConvoysScatter = true;
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", AiInBattleTests.FarOut);
        TaskForce east = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(AiInBattleTests.FarOut, 90, 50));
        TaskForce west = AiInBattleTests.AtSea(sim, "North Sea Fleet Destroyer Flotilla", GeoPoint.Offset(AiInBattleTests.FarOut, 270, 50));
        TaskForce convoy = AiInBattleTests.AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(AiInBattleTests.FarOut, 180, 50));
        convoy.Convoy = new Convoy { FromBaseId = "shanghai", ToBaseId = "shanghai", Ships = convoy.Ships.Count - 1, EscortId = convoy.Ships[convoy.Ships.Count - 1].Id };
        foreach (TaskForce group in new[] { east, west })
            AiInBattleTests.Tasked(sim, group, new DynamicCampaignMod.Core.AI.ReturnTask());
        AiInBattleTests.Tasked(sim, convoy, null);
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, east, west, convoy), AiInBattleTests.Deploy(desron));
        GeoPoint center = plan.Engagement.Point;
        BattleUnit escort = plan.Units.Single(u => u.TaskForce == convoy && u.Hull.Id == convoy.Convoy.EscortId);
        List<BattleUnit> merchants = plan.Units.Where(u => u.TaskForce == convoy && u != escort).ToList();
        Assert.True(merchants.Count >= 2 && merchants.All(m => m.FleeWay?.Count > 0) && !escort.Retreats && escort.Run == null, "(the convoy scatters, its escort stays)");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "withdrawals");
        try
        {
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Withdrawals", folder, new Stores()));
            string SectionOf(BattleUnit unit) => ini.First(s => s.Value.TryGetValue("CampaignTag", out string t) && t == unit.Tag).Key;
            List<Dictionary<string, string>> triggers = ini.Where(s => s.Key.StartsWith("Trigger")).Select(s => s.Value).ToList();
            List<Dictionary<string, string>> withdrawals = triggers.Where(t => t["Name"].Contains(MissionWriter.Withdrawing)).ToList();
            string Conditions(Dictionary<string, string> t) => string.Join("\n", t.Where(k => k.Key.StartsWith("Condition")).OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}"));
            List<string> runners = plan.Units.Where(u => u.Retreats).Select(SectionOf).ToList();
            Assert.True(withdrawals.Count == 2 && withdrawals.All(t => Conditions(t) == Conditions(withdrawals[0]))
                        && withdrawals[0]["Condition_Condition3_Units"].Split(',').OrderBy(s => s).SequenceEqual(runners.OrderBy(s => s))
                        && withdrawals[0]["ConditionsCompleted"] == "<Condition1> OR NOT <Condition2> OR <Condition3>"
                        && !runners.Contains(SectionOf(escort)),
                        $"a trigger a group, none for the convoy's escort, all on the same conditions, every runner's damage among them ({withdrawals.Count})");
            Assert.True(!triggers.Any(t => t.ContainsKey("Action_UnitsRetreat")), "not the game's straight retreat");
            foreach (TaskForce group in new[] { east, west })
            {
                Dictionary<string, string> t = withdrawals.Single(w => w["Name"] == $"{group.Name}{MissionWriter.Withdrawing}");
                List<string> ships = plan.Units.Where(u => u.TaskForce == group && u.Kind == BattleUnitKind.Ship).Select(SectionOf).ToList();
                Assert.True(t["Action_Units"].Split(',').SequenceEqual(ships) && t["Action_UnitTelegraph"] == "5" && !t.ContainsKey("Action_UnitWaypoints"),
                            $"{group.Name}: its ships at flank speed, their way left alone");
            }
            Assert.True(!triggers.Any(t => t["Name"].Contains(convoy.Name + MissionWriter.Withdrawing)), "nothing withdraws the convoy's escort");
            // (0.24.1, B2) A scatter fires once the side detects (UnitDetected) a ship or submarine of ours within 20 nm of the merchant
            // (UnitsInTheArea, its area on the merchant itself, never drawn): DESRON 15's ships, no aircraft of the battle's.
            List<string> hunters = plan.Units.Where(u => u.SideId == "blue" && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)).Select(SectionOf).ToList();
            foreach (BattleUnit merchant in merchants)
            {
                Dictionary<string, string> scatter = triggers.Single(t => t["Name"].EndsWith(" scatters") && t["Action_Units"] == SectionOf(merchant));
                Assert.True(Sails(scatter["Action_UnitWaypoints"], merchant.FleeWay, center) && scatter["Action_UnitTelegraph"] == "5",
                            $"{merchant.Hull.Name} scatters on its way, every point of it: {scatter["Action_UnitWaypoints"]}");
                Assert.True(scatter["Condition_Condition1_Type"] == "UnitDetected" && scatter["Condition_Condition2_Type"] == "UnitsInTheArea"
                            && scatter["Condition_Condition2_PositionNM"] == SectionOf(merchant) && scatter["Condition_Condition2_AreaRadiusNM"] == "20"
                            && scatter["Condition_Condition2_AreaDisplaySide"] == "None" && scatter["Condition_Condition2_MinimumUnits"] == "1"
                            && scatter["Condition_Condition1_Units"] == scatter["Condition_Condition2_Units"]
                            && scatter["Condition_Condition1_Units"].Split(',').OrderBy(s => s).SequenceEqual(hunters.OrderBy(s => s))
                            && scatter["ConditionsCompleted"] == "<Condition1> AND <Condition2>" && !scatter.ContainsKey("Condition_Condition3_Type"),
                            $"{merchant.Hull.Name}: detected AND within 20 nm, their ships only: {scatter["ConditionsCompleted"]}");
            }
            // (0.23) Re-routed from where each ship is as it fires (Patches/RerouteTriggerPatch), known by their names: the
            // scatters, not the groups' withdrawals (their way sailed from the start).
            Assert.True(triggers.All(t => MissionWriter.RerouteOf(t["Name"]) == (t["Name"].EndsWith(" scatters") ? TriggerReroute.Scatter : TriggerReroute.None)),
                        "re-routed as they fire: the scatters, not the groups' withdrawals");
            List<GeoPoint> anchors = new[] { east, west }.Select(g => AiInBattleTests.LeaderOf(plan, g)).Select(l => l.Path[l.Path.Count - 1]).ToList();
            int count = int.Parse(ini["GameplayAnchors"]["NumberOfAnchors"]);
            List<GeoPoint> written = Enumerable.Range(1, count).Select(k => Anchor(ini[ini["GameplayAnchors"][$"Anchor{k}"]])).ToList();
            Assert.True(count == 2 && anchors.All(a => written.Any(w => GeoPoint.DistanceNm(w, a) < 0.01)), $"an anchor a running group, at its way's end ({count})");
            Assert.True(int.Parse(ini["Mission"]["NumberOfTriggers"]) == triggers.Count, "the triggers counted");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    // (0.24.1, B2; B3) Two groups of ours (DESRON 15, the Tarawa group) and a flight of F/A-18s against a red convoy: each merchant's
    // scatter is one trigger, "(detected AND within 20 nm of the merchant) OR (...)", a pair a group of ours, ships only (the flight
    // is in neither list), the first pair without brackets (the game reads a ConditionsCompleted that starts with a bracket and does not
    // end with '>' as a single text); a radar or a sonar switched on that finds contacts far off (or aircraft) is no longer enough.
    public static void AMerchantScattersOnlyForAShipOrSubmarineWithin20Nm()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        // ((0.24.3) The scatter is switched off in the game; its code tested with it on.)
        sim.Battles.ConvoysScatter = true;
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", AiInBattleTests.FarOut);
        TaskForce tarawa = AiInBattleTests.AtSea(sim, "ARG Tarawa", GeoPoint.Offset(AiInBattleTests.FarOut, 270, 30));
        TaskForce convoy = AiInBattleTests.AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(AiInBattleTests.FarOut, 180, 50));
        convoy.Convoy = new Convoy { FromBaseId = "shanghai", ToBaseId = "shanghai", Ships = convoy.Ships.Count - 1, EscortId = convoy.Ships[convoy.Ships.Count - 1].Id };
        AiInBattleTests.Tasked(sim, convoy, null);
        Deployment deployment = AiInBattleTests.Deploy(desron);
        deployment.TaskForces.Add(tarawa);
        deployment.Flights.Add(AiInBattleTests.Hornets(sim, GeoPoint.Offset(convoy.Position, 0, 15)));
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, convoy), deployment);
        BattleUnit escort = plan.Units.Single(u => u.TaskForce == convoy && u.Hull.Id == convoy.Convoy.EscortId);
        List<BattleUnit> merchants = plan.Units.Where(u => u.TaskForce == convoy && u != escort).ToList();
        Assert.True(merchants.Count >= 2 && plan.Units.Any(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Aircraft) && plan.Units.Any(u => u.TaskForce == tarawa),
                    "(a convoy, two groups of ours and a flight in the battle)");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "scatter");
        try
        {
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Scatter", folder, new Stores()));
            string SectionOf(BattleUnit unit) => ini.First(s => s.Value.TryGetValue("CampaignTag", out string t) && t == unit.Tag).Key;
            List<Dictionary<string, string>> scatters = ini.Where(s => s.Key.StartsWith("Trigger") && s.Value["Name"].EndsWith(" scatters")).Select(s => s.Value).ToList();
            List<string> deson = plan.Units.Where(u => u.TaskForce == desron).Select(SectionOf).ToList(), arg = plan.Units.Where(u => u.TaskForce == tarawa).Select(SectionOf).ToList();
            List<string> flight = plan.Units.Where(u => u.Kind == BattleUnitKind.Aircraft && u.SideId == "blue").Select(SectionOf).ToList();
            Assert.True(scatters.Count == merchants.Count, $"a trigger a merchant ({scatters.Count})");
            foreach (BattleUnit merchant in merchants)
            {
                Dictionary<string, string> s = scatters.Single(t => t["Action_Units"] == SectionOf(merchant));
                Assert.True(s["ConditionsCompleted"] == "<Condition1> AND <Condition2> OR (<Condition3> AND <Condition4>)" && s["Action_UnitDisbandFormation"] == "True",
                            $"a pair a group of ours, the second in brackets: {s["ConditionsCompleted"]}");
                var pairs = new[] { (1, 2), (3, 4) };
                foreach (var (seen, near) in pairs)
                    Assert.True(s[$"Condition_Condition{seen}_Type"] == "UnitDetected" && s[$"Condition_Condition{near}_Type"] == "UnitsInTheArea"
                                && s[$"Condition_Condition{seen}_Units"] == s[$"Condition_Condition{near}_Units"]
                                && s[$"Condition_Condition{near}_PositionNM"] == SectionOf(merchant) && s[$"Condition_Condition{near}_AreaRadiusNM"] == "20",
                                $"condition pair {seen}/{near}: detected, and within 20 nm of the merchant");
                List<string> first = s["Condition_Condition1_Units"].Split(',').OrderBy(x => x).ToList(), second = s["Condition_Condition3_Units"].Split(',').OrderBy(x => x).ToList();
                bool order = first.SequenceEqual(deson.OrderBy(x => x)) && second.SequenceEqual(arg.OrderBy(x => x)) || first.SequenceEqual(arg.OrderBy(x => x)) && second.SequenceEqual(deson.OrderBy(x => x));
                Assert.True(order && !first.Concat(second).Any(flight.Contains), "one group a pair, no aircraft among them");
            }
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    // (0.24.3: the scatter feature disabled, the convoy's escort performs ASW duties)
    // DESRON 15 against a red convoy, the scatter as the game has it (off): no merchant has a way to scatter on and no trigger
    // breaks the convoy up; its merchants and escort are one formation, the escort on the game's ASW station (StationRole=ASW), the
    // merchants on none; the escort doesn't withdraw.
    public static void ConvoysKeepTogetherWithAnAswEscort()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        Assert.True(!sim.Battles.ConvoysScatter, "the scatter is off");
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", AiInBattleTests.FarOut);
        TaskForce convoy = AiInBattleTests.AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(AiInBattleTests.FarOut, 180, 50));
        convoy.Convoy = new Convoy { FromBaseId = "shanghai", ToBaseId = "shanghai", Ships = convoy.Ships.Count - 1, EscortId = convoy.Ships[convoy.Ships.Count - 1].Id };
        AiInBattleTests.Tasked(sim, convoy, null);
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, convoy), AiInBattleTests.Deploy(desron));
        BattleUnit escort = plan.Units.Single(u => u.TaskForce == convoy && u.Hull.Id == convoy.Convoy.EscortId);
        List<BattleUnit> merchants = plan.Units.Where(u => u.TaskForce == convoy && u != escort).ToList();
        Assert.True(merchants.Count >= 2 && merchants.All(m => m.FleeWay == null), "no merchant has a way to scatter on");
        Assert.True(!escort.Retreats && escort.Run == null && escort.Intent == BattleIntent.Escort, $"the escort stays with the convoy ({escort.Intent})");
        Assert.True(merchants.All(m => m.Retreats && m.Run == null), "the merchants withdraw together, on their leader's way");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "asw-escort");
        try
        {
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "AswEscort", folder, new Stores()));
            string SectionOf(BattleUnit unit) => ini.First(s => s.Value.TryGetValue("CampaignTag", out string t) && t == unit.Tag).Key;
            Assert.True(!ini.Any(s => s.Key.StartsWith("Trigger") && s.Value["Name"].EndsWith(MissionWriter.Scattering)), "no trigger scatters the convoy");
            Assert.True(ini[SectionOf(escort)].TryGetValue("StationRole", out string role) && role == "ASW", "the escort on the ASW station");
            Assert.True(merchants.All(m => !ini[SectionOf(m)].ContainsKey("StationRole")), "the merchants on none");
            List<string> members = ini["Mission"].Where(k => k.Key.StartsWith("Taskforce2_Formation")).Select(k => k.Value.Split('|')[0].Split(','))
                .FirstOrDefault(f => f.Contains(SectionOf(escort)))?.ToList();
            Assert.True(members != null && merchants.All(m => members.Contains(SectionOf(m))), "the escort and its merchants one formation");
            List<Dictionary<string, string>> withdraws = ini.Where(s => s.Key.StartsWith("Trigger") && s.Value["Name"].Contains(MissionWriter.Withdrawing)).Select(s => s.Value).ToList();
            Assert.True(withdraws.Count == 1 && withdraws[0]["Action_Units"].Split(',').OrderBy(x => x).SequenceEqual(merchants.Select(SectionOf).OrderBy(x => x)),
                        $"one trigger withdraws the convoy: its merchants, not its escort ({withdraws.Count})");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    // (0.25, battle fixes item 1: the player's submarines start at Ahead Slow, at periscope depth; the merchants turn away
    // as a group and the escort hunts the sub) SUBRON 15 stalking a red convoy under the fog of war, red holding no contact on it:
    // our boats start at periscope depth at Ahead Slow (Telegraph=1; before, Ahead Standard); the convoy is one formation whose stations
    // rotate with its leader (what turning together rotates back: BattleSession.TurnTogether), its escort on the ASW station as before;
    // its merchants' withdrawal is the trigger that re-aims their leader (a merchant) as it fires, which is what turns them together.
    public static void SubmarinesStalkAConvoyQuietly()
    {
        CampaignSim sim = AiInBattleTests.Calm(fog: true);
        TaskForce convoy = AiInBattleTests.AtSea(sim, "East Sea Fleet Destroyer Flotilla", AiInBattleTests.FarOut);
        convoy.Convoy = new Convoy { FromBaseId = "shanghai", ToBaseId = "shanghai", Ships = convoy.Ships.Count - 1, EscortId = convoy.Ships[convoy.Ships.Count - 1].Id };
        convoy.Route.Add(new RoutePoint { Point = GeoPoint.Offset(convoy.Position, 90, 300), IsWaypoint = true });
        convoy.SpeedKnots = 12;
        AiInBattleTests.Tasked(sim, convoy, null);
        TaskForce subs = AiInBattleTests.AtSea(sim, "SUBRON 15", GeoPoint.Offset(convoy.Position, 180, 15));
        sim.State.IntelOf("red").Contacts.Remove(subs.Id);
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, subs, convoy), AiInBattleTests.Deploy(subs));
        List<BattleUnit> boats = plan.Units.Where(u => u.TaskForce == subs).ToList();
        BattleUnit escort = plan.Units.Single(u => u.TaskForce == convoy && u.Hull.Id == convoy.Convoy.EscortId);
        List<BattleUnit> merchants = plan.Units.Where(u => u.TaskForce == convoy && u != escort).ToList();
        BattleUnit leader = AiInBattleTests.LeaderOf(plan, convoy);
        Assert.True(boats.Count == 2 && boats.All(b => b.Kind == BattleUnitKind.Submarine), $"(our two boats: {boats.Count})");
        Assert.True(merchants.Contains(leader) && leader.Blind && BattleOrders.ReAims(leader), "a merchant leads, re-aimed once its withdrawal fires");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "quiet-boats");
        try
        {
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "QuietBoats", folder, new Stores()));
            string SectionOf(BattleUnit unit) => ini.First(s => s.Value.TryGetValue("CampaignTag", out string t) && t == unit.Tag).Key;
            foreach (BattleUnit boat in boats)
            {
                Dictionary<string, string> s = ini[SectionOf(boat)];
                Assert.True(s["Telegraph"] == "1" && s["GeoPosition"].EndsWith(",periscope"), $"{boat.Tag}: Ahead Slow at periscope depth ({s["Telegraph"]}, {s["GeoPosition"]})");
            }
            string formation = ini["Mission"].Where(k => k.Key.StartsWith("Taskforce2_Formation")).Select(k => k.Value)
                .FirstOrDefault(f => f.Split('|')[0].Split(',').Contains(SectionOf(escort)));
            Assert.True(formation != null && merchants.All(m => formation.Split('|')[0].Split(',').Contains(SectionOf(m)))
                        && formation.Split('|')[3] == "Loose" && formation.EndsWith("|RotateStationsWithLeader"),
                        $"the convoy one formation, its stations rotating with its leader: {formation}");
            Assert.True(formation.Split('|')[0].Split(',')[0] == SectionOf(leader), "its leader the merchant leading it");
            Dictionary<string, string> station = ini[SectionOf(escort)];
            Assert.True(station["StationRole"] == "ASW" && station.ContainsKey("StationPosition") && station["RotatesWithLeader"] == "True",
                        "the escort on its ASW station, as before");
            Assert.True(merchants.All(m => !ini[SectionOf(m)].ContainsKey("StationRole")), "the merchants on none");
            Dictionary<string, string> withdraws = ini.Values.Single(s => s.TryGetValue("Name", out string n) && n.EndsWith(MissionWriter.Withdrawing + MissionWriter.FromWhatItFound));
            Assert.True(MissionWriter.RerouteOf(withdraws["Name"]) == TriggerReroute.Withdraw && withdraws["Action_UnitTelegraph"] == "5"
                        && withdraws["Action_Units"].Split(',').OrderBy(x => x).SequenceEqual(merchants.Select(SectionOf).OrderBy(x => x)),
                        $"the merchants' withdrawal re-aims their leader as it fires, at flank, the escort not with them: {withdraws["Action_Units"]}");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    // (0.23: blockade and hunt groups charge what they detect) The Frunze Group on a blockade 60 nm from DESRON 15, our
    // F/A-18s nearer to it, the East Sea Fleet's destroyers on station: only the blockade's leader has a trigger to charge, as the game's
    // own missions charge a contact ("Slava SAG prosecutes Orion contact"): once Taskforce2 has classified one of our ships (not our
    // aircraft) and one of them is within 110 nm of where it holds (the area not drawn), it sails its charge at Ahead Full, its speed
    // set on every point. Each ship after it in its formation has one of its own, once every ship before it is sunk; each only while
    // its own ship is afloat (a sunk leader's would fire and disable the rest); each disables those after it. The station group has
    // none; the triggers counted. With a way to its hold, the charge's area is at the way's
    // end, and each charge also disables the holds' triggers of the group's ships, so that their loop doesn't call them back.
    public static void ChargesAreWrittenForChargingGroupsOnly()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", AiInBattleTests.FarOut);
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(AiInBattleTests.FarOut, 90, 60));
        TaskForce station = AiInBattleTests.AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(AiInBattleTests.FarOut, 30, 60));
        AiInBattleTests.Tasked(sim, frunze, new DynamicCampaignMod.Core.AI.LaneTask { Kind = DynamicCampaignMod.Core.AI.LaneTask.Blockade });
        AiInBattleTests.Tasked(sim, station, new DynamicCampaignMod.Core.AI.StationTask { Point = station.Position });
        Deployment deployment = AiInBattleTests.Deploy(desron);
        deployment.Flights.Add(AiInBattleTests.Hornets(sim, GeoPoint.Offset(frunze.Position, 270, 15)));
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, frunze), deployment);
        GeoPoint center = plan.Engagement.Point;
        BattleUnit leader = AiInBattleTests.LeaderOf(plan, frunze);
        List<BattleUnit> ships = plan.Units.Where(u => u.TaskForce == frunze && u.Kind == BattleUnitKind.Ship).ToList();
        Assert.True(leader.Charge != null && ships.Count >= 3 && plan.Units.Any(u => u.TaskForce == station) && plan.Units.Where(u => u.TaskForce == station).All(u => !u.Charges)
                    && plan.Units.Any(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Aircraft), "(the blockade charging, the station group not, our F/A-18s in the battle)");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "charges");
        try
        {
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Charges", folder, new Stores()));
            string SectionOf(BattleUnit unit) => ini.First(s => s.Value.TryGetValue("CampaignTag", out string t) && t == unit.Tag).Key;
            string ours = string.Join(",", plan.Units.Where(u => u.SideId == "blue" && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)).Select(SectionOf));
            List<string> Charges() => ini.Where(s => s.Key.StartsWith("Trigger") && s.Value["Name"].Contains(MissionWriter.Charging))
                .Select(s => s.Key).OrderBy(k => int.Parse(k.Substring("Trigger".Length))).ToList();
            List<string> chain = Charges();
            Assert.True(chain.Count == ships.Count && chain.Select(c => ini[c]["Action_Units"]).SequenceEqual(ships.Select(SectionOf)),
                        $"the blockade's ships each a charge, the leader first, none for the station group ({chain.Count})");
            Assert.True(!ours.Split(',').Any(s => s.Contains("Aircraft")) && ours.Length > 0, $"(our ships, not our aircraft: {ours})");
            for (int k = 0; k < chain.Count; k++)
            {
                Dictionary<string, string> t = ini[chain[k]];
                Assert.True(chain[k] == $"Trigger{int.Parse(chain[0].Substring("Trigger".Length)) + k}", $"ship {k + 1}: the triggers in a row ({chain[k]})");
                Assert.True(t["Name"] == (k == 0 ? "Frunze Group charges" : $"Frunze Group charges, ship {k + 1} leading"), t["Name"]);
                Assert.True(t["Condition_Condition1_Type"] == "UnitClassified" && t["Condition_Condition1_Taskforce"] == "Taskforce2" && t["Condition_Condition1_Units"] == ours,
                            $"ship {k + 1}: once Taskforce2 has classified one of our ships");
                Assert.True(t["Condition_Condition2_Type"] == "UnitsInTheArea" && t["Condition_Condition2_Taskforce"] == "Taskforce1" && t["Condition_Condition2_Units"] == ours
                            && t["Condition_Condition2_MinimumUnits"] == "1" && t["Condition_Condition2_AreaDisplaySide"] == "None"
                            && t["Condition_Condition2_AreaRadiusNM"] == BattleOrders.ChargeReachNm.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
                            && GeoPoint.DistanceNm(Place(t["Condition_Condition2_PositionNM"], center), BattleOrders.HoldsAt(leader)) < 0.01,
                            $"ship {k + 1}: with one of them within 110 nm of where it holds, the area not drawn");
                Assert.True(t["Condition_Condition3_Type"] == "UnitDestroyed" && t["Condition_Condition3_Units"] == t["Action_Units"],
                            $"ship {k + 1}: only while it is afloat itself, the leader too (its conditions otherwise all on our units)");
                Assert.True(k == 0 ? t["ConditionsCompleted"] == "<Condition1> AND <Condition2> AND NOT <Condition3>" && !t.ContainsKey("Condition_Condition4_Type")
                                   : t["ConditionsCompleted"] == "<Condition1> AND <Condition2> AND NOT <Condition3> AND <Condition4>" && t["Condition_Condition4_Type"] == "UnitDestroyed"
                                     && t["Condition_Condition4_Units"] == string.Join(",", ships.Take(k).Select(SectionOf)),
                            $"ship {k + 1}: {(k == 0 ? "the leader" : "once every ship before it is sunk")}");
                Assert.True(t["Action_UnitTelegraph"] == "4" && Sails(t["Action_UnitWaypoints"], leader.Charge, center, BattleOrders.ChargeTelegraph),
                            $"ship {k + 1}: its charge at Ahead Full on every point: {t["Action_UnitWaypoints"]}");
                Assert.True(t.TryGetValue("Action_DisableTriggers", out string later) ? later == string.Join(",", chain.Skip(k + 1)) : k == chain.Count - 1,
                            $"ship {k + 1}: disables those after it ({later})");
            }
            int count = int.Parse(ini["Mission"]["NumberOfTriggers"]);
            Assert.True(count == ini.Keys.Count(s => s.StartsWith("Trigger")) && Enumerable.Range(1, count).All(i => ini.ContainsKey($"Trigger{i}")),
                        $"the triggers counted, Trigger1 to Trigger{count}");

            // A way to its hold first: the area at its end, and the holds' triggers of its ships disabled by each charge.
            leader.Path = new List<GeoPoint> { GeoPoint.Offset(leader.Position, 0, 5) };
            ini = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Charges", folder, new Stores()));
            chain = Charges();
            List<string> sections = ships.Select(SectionOf).ToList();
            List<string> holds = ini.Where(s => s.Key.StartsWith("Trigger") && s.Value["Name"].StartsWith("Frunze Group takes up its hold")).Select(s => s.Key)
                .OrderBy(k => int.Parse(k.Substring("Trigger".Length))).ToList();
            Assert.True(holds.Count == ships.Count && chain.Count == ships.Count, $"(its holds' triggers, {holds.Count}, and its charges)");
            for (int k = 0; k < chain.Count; k++)
            {
                Dictionary<string, string> t = ini[chain[k]];
                Assert.True(GeoPoint.DistanceNm(Place(t["Condition_Condition2_PositionNM"], center), leader.Path[0]) < 0.01, $"ship {k + 1}: the area at its way's end");
                Assert.True(t["Action_DisableTriggers"] == string.Join(",", chain.Skip(k + 1).Concat(holds)), $"ship {k + 1}: disables the holds too ({t["Action_DisableTriggers"]})");
            }
            // (0.23) Re-routed from where each ship is as it fires (Patches/RerouteTriggerPatch), known by their names: the
            // charges, the leader's and each after it, not the holds.
            Assert.True(ini.Where(s => s.Key.StartsWith("Trigger"))
                            .All(s => MissionWriter.RerouteOf(s.Value["Name"]) == (chain.Contains(s.Key) ? TriggerReroute.Charge : TriggerReroute.None)),
                        "re-routed as they fire: the charges, not the holds");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    // (0.23) A way, its loop and its speeds as the mission writes them (MissionWriter.Way): a submarine holding off a beach sails in at
    // Ahead Half and slows to Ahead Slow on its racetrack, its speed set on every point (the game's sprint and drift sets its own on a
    // leg that doesn't: Submarine.ApplyAiTransitSpeed), its way ending on its last point (the game's loiter there, should its trigger
    // never fire; nothing of ours lasts there, so nothing more is written); a ship's speed set where it changes (its loop's first
    // point), there anyway for a ship that may take the loop up loitering (`restart`); one where no racetrack fits sails there, its
    // way's end or beyond it (to loiter), or, already there, is written no waypoint (it starts stopped, from its Telegraph); one
    // leaving sails its way alone; a unit with no battle orders (ours, a flight) its one waypoint.
    public static void AWayItsLoopAndItsSpeeds()
    {
        GeoPoint center = new GeoPoint(30, 130), start = GeoPoint.Offset(center, 90, 10), a = GeoPoint.Offset(center, 90, 20), b = GeoPoint.Offset(center, 90, 30);
        GeoPoint r1 = GeoPoint.Offset(b, 0, 1), r2 = GeoPoint.Offset(b, 180, 1);
        string At(GeoPoint p, string height = "current") => $"{((p.Lon - center.Lon) * 60).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)},{height},"
                                                             + $"{((p.Lat - center.Lat) * 60).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}";
        var boat = new BattleUnit { Kind = BattleUnitKind.Submarine, Position = start, Path = new List<GeoPoint> { a, b }, Loop = new List<GeoPoint> { r1, r2 },
                                    Intent = BattleIntent.Land, Telegraph = 2, LoopTelegraph = 1 };
        var (waypoints, hold) = MissionWriter.Way(boat, center);
        Assert.True(waypoints == $"{At(a)}/SetTelegraph,2|{At(b)}/SetTelegraph,2" && hold == $"{At(r1)}/SetTelegraph,1|{At(r2)}/SetTelegraph,1|Loop",
                    $"in at Ahead Half, then slow on its racetrack, its speed on every point: {waypoints} then {hold}");
        boat.Path.Clear();
        boat.Telegraph = 1;
        (waypoints, hold) = MissionWriter.Way(boat, center);
        Assert.True(waypoints == $"{At(r1)}/SetTelegraph,1|{At(r2)}/SetTelegraph,1|Loop" && hold == null, $"starting on it: {waypoints}");
        var leader = new BattleUnit { Kind = BattleUnitKind.Ship, Position = start, Path = new List<GeoPoint> { a, b }, Loop = new List<GeoPoint> { r1, r2 },
                                      Intent = BattleIntent.Hold, Telegraph = 3, LoopTelegraph = 3 };
        Assert.True(MissionWriter.Way(leader, center) == ($"{At(a, "0")}|{At(b, "0")}", $"{At(r1, "0")}|{At(r2, "0")}|Loop")
                    && MissionWriter.Way(leader, center, restart: true).Hold == $"{At(r1, "0")}/SetTelegraph,3|{At(r2, "0")}|Loop",
                    "a ship: its speed as it is, set again on the loop for one that may take it up loitering");
        var ship = new BattleUnit { Kind = BattleUnitKind.Ship, Position = start, Path = new List<GeoPoint> { a, b }, Loop = new List<GeoPoint> { b }, Telegraph = 3, LoopTelegraph = 0 };
        (waypoints, hold) = MissionWriter.Way(ship, center);
        Assert.True(waypoints == $"{At(a, "0")}|{At(b, "0")}" && hold == null, $"no racetrack: there, its way's end: {waypoints}");
        ship.Path = new List<GeoPoint> { a };
        (waypoints, hold) = MissionWriter.Way(ship, center);
        Assert.True(waypoints == $"{At(a, "0")}|{At(b, "0")}" && hold == null, $"no racetrack: there, beyond its way's end: {waypoints}");
        ship.Path.Clear();
        ship.Loop = new List<GeoPoint> { start };
        ship.Telegraph = 0;
        Assert.True(MissionWriter.Way(ship, center) == (null, null), "already there: no waypoint, stopped from the start");
        ship.Path = new List<GeoPoint> { a, b };
        ship.Loop = null;
        Assert.True(MissionWriter.Way(ship, center) == ($"{At(a, "0")}|{At(b, "0")}", null), "leaving: its way alone");
        var ours = new BattleUnit { Kind = BattleUnitKind.Ship, Position = start, Waypoint = a };
        Assert.True(MissionWriter.Way(ours, center) == (At(a, "0"), null) && MissionWriter.Way(new BattleUnit { Kind = BattleUnitKind.Ship }, center) == (null, null),
                    "no battle orders: its one waypoint, if any");
    }

    // (0.23: the airbases are in the battle, the game has assets for them) Each field of the plan is a land unit of its
    // side's taskforce after its defences, written as the game's missions write an airbase (Senkaku Run's): its unit, variant and flag,
    // under its base's name, on the ground on its runway's heading, an air group of (0.23: allied aircraft can
    // rearm during the battle as in the normal game) its parked aircraft, "<type>=Default,<n>,Trained" a type (Misawa's 10 F-4Es),
    // its deck AI off, its magazine from its
    // base's stocks, known to the other side (SpottedBy); nothing else (no radar, no telegraph). The aircraft homed on one have it as
    // their HomeBase (Ripper 1, bound for Atsugi beyond the battle, none). No trigger counts a field: a convoy's scatter (one of ours
    // set to run) would go at once on the enemy's field it knows of, the AI's retreat (one of theirs set to run) on ours.
    public static void AirfieldsAreWrittenAsTheGamesAirbases()
    {
        var (sim, plan, ripper, _) = AirfieldsInBattleTests.World();
        sim.Battles.PlaceFields(plan);
        BattleUnit runner = plan.Units.First(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Aircraft);
        runner.FleeWay = new List<GeoPoint> { GeoPoint.Offset(runner.Position, 0, 50) };
        plan.Units.Add(new BattleUnit { Tag = "krivak", SideId = "red", UnitIni = "wp_ffg_krivak", Kind = BattleUnitKind.Ship, GroupName = "Krivak", GroupId = 9901,
                                        Position = GeoPoint.Offset(plan.Engagement.Point, 0, 60), Retreats = true, Anchor = GeoPoint.Offset(plan.Engagement.Point, 0, 200) });
        List<BattleUnit> fields = plan.Units.Where(u => u.Kind == BattleUnitKind.Field).ToList();
        // ((Source bases) Atsugi too, Ripper 1's own: 4.)
        Assert.True(fields.Count == 4 && fields.Any(f => f.SideId == "red"), $"the world's fields placed ({fields.Count})");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "fields");
        try
        {
            string path = MissionWriter.Write(plan, "Fields", folder, new Stores());
            foreach (string line in File.ReadAllLines(path).Where(l => l.Contains("=")))
                Assert.True(IniText.AsGameReads(line) == line, $"read whole: {line}");
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(path);
            string SectionOf(string tag) => ini.First(s => s.Value.TryGetValue("CampaignTag", out string t) && t == tag).Key;
            var allowed = new HashSet<string> { "Type", "VariantReference", "Nation", "CampaignTag", "CrewSkill", "GeoPosition", "Heading", "CustomAirGroup",
                                                "FlightDeckAIDisabled", "SpottedBy" };
            foreach (BattleUnit field in fields)
            {
                Assert.True(ini.Any(s => s.Value.TryGetValue("CampaignTag", out string t) && t == field.Tag), $"{field.GroupName} written");
                string section = SectionOf(field.Tag);
                Dictionary<string, string> keys = ini[section];
                string taskforce = field.SideId == "blue" ? "Taskforce1" : "Taskforce2", other = field.SideId == "blue" ? "Taskforce2" : "Taskforce1";
                int landUnits = plan.Units.Count(u => u.SideId == field.SideId && u.Kind == BattleUnitKind.Land);
                int index = landUnits + plan.Units.Where(u => u.SideId == field.SideId && u.Kind == BattleUnitKind.Field).ToList().IndexOf(field) + 1;
                Assert.True(section == $"{taskforce}LandUnit{index}", $"{field.GroupName}: its side's land unit after its defences ({section})");
                Assert.True(keys["Type"] == field.UnitIni && keys["VariantReference"] == field.Variant && keys["Nation"] == field.Nation,
                            $"{field.GroupName}: its airbase, variant and flag ({keys["Type"]} {keys["VariantReference"]} {keys["Nation"]})");
                string[] at = keys["GeoPosition"].Split(',');
                Assert.True(at.Length == 3 && at[2] == "low" && Math.Abs(double.Parse(at[0], System.Globalization.CultureInfo.InvariantCulture) - field.Position.Lat) < 1e-4
                            && keys["Heading"] == field.HeadingDeg.ToString("0", System.Globalization.CultureInfo.InvariantCulture), $"{field.GroupName}: on the ground, on its runway ({keys["GeoPosition"]}, {keys["Heading"]})");
                // (0.24.3: the game's airbase AI on, enemy only) The deck AI off on the player's fields only.
                Assert.True(keys["CustomAirGroup"] == "True" && keys.ContainsKey("FlightDeckAIDisabled") == (field.SideId == "blue") && keys["SpottedBy"] == other,
                            $"{field.GroupName}: its air group, its deck AI off if the player's, known to {other}");
                // ((0.25, package I) Its nation's crews: the US's and Japan's Seasoned, the Soviets' Trained, China's Green.)
                Assert.True(field.ParkedIds.Count > 0 && field.ParkedIds.All(p => keys.TryGetValue(p.Key, out string line) && line == $"Default,{p.Value.Count},{CrewSkills.Key(CrewSkills.Baseline(field.Nation))}"),
                            $"{field.GroupName}: its parked aircraft ({string.Join(", ", field.ParkedIds.Select(p => $"{p.Key}={(keys.TryGetValue(p.Key, out string v) ? v : "none")}"))})");
                Assert.True(field.BaseId != "misawa" || keys["usaf_f-4e"] == "Default,10,Seasoned", "Misawa: its 10 F-4Es flying no sortie, Seasoned (the US's)");
                List<(string Key, string Value)> magazine = BattleFields.Keys(field.Magazine);
                Assert.True(magazine.Count > 0 && magazine.All(m => keys.TryGetValue(m.Key, out string v) && v == m.Value), $"{field.GroupName}: its magazine ({string.Join("; ", magazine)})");
                Assert.True(keys.Keys.All(k => allowed.Contains(k) || k.StartsWith("FlightDeck_") || field.ParkedIds.ContainsKey(k)), $"{field.GroupName}: nothing else ({string.Join(", ", keys.Keys)})");
                Assert.True(ini["Language_en"].TryGetValue(section + "NameOverride", out string name) && name == field.GroupName, $"{field.GroupName}: under its name");
                int count = int.Parse(ini["Mission"][$"NumberOf{taskforce}LandUnits"]);
                Assert.True(count == plan.Units.Count(u => u.SideId == field.SideId && (u.Kind == BattleUnitKind.Land || u.Kind == BattleUnitKind.Field)), $"{taskforce}: its land units counted with its fields ({count})");
            }
            List<BattleUnit> homed = plan.Units.Where(u => u.Kind == BattleUnitKind.Aircraft && u.HomeTag != null).ToList();
            Assert.True(homed.Count >= 4, $"the sorties off Misawa and Eagle 1 homed on their fields ({homed.Count})");
            foreach (BattleUnit aircraft in homed)
                Assert.True(ini[SectionOf(aircraft.Tag)].TryGetValue("HomeBase", out string home) && home == SectionOf(aircraft.HomeTag),
                            $"{aircraft.GroupName}: its field as its home ({home})");
            // ((Source bases) Ripper 1's Atsugi, beyond 300 nm, in the battle all the same: its home.)
            Assert.True(plan.Units.Where(u => u.Flight == ripper).All(u => u.HomeTag != null && ini[SectionOf(u.Tag)].ContainsKey("HomeBase")), "Ripper 1: its own field in it, its home");
            List<string> fieldSections = fields.Select(f => SectionOf(f.Tag)).ToList();
            List<string> triggers = ini.Where(s => s.Key.StartsWith("Trigger")).SelectMany(s => s.Value.Where(k => k.Key.EndsWith("_Units")).SelectMany(k => k.Value.Split(','))).ToList();
            Assert.True(ini.Values.Count(s => s.TryGetValue("Name", out string n) && (n.EndsWith(" scatters") || n.EndsWith(MissionWriter.Withdrawing))) == 2
                        && triggers.Count > 0 && !triggers.Any(fieldSections.Contains),
                        $"the scatter and the retreat count no field ({string.Join(",", triggers)})");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    // (0.25, after the carrier air test: the Midway had a Japanese voice in battle) A US carrier homed at Yokosuka,
    // renamed Midway, off Kyushu with JASDF Tsuiki in her taskforce: she sails her class's Default hull,
    // under its US flag (no Nation key: her voice is her variant's), and the taskforce is written under her nation, not the field's
    // (Taskforce1_Nation=US; the contact reports' voice is Patches/TaskforceVoicePatch's, in the game); the field keeps its Japanese
    // flag. A ship with no hull of its own, of a class whose variants fly several flags, sails one of its own flag's, not the game's
    // Random of any (Battles.FlagVariant): a US group's freighter a US one no other ship sails as, a Soviet group's a Soviet one, its
    // leader too (its class Default flying the US flag).
    public static void AUsShipHomedAtYokosukaSpeaksAmerican()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(1));
        TaskForce midway = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        TaskForce eastSea = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        Assert.True(midway.PortId == "yokosuka" && sim.State.Definition.Base("yokosuka").nation == "US", $"homed at Yokosuka ({midway.PortId})");
        Hull carrier = midway.Ships[0];
        carrier.Variant = null;
        carrier.Name = "Midway CV-41";
        carrier.Renamed = true;
        // (FixedCatalog's merchants: Default, Variant2 and Variant4 US, Variant1 Soviet, Variant3 Liberian.) Ours an escort, a named sister
        // of hers (Variant2) sailing elsewhere: she takes the other US one, not her sister's name. Theirs an escort, the Soviet one; and
        // a leader of an export class (FixedCatalog: its Default Egyptian, its others all Soviet): one of the Soviet
        // ones, not the Default under the Egyptian flag.
        var ours = new Hull { Id = sim.State.NextId(), UnitIni = "civ_ms_freighter_b", Name = "Freighter" };
        var sister = new Hull { Id = sim.State.NextId(), UnitIni = "civ_ms_freighter_b", Name = "Named freighter", Variant = "Variant2" };
        var theirs = new Hull { Id = sim.State.NextId(), UnitIni = "civ_ms_freighter_b", Name = "Freighter" };
        var leading = new Hull { Id = sim.State.NextId(), UnitIni = "wp_ptg_osa_export", Name = "Osa" };
        midway.Ships.Add(ours);
        sim.State.TaskForces.First(t => t.Name == "DESRON 15").Ships.Add(sister);
        eastSea.Ships.Add(theirs);
        eastSea.Ships.Insert(0, leading);
        sim.Orders.Sortie(midway);
        var engagement = new Engagement { Id = 5002, Point = new GeoPoint(31.0, 131.6), PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
        var deployment = new Deployment();
        deployment.TaskForces.Add(midway);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        // JASDF Tsuiki, a field of ours under the Japanese flag, the taskforce's first land unit (the game voiced the whole taskforce with it).
        plan.Units.Add(new BattleUnit { Tag = "tsuiki", SideId = "blue", Nation = "Japan", UnitIni = "airfield_small_1", Kind = BattleUnitKind.Field, Variant = "Default",
                                        GroupName = "JASDF Tsuiki", GroupId = -200001, BaseId = "tsuiki", Position = new GeoPoint(33.69, 131.04) });
        BattleUnit midwayUnit = plan.Units.First(u => u.Hull == carrier), ourFreighter = plan.Units.First(u => u.Hull == ours), theirFreighter = plan.Units.First(u => u.Hull == theirs);
        Assert.True(midwayUnit.Nation == "US" && midwayUnit.Variant == null && ourFreighter.Nation == "US" && theirFreighter.Nation == "Soviet",
                    $"under their own flags ({midwayUnit.Nation} {midwayUnit.Variant}, {ourFreighter.Nation}, {theirFreighter.Nation})");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "voices");
        try
        {
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Off Kyushu", folder, new Stores()));
            string SectionOf(BattleUnit unit) => ini.First(s => s.Value.TryGetValue("CampaignTag", out string t) && t == unit.Tag).Key;
            Dictionary<string, string> she = ini[SectionOf(midwayUnit)];
            Assert.True(SectionOf(midwayUnit) == "Taskforce1Vessel1" && she["Type"] == "usn_cv_kitty_hawk" && she["VariantReference"] == "Default" && !she.ContainsKey("Nation")
                        && ini["Language_en"]["Taskforce1Vessel1NameOverride"] == "Midway CV-41",
                        $"Midway: the first vessel, her class's Default hull (US), no Nation key, under her name ({SectionOf(midwayUnit)} {she["VariantReference"]})");
            // ((1.0.5 fix, a game not in English) The game reads a unit's NameOverride and the mission's Name from [Language_<its language>]
            // alone (SceneCreator, no fallback to English): in a German game the texts stand once more under [Language_de], line for line;
            // in an English game, and with no language given, the mission is the very file it was.
            string english = File.ReadAllText(MissionWriter.Write(plan, "Off Kyushu", folder, new Stores()));
            Assert.True(File.ReadAllText(MissionWriter.Write(plan, "Off Kyushu", folder, new Stores(), null, null, "en")) == english, "an English game: the mission as before");
            Dictionary<string, Dictionary<string, string>> german = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Off Kyushu", folder, new Stores(), null, null, "de"));
            Assert.True(german.ContainsKey("Language_de") && german["Language_de"].Count == german["Language_en"].Count
                        && german["Language_en"].All(e => german["Language_de"].TryGetValue(e.Key, out string same) && same == e.Value)
                        && german["Language_de"]["Taskforce1Vessel1NameOverride"] == "Midway CV-41" && german["Language_de"].ContainsKey("Name") && german["Language_de"].ContainsKey("Description"),
                        "a German game: every text under [Language_de] too, her name with them");
            Assert.True(german.Count == ini.Count + 1
                        && german.Where(s => s.Key != "Language_de").All(s => ini.TryGetValue(s.Key, out Dictionary<string, string> before) && before.Count == s.Value.Count
                                                                               && s.Value.All(e => before.TryGetValue(e.Key, out string was) && was == e.Value)),
                        "and nothing else in the mission changed");
            Assert.True(File.ReadAllText(MissionWriter.Write(plan, "Off Kyushu", folder, new Stores(), null, null, "../x")) == english, "a language that is no code: nothing written for it");
            Assert.True(ini.Where(s => s.Key.Contains("Vessel") || s.Key.Contains("Submarine")).All(s => !s.Value.ContainsKey("Nation")),
                        "no ship is written under another flag than its variant's");
            Assert.True(ini["Mission"].TryGetValue("Taskforce1_Nation", out string player) && player == "US",
                        $"the player's taskforce under Midway's nation, not Tsuiki's ({player})");
            string enemyNation = plan.Units.First(u => u.SideId == "red" && u.Kind == BattleUnitKind.Ship).Nation;
            Assert.True(!string.IsNullOrEmpty(enemyNation) && ini["Mission"].TryGetValue("Taskforce2_Nation", out string enemy) && enemy == enemyNation,
                        $"the enemy's under its first ship's ({enemyNation})");
            Dictionary<string, string> field = ini[SectionOf(plan.Units.First(u => u.Tag == "tsuiki"))];
            Assert.True(SectionOf(plan.Units.First(u => u.Tag == "tsuiki")) == "Taskforce1LandUnit1" && field["Nation"] == "Japan",
                        "Tsuiki: the taskforce's first land unit, still under the Japanese flag");
            BattleUnit leaderUnit = plan.Units.First(u => u.Hull == leading);
            Assert.True(leaderUnit.ShipIndex == 0 && leaderUnit.Nation == "Soviet", $"a Soviet leader ({leaderUnit.ShipIndex}, {leaderUnit.Nation})");
            Assert.True(ini[SectionOf(ourFreighter)]["VariantReference"] == "Variant4" && ini[SectionOf(theirFreighter)]["VariantReference"] == "Variant1"
                        && new[] { "Variant1", "Variant2" }.Contains(ini[SectionOf(leaderUnit)]["VariantReference"]),
                        $"hull-less ships of their own flag, not a sister's name, a leader too ({ini[SectionOf(ourFreighter)]["VariantReference"]}, "
                        + $"{ini[SectionOf(theirFreighter)]["VariantReference"]}, {ini[SectionOf(leaderUnit)]["VariantReference"]})");
            // Without her sister sailing, either US one (by her hull's id).
            sister.Variant = null;
            Assert.True(new[] { "Variant2", "Variant4" }.Contains(sim.Battles.Plan(engagement, deployment).Units.First(u => u.Hull == ours).Variant), "either US one");
            Assert.True(MissionWriter.TaskforceNation(plan.Units.Where(u => u.Tag == "tsuiki")) == "Japan" && MissionWriter.TaskforceNation(new BattleUnit[0]) == null,
                        "a side with only its field speaks with its field's; none with nothing");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    // (0.23, the AI package: aircraft MissionType follows the mission (AntiAir, AntiShip, AntiGround)) Each of
    // the enemy's aircraft is written with the mission of its campaign task (AiInBattleTests.OnTheirMissions) and its waypoint where
    // that task aims it: AntiAir for its interception, escorts, cover and CAP, AntiShip for its strike, AntiGround for its strike on
    // a base; none for its search, nor for ours (the player's own to command).
    public static void EnemyAircraftAreWrittenWithTheirMissions()
    {
        var (_, plan, flights, ours, _, _) = AiInBattleTests.OnTheirMissions();
        GeoPoint center = plan.Engagement.Point;
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "missions");
        try
        {
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Missions", folder, new Stores()));
            Dictionary<string, string> SectionOf(BattleUnit unit) => ini.Values.First(s => s.TryGetValue("CampaignTag", out string t) && t == unit.Tag);
            var missions = new Dictionary<string, string>
            {
                ["intercept"] = "AntiAir", ["escort"] = "AntiAir", ["base escort"] = "AntiAir", ["cover"] = "AntiAir", ["cap"] = "AntiAir",
                ["strike"] = "AntiShip", ["base strike"] = "AntiGround", ["search"] = null,
            };
            foreach (var mission in missions)
            {
                List<BattleUnit> units = plan.Units.Where(u => u.Flight == flights[mission.Key]).ToList();
                Assert.True(units.Count == 2, $"({mission.Key}: in the battle)");
                foreach (BattleUnit unit in units)
                {
                    Dictionary<string, string> section = SectionOf(unit);
                    Assert.True(mission.Value == null ? !section.ContainsKey("MissionType") : section.TryGetValue("MissionType", out string written) && written == mission.Value,
                                $"{mission.Key}: MissionType {(section.TryGetValue("MissionType", out string was) ? was : "none")}");
                    Assert.True(GeoPoint.DistanceNm(Place(section["Waypoints"], center), unit.Waypoint.Value) < 0.01, $"{mission.Key}: its waypoint ({section["Waypoints"]})");
                }
            }
            Assert.True(plan.Units.Where(u => u.Flight == ours).All(u => !SectionOf(u).ContainsKey("MissionType")), "ours: none");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }
}
