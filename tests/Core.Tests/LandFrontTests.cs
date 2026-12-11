using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;

// (Rework H1; H1b-2: the land war on the whole map's baked cells) The land
// war's start in the three playable campaigns: campaign.json's "landWar" and its regions, the owners at the start (the countries' sides,
// H1's start lines and pockets, the pockets round the bases taken at the start), the fronts in contact, the order of battle on its own
// side's cells, the garrisons, the save (owners only where changed, unknown ids put right; new campaigns only), the time it takes, the
// refusals. (FrontTests is the AI's naval fronts.)
internal static class LandFrontTests
{
    private static readonly string[] Playable = { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" };

    private static readonly Dictionary<string, string[]> Expected = new Dictionary<string, string[]>
    {
        ["east_asia_1985"] = new[] { "korea", "hokkaido", "kyushu", "okinawa" },
        ["pacific_1985_red_tide"] = new[] { "korea", "hokkaido", "kyushu", "taiwan", "okinawa" },
        ["atlantic_1972_hold_the_gap"] = new[] { "north_norway", "central_front" },
    };

    private static readonly Dictionary<string, CampaignDefinition> Loaded = new Dictionary<string, CampaignDefinition>();

    internal static CampaignDefinition Definition(string folder)
    {
        if (!Loaded.TryGetValue(folder, out CampaignDefinition definition))
            Loaded[folder] = definition = CampaignDefinition.Load(TestPaths.Campaign(folder));
        return definition;
    }

    // A new campaign's state under the new rules (where the land war is made), with no units' catalogue needed beyond the fixed one.
    internal static CampaignState NewState(string folder) =>
        StateFactory.Create(Definition(folder), new FixedCatalog(), new StartOptions { NewRules = true });

    internal static LandFronts LandOf(CampaignState state, Func<string, BaseDefinition, double> portSupply = null)
    {
        var land = new LandFronts(state, LandMap.For(state.Definition));
        land.PortSupply = portSupply ?? ((side, port) => 1);
        return land;
    }

    private static LandCell At(LandFronts land, double lat, double lon) => land.Map.CellAt(lat, lon) ?? land.Map.NearestCell(lat, lon, 15);

    // Every campaign's land war loads (validated at load) with its regions in H1's order (Okinawa added in the Pacific: the pocket there
    // named), the start fronts marked, the regions' cities and orders of battle; Hold the Gap's land supply by country (West
    // Germany, France, the Benelux 0.5, Norway 0.3, red 1).
    public static void EveryRegionLoads()
    {
        foreach (string folder in Playable)
        {
            CampaignDefinition definition = Definition(folder);
            Assert.True(definition.Regions.Select(f => f.id).SequenceEqual(Expected[folder]), $"{folder}: {string.Join(", ", definition.Regions.Select(f => f.id))}");
            foreach (LandRegionDefinition region in definition.Regions.Where(r => r.id != "okinawa"))
                Assert.True(region.cities.Count > 0 && region.divisions.Count > 0, $"{folder} {region.id}: its cities and divisions");
            Assert.True(definition.Regions.Where(r => r.startFront).Select(r => r.id).SequenceEqual(folder.StartsWith("atlantic") ? new[] { "central_front" } : new[] { "korea" }),
                        $"{folder}: the start fronts");
        }
        LandWarDefinition gap = Definition("atlantic_1972_hold_the_gap").landWar;
        Assert.True(gap.LandSupplyOf("West Germany", "blue") == 0.5 && gap.LandSupplyOf("France", "blue") == 0.5 && gap.LandSupplyOf("Norway", "blue") == 0.3
                    && gap.LandSupplyOf("Poland", "red") == 1 && gap.LandSupplyOf("Italy", "blue") == 0.3 && gap.LandSupplyOf("Portugal", "blue") == 0
                    && gap.Country("United Kingdom").islandSupply == 0.3, "Hold the Gap's land supply");
        // (Pacific 1985's South Korea 30 % of its own and Taiwan's island 30 %, as Japan's; Red Tide's South
        // Korea still lives on its lanes.)
        CampaignDefinition east = Definition("east_asia_1985");
        Assert.True(east.landWar.LandSupplyOf("South Korea", "blue") == 0.3 && east.landWar.Country("Taiwan").islandSupply == 0.3 && east.landWar.Country("Japan").islandSupply == 0.3,
                    "Pacific 1985's South Korea, Taiwan and Japan: 30 % of their own");
        Assert.True(Definition("pacific_1985_red_tide").landWar.LandSupplyOf("South Korea", "blue") == 0, "Red Tide's South Korea lives on its lanes");
    }

    // (Campaign editor) A cell painted in "startCells" starts with that side over a region's line and a base's pocket, only that cell changes,
    // an id the bake doesn't have is ignored, and painting leaves the bake valid (LandMap.CampaignInputsHash doesn't read it).
    public static void PaintedStartCellsWinOverEveryOtherRule()
    {
        const string folder = "atlantic_1972_hold_the_gap";
        CampaignDefinition plain = Definition(folder), painted = CampaignDefinition.Load(TestPaths.Campaign(folder));
        LandFronts before = LandOf(StateFactory.Create(plain, new FixedCatalog(), new StartOptions { NewRules = true }));
        LandCell bonn = At(before, 50.73, 7.1), istanbul = At(before, 41.01, 28.98);
        Assert.True(before.StartOwnerOf(bonn) == "blue" && before.StartOwnerOf(istanbul) == "red", "the start before painting");
        // (Over the campaign's own painted front, which is the start before this test's painting: its cells kept, three added.)
        painted.landWar.startCells = new Dictionary<string, string>(plain.landWar.startCells) { [bonn.Id] = "red", [istanbul.Id] = "blue", ["9999,9999"] = "red" };
        Assert.True(LandMap.CampaignInputsHash(plain) == LandMap.CampaignInputsHash(painted), "painting needs no new bake");
        LandFronts after = LandOf(StateFactory.Create(painted, new FixedCatalog(), new StartOptions { NewRules = true }));
        foreach (LandCell cell in after.Map.Cells)
        {
            string expected = cell.Id == bonn.Id ? "red" : cell.Id == istanbul.Id ? "blue" : before.StartOwnerOf(before.Map.Cells[cell.Index]);
            Assert.True(after.StartOwnerOf(cell) == expected, $"cell {cell.Id}: {after.StartOwnerOf(cell)}, expected {expected}");
        }
    }

    // Hold the Gap's Egypt and Syria have land supply of their own ("supplyFrom" at Cairo and Damascus, on their
    // own ground; Cairo's rail node a source, so Egypt's rail doesn't cap it at Alexandria's lane): with every port worth nothing their
    // ground is still fed, red's 1.
    public static void EgyptAndSyriaHaveLandSupply()
    {
        LandFronts land = LandOf(NewState("atlantic_1972_hold_the_gap"), (side, port) => 0);
        foreach (var (country, lat, lon) in new[] { ("Egypt", 30.04, 31.24), ("Syria", 33.51, 36.29) })
        {
            LandCell from = land.Map.NearestCell(lat, lon, 15);
            Assert.True(from != null && from.Country == country && land.SourceValue[from.Index] == 1 && land.OwnerOf(from) == "red",
                        $"{country}: a source on its own ground ({from?.Country}, {(from == null ? -1 : land.SourceValue[from.Index])})");
            Assert.True(land.SupplyAt(from, "red") == 1, $"{country}: fed by land ({land.SupplyAt(from, "red"):0.00})");
        }
        Assert.True(Definition("atlantic_1972_hold_the_gap").landWar.rail.nodes.Single(n => n.id == "cairo").source, "Cairo's rail node a source");
    }

    // (The land starts from H1's start lines and pockets plus a pocket round each base conquered at the start) The owners
    // at the start: the countries' sides; the lines (Korea's DMZ, the Ems-Weser line: Hamburg red, Bonn blue); the pockets (Chinhae in
    // Pacific 1985); a pocket of pocketKm round each base taken at the start (Okinawa, Kaohsiung and Taichung, Subic and Clark; Bergen,
    // Trondheim, Aalborg, Copenhagen, Istanbul), not beyond it (Taipei, Manila, Oslo, Ankara blue); the numbers printed.
    public static void TheStartOwnersFollowTheLinesAndThePockets()
    {
        void Is(LandFronts land, string what, double lat, double lon, string side) =>
            Assert.True(land.OwnerOf(At(land, lat, lon)) == side, $"{what} {side}'s ({land.OwnerOf(At(land, lat, lon))})");
        LandFronts east = LandOf(NewState("east_asia_1985"));
        Is(east, "Seoul", 37.57, 126.98, "blue");
        Is(east, "Pyongyang", 39.02, 125.75, "red");
        Is(east, "Chinhae", 35.14, 128.66, "red");
        // ((The new start) Korea painted: blue holds its middle, red the north and the south coast round Busan and Gwangju.)
        Is(east, "Busan", 35.10, 129.04, "red");
        Is(east, "Gwangju", 35.16, 126.85, "red");
        Is(east, "Daejeon", 36.35, 127.38, "blue");
        Is(east, "Daegu", 35.87, 128.60, "blue");
        Is(east, "Kadena", 26.36, 127.77, "red");
        Is(east, "Kaohsiung", 22.63, 120.30, "red");
        Is(east, "Taichung", 24.26, 120.62, "red");
        Is(east, "Taipei", 25.03, 121.56, "red");
        Is(east, "Subic Bay", 14.80, 120.27, "red");
        Is(east, "Manila", 14.60, 120.98, "red");
        Is(east, "Tokyo", 35.68, 139.69, "blue");
        Is(east, "Fukuoka", 33.59, 130.40, "blue");
        LandFronts tide = LandOf(NewState("pacific_1985_red_tide"));
        Is(tide, "Chinhae (Red Tide)", 35.14, 128.66, "blue");
        Is(tide, "Kadena (Red Tide)", 26.36, 127.77, "blue");
        Is(tide, "Taipei (Red Tide)", 25.03, 121.56, "blue");
        Is(tide, "Fuzhou (Red Tide)", 26.07, 119.30, "red");
        // (H1b-2: Pacific 1985's Malaysia, Singapore and Indonesia fallen to red before the start; Red Tide's blue.)
        Is(east, "Singapore", 1.29, 103.85, "red");
        Is(east, "Jakarta", -6.2, 106.85, "red");
        Is(east, "Kuching", 1.55, 110.35, "red");
        Is(tide, "Jakarta (Red Tide)", -6.2, 106.85, "blue");
        // (H1b-2, Hold the Gap: red holds Norway but the Oslo fjord; its line on the Rhine in the north, the Ruhr cut, Hamburg, Hanover
        // and Schleswig-Holstein red; Thrace, Istanbul on both shores and Macedonia red.)
        LandFronts gap = LandOf(NewState("atlantic_1972_hold_the_gap"));
        Is(gap, "Hamburg", 53.55, 10.0, "red");
        Is(gap, "Hanover", 52.37, 9.73, "red");
        Is(gap, "Kiel", 54.32, 10.13, "red");
        Is(gap, "Münster", 51.96, 7.63, "red");
        Is(gap, "Dortmund's north", 51.6, 7.45, "red");
        Is(gap, "Cologne", 50.94, 6.96, "blue");
        Is(gap, "Bonn", 50.73, 7.10, "blue");
        Is(gap, "Frankfurt", 50.11, 8.68, "blue");
        Is(gap, "Leipzig", 51.34, 12.37, "red");
        Is(gap, "Bergen", 60.34, 5.30, "red");
        Is(gap, "Stavanger", 58.97, 5.73, "red");
        Is(gap, "Trondheim", 63.43, 10.40, "red");
        Is(gap, "Narvik", 68.44, 17.43, "red");
        Is(gap, "Oslo", 59.91, 10.75, "blue");
        Is(gap, "Horten", 59.42, 10.48, "blue");
        Is(gap, "Aalborg", 57.05, 9.92, "red");
        Is(gap, "Copenhagen", 55.68, 12.57, "red");
        Is(gap, "Istanbul", 41.01, 28.98, "red");
        Is(gap, "Üsküdar", 41.02, 29.05, "red");
        Is(gap, "Edirne", 41.68, 26.56, "red");
        Is(gap, "Thessaloniki", 40.64, 22.94, "red");
        Is(gap, "Athens", 37.98, 23.73, "blue");
        Is(gap, "Izmir", 38.42, 27.14, "blue");
        Is(gap, "Ankara", 39.93, 32.85, "blue");
        Is(gap, "Bursa", 40.19, 29.06, "blue");
        Is(gap, "Paris", 48.86, 2.35, "blue");
        // ((The new start) A red bulge into the Netherlands and Belgium: some of their cells red's, their capitals and
        // Antwerp blue's.)
        Is(gap, "Amsterdam", 52.37, 4.90, "blue");
        Is(gap, "The Hague", 52.08, 4.30, "blue");
        Is(gap, "Brussels", 50.85, 4.35, "blue");
        Is(gap, "Antwerp", 51.22, 4.40, "blue");
        Assert.True(gap.Map.Cells.Any(c => c.Country == "Netherlands" && gap.OwnerOf(c) == "red") && gap.Map.Cells.Any(c => c.Country == "Belgium" && gap.OwnerOf(c) == "red"),
                    "the red bulge into the Netherlands and Belgium");
        Is(gap, "Moscow", 55.76, 37.62, "red");
        foreach (string folder in Playable)
        {
            LandFronts land = LandOf(NewState(folder));
            var changed = land.Map.Cells.Where(c => land.OwnerOf(c) != c.StartSide).GroupBy(c => (land.FrontOf(c), land.OwnerOf(c))).Select(g => $"{g.Key.Item1} {g.Key.Item2} {g.Count()}");
            Console.WriteLine($"    {folder}: {land.Summary()}");
            Console.WriteLine($"      not their country's side at the start: {string.Join(", ", changed)}");
            // (Every base on a cell starts on its own side's ground.)
            var wrong = land.Map.Cells.SelectMany(c => c.BaseIds.Select(id => (Cell: c, Base: Definition(folder).Base(id)))).Where(x => land.OwnerOf(x.Cell) != x.Base.side)
                .Select(x => $"{x.Base.id} ({x.Base.side}) on {land.OwnerOf(x.Cell)}'s {x.Cell.Country}").ToList();
            Console.WriteLine($"      bases on the other side's ground: {(wrong.Count == 0 ? "none" : string.Join(", ", wrong))}");
            Assert.True(wrong.Count == 0, $"{folder}: every base on its own side's ground");
        }
    }

    // (A front is wherever enemy cells touch) The fronts in contact at the start: Korea in both Pacific campaigns; in Pacific 1985
    // the pockets (Okinawa, Taiwan, the Philippines); in Hold the Gap North Norway, the Central Front, Norway's and Denmark's pockets,
    // Turkey; the regions that are fought over open (both sides hold cells), Kyushu and Hokkaido quiet.
    public static void TheFrontsAreWhereTheSidesTouch()
    {
        foreach (string folder in Playable)
        {
            var (sim, _) = LandOutcomeTests.Fresh(folder);
            var contact = sim.Fronts.Map.Cells.Where(c => sim.Fronts.Contact[c.Index]).Select(c => sim.Fronts.FrontOf(c)).Distinct().ToList();
            var open = sim.State.Fronts.Fronts.Where(f => f.Open).Select(f => f.Id).ToList();
            Console.WriteLine($"    {folder}: contact {string.Join(", ", contact)}; open {string.Join(", ", open)}");
            // (Okinawa's pocket is all of its island: no contact there.)
            string[] must = folder == "east_asia_1985" ? new[] { "korea" }
                : folder == "pacific_1985_red_tide" ? new[] { "korea" } : new[] { "central_front", "Norway", "Turkey", "Greece", "Netherlands", "Belgium" };
            foreach (string id in must)
                Assert.True(contact.Contains(id) && open.Contains(id), $"{folder}: {id} in contact and open");
            // ((The new start) Denmark all red's: no Danish front in contact; the red bulge makes the Netherlands and Belgium
            // fronts.)
            if (folder.StartsWith("atlantic"))
                Assert.True(!contact.Contains("Denmark"), $"{folder}: Denmark in no contact");
            Assert.True(!open.Contains("kyushu") && !open.Contains("hokkaido"), $"{folder}: Kyushu and Hokkaido quiet");
            // ((Those fronts come alive) Hold the Gap's Greece, Turkey and Denmark fought over from the start, both
            // sides' divisions in their theatres.)
            sim.Fronts.Battle.Prepare();
            var fought = sim.Fronts.Battle.Theatres.Where(t => t.Divisions.Select(d => d.SideId).Distinct().Count() == 2).Select(t => t.Key.Id).ToList();
            Console.WriteLine($"      fought over: {string.Join(", ", fought)}");
            if (folder.StartsWith("atlantic"))
                foreach (string id in new[] { "central_front", "Greece", "Turkey" })
                    Assert.True(fought.Contains(id), $"{folder}: {id} fought over");
        }
    }

    // (A country with several separate stretches gets them named apart, stable while a stretch exists) Hold the
    // Gap's Turkey and Denmark, Pacific 1985's Taiwan: their stretches named apart (two far apart in latitude "(north)"/"(south)", else by
    // the nearest key city), the names the same after three days of fighting while the stretches last, and a notice's front name the
    // stretch's.
    public static void ACountrysStretchesAreNamedApart()
    {
        // ((The new start) Denmark all red's: no Danish stretch left to name; Turkey's still named apart.)
        foreach (var (folder, fronts) in new[] { ("atlantic_1972_hold_the_gap", new[] { "Turkey" }) })
        {
            CampaignState state = NewState(folder);
            LandFronts land = LandOf(state);
            land.Battle.Prepare();
            Assert.True(land.StretchNames("Denmark").Count == 0, $"{folder}: no Danish stretch ({string.Join(", ", land.StretchNames("Denmark"))})");
            var before = fronts.ToDictionary(f => f, f => land.StretchNames(f));
            foreach (string f in fronts)
            {
                Console.WriteLine($"    {folder} {f}: {string.Join(", ", before[f])}");
                Assert.True(before[f].Count >= 2 && before[f].Distinct().Count() == before[f].Count && before[f].All(n => n.StartsWith(f + " (")), $"{folder} {f}: named apart");
            }
            // ((The new start) Followed hour by hour: Turkey's Istanbul stretch ends on the second day (no contact left within
            // StretchKeepKm of it), so a name may go only with its stretch: none of the front's contact cells left near its last anchor.)
            var anchors = fronts.ToDictionary(f => f, f => state.Fronts.Front(f).Stretches.ToDictionary(s => s.Name, s => s.Anchor));
            var ended = new List<string>();
            for (int h = 0; h < 72; h++)
            {
                LandCombatTests.Run(state, land, 1);
                foreach (string f in fronts)
                {
                    var now = (state.Fronts.Front(f)?.Stretches ?? new List<FrontStretch>()).ToDictionary(s => s.Name, s => s.Anchor);
                    if (now.Count > 0)
                        foreach (var gone in anchors[f].Where(a => before[f].Contains(a.Key) && !now.ContainsKey(a.Key)))
                        {
                            LandCell at = land.Map.Cell(gone.Value);
                            var near = land.Map.Cells.Where(c => land.Contact[c.Index] && land.FrontOf(c) == f && GeoPoint.DistanceNm(c.Centre, at.Centre) * 1.852 <= LandFronts.StretchKeepKm).ToList();
                            Assert.True(near.Count == 0, $"{folder} {f}: {gone.Key} lost at hour {h + 1} with {near.Count} contact cells still within {LandFronts.StretchKeepKm} km");
                            ended.Add($"{gone.Key} at hour {h + 1}");
                            before[f].Remove(gone.Key);
                        }
                    anchors[f] = now;
                }
            }
            foreach (string f in fronts)
            {
                List<string> after = land.StretchNames(f);
                Console.WriteLine($"      after three days: {string.Join(", ", after)}; ended: {string.Join(", ", ended)}");
                // ((Rework I0) The mobile fronts split a stretch in three days (Turkey's by Istanbul and Sinop): the old stretches keep their
                // names, a piece split off gets a new one of its own, distinct, as any new stretch.)
                Assert.True(after.Count == 0 || before[f].All(n => after.Contains(n)) && after.Distinct().Count() == after.Count && after.All(n => n.StartsWith(f + " (")),
                            $"{folder} {f}: the names kept ({string.Join(", ", after)})");
            }
        }
        // (Norway: one stretch round the Oslo fjord, its name the country's; a blue rising at Trondheim makes two, far apart: north and south.)
        LandFronts norway = LandOf(NewState("atlantic_1972_hold_the_gap"));
        norway.Battle.Prepare();
        LandCell oslo = norway.Map.Cells.First(c => c.Cities.Contains("Oslo"));
        Assert.True(norway.StretchNames("Norway").Count == 0 && norway.FrontName("Norway", oslo) == "Norway", "one stretch: Norway");
        LandCell narvik = norway.Map.Cells.First(c => c.Cities.Contains("Trondheim"));
        norway.HandOver(narvik, "blue");
        foreach (LandCell n in narvik.Neighbours)
            norway.SetOwner(n, "blue");
        norway.Battle.Prepare();
        LandCell narvikLine = narvik.Neighbours.SelectMany(n => n.Neighbours).First(c => norway.OwnerOf(c) == "red" && norway.FrontOf(c) == "Norway");
        Console.WriteLine($"    Norway with Trondheim blue: {string.Join(", ", norway.StretchNames("Norway"))}");
        Assert.True(norway.StretchNames("Norway").OrderBy(n => n).SequenceEqual(new[] { "Norway (north)", "Norway (south)" }), string.Join(", ", norway.StretchNames("Norway")));
        Assert.True(norway.FrontName("Norway", narvikLine) == "Norway (north)" && norway.FrontName("Norway", oslo) == "Norway (south)" && norway.FrontName("central_front", null) == "Central Front",
                    "a place's front name");
    }

    // The order of battle: every division of every region on a cell its side holds (moved there as the land war opened if its place was
    // the other's or the sea, warned), the same names and strengths as H1's; ids "land/n", the next one never reused.
    public static void TheOrderOfBattleStandsOnItsOwnSide()
    {
        foreach (string folder in Playable)
        {
            CampaignState state = NewState(folder);
            LandFronts land = LandOf(state);
            List<DivisionDefinition> oob = Definition(folder).OrderOfBattle().ToList();
            Assert.True(state.Fronts.Divisions.Select(d => d.Name).SequenceEqual(oob.Select(d => d.name))
                        && state.Fronts.Divisions.Zip(oob, (d, o) => d.Strength == o.strength && d.SideId == o.side).All(x => x), $"{folder}: H1's order of battle");
            foreach (DivisionState d in state.Fronts.Divisions)
                Assert.True(land.Map.Cell(d.CellId) is LandCell c && land.OwnerOf(c) == d.SideId, $"{folder}: {d} on its own side's cell");
            Console.WriteLine($"    {folder}: {state.Fronts.Divisions.Count} divisions; moved as it opened: {land.Warnings.Count}" + (land.Warnings.Count > 0 ? $" ({string.Join("; ", land.Warnings)})" : ""));
            Assert.True(land.Warnings.Count == 0, $"{folder}: every division of the order of battle placed on its side's ground");
            int next = state.Fronts.NextDivision;
            Assert.True(next == oob.Count + 1 && state.Fronts.NewDivisionId() == $"land/{next}" && state.Fronts.NextDivision == next + 1, $"{folder}: the next division's id");
        }
    }

    // (Divisions and garrisons) Garrisons away from where the war starts: a Japanese cell on Honshu and in Kyushu has one, at full; a
    // Korean or Central Front cell none; the occupier of a start pocket has its own; a cell taken has none for its taker, and its home side's
    // comes back worn out.
    public static void GarrisonsHoldTheRestOfEachCountry()
    {
        CampaignState state = NewState("east_asia_1985");
        LandFronts land = LandOf(state);
        LandCell nagoya = At(land, 35.18, 136.91), kumamoto = At(land, 32.80, 130.71), seoul = At(land, 37.57, 126.98), kadena = At(land, 26.36, 127.77);
        Assert.True(land.Battle.GarrisonLeft(nagoya) == LandBattle.GarrisonOrg && land.Battle.GarrisonLeft(kumamoto) == LandBattle.GarrisonOrg, "Nagoya and Kumamoto garrisoned");
        Assert.True(land.Battle.GarrisonLeft(seoul) == 0, "none where the war starts (Korea)");
        Assert.True(land.Battle.GarrisonLeft(kadena) > 0, "the pocket's occupier holds its ground");
        land.SetOwner(nagoya, "red");
        Assert.True(land.Battle.GarrisonLeft(nagoya) == 0 && state.Fronts.Garrisons[nagoya.Id] == 0, "taken: none, worn out for its home side");
        land.SetOwner(nagoya, "blue");
        Assert.True(land.Battle.GarrisonLeft(nagoya) == 0, "back: it comes back slowly");
        LandFronts gap = LandOf(NewState("atlantic_1972_hold_the_gap"));
        Assert.True(gap.Battle.GarrisonLeft(At(gap, 50.73, 7.10)) == 0 && gap.Battle.GarrisonLeft(At(gap, 48.86, 2.35)) > 0, "Bonn none (Central Front), Paris one");
    }

    // The save: owners only where they differ from the start (by cell id), the divisions, the garrisons worn, the same to the byte; a save
    // with an id that is no cell now (a re-bake) loses it, logged, and a division on one is moved to its side's nearest cell; an older
    // save (no land war) loads with none and runs (new campaigns only).
    public static void TheSaveKeepsWhatChangedAndPutsUnknownIdsRight()
    {
        CampaignDefinition definition = Definition("pacific_1985_red_tide");
        CampaignState state = NewState("pacific_1985_red_tide");
        LandFronts land = LandOf(state);
        Assert.True(state.Fronts.Started && state.Fronts.Owners.Count == 0 && state.Fronts.Garrisons.Count == 0, "a new campaign saves no owner nor garrison");
        LandCell seoul = At(land, 37.57, 126.98), nagoya = At(land, 35.18, 136.91);
        land.SetOwner(seoul, "red");
        land.Battle.SetGarrison(nagoya.Index, 12.5);
        state.Fronts.Divisions[0].Strength = 42.5;
        state.Fronts.Divisions[0].Organisation = 7;
        Assert.True(state.Fronts.Owners.Count == 1 && state.Fronts.Owners[seoul.Id] == "red", "Seoul's owner only");
        var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "land" };
        string json = CampaignSave.Write(state, header);
        CampaignState loaded = CampaignSave.Read(json, definition, out _, out string refused);
        Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json, $"round trip ({refused})");
        LandFronts again = LandOf(loaded);
        Assert.True(again.OwnerOf(At(again, 37.57, 126.98)) == "red" && again.Battle.GarrisonLeft(At(again, 35.18, 136.91)) == 12.5
                    && loaded.Fronts.Divisions[0].Strength == 42.5 && loaded.Fronts.Divisions.Select(d => d.CellId).SequenceEqual(state.Fronts.Divisions.Select(d => d.CellId)),
                    "Seoul red, Nagoya's garrison worn, the divisions where they were");
        Assert.True(again.Warnings.Count == 0, string.Join("; ", again.Warnings));

