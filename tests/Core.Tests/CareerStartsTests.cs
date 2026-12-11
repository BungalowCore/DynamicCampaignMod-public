using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework M1c) Career's starts: the list of starts in the three
// campaigns' campaign.json, every sea start on open water in its named area, every start's nation able to compose a start within the
// campaign's one budget, the pick rules (3-5 ships, submarines 1 or 1-3, squadrons 1-2, no tiers nor class limits), and
// a start taken (Sim/CareerStarts.Apply): the new task force on top of the side's forces, its ships under the nation's flag (stand-ins too),
// the player's post, saved.
internal static class CareerStartsTests
{
    private static readonly string[] Campaigns = { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" };
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();
    private static readonly Dictionary<string, NavGrid> Navs = new Dictionary<string, NavGrid>();

    private static CampaignDefinition Load(string id) =>
        Definitions.TryGetValue(id, out CampaignDefinition d) ? d : Definitions[id] = CampaignDefinition.Load(TestPaths.Campaign(id));

    private static NavGrid Nav(string id)
    {
        if (Navs.TryGetValue(id, out NavGrid nav))
            return nav;
        CampaignDefinition d = Load(id);
        return Navs[id] = new NavGrid(Heightmap.Load(d.bounds, TestPaths.Heightmap).Carve(d.straits), d.bounds);
    }

    private static int YearOf(string id) => Load(id).start.Year;

    // The game's hulls and flags (HistoricalStartTests.GameHulls: each class's variants and their nations, from the game's files) priced as
    // the game's UnitCatalog prices them: the campaign's own frozen "values".
    internal sealed class StartsCatalog : IUnitCatalog
    {
        private readonly HistoricalStartTests.GameHulls _hulls;
        private readonly CampaignDefinition _definition;

        public StartsCatalog(CampaignDefinition definition)
        {
            _definition = definition;
            _hulls = new HistoricalStartTests.GameHulls(definition.start.Year);
        }

        private double ValueOf(string unit) => _definition.values.TryGetValue(unit, out double v) ? v : 0;

        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _hulls.Ship(unitIni);
            spec.Value = ValueOf(unitIni);
            return spec;
        }

        // (And its roles as the game's [AI] Role gives them: CareerStarts.IsBomber reads them.)
        public AircraftSpec Aircraft(string unitIni)
        {
            AircraftSpec spec = _hulls.Aircraft(unitIni);
            spec.Value = ValueOf(unitIni);
            string ini = System.IO.Path.Combine(TestPaths.Units, "aircraft", unitIni + ".ini");
            string role = System.IO.File.Exists(ini) ? System.IO.File.ReadLines(ini).Select(l => l.Split(new[] { "//" }, StringSplitOptions.None)[0].Trim())
                .FirstOrDefault(l => l.StartsWith("Role=")) : null;
            if (role != null)
                spec.Roles = role.Substring(5).Split(',').Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
            return spec;
        }

        public WeaponSpec Weapon(string ammo) => _hulls.Weapon(ammo);
        public string DisplayName(string unitIni) => _hulls.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _hulls.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _hulls.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _hulls.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _hulls.AmmoCategory(ammo);
    }

    private static readonly Dictionary<string, StartsCatalog> Catalogs = new Dictionary<string, StartsCatalog>();

    private static StartsCatalog Catalog(string id) => Catalogs.TryGetValue(id, out StartsCatalog c) ? c : Catalogs[id] = new StartsCatalog(Load(id));

    // A Career game of the real campaign at its start, with its real sea routing.
    private static CampaignSim Sim(string id)
    {
        CampaignDefinition d = Load(id);
        StartsCatalog catalog = Catalog(id);
        var sim = new CampaignSim(StateFactory.Create(d, catalog, new StartOptions { Mode = CampaignMode.Career }), Nav(id), catalog);
        sim.State.Command.Sync(sim.State);
        return sim;
    }

    // ((1.0.1 package 7) A ship the Admiralty lends for the first order (AdmiraltyRequests.MaybeLend: a seeded chance by the order's id, which
    // any change to the campaign's ids moves) sails in a group of her own: not the start's group, nor a starting group re-formed.)
    private static bool Lent(TaskForce t) => t.Ships.Any(h => h.LoanedFor != 0);

    private static CareerStartDefinition Start(string campaign, string id) => Load(campaign).careerStarts.Start(id) ?? throw new Exception($"no start {id}");

    private static CareerStarts.Pick Ships(params string[] units) => new CareerStarts.Pick { Units = units.ToList() };

    // The list of starts, as campaign.json has it: Pacific 1985 9 starts (blue), Red Tide 10 (red), Hold the Gap 20 (NATO); one budget
    // each (450, 450, 245; (game 0.9.2's prices, adjusted) 515, 515, 295); a submarine start 1 boat on the blue side, 1-3 on the red; every start's nations of the playable side; Tsuiki for the
    // US and Japan; the kinds and difficulties as set.
    public static void TheListLoads()
    {
        var expected = new Dictionary<string, (int Count, int Budget, int Subs)>
        {
            // ((1.0.1 package 7: one boat, like blue) Red Tide's submarine start one boat too.)
            ["east_asia_1985"] = (9, 515, 1), ["pacific_1985_red_tide"] = (10, 515, 1), ["atlantic_1972_hold_the_gap"] = (20, 295, 1),
        };
        foreach (string id in Campaigns)
        {
            CampaignDefinition d = Load(id);
            CareerStartsDefinition starts = d.careerStarts;
            Assert.True(starts != null && starts.starts.Count == expected[id].Count, $"{id}: {starts?.starts.Count} starts");
            Assert.True(starts.budget == expected[id].Budget && starts.subsMost == expected[id].Subs, $"{id}: budget {starts.budget}, subs {starts.subsMost}");
            SideDefinition side = d.PlayableSides().Single();
            foreach (CareerStartDefinition s in starts.starts)
            {
                Assert.True(s.nations.All(n => side.nations.Contains(n)), $"{s.id}: {string.Join(", ", s.nations)} of {side.id}");
                Assert.True(s.kind != null && s.difficulty != null, $"{s.id}: kind and difficulty");
                if (s.kind == CareerStartKind.Air)
                    Assert.True(d.Base(s.@base) is BaseDefinition b && b.kind == BaseKind.AirBase && b.side == side.id, $"{s.id}: an airfield of {side.id}'s");
            }
        }
        Assert.True(Start("east_asia_1985", "pac_tsuiki").nations.SequenceEqual(new[] { "US", "Japan" }), "Tsuiki for the US and Japan");
        Assert.True(Load("east_asia_1985").careerStarts.starts.Count(s => s.kind == CareerStartKind.Sub) == 4, "Pacific 1985: four submarine starts");
        Assert.True(Load("atlantic_1972_hold_the_gap").careerStarts.starts.Where(s => s.difficulty == CareerDifficulty.Easy).All(s => s.nations.Single() is "US" or "UK"),
                    "Hold the Gap's easy starts: the US's three and the UK's Malta");
        // (The UK air base and the Italian start medium.)
        Assert.True(Start("atlantic_1972_hold_the_gap", "htg_uk_mildenhall").difficulty == CareerDifficulty.Medium
                    && Start("atlantic_1972_hold_the_gap", "htg_it_otranto").difficulty == CareerDifficulty.Medium, "the two medium starts");
    }

