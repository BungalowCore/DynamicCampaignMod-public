using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework I1b: the fronts filled with divisions like HoI4; then dynamic, not a WW1
// line: a thin line + mass) The land war's fronts filled (Sim/Fronts/LandBattle.Redeploy, ThinLine, Territorials): the rear sent to a line
// not held even thinly (a sector at most ThinLineWidth times its holder's frontage) though not outnumbered, by piece of land (a pocket never
// drains it), those marching in counted, brigades at their frontage; the countries' territorial reserves raised on the spot only when no rear
// division can come (60 %, one a ThinLineWidth x 3 missing cells, one a country a TerritorialHours on a front, up to its "territorials", named
// by its districts, unique, each country its own), kept in the save; and none raised where a country has none.
internal static class LandTerritorialTests
{
    private const string Folder = "east_asia_1985";
    private static readonly string[] Playable = { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" };

    // (The cached definitions are shared by the tests: every country's reserve of `folder` set as given, the others none (the campaign's own
    // numbers, I1a's, left out of these tests), and all put back after; a country without an entry gets one for the test.)
    private static void WithTerritorials(string folder, Dictionary<string, int> counts, List<string> names, Action test)
    {
        LandWarDefinition war = LandFrontTests.Definition(folder).landWar;
        var was = war.countries.ToDictionary(c => c.Key, c => (c.Value.territorials, c.Value.territorialNames));
        try
        {
            foreach (var entry in counts)
                if (!war.countries.ContainsKey(entry.Key))
                    war.countries[entry.Key] = new LandCountryDefinition();
            foreach (var country in war.countries)
            {
                country.Value.territorials = counts.TryGetValue(country.Key, out int n) ? n : 0;
                country.Value.territorialNames = names ?? new List<string>();
            }
            test();
        }
        finally
        {
            foreach (string added in war.countries.Keys.Where(k => !was.ContainsKey(k)).ToList())
                war.countries.Remove(added);
            foreach (var entry in was)
                (war.countries[entry.Key].territorials, war.countries[entry.Key].territorialNames) = entry.Value;
        }
    }

    private static void WithJapan(int count, List<string> names, Action test) =>
        WithTerritorials(Folder, new Dictionary<string, int> { ["Japan"] = count }, names, test);

    private static void NoPools(CampaignState state)
    {
        foreach (FrontReinforcementDefinition entry in state.Definition.Regions.SelectMany(r => r.reinforcements).Concat(state.Definition.landWar.pools))
            state.Fronts.Reinforcements[entry.name] = new FrontReinforcementState { Arrived = entry.count };
        LandCombatTests.NoProduction(state);
    }

    private sealed class Landing
    {
        public CampaignState State;
        public LandFronts Land;
        public LandCell Beach;
        public List<LandCell> Head, Line;
        public List<DivisionState> Rear;
        public string Front => Land.FrontOf(Beach);
    }

    // A Soviet landing near Niigata set up by hand on East Asia 1985's Honshu, nothing else on the map and no pools: the beach and its cells
    // within `hops` red's (its beachhead, Rework I0: the front's entry), `red` Soviet marines on the beach, `blue` Japanese infantry on blue's
    // line cells about them, and `rears` Japanese
    // infantry (`brigades`: brigades) at Osaka, far behind, joined to them by land. The clock started (no hour stepped yet).
    private static Landing Niigata(int red, int blue, int rears = 0, int hops = 1, bool brigades = false)
    {
        CampaignState state = LandFrontTests.NewState(Folder);
        NoPools(state);
        state.Fronts.Divisions.Clear();
        LandFronts land = LandFrontTests.LandOf(state);
        LandCell beach = land.Map.CellAt(37.92, 139.04) ?? land.Map.NearestCell(37.92, 139.04, 15);
        var head = new List<LandCell> { beach };
        for (int k = 0; k < hops; k++)
            head = head.Concat(head.SelectMany(c => c.Neighbours)).Distinct().ToList();
        foreach (LandCell c in head)
            land.SetOwner(c, "red");
        // ((Rework I0) A landing's beachhead, as FrontOutcomes.LandOnCoast marks it; its marines, never supplied, no pocket that surrenders.)
        land.Standing(land.FrontOf(beach)).Entries["red"] = beach.Id;
        for (int i = 0; i < red; i++)
            land.AddDivision("red", "Soviet", "marines", $"Soviet {i + 1} Naval Infantry", beach, 100);
        List<LandCell> line = land.Map.Cells.Where(c => land.OwnerOf(c) == "blue" && c.Neighbours.Any(n => head.Contains(n))).OrderBy(c => c.Index).ToList();
        LandCell osaka = land.Map.CellAt(34.69, 135.50) ?? land.Map.NearestCell(34.69, 135.50, 15);
        // ((The blue divisions on the main line: the line cells joined to Osaka by blue's land, not one the beachhead cut off.)
        land.Battle.Prepare();
        List<LandCell> main = line.Where(c => land.Comp[c.Index] == land.Comp[osaka.Index]).ToList();
        for (int i = 0; i < blue; i++)
            land.AddDivision("blue", "Japan", "infantry", $"JGSDF {i + 1} Division", main[i % main.Count], 100);
        var rear = new List<DivisionState>();
        for (int i = 0; i < rears; i++)
        {
            DivisionState d = land.AddDivision("blue", "Japan", "infantry", $"JGSDF Osaka {i + 1} {(brigades ? "Brigade" : "Division")}", osaka, 100);
            d.Brigade = brigades;
            rear.Add(d);
        }
        land.Update();
        return new Landing { State = state, Land = land, Beach = beach, Head = head, Line = line, Rear = rear };
    }

    private static void Hour(CampaignState state, LandFronts land)
    {
        state.Now = state.Now.AddHours(1);
        land.Update();
    }

    private static void Hour(Landing l) => Hour(l.State, l.Land);

    // (Up to the first redeployment: RedeployHours.)
    private static void ToRedeploy(Landing l)
    {
        do
            Hour(l);
        while (l.State.Now.Hour % (int)LandBattle.RedeployHours != 0);
    }

    private static List<DivisionState> TerritorialsOf(CampaignState state) =>
        state.Fronts.Divisions.Where(d => d.Name.EndsWith(" Territorial Division", StringComparison.Ordinal)).ToList();

    private static int Thin(string type = "infantry", bool brigade = false) => LandBattle.ThinLineWidth * FrontSectors.FrontageCells(type, brigade);

    // (It also sends them while the side's line in that theatre is short; then dynamic, not a WW1 line: held thinly,
    // a sector at most LandBattle.ThinLineWidth times its holder's frontage) One Japanese division against one Soviet: not outnumbered (H1b-2's
    // rule sends none: checked), but their line about the beachhead wider than even a thin sector: the division at Osaka is sent; none raised
    // (no reserve). A line two divisions hold thinly sends none.
    public static void TheRearIsSentToAShortLineThoughNotOutnumbered()
    {
        WithJapan(0, null, () =>
        {
            Landing l = Niigata(red: 1, blue: 1, rears: 1, hops: 2);
            DivisionState rear = l.Rear[0];
            Assert.True(l.Land.Map.Cell(rear.CellId) is LandCell osaka && l.Land.Battle.TheatreAt(osaka.Index) == null, "Osaka in the rear");
            ToRedeploy(l);
            LandBattle.Theatre t = l.Land.Battle.Theatres.Single(x => x.Key.Id == l.Front);
            int blue = t.Divisions.Count(d => d.SideId == "blue"), red = t.Divisions.Count(d => d.SideId == "red");
            Assert.True(blue >= red, $"not outnumbered ({blue} to {red})");
            int line = l.Land.Battle.SectorCover[(l.Front, "blue")].Line;
            Assert.True(line > Thin(), $"the line ({line} cells) wider than a thin sector");
            Assert.True(l.Land.Battle.LineShort[(l.Front, "blue")] > 0 && rear.MarchTo != null, $"the rear division sent: {rear}");
            Assert.True(TerritorialsOf(l.State).Count == 0 && l.State.Fronts.Territorials.Count == 0, "no territorials: no reserve");

            Landing small = Niigata(red: 1, blue: 2, rears: 1, hops: 1);
            Hour(small);
            var cover = small.Land.Battle.SectorCover[(small.Front, "blue")];
            Assert.True(cover.Holders == 2 && cover.Line <= LandBattle.ThinLineWidth * cover.Frontage, $"the small line held thinly by two: {cover}");
            for (int h = 0; h < 7; h++)
                Hour(small);
            Assert.True(small.Rear[0].MarchTo == null, $"none sent to a line held thinly: {small.Rear[0]}");
        });
    }

    // (I1b) While rear divisions joined by land can make the line up, no territorial is raised though the country has a
    // reserve: enough of them at Osaka are all sent at the first redeployment, and while they are still marching (counted; Rework I0: a
    // quarter of a day on, the marches some eight times H2's pace) none raised.
    public static void ATerritorialWaitsWhileTheRearCanCome()
    {
        WithJapan(3, null, () =>
        {
            Landing probe = Niigata(red: 1, blue: 0, hops: 2);
            int rears = (probe.Line.Count + Thin() - 1) / Thin();
            Landing l = Niigata(red: 1, blue: 0, rears: rears, hops: 2);
            ToRedeploy(l);
            Assert.True(l.Rear.All(d => d.MarchTo != null), $"all {rears} sent ({l.Rear.Count(d => d.MarchTo != null)})");
            // ((Front AI FA1: days were far too long to reinforce) A march is 12 h at most now, here over inside the six hours: none raised
            // while any is on its way. Arrived, one taken into the reserve no longer counts (by design, ThinLine).)
            for (int h = 0; h < 6 && l.Rear.Any(d => d.MarchTo != null); h++)
            {
                Hour(l);
                Assert.True(TerritorialsOf(l.State).Count == 0 || l.Rear.All(d => d.MarchTo == null), $"none raised, hour {h + 1} ({l.Rear.Count(d => d.MarchTo != null)} of {rears} still marching)");
            }
            Assert.True(TerritorialsOf(l.State).Count == 0 && l.State.Fronts.Territorials.Count == 0,
                        $"none raised while the rear comes ({TerritorialsOf(l.State).Count}; short {l.Land.Battle.LineShort[(l.Front, "blue")]})");
        });
    }

    // (I1b: pockets once drained the rear and the reserve) A Japanese cell cut off inside the beachhead (a pocket none can
    // reach) while five divisions hold the main line thinly: the division at Osaka stays; one territorial is raised, in the pocket itself
    // (Japan holds it, its own island production supplies it), none on the main line, then or after.
    public static void APocketDoesNotDrainTheRear()
    {
        WithJapan(3, null, () =>
        {
            // ((Rework I0) Three Soviet divisions: one alone is thrown back within the hours before the redeployment, the fronts some eight
            // times H2's pace.)
            Landing l = Niigata(red: 3, blue: 5, rears: 1, hops: 2);
            var arrived = new List<string>();
            l.Land.DivisionArrived += (f, d) => arrived.Add(d.CellId);
            // (Cut off the hour before a redeployment: the Soviets take it back within hours.)
            while (l.State.Now.Hour % (int)LandBattle.RedeployHours != (int)LandBattle.RedeployHours - 1)
                Hour(l);
            // ((Rework I0) The pocket chosen then: a red cell by the beach with red's all about it and no division in it.)
            LandCell pocket = l.Beach.Neighbours.Where(n => l.Land.OwnerOf(n) == "red" && n.Neighbours.All(x => l.Land.OwnerOf(x) == "red")
                                                            && !l.State.Fronts.Divisions.Any(d => d.CellId == n.Id)).OrderBy(n => n.Index).First();
            l.Land.SetOwner(pocket, "blue");
            l.Land.Battle.Prepare();
            Hour(l);
            // (Its cell in no sector: short, as the main line is not.)
            var cover = l.Land.Battle.SectorCover[(l.Front, "blue")];
            Assert.True(!l.State.Fronts.Divisions.Any(d => l.Land.Battle.SectorOf(d)?.Cells.Contains(pocket.Index) == true) && l.Land.Battle.LineShort[(l.Front, "blue")] >= 1,
                        $"the pocket in no sector, short at the redeployment: {cover}, short {l.Land.Battle.LineShort[(l.Front, "blue")]}");
            Assert.True(l.Rear[0].MarchTo == null, $"the rear not sent to it: {l.Rear[0]}");
            Assert.True(arrived.Count == 1 && arrived[0] == pocket.Id && l.State.Fronts.Territorials["Japan"] == 1, $"one raised, in the pocket: {string.Join(", ", arrived)} ({pocket.Id})");
            for (int h = 0; h < 12; h++)
                Hour(l);
            // ((1.0.1 package 5, 05c1c266: "24h plus a slower recovery") Within these 12 hours the main line's divisions, worn and slower to
            // recover now, give up sectors and the main line itself reads short (3): Redeploy's own rule sends the rear to it (a main line cell),
            // as it should. What this test holds is the pocket's part: the rear never sent to the pocket, and the pocket never makes the main
            // line short by itself (the sectors' check above, before the line wore).)
            Assert.True(l.Rear[0].MarchTo != pocket.Id && (l.Rear[0].MarchTo == null || l.Land.Battle.LineShort[(l.Front, "blue")] > 0),
                        $"the rear not drained to the pocket: {l.Rear[0]} (marching to {l.Rear[0].MarchTo}, the pocket {pocket.Id}; short {l.Land.Battle.LineShort[(l.Front, "blue")]})");
            // ((05c1c266) The pocket's territorial, slower to recover now, may be beaten and another raised there: the pocket's own, never one on
            // the main line.)
            Assert.True(arrived.All(c => c == pocket.Id), $"none raised on the main line after: {string.Join(", ", arrived)}");
        });
    }

    // (I1b: territorials need supply like reinforcements) The beachhead's line with Honshu's supply cut (Japan's island
    // production taken away, its ports' lanes closed): none raised at the redeployments; the lanes open again: one comes at the next.
    public static void NoTerritorialWithoutSupply()
    {
        LandCountryDefinition japan = LandFrontTests.Definition(Folder).landWar.Country("Japan");
        double? island = japan.islandSupply;
        try
        {
            japan.islandSupply = null;
            WithJapan(3, null, () =>
            {
                bool open = false;
                Landing l = Niigata(red: 1, blue: 0, hops: 2);
                l.Land.PortSupply = (side, port) => open ? 1 : 0;
                ToRedeploy(l);
                ToRedeploy(l);
                Assert.True(l.Land.Battle.SupplyOf(l.Front, "blue") <= 0 && l.Land.Battle.LineShort[(l.Front, "blue")] > 0 && TerritorialsOf(l.State).Count == 0,
                            $"cut off: none raised ({TerritorialsOf(l.State).Count}, supply {l.Land.Battle.SupplyOf(l.Front, "blue")})");
                open = true;
                ToRedeploy(l);
                Assert.True(TerritorialsOf(l.State).Count == 1 && l.State.Fronts.Territorials["Japan"] == 1, $"supplied again: one raised ({TerritorialsOf(l.State).Count})");
            });
        }
        finally
        {
            japan.islandSupply = island;
        }
    }

    // (I1b) The shortfall counts the divisions already marching in from outside the theatre, each ThinLineWidth times its
    // frontage: a division's (infantry 3) and a brigade's (half, 2); the same line with none marching is the larger by that.
    public static void ThoseMarchingInAndBrigadesCountAtTheirFrontage()
    {
        Assert.True(FrontSectors.FrontageCells("infantry", true) == 2 && FrontSectors.FrontageCells("armour", true) == 1 && FrontSectors.FrontageCells("armour", false) == 2,
                    "a brigade half its type's frontage, one at least");
        WithJapan(0, null, () =>
        {
            int Short(int marching, bool brigades)
            {
                Landing l = Niigata(red: 1, blue: 0, rears: marching, hops: 2, brigades: brigades);
                foreach (DivisionState d in l.Rear)
                    d.MarchTo = l.Line[0].Id;
                ToRedeploy(l);
                return l.Land.Battle.LineShort[(l.Front, "blue")];
            }
            int none = Short(0, false), division = Short(1, false), brigade = Short(1, true);
            Console.WriteLine($"    short: {none} cells; one division marching in {division}; one brigade {brigade}");
            Assert.True(none > Thin(), $"the line short ({none})");
            Assert.True(division == none - Thin() && brigade == none - Thin(brigade: true), $"{division} = {none} - {Thin()}; {brigade} = {none} - {Thin(brigade: true)}");
        });
        // (Brigades sent from the rear: as many as the shortfall over a brigade's thin width, the outnumbering rule out of it (one division on
        // each side).)
        WithJapan(0, null, () =>
        {
            Landing l = Niigata(red: 1, blue: 1, rears: 8, hops: 2, brigades: true);
            ToRedeploy(l);
            int shortfall = l.Land.Battle.LineShort[(l.Front, "blue")], sent = l.Rear.Count(d => d.MarchTo != null);
            int want = Math.Min(8, (shortfall + Thin(brigade: true) - 1) / Thin(brigade: true));
            Assert.True(shortfall > 0 && sent == want, $"{sent} brigades sent for {shortfall} cells ({want} wanted)");
        });
    }

    // (A TERRITORIAL RESERVE per country raises second-line divisions on the spot, at 60 % strength, at most one per country per 12
    // game hours per theatre, up to the country's reserve size; names by district, unique) One Japanese division on a wide line, none
    // in the rear, a reserve of 3: the first raised at the first redeployment, on a line cell of blue's in the theatre in no sector (else in a
    // sector too wide), Japanese
    // infantry at 60 %, the next not before 12 h
    // later, three at most; named Hokkaido, Tohoku, Kanto 1st (a red division already "Hokkaido 1st Territorial Division": Hokkaido 2nd
    // instead), all names unique; each told as a reinforcement (DivisionArrived).
    public static void TerritorialsAreRaisedWhenNoRearCanCome()
    {
        WithJapan(3, new List<string> { "Hokkaido", "Tohoku", "Kanto" }, () =>
        {
            // ((Rework I0) Three Soviet divisions with the named one: fewer are thrown back before the third is due, at the new pace.
            // (Front AI FA3) Four: against three, the unsupplied marines' organisation gone, blue rushes (RushAboveWeak) and its push
            // shortens its line to held before the third is due.)
            Landing l = Niigata(red: 3, blue: 1, hops: 3);
            l.Land.AddDivision("red", "Soviet", "marines", "Hokkaido 1st Territorial Division", l.Beach, 100);
            var arrived = new List<(string Name, double Strength, string Front, DateTime When)>();
            bool ranked = false;
            string where = "";
            l.Land.DivisionArrived += (f, d) =>
            {
                arrived.Add((d.Name, d.Strength, f, l.State.Now));
                // ((I1b) The first on a cell in no sector (ThinLine's rank 0), by the sectors it was raised against;
                // (Rework I0) or, with every line cell in a sector (the fronts moving faster, the one holder's sector widened over the whole
                // line by then), in a sector wider than a thin one (rank 1).)
                if (arrived.Count == 1)
                {
                    int cell = l.Land.Map.Cell(d.CellId).Index;
                    var cover = l.Land.Battle.SectorCover[(l.Front, "blue")];
                    FrontSectors.Sector sector = l.State.Fronts.Divisions.Where(x => x != d).Select(x => l.Land.Battle.SectorOf(x))
                        .FirstOrDefault(s => s != null && s.Holder.SideId == "blue" && s.Cells.Contains(cell));
                    ranked = sector == null || cover.Uncovered + cover.CutOff == 0 && sector.Cells.Length > LandBattle.ThinLineWidth * sector.Frontage;
                    where = $"{(sector == null ? "in no sector" : $"in a sector of {sector.Cells.Length} cells, frontage {sector.Frontage}")}; {cover}";
                }
            };
            ToRedeploy(l);
            Assert.True(arrived.Count == 1, $"the first raised at the first redeployment ({arrived.Count})");
            Assert.True(ranked, $"on a cell in no sector, else in a sector too wide: {where}");
            DivisionState first = TerritorialsOf(l.State).Single(d => d.SideId == "blue");
            LandCell at = l.Land.Map.Cell(first.CellId);
            Assert.True(first.Nation == "Japan" && first.Type == "infantry" && Math.Abs(arrived[0].Strength - LandBattle.TerritorialStrength) < 2
                        && l.Land.OwnerOf(at) == "blue" && l.Land.FrontOf(at) == l.Front && at.Country == "Japan" && l.Line.Contains(at),
                        $"Japanese infantry at 60 % on blue's line: {first} ({arrived[0].Strength:0.0} %)");
            for (int h = 0; h < 60; h++)
                Hour(l);
            Console.WriteLine($"    raised: {string.Join("; ", arrived.Select(a => $"{a.Name} {a.When:dd HH}h"))}; line "
                              + $"{(l.Land.Battle.SectorCover.TryGetValue((l.Front, "blue"), out var line) ? line.ToString() : "none")}; "
                              + string.Join("; ", l.State.Fronts.Divisions.Where(d => d.SideId == "red")));
            Assert.True(arrived.Count == 3 && l.State.Fronts.Territorials["Japan"] == 3, $"three at most ({arrived.Count}, {l.State.Fronts.Territorials["Japan"]})");
            for (int i = 1; i < arrived.Count; i++)
                Assert.True((arrived[i].When - arrived[i - 1].When).TotalHours >= LandBattle.TerritorialHours, $"one a {LandBattle.TerritorialHours} h at most: {arrived[i - 1].When:HH} {arrived[i].When:HH}");
            Assert.True(arrived.Select(a => a.Name).SequenceEqual(new[] { "Hokkaido 2nd Territorial Division", "Tohoku 1st Territorial Division", "Kanto 1st Territorial Division" }),
                        $"named by district: {string.Join(", ", arrived.Select(a => a.Name))}");
            Assert.True(l.State.Fronts.Divisions.Select(d => d.Name).Distinct().Count() == l.State.Fronts.Divisions.Count, "every name unique");
            Assert.True(arrived.All(a => a.Front == l.Front), "told on the front");
        });
        // (The same with a reserve of 2: the third, still wanted on the line above, is never raised.)
        WithJapan(2, null, () =>
        {
            Landing l = Niigata(red: 1, blue: 0, hops: 3);
            for (int h = 0; h < 66; h++)
                Hour(l);
            Assert.True(TerritorialsOf(l.State).Count == 2 && l.State.Fronts.Territorials["Japan"] == 2, $"the country's reserve its most ({TerritorialsOf(l.State).Count})");
        });
    }

    // (I1b) Two countries of one side on one front, each with a reserve and no division of that side anywhere: each raises
    // its own (its nation's type, on a cell of its own country) at the first redeployment.
    public static void TwoCountriesOnAFrontRaiseTheirOwn()
    {
        foreach (string folder in Playable)
        {
            CampaignDefinition definition = LandFrontTests.Definition(folder);
            LandWarDefinition war = definition.landWar;
            CampaignState state = LandFrontTests.NewState(folder);
            NoPools(state);
            LandFronts land = LandFrontTests.LandOf(state);
            land.Update();
            Hour(state, land);
            foreach (LandBattle.Theatre t in land.Battle.Theatres.Where(x => x.Divisions.Count > 0).ToList())
                foreach (string side in definition.sides.Select(s => s.id))
                {
                    if (!t.Divisions.Any(d => d.SideId != side))
                        continue;
                    List<string> countries = t.Cells.Select(i => land.Map.Cells[i])
                        .Where(c => land.OwnerOf(c) == side && c.Neighbours.Any(n => land.OwnerOf(n) != side) && definition.LandSideOf(c.Country) == side
                                    && definition.TerritorialType(war.NationOf(c.Country)) != null)
                        .GroupBy(c => c.Country).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).Take(2).ToList();
                    if (countries.Count < 2)
                        continue;
                    WithTerritorials(folder, countries.ToDictionary(c => c, c => 2), null, () =>
                    {
                        state.Fronts.Divisions.RemoveAll(d => d.SideId == side);
                        land.Battle.Prepare();
                        do
                            Hour(state, land);
                        while (state.Now.Hour % (int)LandBattle.RedeployHours != 0);
                        List<DivisionState> raised = TerritorialsOf(state).Where(d => d.SideId == side).ToList();
                        Console.WriteLine($"    {folder} {t.Key.Id} {side}: {string.Join("; ", raised)}");
                        foreach (string country in countries)
                        {
                            // ((One a country a front: a country with cells in another front's theatre may raise one there too.)
                            Assert.True(state.Fronts.TerritorialsRaised.ContainsKey(country + "/" + t.Key.Id), $"{country} raised one on {t.Key.Id}");
                            DivisionState d = raised.FirstOrDefault(x => x.Name.StartsWith(country + " ", StringComparison.Ordinal) && land.Battle.TheatreAt(land.Map.Cell(x.CellId).Index) == t)
                                              ?? raised.First(x => x.Name.StartsWith(country + " ", StringComparison.Ordinal));
                            Assert.True(d.Nation == war.NationOf(country) && d.Type == definition.TerritorialType(d.Nation) && land.Map.Cell(d.CellId).Country == country,
                                        $"{country}'s own: {d} in {land.Map.Cell(d.CellId)}");
                        }
                    });
                    return;
                }
        }
        Assert.True(false, "a front with two countries of one side");
    }