        // (Ids that are no cell now: an owner dropped, a garrison dropped, a division on one moved to its side's nearest cell.)
        loaded.Fronts.Owners["999,999"] = "red";
        loaded.Fronts.Garrisons["998,998.1"] = 3;
        DivisionState rok = loaded.Fronts.Divisions.First(d => d.SideId == "blue");
        LandCell busan = At(again, 35.10, 129.04);
        // (Busan's hex with a seventh island part: no cell, its place Busan's.)
        rok.CellId = LandGrid.IdOf(busan.Q, busan.R, 7);
        Assert.True(again.Map.Cell(rok.CellId) == null, "no such cell");
        DivisionState kpa = loaded.Fronts.Divisions.First(d => d.SideId == "red");
        kpa.CellId = busan.Id;
        var tidied = LandOf(loaded);
        Assert.True(!loaded.Fronts.Owners.ContainsKey("999,999") && !loaded.Fronts.Garrisons.ContainsKey("998,998.1"), "unknown ids dropped");
        Assert.True(tidied.Map.Cell(rok.CellId) is LandCell r && tidied.OwnerOf(r) == "blue" && GeoPoint.DistanceNm(r.Centre, busan.Centre) < 60,
                    $"the division on no cell snapped near Busan: {rok.CellId}");
        Assert.True(tidied.Map.Cell(kpa.CellId) is LandCell k && tidied.OwnerOf(k) == "red", $"the red division on blue's Busan moved to red's ground: {kpa.CellId}");
        Assert.True(tidied.Warnings.Count == 4, string.Join("; ", tidied.Warnings));