    // (CampaignDefinition.ValidateCareerStarts) A bad start is refused at load, naming it: a nation of the enemy's side, an air start on a
    // naval base or the enemy's field, a sea start outside the bounds or with a base, an id twice, no budget, too many submarines.
    public static void BadStartsAreRefusedAtLoad()
    {
        string Refused(params (string From, string To)[] edits)
        {
            string text = TestPaths.CampaignForACopy("east_asia_1985");
            foreach (var (from, to) in edits)
            {
                Assert.True(text.Contains(from), $"the test's text: {from}");
                text = text.Replace(from, to);
            }
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"dcm_starts_{Guid.NewGuid():N}.json");
            System.IO.File.WriteAllText(path, text);
            try
            {
                CampaignDefinition.Load(path);
                return null;
            }
            catch (System.IO.InvalidDataException e)
            {
                return e.Message;
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }
        const string Luzon = "\"id\": \"pac_us_luzon_strait\", \"name\": \"Luzon Strait\", \"nations\": [\"US\"], \"kind\": \"sub\", \"difficulty\": \"medium\", \"lat\": 20.9, \"lon\": 121.2";
        Assert.True(Refused() == null, "the shipped list loads");
        void Is(string message, string expected, string what) => Assert.True(message != null && message.Contains(expected), $"{what}: {message ?? "accepted"}");
        Is(Refused((Luzon, Luzon.Replace("[\"US\"]", "[\"Soviet\"]"))), "pac_us_luzon_strait", "a red nation");
        Is(Refused((Luzon, Luzon.Replace("[\"US\"]", "[]"))), "nations", "no nation");
        Is(Refused((Luzon, Luzon.Replace("\"lat\": 20.9", "\"lat\": 80.9"))), "inside the campaign bounds", "outside the bounds");
        Is(Refused((Luzon, Luzon + ", \"base\": \"sasebo\"")), "no home port", "a sea start with a base");
        Is(Refused((Luzon, Luzon.Replace("\"kind\": \"sub\"", "\"kind\": \"air\""))), "air start", "an air start without a field");
        const string Tsuiki = "\"difficulty\": \"medium\", \"base\": \"tsuiki\"";
        Is(Refused((Tsuiki, Tsuiki.Replace("tsuiki", "sasebo"))), "airfield", "an air start on a naval base");
        Is(Refused((Tsuiki, Tsuiki.Replace("tsuiki", "knevichi"))), "airfield", "an air start on the enemy's field");
        Is(Refused(("\"id\": \"pac_us_erimo\"", "\"id\": \"pac_us_luzon_strait\"")), "id of its own", "an id twice");
        Is(Refused(("\"budget\": 515", "\"budget\": 0")), "budget", "no budget");
        Is(Refused(("\"subsMost\": 1", "\"subsMost\": 4")), "subsMost", "four submarines");
        Is(Refused((Luzon, Luzon.Replace("\"difficulty\": \"medium\", ", ""))), "difficulty", "no difficulty");
    }

    // (Named sea points checked against the heightmap) Every sea start on open water by the mod's own rules: a navigable cell of the
    // routes' grid (NavGrid, 2 of its 4 heightmap pixels sea), and the point's heightmap cell and its eight neighbours all deep enough for
    // ships (NavGrid.OpenWaterDepthM) or submarines (SubmarineDepthM): not on land nor in a shallow inlet; and in a sector of the player's side.
    public static void EverySeaStartIsOnOpenWater()
    {
        foreach (string id in Campaigns)
        {
            CampaignDefinition d = Load(id);
            NavGrid nav = Nav(id);
            SectorMap sectors = SectorMap.For(d);
            foreach (CareerStartDefinition s in d.careerStarts.starts.Where(s => s.AtSea))
            {
                var p = new GeoPoint(s.lat.Value, s.lon.Value);
                int depth = s.kind == CareerStartKind.Sub ? NavGrid.SubmarineDepthM : NavGrid.OpenWaterDepthM;
                Assert.True(nav.IsNavigable(p) && nav.IsOpenWater(p, depth), $"{id} {s.id} ({s.lat}, {s.lon}): open water {depth} m deep ({nav.DepthM(p)} m)");
                Assert.True(sectors.SectorAt(p) is string sector && d.sectors.Any(x => x.id == sector), $"{id} {s.id}: in a sector");
            }
        }
    }

    // The areas named, by sector: a sanity check that no point slipped to the wrong sea.
    public static void TheStartsAreInTheAreasNamed()
    {
        var expected = new Dictionary<string, string>
        {
            ["pac_us_luzon_strait"] = "northern_south_china_sea", ["pac_us_erimo"] = "japan_pacific", ["pac_au_celebes"] = "indonesian_seas",
            ["pac_au_arafura"] = "timor_arafura", ["pac_us_tokara"] = "philippine_sea", ["pac_us_samar"] = "philippine_sea", ["pac_jp_oki"] = "sea_of_japan",
            ["pac_jp_tsugaru"] = "sea_of_japan",
            ["rt_su_japan_trench"] = "japan_pacific", ["rt_su_cam_ranh_sea"] = "south_china_sea", ["rt_su_vladivostok"] = "sea_of_japan",
            ["rt_cn_penghu"] = "taiwan_strait", ["rt_cn_yellow_sea"] = "yellow_sea", ["rt_cn_paracels"] = "northern_south_china_sea",
            ["rt_cn_east_of_taiwan"] = "east_china_sea", ["rt_su_makassar"] = "indonesian_seas",
            ["htg_us_black_sea"] = "black_sea", ["htg_us_barents"] = "norwegian_barents", ["htg_us_iceland_faroes"] = "giuk_gap",
            ["htg_us_south_of_crete"] = "eastern_med", ["htg_us_west_of_ireland"] = "channel_approaches", ["htg_uk_east_of_england"] = "north_sea",
            ["htg_uk_kaliningrad"] = "baltic_sea", ["htg_uk_malta"] = "western_med", ["htg_fr_channel"] = "channel_approaches",
            ["htg_fr_west_of_corsica"] = "western_med", ["htg_gr_myrtoan"] = "eastern_med", ["htg_tr_chios"] = "eastern_med",
            ["htg_ca_denmark_strait"] = "giuk_gap", ["htg_no_north_sea"] = "north_sea", ["htg_de_german_bight"] = "north_sea",
            ["htg_nl_texel"] = "north_sea", ["htg_it_otranto"] = "western_med",
        };
        foreach (string id in Campaigns)
        {
            CampaignDefinition d = Load(id);
            SectorMap sectors = SectorMap.For(d);
            foreach (CareerStartDefinition s in d.careerStarts.starts.Where(s => s.AtSea))
                Assert.True(sectors.SectorAt(s.lat.Value, s.lon.Value) == expected[s.id], $"{s.id}: {sectors.SectorAt(s.lat.Value, s.lon.Value)}, expected {expected[s.id]}");
        }
    }

    // Every start's every nation can compose a valid start within the campaign's budget (the F7 entry's default pick), and its
    // catalogue holds what the start needs: surface ships for a task force, a submarine for a submarine start, a squadron for an air start.
    public static void EveryStartCanBePickedWithinTheBudget()
    {
        foreach (string id in Campaigns)
        {
            CampaignDefinition d = Load(id);
            StartsCatalog catalog = Catalog(id);
            CampaignState state = StateFactory.Create(d, catalog, new StartOptions { Mode = CampaignMode.Career });
            foreach (CareerStartDefinition s in d.careerStarts.starts)
                foreach (string nation in s.nations)
                {
                    CareerStarts.Pick pick = CareerStarts.DefaultPick(d, catalog, s, nation, state);
                    Assert.True(pick != null, $"{id} {s.id} ({nation}): no valid pick within {d.careerStarts.budget}");
                    Assert.True(CareerStarts.CostOf(d, catalog, s, nation, pick) <= d.careerStarts.budget, $"{s.id}: within the budget");
                }
        }
    }