    // (Raised counts tracked per country in FrontState so saves keep them) A save after two raised: the count and the last raising
    // written and read the same to the byte, and the war going on from the loaded save exactly as from the kept one (more raised, as in
    // it); without "territorialNames", "Japan 1st Territorial Division". An older save without the fields reads as none raised.
    public static void TheTerritorialsRaisedRoundTripInTheSave()
    {
        WithJapan(4, null, () =>
        {
            Landing l = Niigata(red: 1, blue: 0, hops: 3);
            CampaignState state = l.State;
            LandFronts land = l.Land;
            for (int h = 0; h < 20; h++)
                Hour(state, land);
            Assert.True(state.Fronts.Territorials.TryGetValue("Japan", out int two) && two == 2 && state.Fronts.TerritorialsRaised.Count == 1, $"two raised ({two})");
            Assert.True(TerritorialsOf(state).Select(d => d.Name).OrderBy(n => n, StringComparer.Ordinal).SequenceEqual(new[] { "Japan 1st Territorial Division", "Japan 2nd Territorial Division" }),
                        $"named by the country: {string.Join(", ", TerritorialsOf(state).Select(d => d.Name))}");
            CampaignDefinition definition = LandFrontTests.Definition(Folder);
            var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "territorials" };
            string json = CampaignSave.Write(state, header);
            CampaignState loaded = CampaignSave.Read(json, definition, out _, out string refused);
            Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json, $"round trip ({refused})");
            Assert.True(loaded.Fronts.Territorials["Japan"] == 2 && loaded.Fronts.TerritorialsRaised.SequenceEqual(state.Fronts.TerritorialsRaised), "the count and the last raising kept");
            LandFronts again = LandFrontTests.LandOf(loaded);
            for (int h = 0; h < 36; h++)
            {
                Hour(state, land);
                Hour(loaded, again);
            }
            Assert.True(LandCombatTests.Digest(state) == LandCombatTests.Digest(loaded) && state.Fronts.Territorials["Japan"] == loaded.Fronts.Territorials["Japan"]
                        && state.Fronts.Territorials["Japan"] >= 3, $"the same war after it, more raised ({state.Fronts.Territorials["Japan"]}, {loaded.Fronts.Territorials["Japan"]})");
            // (An older save: the fields left out.)
            string old = System.Text.RegularExpressions.Regex.Replace(json, "\"Territorials(Raised)?\":\\{[^}]*\\},", "");
            Assert.True(json.Length - old.Length > 40 && !old.Contains("\"TerritorialsRaised\""), "the fields found in the save");
            CampaignState older = CampaignSave.Read(old, definition, out _, out refused);
            Assert.True(older != null && older.Fronts.Territorials.Count == 0 && older.Fronts.TerritorialsRaised.Count == 0, $"an older save: none raised ({refused})");
        });
    }

    // (Default 0 = none) The same landing with no reserve: none raised, the counts empty, the divisions as they were. A nation's
    // territorials are its infantry, else its first type in "divisionTemplates" (from the loaded templates); a country's nation its own, else
    // its first pool's, else its name.
    public static void NoTerritorialsChangeNothing()
    {
        WithJapan(0, null, () =>
        {
            Landing l = Niigata(red: 1, blue: 0, hops: 3);
            for (int h = 0; h < 48; h++)
                Hour(l);
            Assert.True(TerritorialsOf(l.State).Count == 0 && l.State.Fronts.Territorials.Count == 0 && l.State.Fronts.TerritorialsRaised.Count == 0
                        && l.State.Fronts.Divisions.All(d => d.SideId == "red"), "none raised");
        });
        foreach (string folder in Playable)
        {
            CampaignDefinition definition = LandFrontTests.Definition(folder);
            foreach (string nation in definition.divisionTemplates.Select(t => t.nation).Distinct())
            {
                string want = definition.divisionTemplates.Any(t => t.nation == nation && t.type == "infantry") ? "infantry"
                    : definition.divisionTemplates.First(t => t.nation == nation).type;
                Assert.True(definition.TerritorialType(nation) == want, $"{folder}: {nation}'s territorials {definition.TerritorialType(nation)}, {want} wanted");
            }
            Assert.True(definition.TerritorialType("Atlantis") == null, "none without a template");
            LandWarDefinition war = definition.landWar;
            foreach (string country in definition.landNations.Keys)
            {
                string want = war.Country(country)?.nation ?? war.pools.FirstOrDefault(p => p.country == country)?.nation ?? country;
                Assert.True(war.NationOf(country) == want, $"{folder}: {country}'s nation {war.NationOf(country)}, {want} wanted");
            }
        }
    }
}