        // (An older save: its JSON without the field.)
        JObject root = JObject.Parse(json);
        ((JObject)root["State"]).Remove("Fronts");
        CampaignState old = CampaignSave.Read(root.ToString(Newtonsoft.Json.Formatting.None), definition, out _, out refused);
        Assert.True(old != null && !old.Fronts.Started && old.Fronts.Divisions.Count == 0, $"an older save: no land war ({refused})");
        var (sim, _) = LandOutcomeTests.Load(old, "pacific_1985_red_tide", fixedCatalog: true);
        Assert.True(!sim.Fronts.On && sim.Fronts.Summary() == "", "and none made for it");
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddHours(2));
        Assert.True(!sim.State.Fronts.Started && sim.State.Fronts.Divisions.Count == 0, "nor made as it runs");
    }

    // No land war under the classic rules, nor for a campaign without a land map (Red Storm Rising).
    public static void NoLandWarWithoutTheNewRulesOrALandMap()
    {
        CampaignState classic = StateFactory.Create(Definition("east_asia_1985"), new FixedCatalog(), new StartOptions { NewRules = false });
        Assert.True(!classic.Fronts.Started && !LandOf(classic).On, "classic rules: none");
        CampaignDefinition without = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        without.landWar = null;
        CampaignState none = StateFactory.Create(without, new FixedCatalog(), new StartOptions { NewRules = true });
        Assert.True(!none.Fronts.Started, "a campaign without a land war: none");
    }

    // Opening the land war (owners, contact, pieces, supply groups, the first theatres and their depth) takes well under a second a campaign
    // (the land map already loaded); timed warm, the times printed.
    public static void TheLandWarOpensQuickly()
    {
        foreach (bool timed in new[] { false, true })
            foreach (string folder in Playable)
            {
                CampaignState state = NewState(folder);
                LandMap.For(state.Definition);
                var timer = Stopwatch.StartNew();
                LandFronts land = LandOf(state);
                long ms = timer.ElapsedMilliseconds;
                if (!timed)
                    continue;
                Console.WriteLine($"    {folder}: opened in {ms} ms ({land.BuildMs} ms inside)");
                Assert.True(ms < 1000, $"{folder}: {ms} ms");
            }
    }

    // Land war data that is wrong is refused at load, saying why.
    public static void BadLandWarDataIsRefused()
    {
        string text = TestPaths.CampaignForACopy("east_asia_1985");
        string folder = Path.Combine(Path.GetTempPath(), "dcm_land_front");
        Directory.CreateDirectory(folder);
        void Refused(string from, string to, string says)
        {
            Assert.True(text.Contains(from), $"the campaign has {from}");
            string bad = Path.Combine(folder, "campaign.json");
            File.WriteAllText(bad, text.Replace(from, to));
            try
            {
                CampaignDefinition.Load(bad);
                Assert.True(false, $"{says}: loaded");
            }
            catch (InvalidDataException e)
            {
                Assert.True(e.Message.Contains(says), $"{says}: {e.Message}");
            }
        }
        Refused("\"name\": \"Korea\", \"startFront\": true, \"tempo\": 30", "\"name\": \"Korea\", \"startFront\": true, \"tempo\": 0", "\"tempo\"");
        Refused("\"tempo\": 30, \"attacker\": \"red\",", "\"tempo\": 30, \"attacker\": \"green\",", "an unknown side");
        // ((Rework I1b) The KPA and JGSDF pools gave way to territorials: Hokkaido's and Korea's reinforcements tested instead.)
        // ((1.0.4, the statistics study's tuning) The reinforcement schedules left the data with the standard production: an entry written
        // again is still checked, and a "wave" needs its "days".)
        const string none = "\"reinforcements\": [],";
        string Entry(string rest) => "\"reinforcements\": [{ \"name\": \"Test Corps\", \"side\": \"blue\", \"nation\": \"Japan\", " + rest + " }],";
        Refused(none, Entry("\"types\": [\"marines\"], \"everyDays\": 6, \"count\": 5"), "no \"divisionTemplates\" entry");
        Refused(none, Entry("\"types\": [\"infantry\"], \"everyDays\": 6, \"count\": 0"), "\"count\"");
        Refused(none, Entry("\"types\": [\"infantry\"], \"wave\": true, \"count\": 5"), "\"days\"");
        Refused("\"nation\": \"Japan\", \"territorials\": 5", "\"nation\": \"Japan\", \"territorials\": 201", "\"territorials\"");
        Refused("\"nation\": \"Vietnam\", \"territorials\": 8", "\"nation\": \"Atlantis\", \"territorials\": 8", "give it a \"nation\"");
        Refused("\"territorialNames\": [\"Luzon\",", "\"territorialNames\": [\" \",", "blank \"territorialNames\"");
        Refused("\"pools\": [],", "\"pools\": [{ \"name\": \"Wrong Pool\", \"country\": \"China\", \"side\": \"blue\", \"nation\": \"Japan\", \"types\": [\"infantry\"], \"everyDays\": 6, \"count\": 4 }],",
                "\"country\"");
        Refused("\"landSupply\": { \"red\": 1, \"blue\": 0 }", "\"landSupply\": { \"red\": 1.5, \"blue\": 0 }", "\"landSupply\"");
        Refused("\"rule\": \"allLand\"", "\"rule\": \"someLand\"", "\"rule\"");
        Refused("{ \"name\": \"Seoul\", \"lat\": 37.57, \"lon\": 126.98", "{ \"name\": \"Seoul\", \"lat\": 47.57, \"lon\": 126.98", "inside its \"area\"");
    }
}