    // ((Rework G4b: a custom order based on the current start and context) Every start of the three campaigns has its written first
    // order (a valid kind; an air start never a hold or a defence; a defence of a base of ours, a raid on a port of the enemy's at the start), and
    // taking the start with its default pick issues it under way from his superior. Every sea start keeps its written words (its object found
    // where the writer put it, within reach). An air start's depends on the squadrons picked (this catalogue gives every type one air-to-air
    // loadout, so here none can strike a ship nor cover a lane): its order, or none and told so.
    public static void EveryStartGetsItsFirstOrder()
    {
        int written = 0, all = 0;
        var lost = new List<string>();
        foreach (string id in Campaigns)
        {
            CampaignDefinition d = Load(id);
            foreach (CareerStartDefinition s in d.careerStarts.starts)
            {
                FirstOrderDefinition f = s.firstOrder;
                Assert.True(f != null && FirstOrderDefinition.Kinds.Contains(f.kind) && !string.IsNullOrWhiteSpace(f.title) && !string.IsNullOrWhiteSpace(f.briefing)
                            && f.radiusNm > 0 && f.days > 0, $"{s.id}: a written first order");
                Assert.True(s.kind != CareerStartKind.Air || f.kind != "hold" && f.kind != "defend", $"{s.id}: an air start holds nothing");
                CampaignSim sim = Sim(id);
                string side = sim.State.PlayerSideId;
                if (f.kind == "defend")
                    Assert.True(sim.State.OwnerOf(f.@base) == side, $"{s.id}: {f.@base} ours at the start");
                if (f.kind == "raid")
                    Assert.True(sim.State.OwnerOf(f.@base) is string owner && owner != side && !sim.State.IsDepot(d.Base(f.@base)), $"{s.id}: {f.@base} an enemy port");
                string nation = s.nations[0];
                CareerStarts.Pick pick = CareerStarts.DefaultPick(d, Catalog(id), s, nation, sim.State);
                // ((1.0.1 aswOrder) A hunt's start with one ship of the cheapest class that can hunt a submarine in it: the cheapest of all, the
                // default pick, can't everywhere (Pegasus hydrofoils off Samar, Alvands in the Strait of Otranto), and is rightly given another order.)
                bool Hunts(string unit) => DynamicCampaignMod.Core.Intel.Detection.AswRated(Catalog(id).Ship(unit))
                                           || DynamicCampaignMod.Core.AI.Commander.AswShip(Catalog(id), new Hull { UnitIni = unit });
                if (f.kind == "hunt" && s.kind == CareerStartKind.Tf && !pick.Units.Any(Hunts))
                {
                    // ((1.0.1 aswOrder) The default pick itself: a hold of the waters, its briefing saying why truly (his ships can't hunt
                    // one), never that the submarine lies beyond his reach.)
                    CampaignSim plain = Sim(id);
                    Assert.True(CareerStarts.Apply(plain, s, nation, pick) == null, $"{s.id}: the default pick taken");
                    AdmiraltyOrder held = plain.State.AdmiraltyOrders.SingleOrDefault(o => o.SideId == side);
                    Assert.True(held != null && held.Title.StartsWith("Hold the waters") && held.Briefing.Contains("your ships carry nothing to hunt one with")
                                && !held.Briefing.Contains("beyond your reach"), $"{s.id}: the default pick's order ({held?.Title}: {held?.Briefing})");
                    Console.WriteLine($"  {s.id}: default pick's order: {held.Title}");
                    pick = CareerStarts.Catalogue(d, Catalog(id), nation).Where(c => !c.Submarine && Hunts(c.Unit))
                        .Select(c => Ships(new[] { c.Unit }.Concat(pick.Units.Skip(1)).ToArray()))
                        .First(p => CareerStarts.Refused(d, Catalog(id), s, nation, p, sim.State) == null);
                }
                Assert.True(CareerStarts.Apply(sim, s, nation, pick) == null, $"{s.id}: taken");
                AdmiraltyOrder order = sim.State.AdmiraltyOrders.SingleOrDefault(o => o.SideId == side);
                all++;
                if (order == null)
                {
                    Assert.True(s.kind == CareerStartKind.Air && sim.State.Messages.Any(m => m.Text.StartsWith("No orders from")), $"{s.id}: a first order");
                    lost.Add($"{s.id} (none)");
                    continue;
                }
                Assert.True(order.Status == OrderStatus.Active && order.OperationId == 0 && sim.State.Messages.Any(m => m.Text.StartsWith("Orders from")), $"{s.id}: under way, told");
                if (order.Title == f.title.Trim())
                    written++;
                else
                    lost.Add($"{s.id} ({order.Title})");
                Assert.True(s.kind == CareerStartKind.Air || order.Title == f.title.Trim(), $"{s.id}: a sea start's order as written ({order.Title})");
            }
        }
        Console.WriteLine($"  first orders: {written} of {all} as written; else {string.Join(", ", lost)}");
    }

    // (The stand-ins used as the nation's catalogue) A nation's start catalogue is its catalogue's classes and the hulls its forces
    // sail as its ships. ((Game 0.9) Hold the Gap's UK has both: its own six classes, in its catalogue since the game has them, and the
    // stand-ins left, a Galveston for HMS Blake, an Alvand for a Tribal, an Indian Blackwood, priced as the game's frozen values.) The US's
    // is its catalogue's (no stand-ins); no landing nor replenishment ship.
    public static void TheStartCatalogueTakesTheStandIns()
    {
        CampaignDefinition gap = Load("atlantic_1972_hold_the_gap");
        StartsCatalog catalog = Catalog("atlantic_1972_hold_the_gap");
        List<CareerStarts.StartClass> uk = CareerStarts.Catalogue(gap, catalog, "UK");
        foreach (string unit in new[] { "usn_clg_oklahoma_city", "ir_ffg_alvand", "ins_ff_blackwood" })
            Assert.True(uk.Any(c => c.Unit == unit && c.StandIn), $"the UK's {unit}, a stand-in: {string.Join(", ", uk.Select(c => c.Unit))}");
        // ((1.0.1: British units added to the 1972 Atlantic campaigns only, cd376c59) With the Battle: ten ((1.0.1 package 7)
        // the Churchill removed again); the Leaf, a replenishment ship, and the landing ships are not offered.)
        // ((1.0.3: the C-class added as an exception) And the C-class, an old destroyer at tier 0, offered at a Career start as
        // the Battle is: eleven. Hermes, a carrier, is not (no carrier, battleship or landing ship at a start).)
        foreach (string unit in new[] { "rn_ddg_county_batch2", "rn_ff_leander", "rn_ff_rothesay", "rn_ss_oberon", "rn_ss_porpoise", "rn_ssn_valiant", "rn_dd_battle", "rn_dd_c-class" })
            Assert.True(uk.Any(c => c.Unit == unit && !c.StandIn), $"the UK's own {unit}, its catalogue's: {string.Join(", ", uk.Select(c => c.Unit))}");
        Assert.True(uk.Count == 11 && uk.All(c => c.Unit != "rn_ssn_churchill" && c.Unit != "rn_cv_centaur") && uk.All(c => c.Price > 0) && uk.All(c => c.Unit != "rn_ao_leaf"),
                    $"the UK's eleven, all priced, no Leaf nor Hermes: {uk.Count}");
        Assert.True(uk.First(c => c.Unit == "ir_ffg_alvand").Price == (int)Math.Round(gap.values["ir_ffg_alvand"]), "a stand-in priced as the game's frozen value");
        Assert.True(uk.All(c => c.Unit != "rn_lpd_fearless" && c.Unit != "rn_lsl_roundtable"), "no landing ship of the UK's either");
        Assert.True(uk.Any(c => c.Submarine) && uk.Any(c => !c.Submarine), "ships and submarines");
        List<CareerStarts.StartClass> us = CareerStarts.Catalogue(gap, catalog, "US");
        Assert.True(us.All(c => !c.StandIn) && us.All(c => gap.catalogue.Any(e => e.unit == c.Unit && e.nation == "US")), "the US's: its catalogue's");
        Assert.True(us.All(c => c.Unit != "usn_lst_newport" && c.Unit != "usn_ao_t2"), "no landing nor replenishment ship");
        Assert.True(us.Select(c => c.Price).SequenceEqual(us.Select(c => c.Price).OrderBy(x => x)), "cheapest first");
        // (Turkey has no aircraft in the catalogue: its F-5As are its squadrons'.)
        Assert.True(CareerStarts.AircraftCatalogue(gap, catalog, "Turkey").Select(c => c.Unit).SequenceEqual(new[] { "usaf_f-5a" }), "Turkey flies F-5As");
    }

    // The rules a pick must keep: the nation's classes only, the budget the only limit on a task force (ships and submarines
    // mixed) and an air start, a submarine start 1 boat (blue) or 1-3 (red), no tier nor class limit.
    public static void PickRules()
    {
        CampaignDefinition pac = Load("east_asia_1985"), red = Load("pacific_1985_red_tide");
        StartsCatalog catalog = Catalog("east_asia_1985"), redCatalog = Catalog("pacific_1985_red_tide");
        CareerStartDefinition samar = Start("east_asia_1985", "pac_us_samar"), luzon = Start("east_asia_1985", "pac_us_luzon_strait");
        string Refused(CareerStartDefinition s, string nation, CareerStarts.Pick p) => CareerStarts.Refused(pac, catalog, s, nation, p);
        Assert.True(Refused(samar, "US", Ships("usn_ff_knox_84", "usn_ff_knox_84", "usn_ff_knox_84")) == null, "three Knoxes");
        Assert.True(Refused(samar, "US", Ships("usn_ff_knox_84")) == null, "one ship: no count cap");
        Assert.True(Refused(samar, "US", Ships()) != null, "nothing picked");
        // ((Game 0.9.2's prices: the budget 515, was 450) Twelve fit, thirteen don't.)
        Assert.True(Refused(samar, "US", Ships(Enumerable.Repeat("usn_phm_pegasus", 12).ToArray())) == null, "twelve Pegasus (480): as many as the budget buys");
        Assert.True(Refused(samar, "US", Ships(Enumerable.Repeat("usn_phm_pegasus", 13).ToArray())) is string thirteen && thirteen.Contains("budget"), "thirteen (520): over the budget");
        Assert.True(Refused(samar, "Japan", Ships("jmsdf_dd_yamagumo", "jmsdf_dd_yamagumo", "jmsdf_dd_yamagumo")) != null, "offered to the US only");
        Assert.True(Refused(samar, "US", Ships("jmsdf_dd_yamagumo", "usn_ff_knox_84", "usn_ff_knox_84")) != null, "only the nation's classes");
        Assert.True(Refused(samar, "US", Ships("usn_ssn_permit", "usn_ff_knox_84")) == null, "a submarine in a task force");
        Assert.True(Refused(samar, "US", Ships("usn_ssn_permit")) is string subsOnly && subsOnly.Contains("surface ship"), "submarines only: the submarine start's, not a task force");
        // ((Rework G6: a Captain's first task force excludes carriers, amphibious ships, replenishment ships and battleships) Not on the list.)
        Assert.True(Refused(samar, "US", Ships("usn_ff_knox_84", "usn_cv_kitty_hawk")) != null
                    && !CareerStarts.Catalogue(pac, Catalog("east_asia_1985"), "US").Any(c => c.Unit == "usn_cv_kitty_hawk" || c.Unit.Contains("_bb_")), "no carriers nor battleships");
        // No tier, no class limit: the Kidd is above the first tier; past its class limit when the budget allows.
        Assert.True(pac.catalogue.First(e => e.unit == "usn_ddg_kidd" && e.side == "blue").tier > 0, "the Kidd is above the first tier");
        Assert.True(Refused(samar, "US", Ships("usn_ddg_kidd")) == null, "a Kidd: no tier");
        List<CareerStarts.StartClass> us = CareerStarts.Catalogue(pac, catalog, "US");
        CatalogueEntry capped = pac.catalogue.Where(e => e.side == "blue" && e.nation == "US" && !e.aircraft && !e.ground && e.Limit is int l && us.Any(c => c.Unit == e.unit)
                                                         && (l + 1) * us.First(c => c.Unit == e.unit).Price <= pac.careerStarts.budget).FirstOrDefault();
        if (capped != null)
            Assert.True(Refused(samar, "US", Ships(Enumerable.Repeat(capped.unit, capped.Limit.Value + 1).ToArray())) == null, $"{capped.Limit + 1} {capped.unit}, past its limit: no class limit");
        // A submarine start: one boat on the blue side, 1-3 on the red.
        Assert.True(Refused(luzon, "US", Ships("usn_ssn_permit")) == null, "one SSN");
        Assert.True(Refused(luzon, "US", Ships("usn_ssn_permit", "usn_ssn_permit")) != null, "blue: one boat only");
        Assert.True(Refused(luzon, "US", Ships("usn_ff_knox_84")) != null, "a submarine start: submarines only");
        CareerStartDefinition trench = Start("pacific_1985_red_tide", "rt_su_japan_trench");
        // ((1.0.1 package 7: one boat, like blue) Red too: one boat, not two.)
        Assert.True(CareerStarts.Refused(red, redCatalog, trench, "Soviet", Ships("wp_ss_foxtrot")) == null, "red: one boat");
        Assert.True(CareerStarts.Refused(red, redCatalog, trench, "Soviet", Ships("wp_ss_foxtrot", "wp_ss_foxtrot")) != null, "red: one boat only, like blue");
        // ((The player chooses without points and then starts with 0 points in the campaign) A submarine start is
        // free: its boats' price is no bar, whatever the budget.
        var dearest = CareerStarts.Catalogue(red, redCatalog, "Soviet").Where(c => c.Submarine).OrderByDescending(c => c.Price).First();
        // ((1.0.1 package 7) One boat now: the dearest alone is over the budget.)
        CareerStarts.Pick three = Ships(dearest.Unit);
        Assert.True(CareerStarts.Free(trench) && !CareerStarts.Free(samar) && CareerStarts.CostOf(red, redCatalog, trench, "Soviet", three) > CareerStarts.Budget(red)
                    && CareerStarts.Refused(red, redCatalog, trench, "Soviet", three) == null,
                    $"one {dearest.Unit} at {dearest.Price}, over the budget of {CareerStarts.Budget(red)}: {CareerStarts.Refused(red, redCatalog, trench, "Soviet", three) ?? "taken"}");
        // An air start: squadrons of the nation's types, as many as the budget buys, at half price.
        CampaignState state = StateFactory.Create(pac, catalog, new StartOptions { Mode = CampaignMode.Career });
        CareerStartDefinition tsuiki = Start("east_asia_1985", "pac_tsuiki");
        CareerStarts.Pick Air(params string[] types) => new CareerStarts.Pick { Squadrons = types.ToList() };
        int f1 = CareerStarts.AirTypes(pac, catalog, tsuiki, "Japan").First(c => c.Unit == "jasdf_f-1").Price;
        Assert.True(f1 == (int)Math.Round(Shipyards.CostOf(catalog, pac.catalogue.First(e => e.unit == "jasdf_f-1")) * Shipyards.AircraftPerOrder * 0.5), "a squadron: 4 aircraft at half price");
        Assert.True(CareerStarts.Refused(pac, catalog, tsuiki, "Japan", Air("jasdf_f-1", "jasdf_f-4ej"), state) == null, "two squadrons");
        int many = pac.careerStarts.budget / f1;
        Assert.True(CareerStarts.Refused(pac, catalog, tsuiki, "Japan", Air(Enumerable.Repeat("jasdf_f-1", many).ToArray()), state) == null, $"{many} squadrons: no count cap");
        Assert.True(CareerStarts.Refused(pac, catalog, tsuiki, "Japan", Air(Enumerable.Repeat("jasdf_f-1", many + 1).ToArray()), state) is string air && air.Contains("budget"), "one more: over the budget");
        Assert.True(CareerStarts.Refused(pac, catalog, tsuiki, "Japan", Air(), state) != null, "none: refused");
        Assert.True(CareerStarts.Refused(pac, catalog, tsuiki, "Japan", Air("usaf_f-15c"), state) != null, "another nation's type");
        Assert.True(CareerStarts.Refused(pac, catalog, tsuiki, "Japan", Ships("jmsdf_dd_yamagumo"), state) != null, "no ships");
        state.BaseOwner["tsuiki"] = "red";
        Assert.True(CareerStarts.Refused(pac, catalog, tsuiki, "Japan", Air("jasdf_f-1"), state) is string lost && lost.Contains("no longer ours"), "the field lost");
    }

    // (A nation picks from all of its own aircraft types) Japan and the US at Tsuiki each get every aircraft
    // type of their own nation in the campaign (no tier, nothing of the field's). The UK in Hold the Gap had no aircraft type of its own and
    // took the types the side flies at Mildenhall (the USAF's F-4D: "OK until RN/RAF content"); (game 0.9) that content is here: the UK
    // flies its own squadrons' types, the Harrier GR.1, the Vulcan and the Nimrod MR.1, and none of the USAF's.
    public static void AnAirStartOffersTheNationsOwnTypes()
    {
        CampaignDefinition pac = Load("east_asia_1985"), gap = Load("atlantic_1972_hold_the_gap");
        StartsCatalog catalog = Catalog("east_asia_1985"), gapCatalog = Catalog("atlantic_1972_hold_the_gap");
        CareerStartDefinition tsuiki = Start("east_asia_1985", "pac_tsuiki");
        foreach (string nation in new[] { "Japan", "US" })
        {
            var own = pac.catalogue.Where(e => e.side == "blue" && e.aircraft && e.nation == nation && !Airlift.IsTransport(pac, e.unit)).Select(e => e.unit).OrderBy(u => u, StringComparer.Ordinal);
            var offered = CareerStarts.AirTypes(pac, catalog, tsuiki, nation).Select(c => c.Unit).OrderBy(u => u, StringComparer.Ordinal);
            Assert.True(offered.SequenceEqual(own), $"{nation} at Tsuiki: {string.Join(", ", offered)} (its own: {string.Join(", ", own)})");
        }
        Assert.True(CareerStarts.AirTypes(pac, catalog, tsuiki, "US").All(c => c.Unit != "jasdf_f-1"), "the US: none of the JASDF's");
        var british = CareerStarts.AirTypes(gap, gapCatalog, Start("atlantic_1972_hold_the_gap", "htg_uk_mildenhall"), "UK").Select(c => c.Unit).OrderBy(u => u, StringComparer.Ordinal).ToList();
        // ((1.0.1: British units added to the 1972 Atlantic campaigns only, cd376c59) The UK now has aircraft types
        // of its own in the catalogue (the Vulcan, Victor B.2 and K.2, Canberra, Harrier GR.1; (package 7) no FRS.1): the rule, every type of
        // its own there, as Japan and the US at Tsuiki; the Nimrod MR.1 of its squadrons is no catalogue type.)
        var britishOwn = gap.catalogue.Where(e => e.side == "blue" && e.aircraft && e.nation == "UK" && !Airlift.IsTransport(gap, e.unit)).Select(e => e.unit).OrderBy(u => u, StringComparer.Ordinal).ToList();
        Assert.True(britishOwn.Count == 5 && british.SequenceEqual(britishOwn), $"the UK at Mildenhall: its own catalogue's types ({string.Join(", ", british)})");
    }


    // (Bombers keep full price) The types the game's [AI] Role calls HeavyBomber cost a whole squadron's price, every other type
    // half: Pacific 1985's B-52G (US), Red Tide's Tu-16K and Tu-22M2 (Soviet) and H-6A and H-6D (China); none of NATO's in Hold the Gap.
    public static void BombersKeepFullPrice()
    {
        var expected = new Dictionary<string, string[]>
        {
            ["east_asia_1985"] = new[] { "usaf_b-52g" },
            ["pacific_1985_red_tide"] = new[] { "pla_h-6a", "pla_h-6d", "wp_tu-16k", "wp_tu-22m2" },
            ["atlantic_1972_hold_the_gap"] = new string[0],
        };
        foreach (string id in Campaigns)
        {
            CampaignDefinition d = Load(id);
            StartsCatalog catalog = Catalog(id);
            var full = new List<string>();
            foreach (string nation in d.PlayableSides().Single().nations)
                foreach (CareerStarts.StartClass c in CareerStarts.AircraftCatalogue(d, catalog, nation))
                {
                    int whole = Shipyards.CostOf(catalog, d.catalogue.FirstOrDefault(e => e.unit == c.Unit && e.aircraft) ?? new CatalogueEntry { unit = c.Unit, aircraft = true }) * CareerStarts.SquadronSize;
                    bool bomber = CareerStarts.IsBomber(catalog, c.Unit);
                    Assert.True(c.Price == (bomber ? whole : (int)Math.Round(whole * CareerStarts.AircraftPriceShare)), $"{id} {c.Unit}: {c.Price} of {whole}");
                    if (bomber)
                        full.Add(c.Unit);
                }
            Assert.True(full.Distinct().OrderBy(u => u, StringComparer.Ordinal).SequenceEqual(expected[id]), $"{id}: full price for {string.Join(", ", full)}");
        }
        Assert.True(!CareerStarts.IsBomber(Catalog("east_asia_1985"), "usn_a-6e") && !CareerStarts.IsBomber(Catalog("east_asia_1985"), "usaf_f-4e"), "the game's attack \"Bomber\"s at half price");
    }

    // (Added on top of the side's starting forces) A sea start taken: a new task force of the ships picked at the start's point, at
    // sea, patrolling there, under the nation's flag (Hold the Gap's UK on stand-in hulls: Hull.Nation "UK", the panel's and battle's flag
    // UK), in the sector there, the player's post; the side's other forces untouched; the start and nation saved, and loaded back.
    public static void ASeaStartMakesTheTaskForceAndThePost()
    {
        CampaignSim sim = Sim("atlantic_1972_hold_the_gap");
        CampaignState state = sim.State;
        CareerStartDefinition flamborough = Start("atlantic_1972_hold_the_gap", "htg_uk_east_of_england");
        List<int> before = state.TaskForces.Select(t => t.Id).ToList();
        int ships = state.TaskForces.Sum(t => t.Ships.Count);
        string refused = CareerStarts.Apply(sim, flamborough, "UK", Ships("rn_ddg_county_batch2", "rn_ff_leander", "rn_ff_leander"));
        Assert.True(refused == null, refused);
        TaskForce group = state.TaskForces.Single(t => !before.Contains(t.Id) && !Lent(t));
        Assert.True(state.TaskForces.Count(t => !Lent(t)) == before.Count + 1 && state.TaskForces.Where(t => !Lent(t)).Sum(t => t.Ships.Count) == ships + 3, "on top of the side's forces");
        Assert.True(group.AtSea && GeoPoint.DistanceNm(group.Position, new GeoPoint(54.0, 3.0)) < 1 && group.SideId == "blue", "at sea, east of England");
        // ((Game 0.9) The County and the Leanders are the Royal Navy's own classes now: no flag of another's to fly over them.)
        Assert.True(group.Ships.All(h => h.Nation == null) && group.Nation == "UK", "the group British, its ships the Royal Navy's own classes");
        Assert.True(group.Ships.All(h => Flags.OfShip(state, sim.Catalog, group.SideId, h, null) == "UK"), "in battle too");
        Assert.True(group.Ships.All(h => h.HomeId != null && state.Base(h.HomeId).kind != BaseKind.AirBase), "a home port for supply (not in the data)");
        Assert.True(group.Mission?.Kind == MissionKind.Patrol, "patrolling there");
        CommandNode post = Career.PlayerNode(state);
        Assert.True(post != null && post.Level == CommandLevel.TaskForce && post.MoverId == group.Id, "his post");
        Assert.True(state.Command.SectorOf(post)?.SectorId == "north_sea", $"in the North Sea's sector ({state.Command.SectorOf(post)?.SectorId})");
        Assert.True(state.CareerStartId == "htg_uk_east_of_england" && state.CareerNation == "UK", "the start and nation kept");
        // (Saved and loaded, as the reflection save keeps every field.)
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "M1c", PlayerSideId = "blue", CampaignTime = state.Now };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, header), state.Definition, out _, out refused);
        Assert.True(refused == null && loaded.CareerStartId == "htg_uk_east_of_england" && loaded.CareerNation == "UK", "saved");
        Assert.True(loaded.Command.PlayerNode?.MoverId == group.Id && loaded.TaskForces.First(t => t.Id == group.Id) is TaskForce saved && saved.Nation == "UK"
                    && saved.Ships.All(h => Flags.OfShip(loaded, sim.Catalog, saved.SideId, h, null) == "UK"), "post and flags saved");
        // (A nation of another side's, a Theatre Commander game: refused.)
        Assert.True(CareerStarts.Apply(sim, flamborough, "Soviet", Ships("rn_ddg_county_batch2", "rn_ff_leander", "rn_ff_leander")) != null, "not his side's nation");
    }

    // ((Rework M1g-1: the builder's name box) The name the player gave his group sails with it, cleaned; one his side already sails
    // under, or none, and the navy names it as before.
    public static void ASeaStartTakesTheNameGiven()
    {
        foreach ((string given, string expect) in new[] { ("  Northern   Shield ", "Northern Shield"), ("", null), (null, null) })
        {
            CampaignSim sim = Sim("atlantic_1972_hold_the_gap");
            List<int> before = sim.State.TaskForces.Select(t => t.Id).ToList();
            CareerStarts.Pick pick = Ships("rn_ddg_county_batch2", "rn_ff_leander");
            pick.Name = given;
            Assert.True(CareerStarts.Apply(sim, Start("atlantic_1972_hold_the_gap", "htg_uk_east_of_england"), "UK", pick) == null, "applied");
            TaskForce group = sim.State.TaskForces.Single(t => !before.Contains(t.Id) && !Lent(t));
            Assert.True(expect == null ? !string.IsNullOrWhiteSpace(group.Name) && group.Name != given : group.Name == expect, $"\"{given}\": {group.Name}");
        }
        CampaignSim taken = Sim("atlantic_1972_hold_the_gap");
        string existing = taken.State.TaskForces.First(t => t.SideId == "blue").Name;
        List<int> old = taken.State.TaskForces.Select(t => t.Id).ToList();
        CareerStarts.Pick same = Ships("rn_ddg_county_batch2");
        same.Name = existing;
        Assert.True(CareerStarts.Apply(taken, Start("atlantic_1972_hold_the_gap", "htg_uk_east_of_england"), "UK", same) == null
                    && taken.State.TaskForces.Single(t => !old.Contains(t.Id) && !Lent(t)).Name != existing, $"a name the side already sails under ({existing}) left to the navy");
    }

    // ((A Rentz picked sailed as McInerney, two Brookes as Brooke and Ramsey; now the pick is honoured and shown in
    // the row) A ship sails as the hull picked in the builder (PickedShip.Hull), name and variant: two Brookes picked as Talbot FFG-4 and Julius A. Furer
    // FFG-6 sail as them. A name taken (one of the side's ships afloat bears it, or picked twice) falls back to the next free name, in the group's order
    // after every pick honoured, with one line saying so; a ship with no pick listed first does not take a later ship's picked name; a name not of the
    // class is no pick.
    public static void ACareerStartSailsTheHullsPicked()
    {
        const string Brooke = "usn_ffg_brooke";
        CareerStarts.PickedShip Picked(string hull) => new CareerStarts.PickedShip { Unit = Brooke, Hull = hull };
        TaskForce Sail(CampaignSim sim, params CareerStarts.PickedShip[] ships)
        {
            List<int> before = sim.State.TaskForces.Select(t => t.Id).ToList();
            string refused = CareerStarts.Apply(sim, Start("east_asia_1985", "pac_us_samar"), "US", new CareerStarts.Pick { Ships = ships.ToList() });
            Assert.True(refused == null, refused);
            return sim.State.TaskForces.Single(t => !before.Contains(t.Id) && !Lent(t));
        }
        string Names(TaskForce group) => string.Join(", ", group.Ships.Select(h => $"{h.Name} ({h.Variant})"));
        CampaignSim sim = Sim("east_asia_1985");
        ShipSpec spec = sim.Catalog.Ship(Brooke);
        string VariantOf(string name) => spec.Hulls.Single(h => h.Name.Trim() == name).Variant;
        Assert.True(sim.State.TaskForces.Where(t => t.SideId == "blue").SelectMany(t => t.Ships).All(h => h.UnitIni != Brooke)
                    && spec.Hulls.Select(h => h.Name.Trim()).SequenceEqual(new[] { "Brooke FFG-1", "Ramsey FFG-2", "Schofield FFG-3", "Talbot FFG-4", "Richard L. Page FFG-5", "Julius A. Furer FFG-6" })
                    && CareerStarts.HullChoices(sim.State.Definition, sim.Catalog, "US", Brooke).SequenceEqual(spec.Hulls.Select(h => h.Name.Trim())),
                    "(no Brooke at sea at the start; her six hulls in 1985, the builder's arrows the same)");
        TaskForce two = Sail(sim, Picked("Talbot FFG-4"), Picked("Julius A. Furer FFG-6"));
        Assert.True(two.Ships.Select(h => h.Name).SequenceEqual(new[] { "Talbot FFG-4", "Julius A. Furer FFG-6" })
                    && two.Ships[0].Variant == VariantOf("Talbot FFG-4") && two.Ships[1].Variant == VariantOf("Julius A. Furer FFG-6") && two.Ships.All(h => !h.Renamed),
                    $"two Brookes as picked, names and variants: {Names(two)}");
        Assert.True(!sim.State.Feed.Any(m => m.Text.StartsWith("Names already in use")), "nothing to tell");

        // (Talbot afloat on the side; Ramsey picked twice.)
        CampaignSim taken = Sim("east_asia_1985");
        taken.State.TaskForces.First(t => t.SideId == "blue").Ships.Add(new Hull { Id = taken.State.NextShipId(), UnitIni = Brooke, Name = "Talbot FFG-4", Variant = VariantOf("Talbot FFG-4") });
        TaskForce four = Sail(taken, Picked("Talbot FFG-4"), Picked("Ramsey FFG-2"), Picked("Ramsey FFG-2"), Picked("Brooke FFG-1"));
        Assert.True(four.Ships.Select(h => h.Name).SequenceEqual(new[] { "Schofield FFG-3", "Ramsey FFG-2", "Richard L. Page FFG-5", "Brooke FFG-1" })
                    && four.Ships.All(h => h.Variant == VariantOf(h.Name)), $"the picks honoured first, the others the next free names: {Names(four)}");
        Assert.True(taken.State.Feed.Count(m => m.Text.StartsWith("Names already in use")) == 1
                    && taken.State.Feed.Single(m => m.Text.StartsWith("Names already in use")).Text == "Names already in use: Talbot FFG-4 sails as Schofield FFG-3; Ramsey FFG-2 sails as Richard L. Page FFG-5.",
                    "one line for the picks not honoured");

        // (No pick first, then a pick; a name of another class.)
        CampaignSim order = Sim("east_asia_1985");
        TaskForce three = Sail(order, Picked(null), Picked("Brooke FFG-1"), Picked("Rentz FFG-46"));
        Assert.True(three.Ships.Select(h => h.Name).SequenceEqual(new[] { "Ramsey FFG-2", "Brooke FFG-1", "Schofield FFG-3" }),
                    $"the ship with no pick doesn't take the picked name; another class's name is no pick: {Names(three)}");
    }

    // A Pacific start for the US: its own classes fly their own flag (no Hull.Nation), and Theatre Commander has no start.
    public static void AStartNeedsCareerAndKeepsOwnFlags()
    {
        CampaignSim sim = Sim("east_asia_1985");
        CareerStartDefinition samar = Start("east_asia_1985", "pac_us_samar");
        CareerStarts.Pick pick = Ships("usn_ffg_oliver_hazard_perry", "usn_ff_knox_84", "usn_ff_knox_84");
        sim.State.Mode = CampaignMode.TheatreCommander;
        Assert.True(CareerStarts.Apply(sim, samar, "US", pick) != null, "Theatre Commander: no start");
        sim.State.Mode = CampaignMode.Career;
        string refused = CareerStarts.Apply(sim, samar, "US", pick);
        Assert.True(refused == null, refused);
        TaskForce group = sim.State.TaskForces.First(t => t.Id == Career.PlayerNode(sim.State).MoverId);
        Assert.True(group.Ships.Select(h => h.UnitIni).SequenceEqual(pick.Units) && group.Ships.All(h => h.Nation == null) && group.Nation == "US", "US classes, their own flag");
        // ((M1f) Named as the campaign names a US ASW group, not after its first ship's class.)
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(group.Name, @"^DESRON \d+$") && sim.State.TaskForces.Count(t => t.SideId == group.SideId && t.Name == group.Name) == 1,
                    $"a DESRON of its own: {group.Name}");
        // (A submarine start: the boat alone, (M1f) under a group name all the same, "SUBRON <n>".)
        CampaignSim boat = Sim("east_asia_1985");
        refused = CareerStarts.Apply(boat, Start("east_asia_1985", "pac_us_luzon_strait"), "US", Ships("usn_ssn_permit"));
        Assert.True(refused == null, refused);
        TaskForce sub = boat.State.TaskForces.First(t => t.Id == Career.PlayerNode(boat.State).MoverId);
        Assert.True(sub.Ships.Count == 1 && System.Text.RegularExpressions.Regex.IsMatch(sub.Name, @"^SUBRON \d+$")
                    && boat.State.Command.SectorOf(Career.PlayerNode(boat.State))?.SectorId == "northern_south_china_sea",
                    $"one SSN, a SUBRON, in the Luzon Strait's sector ({sub.Name})");
        // (And he starts with no points. A task force start's points are not Apply's to set: here they are still the
        // side's, and the game's start then gives it the budget's rest (GameStart.Apply; StartScreensTests.ACareerStartTellsTakeCommandOnce,
        // which also takes a submarine start through it).)
        Assert.True(boat.State.PointsOf("blue") == 0 && sim.State.PointsOf("blue") > 0,
                    $"a submarine start: no points ({boat.State.PointsOf("blue")}); a task force's untouched by Apply ({sim.State.PointsOf("blue")})");
    }

    // ((M1f: every Career start gets a group name, single-ship starts too, not "TF Oliver Hazard Perry") The start's task
    // force named in its navy's style, as the campaign's groups are (package B's templates): the template the ships hold ("Iowa Battle Group"
    // by her leader, "Escort Flotilla <n>", "Escort Division <n>", "DESRON <n>" the lowest number free on the side), none held the nation's
    // first of its kind, numbered ("TG 70.<n>", "Escort Flotilla <n>"), boats "SUBRON <n>"; a ship alone a group name too; a navy with no
    // templates "Task Group <n>"; never a ship's or class's name.)
    public static void AStartTaskForceIsNamedLikeTheCampaignsGroups()
    {
        CampaignSim sim = Sim("east_asia_1985");
        CampaignState state = sim.State;
        string Named(string nation, TaskForce group) => CareerStarts.GroupName(state, sim.Catalog, nation, group);
        string iowa = Named("US", NamedGroup(state, ("usn_bb_iowa", "Iowa BB-61"), ("usn_cg_ticonderoga", "Bunker Hill CG-52"), ("usn_dd_spruance", "Fife DD-991")));
        Assert.True(iowa == "Iowa Battle Group", $"a battleship group by its leader: {iowa}");
        string flotilla = Named("Japan", NamedGroup(state, ("jmsdf_ddh_haruna", "Hiei DDH-142"), ("jmsdf_dd_hatsuyuki", "Shirayuki DD-123"), ("jmsdf_dd_yamagumo", "Akigumo DD-120")));
        Assert.True(Matches(flotilla, @"^Escort Flotilla \d+$") && !state.TaskForces.Any(t => t.SideId == "blue" && t.Name == flotilla),
                    $"Japan's escort flotilla, a number free: {flotilla}");
        TaskForce perries = NamedGroup(state, ("usn_ffg_oliver_hazard_perry", "Oliver Hazard Perry FFG-7"), ("usn_ffg_oliver_hazard_perry", "McInerney FFG-8"));
        string desron = Named("US", perries);
        Assert.True(Matches(desron, @"^DESRON \d+$") && !desron.Contains("Perry"), $"two Perrys: a DESRON, {desron}");
        state.TaskForces.Add(new TaskForce { Id = state.NextId(), SideId = "blue", Name = desron });
        Assert.True(Named("US", perries) != desron, "the next number when that one is taken");
        string district = Named("Japan", NamedGroup(state, ("jmsdf_dd_yamagumo", "Yamagumo DD-113"), ("jmsdf_dd_yamagumo", "Makigumo DD-114")));
        Assert.True(Matches(district, @"^Escort Division \d+$"), $"two Yamagumos: Japan's escort division, {district}");
        // (None held (classes none of the nation's templates lists): the nation's first surface action template, else its first ASW one, numbered.)
        string unheldUs = Named("US", NamedGroup(state, ("jmsdf_dd_yamagumo", "Yamagumo DD-113"), ("jmsdf_dd_yamagumo", "Makigumo DD-114")));
        Assert.True(Matches(unheldUs, @"^TG 70\.\d+$"), $"the US style all the same: {unheldUs}");
        string unheldJapan = Named("Japan", NamedGroup(state, ("usn_ff_knox_84", "Knox FF-1052"), ("usn_ff_knox_84", "Roark FF-1053")));
        Assert.True(Matches(unheldJapan, @"^Escort Flotilla \d+$"), $"Japan's style all the same: {unheldJapan}");
        string boats = Named("US", NamedGroup(state, ("usn_ssn_permit", "Permit SSN-594"), ("usn_ssn_permit", "Plunger SSN-595")));
        Assert.True(Matches(boats, @"^SUBRON \d+$"), $"two boats: a SUBRON, {boats}");
        // (A ship alone a group name too, never her own.)
        string lone = Named("US", NamedGroup(state, ("usn_ffg_oliver_hazard_perry", "Oliver Hazard Perry FFG-7")));
        Assert.True(Matches(lone, @"^DESRON \d+$"), $"a Perry alone: a DESRON, {lone}");
        string loneBoat = Named("Japan", NamedGroup(state, ("jmsdf_ss_yushio", "Yushio SS-573")));
        Assert.True(Matches(loneBoat, @"^Submarine Division \d+$"), $"a Japanese boat alone: a submarine division, {loneBoat}");
        // (A nation with no templates of its own: "Task Group <n>".)
        CampaignSim gap = Sim("atlantic_1972_hold_the_gap");
        string iceland = CareerStarts.GroupName(gap.State, gap.Catalog, "Iceland", NamedGroup(gap.State, ("jmsdf_dd_yamagumo", "Odinn"), ("jmsdf_dd_yamagumo", "Aegir")));
        Assert.True(Matches(iceland, @"^Task Group \d+$"), $"no templates: {iceland}");
    }

    // ((M1f: navy-style group-name templates for Hold the Gap's NATO navies, period 1972) Each NATO navy's start task force named
    // in its own style, the Royal Navy's ordinal the lowest free ("3rd Destroyer Squadron": the 1st and 2nd are at sea), a single ship or
    // boat too; the blue templates only name: the player's side never forms groups by template (red is the AI's only), so no blue starting
    // group is re-formed or renamed (each keeps its campaign.json force's name, none takes a template id).
    public static void HoldTheGapsNatoNaviesNameTheirStarts()
    {
        CampaignSim gap = Sim("atlantic_1972_hold_the_gap");
        CampaignState state = gap.State;
        string uk = CareerStarts.Apply(gap, Start("atlantic_1972_hold_the_gap", "htg_uk_east_of_england"), "UK", Ships("rn_ddg_county_batch2", "rn_ff_leander", "rn_ff_leander"));
        Assert.True(uk == null, uk);
        string ukName = state.TaskForces.First(t => t.Id == Career.PlayerNode(state).MoverId).Name;
        Assert.True(ukName == "3rd Destroyer Squadron", $"the Royal Navy's style, the 1st and 2nd already at sea: {ukName}");
        string Named(string nation, params (string Unit, string Name)[] ships) => CareerStarts.GroupName(state, gap.Catalog, nation, NamedGroup(state, ships));
        var expected = new (string Nation, string Pattern, (string Unit, string Name)[] Ships)[]
        {
            ("US", @"^Forrestal Task Group$", new[] { ("usn_cv_forrestal_75", "Forrestal CV-59"), ("usn_ff_knox_72", "Knox FF-1052") }),
            ("US", @"^TG 20\.\d+$", new[] { ("usn_cg_belknap_72", "Belknap CG-26"), ("usn_ff_knox_72", "Knox FF-1052") }),
            ("US", @"^DESRON \d+$", new[] { ("usn_ff_knox_72", "Knox FF-1052") }),
            ("US", @"^SUBRON \d+$", new[] { ("usn_ssn_sturgeon_72", "Sturgeon SSN-637") }),
            ("UK", @"^\d+(st|nd|rd|th) Frigate Squadron$", new[] { ("rn_ff_leander", "Andromeda F57") }),
            ("UK", @"^\d+(st|nd|rd|th) Submarine Squadron$", new[] { ("rn_ss_oberon", "S09 Oberon") }),
            ("Canada", @"^\d+(st|nd|rd|th) Canadian Escort Squadron$", new[] { ("jmsdf_dd_minegumo", "Annapolis DDH-265") }),
            ("Canada", @"^\d+(st|nd|rd|th) Canadian Submarine Squadron$", new[] { ("rcn_ss_oberon", "Ojibwa S72") }),
            ("France", @"^Groupe d'action navale \d+$", new[] { ("usn_clg_oklahoma_city", "Colbert C611"), ("jmsdf_dd_takatsuki", "Suffren D602") }),
            ("France", @"^Escadrille d'escorteurs \d+$", new[] { ("jmsdf_dd_takatsuki", "Suffren D602") }),
            ("France", @"^Escadrille de sous-marins \d+$", new[] { ("fr_ss_daphne", "Daphné S641") }),
            ("Netherlands", @"^Smaldeel \d+$", new[] { ("jmsdf_dd_takatsuki", "Tromp") }),
            ("Netherlands", @"^Onderzeebootsmaldeel \d+$", new[] { ("fr_ss_daphne", "Potvis") }),
            ("Norway", @"^\d+\. Fregattskvadron$", new[] { ("knm_ffg_oslo", "Oslo F300") }),
            ("Norway", @"^\d+\. MTB-skvadron$", new[] { ("knm_ptg_snogg", "Snøgg P980") }),
            ("Norway", @"^\d+\. Ubåtskvadron$", new[] { ("knm_ss_kobben", "Kobben S318") }),
            ("Denmark", @"^\d+\. Eskadre$", new[] { ("jmsdf_dd_yamagumo", "Peder Skram F352") }),
            ("Denmark", @"^\d+\. Ubådseskadrille$", new[] { ("fgs_ss_type_205", "Narhvalen S320") }),
            ("Germany", @"^\d+\. Zerstörergeschwader$", new[] { ("fgs_ddg_lutjens", "Lütjens D185") }),
            ("Germany", @"^\d+\. Geleitgeschwader$", new[] { ("ir_ffg_alvand", "Köln F220") }),
            ("Germany", @"^\d+\. Schnellbootgeschwader$", new[] { ("ins_pt_saar", "Jaguar P6058") }),
            ("Germany", @"^\d+\. Ubootgeschwader$", new[] { ("fgs_ss_type_205", "U-1 S180") }),
            ("Italy", @"^\d+ª Divisione Navale$", new[] { ("usn_cg_leahy_68", "Vittorio Veneto C550"), ("ran_ddg_perth", "Impavido D570") }),
            ("Italy", @"^\d+ª Squadriglia Cacciatorpediniere$", new[] { ("ran_ddg_perth", "Impavido D570") }),
            ("Italy", @"^\d+° Gruppo Sommergibili$", new[] { ("fr_ss_daphne", "Toti S506") }),
            ("Greece", @"^\d+i Moira Antitorpilikon$", new[] { ("usn_dd_gearing", "Themistoklis D210") }),
            ("Turkey", @"^\d+\. Muhrip Filotillası$", new[] { ("usn_dd_gearing", "Adatepe D353") }),
            ("Turkey", @"^\d+\. Denizaltı Filotillası$", new[] { ("usn_ss_balao_guppy_ii", "Dumlupınar S339") }),
            ("Portugal", @"^\d+ª Esquadrilha de Escoltas$", new[] { ("knm_ffg_oslo", "Almirante Pereira da Silva F472") }),
        };
        foreach (var (nation, pattern, ships) in expected)
        {
            string name = Named(nation, ships);
            Assert.True(Matches(name, pattern), $"{nation} {string.Join("+", ships.Select(s => s.Unit))}: {name}, not {pattern}");
        }
        // (Every NATO start nation's catalogue first class, alone: a name of its own navy's, not "Task Group".)
        foreach (string nation in state.Definition.careerStarts.starts.Where(s => s.kind != CareerStartKind.Air).SelectMany(s => s.nations).Distinct())
            foreach (CareerStarts.StartClass c in CareerStarts.Catalogue(state.Definition, gap.Catalog, nation).GroupBy(c => c.Submarine).Select(g => g.First()))
            {
                string name = Named(nation, (c.Unit, "Test 1"));
                Assert.True(!name.StartsWith("Task Group") && name != "Test 1", $"{nation} {c.Unit}: {name}");
            }
        // (Names only: the player's side forms no groups by template; its starting groups as campaign.json writes them.)
        Assert.True(!DynamicCampaignMod.Core.AI.GroupTemplates.Templated(state, "blue") && DynamicCampaignMod.Core.AI.GroupTemplates.Templated(state, "red"), "blue never templated");
        var forceNames = new HashSet<string>(state.Definition.forces.Where(f => f.side == "blue").Select(f => f.name));
        Assert.True(state.TaskForces.Where(t => t.SideId == "blue" && t.Id != Career.PlayerNode(state).MoverId && !Lent(t)).All(t => t.TemplateId == null && (forceNames.Contains(t.Name) || t.Convoy != null)),
                    "no blue starting group re-formed or renamed");
        Assert.True(DynamicCampaignMod.Core.AI.GroupTemplates.Numbered("{nth} Frigate Squadron", 1) == "1st Frigate Squadron"
                    && DynamicCampaignMod.Core.AI.GroupTemplates.Numbered("{nth} X", 2) == "2nd X" && DynamicCampaignMod.Core.AI.GroupTemplates.Numbered("{nth} X", 3) == "3rd X"
                    && DynamicCampaignMod.Core.AI.GroupTemplates.Numbered("{nth} X", 11) == "11th X" && DynamicCampaignMod.Core.AI.GroupTemplates.Numbered("{nth} X", 22) == "22nd X"
                    && DynamicCampaignMod.Core.AI.GroupTemplates.Numbered("KPUG-{n}", 4) == "KPUG-4", "the ordinals");
    }

    private static bool Matches(string text, string pattern) => text != null && System.Text.RegularExpressions.Regex.IsMatch(text, pattern);

    // A blue task force of the given ships, named as given (not added to the state).
    private static TaskForce NamedGroup(CampaignState state, params (string Unit, string Name)[] ships)
    {
        var group = new TaskForce { Id = state.NextId(), SideId = "blue" };
        foreach (var (unit, name) in ships)
            group.Ships.Add(new Hull { Id = state.NextShipId(), UnitIni = unit, Name = name });
        return group;
    }

    // (What was composed is what the field has) An air start taken: the field the player's post, holding exactly the
    // squadrons composed (4 aircraft each, the nation's flag); the field's own squadrons moved to the side's nearest other airfield with their
    // stores: the targets and the weapons and fuel in stock (not left behind); at an empty field (Sinop) only the new ones.
    public static void AnAirStartTakesTheField()
    {
        CampaignSim sim = Sim("east_asia_1985");
        CampaignState state = sim.State;
        CareerStartDefinition tsuiki = Start("east_asia_1985", "pac_tsuiki");
        List<Squadron> there = state.Squadrons.Where(s => s.BaseId == "tsuiki").ToList();
        Assert.True(there.Count == 2, "Tsuiki's two JASDF squadrons");
        BaseStock stock = state.StockOf("tsuiki");
        var f1Stores = new BaseStock();
        Logistics.AddAircraftStores(f1Stores, sim.Catalog, sim.Catalog.Aircraft("jasdf_f-1"), 4);
        string weapon = f1Stores.Ammo.Keys.FirstOrDefault(k => stock.AmmoOf(k) > 0);
        var weaponBefore = state.Definition.bases.ToDictionary(b => b.id, b => weapon == null ? 0 : state.StockOf(b.id).AmmoOf(weapon));
        var fuelBefore = state.Definition.bases.ToDictionary(b => b.id, b => state.StockOf(b.id).JetFuelT);
        string refused = CareerStarts.Apply(sim, tsuiki, "US", new CareerStarts.Pick { Squadrons = { "usn_f-4j", "usn_f-4j" } });
        Assert.True(refused == null, refused);
        CommandNode post = Career.PlayerNode(state);
        Assert.True(post?.Level == CommandLevel.Base && post.BaseId == "tsuiki", "his post: Tsuiki");
        List<Squadron> now = state.Squadrons.Where(s => s.BaseId == "tsuiki").ToList();
        // ((Rework Q2.2, the squadron rule) The type picked twice: one squadron of both picks' aircraft.)
        Assert.True(now.Count == 1 && now.All(s => s.Nation == "US" && s.Airframes.Count == 2 * CareerStarts.SquadronSize && s.Airframes.All(a => a.UnitIni == "usn_f-4j")),
                    $"exactly one US F-4J squadron of both picks: {string.Join(", ", now.Select(s => s.Name))}");
        Assert.True(there.All(s => s.BaseId != "tsuiki" && state.Base(s.BaseId).kind == BaseKind.AirBase && state.OwnerOf(s.BaseId) == "blue"),
                    $"the JASDF's moved: {string.Join(", ", there.Select(s => s.BaseId))}");
        Assert.True(now.All(s => Career.CommandsSquadron(state, s)) && there.All(s => !Career.CommandsSquadron(state, s)), "his squadrons, not the ones moved");
        string to = there[0].BaseId;
        Assert.True(state.StockOf(to).JetFuelT > fuelBefore[to], $"fuel went with them to {to}");
        Assert.True(weapon != null && state.StockOf(to).AmmoOf(weapon) > weaponBefore[to], $"their {weapon} went with them to {to}");
        Assert.True(state.CareerStartId == "pac_tsuiki" && state.CareerNation == "US", "kept");

        CampaignSim gap = Sim("atlantic_1972_hold_the_gap");
        CareerStartDefinition sinop = Start("atlantic_1972_hold_the_gap", "htg_tr_sinop");
        Assert.True(gap.State.Squadrons.All(s => s.BaseId != "sinop_field"), "Sinop's field empty");
        int count = gap.State.Squadrons.Count;
        refused = CareerStarts.Apply(gap, sinop, "Turkey", new CareerStarts.Pick { Squadrons = { "usaf_f-5a" } });
        Assert.True(refused == null, refused);
        Squadron raised = gap.State.Squadrons.Single(s => s.BaseId == "sinop_field");
        Assert.True(gap.State.Squadrons.Count == count + 1 && raised.Airframes.Count == CareerStarts.SquadronSize && raised.Airframes.All(a => a.UnitIni == "usaf_f-5a"),
                    "four F-5As raised");
        Assert.True(Flags.OfSquadron(gap.State, raised) == "Turkey" && Career.PlayerNode(gap.State)?.BaseId == "sinop_field", "Turkish, his field");
    }

    // The weapons and fuel a moved squadron leaves with: its whole stores, as far as the old field's stock holds them.
    public static void MovedSquadronsTakeTheirStores()
    {
        CampaignSim sim = Sim("east_asia_1985");
        CampaignState state = sim.State;
        AircraftSpec f1 = sim.Catalog.Aircraft("jasdf_f-1");
        var stores = new BaseStock();
        Logistics.AddAircraftStores(stores, sim.Catalog, f1, 4);
        BaseStock from = state.StockOf("tsuiki"), into = state.StockOf("misawa");
        foreach (var a in stores.Ammo)
            from.Add(a.Key, a.Value - from.AmmoOf(a.Key) + 1);
        from.JetFuelT = stores.JetFuelT + 1;
        var before = stores.Ammo.ToDictionary(a => a.Key, a => into.AmmoOf(a.Key));
        double fuel = into.JetFuelT;
        Logistics.MoveStores(state, sim.Catalog, f1, 4, "tsuiki", "misawa");
        Assert.True(stores.Ammo.All(a => from.AmmoOf(a.Key) == 1 && into.AmmoOf(a.Key) == before[a.Key] + a.Value), "every weapon's whole stores, one left");
        Assert.True(Math.Abs(from.JetFuelT - 1) < 1e-6 && Math.Abs(into.JetFuelT - fuel - stores.JetFuelT) < 1e-6, "the fuel");
        // (Short: what there is.)
        from.JetFuelT = 2;
        Logistics.MoveStores(state, sim.Catalog, f1, 4, "tsuiki", "misawa");
        Assert.True(from.JetFuelT == 0, "only what the stock holds");
    }
}
