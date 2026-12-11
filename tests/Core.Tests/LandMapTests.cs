using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework H1b: the land war covers the whole map, like Hearts of Iron 4) The baked land cells of the three playable campaigns
// (tools/LandBake -> land_cells.bin, land_raster.bin; Sim/Fronts/LandMap): they load, are up to date with what they were baked from, lie
// on land and link only across it; the countries are 1972's and 1985's (Germany split, the USSR, Czechoslovakia and Yugoslavia whole),
// neutrals have none, the sides are as set; the bases stand where they should, the ports serve their coasts, the ids stay put, and the
// load is fast.
internal static class LandMapTests
{
    private static readonly string[] Playable = { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" };
    private static readonly string[] Pacific = { "east_asia_1985", "pacific_1985_red_tide" };
    private const string Gap = "atlantic_1972_hold_the_gap";

    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Definition(string folder) =>
        Definitions.TryGetValue(folder, out CampaignDefinition d) ? d : Definitions[folder] = CampaignDefinition.Load(TestPaths.Campaign(folder));

    private static LandMap Land(string folder) => LandMap.For(Definition(folder));

    private static string RepoFile(params string[] parts) =>
        Path.Combine(new[] { Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(TestPaths.Campaign(Gap))))) }.Concat(parts).ToArray());

    // (At a place: its cell's country and side, "-" for none.)
    private static string At(LandMap land, double lat, double lon) => land.CellAt(lat, lon) is LandCell c ? $"{c.Country}/{c.StartSide}" : "-";

    // Each campaign's files load, its cells about what is expected (30-60k for the Pacific's, the Atlantic's fewer: Europe and the
    // North American edge), their ids once each, their raster finding each cell's own land; Red Storm Rising (a stub) has none.
    public static void TheBakedFilesLoadForEachCampaign()
    {
        foreach (string folder in Playable)
        {
            LandMap land = Land(folder);
            Assert.True(land != null, $"{folder}: baked land files");
            Assert.InRange(land.Cells.Count, folder.StartsWith("atlantic") ? 15000 : 30000, folder.StartsWith("atlantic") ? 25000 : 60000, $"{folder} cells");
            Assert.True(land.Cells.Select(c => c.Id).Distinct().Count() == land.Cells.Count, $"{folder}: an id once each");
            Assert.True(land.Cells.All(c => land.Cell(c.Id) == c && c.LandPixels > 0 && c.StartSide != null), $"{folder}: each cell found by its id, with land and a side");
            // (Its centre: the mean of its land, inside itself or a neighbour, a crescent's off it.)
            int home = land.Cells.Count(c => land.CellAt(c.Centre.Lat, c.Centre.Lon) is LandCell at && (at == c || c.Neighbours.Contains(at)));
            Assert.True(home >= 0.97 * land.Cells.Count, $"{folder}: {home} of {land.Cells.Count} cells' centres on themselves or a neighbour");
        }
        Assert.True(LandMap.For(CampaignDefinition.Load(TestPaths.Fixture)) == null, "the tests' fixture: none");
    }

    // On land (the heightmap at or above 0 under nearly every centre), linked both ways and only across land: no cell of Britain touches
    // France's, nor Taiwan's China's, nor Japan's Korea's; the continent one piece through the belligerents (Paris to Moscow, Hanoi to
    // Vladivostok), Portugal cut off by neutral Spain; about six neighbours a cell inland.
    public static void CellsAreOnLandAndConnectedSensibly()
    {
        foreach (string folder in Playable)
        {
            LandMap land = Land(folder);
            CampaignDefinition definition = Definition(folder);
            Heightmap heights = Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits);
            int onLand = land.Cells.Count(c => heights.At(c.Centre.Lat, c.Centre.Lon) >= 0);
            Assert.True(onLand >= 0.97 * land.Cells.Count, $"{folder}: {onLand} of {land.Cells.Count} centres on land");
            Assert.True(land.Cells.All(c => c.Neighbours.All(n => n != c && n.Neighbours.Contains(c))), $"{folder}: neighbours both ways");
            var inland = land.Cells.Where(c => !c.Coast).ToList();
            double mean = inland.Average(c => c.Neighbours.Length);
            Assert.InRange(mean, 5.5, 7, $"{folder}: an inland cell's neighbours");
            // (Neighbours a cell or so apart: the projection's stretch at the map's edges, a border's bulge.)
            double far = land.Cells.SelectMany(c => c.Neighbours.Select(n => GeoPoint.DistanceNm(c.Centre, n.Centre))).Max();
            Assert.True(far < 45, $"{folder}: neighbours' centres at most {far:0} nm apart");
        }
        LandMap gap = Land(Gap);
        Assert.True(Linked(gap, (48.86, 2.35), (55.75, 37.62)), "Paris to Moscow by land");
        Assert.True(!Linked(gap, (51.51, -0.13), (48.86, 2.35)), "London and Paris: the Channel between");
        Assert.True(!Linked(gap, (38.72, -9.14), (48.86, 2.35)), "Lisbon and Paris: neutral Spain between");
        // (The Bosporus, carved: Istanbul's European shore and its Asian shore never one cell nor neighbours.)
        LandCell europe = gap.CellAt(41.05, 28.85), asia = gap.CellAt(41.0, 29.2);
        Assert.True(europe != null && asia != null && europe != asia && !europe.Neighbours.Contains(asia), "the Bosporus stays sea");
        foreach (string folder in Pacific)
        {
            LandMap land = Land(folder);
            Assert.True(Linked(land, (21.03, 105.85), (43.80, 131.95)) && Linked(land, (39.90, 116.40), (39.02, 125.75)), $"{folder}: Hanoi, Beijing, Ussuriysk, Pyongyang by land");
            Assert.True(Linked(land, (37.57, 126.98), (39.02, 125.75)), $"{folder}: Seoul to Pyongyang across the DMZ");
            Assert.True(!Linked(land, (25.03, 121.56), (26.07, 119.30)), $"{folder}: Taiwan and Fujian: the strait between");
            Assert.True(!Linked(land, (35.68, 139.69), (37.57, 126.98)), $"{folder}: Japan and Korea: the sea between");
        }
    }

    // Whether two places' cells are one piece of land through cells.
    private static bool Linked(LandMap land, (double Lat, double Lon) a, (double Lat, double Lon) b)
    {
        LandCell from = land.CellAt(a.Lat, a.Lon), to = land.CellAt(b.Lat, b.Lon);
        Assert.True(from != null && to != null, $"cells at {a} and {b}");
        var seen = new HashSet<LandCell> { from };
        var queue = new Queue<LandCell>(seen);
        while (queue.Count > 0)
        {
            LandCell cell = queue.Dequeue();
            if (cell == to)
                return true;
            foreach (LandCell next in cell.Neighbours)
                if (seen.Add(next))
                    queue.Enqueue(next);
        }
        return false;
    }

    // (Rework H1b: Germany split into West and East along the inner German border) Hamburg, Hanover, Lübeck, Fehmarn, Wolfsburg,
    // Helmstedt, Coburg, Hof and Bonn West Germany's (blue); Leipzig, Magdeburg, Schwerin, Rostock, Eisenach, Salzwedel, Dresden and Berlin
    // East Germany's (red: West Berlin left out, Berlin is East).
    public static void GermanyIsSplit()
    {
        LandMap land = Land(Gap);
        var west = new[] { ("Hamburg", 53.55, 10.00), ("Hanover", 52.37, 9.73), ("Lübeck", 53.87, 10.69), ("Fehmarn", 54.47, 11.15), ("Wolfsburg", 52.42, 10.78),
                           ("Helmstedt", 52.23, 11.01), ("Coburg", 50.26, 10.96), ("Hof", 50.32, 11.92), ("Bonn", 50.73, 7.10), ("Kassel", 51.31, 9.48) };
        var east = new[] { ("Leipzig", 51.34, 12.37), ("Magdeburg", 52.13, 11.63), ("Schwerin", 53.63, 11.41), ("Rostock", 54.09, 12.10), ("Eisenach", 50.97, 10.32),
                           ("Salzwedel", 52.85, 11.15), ("Dresden", 51.05, 13.74), ("Berlin", 52.52, 13.40) };
        foreach (var (name, lat, lon) in west)
            Assert.True(At(land, lat, lon) == "West Germany/blue", $"{name}: {At(land, lat, lon)}");
        foreach (var (name, lat, lon) in east)
            Assert.True(At(land, lat, lon) == "East Germany/red", $"{name}: {At(land, lat, lon)}");
        Assert.True(land.Cells.Any(c => c.Country == "West Germany" && c.Neighbours.Any(n => n.Country == "East Germany")), "the inner German border: cells touching");
    }

    // (The USSR: the union of the ex-Soviet republics; Czechoslovakia CZ + SK; Yugoslavia's republics one, neutral) Kiev, Minsk,
    // Riga, Tallinn, Vilnius, Kishinev and Tbilisi the USSR's; Prague and Bratislava Czechoslovakia's; Belgrade, Zagreb, Ljubljana,
    // Sarajevo, Skopje no cell. In the Pacific, the Soviet Far East the USSR's.
    public static void TheUssrCzechoslovakiaAndYugoslaviaAreWhole()
    {
        LandMap gap = Land(Gap);
        foreach (var (name, lat, lon) in new[] { ("Kiev", 50.45, 30.52), ("Minsk", 53.90, 27.57), ("Riga", 56.95, 24.11), ("Tallinn", 59.44, 24.75), ("Vilnius", 54.69, 25.28),
                                                  ("Kishinev", 47.01, 28.86), ("Tbilisi", 41.72, 44.79), ("Moscow", 55.75, 37.62), ("Kaliningrad", 54.71, 20.51) })
            Assert.True(At(gap, lat, lon) == "USSR/red", $"{name}: {At(gap, lat, lon)}");
        foreach (var (name, lat, lon) in new[] { ("Prague", 50.08, 14.42), ("Bratislava", 48.15, 17.11), ("Košice", 48.72, 21.26) })
            Assert.True(At(gap, lat, lon) == "Czechoslovakia/red", $"{name}: {At(gap, lat, lon)}");
        foreach (var (name, lat, lon) in new[] { ("Belgrade", 44.79, 20.45), ("Zagreb", 45.81, 15.98), ("Ljubljana", 46.06, 14.51), ("Sarajevo", 43.86, 18.41), ("Skopje", 42.00, 21.43) })
            Assert.True(At(gap, lat, lon) == "-", $"{name} (Yugoslavia, neutral): {At(gap, lat, lon)}");
        Assert.True(gap.Country("USSR").Cells > 4000 && gap.Country("Czechoslovakia").Cells > 150, "the USSR and Czechoslovakia whole");
        Assert.True(gap.Countries.All(c => c.Name != "Russia" && c.Name != "Ukraine" && c.Name != "Czechia" && c.Name != "Slovakia" && c.Name != "Germany"), "no modern country left");
        foreach (string folder in Pacific)
            foreach (var (name, lat, lon) in new[] { ("Ussuriysk", 43.80, 131.95), ("Khabarovsk", 48.48, 135.08), ("Yuzhno-Sakhalinsk", 46.96, 142.74), ("Irkutsk", 52.29, 104.28) })
                Assert.True(At(Land(folder), lat, lon) == "USSR/red", $"{folder} {name}: {At(Land(folder), lat, lon)}");
    }

    // (Neutral land is closed to both) No cell in a neutral country: Stockholm, Bern, Vienna, Madrid, Helsinki, Dublin, Tirana,
    // Barcelona, Seville; in the Pacific, Ulaanbaatar, Bangkok, Vientiane, Phnom Penh, Port Moresby, Hong Kong; in Pacific 1985 (blue's
    // nations didn't list them) not Kuala Lumpur, Singapore and Jakarta any more (H1b-2). No neutral is a country of the map.
    public static void NeutralsHaveNoCells()
    {
        LandMap gap = Land(Gap);
        foreach (var (name, lat, lon) in new[] { ("Stockholm", 59.33, 18.07), ("Bern", 46.95, 7.45), ("Vienna", 48.21, 16.37), ("Madrid", 40.42, -3.70), ("Helsinki", 60.17, 24.94),
                                                  ("Dublin", 53.35, -6.26), ("Tirana", 41.33, 19.82), ("Barcelona", 41.39, 2.17), ("Seville", 37.39, -5.98) })
            Assert.True(At(gap, lat, lon) == "-", $"{name}: {At(gap, lat, lon)}");
        foreach (string folder in Pacific)
            foreach (var (name, lat, lon) in new[] { ("Ulaanbaatar", 47.89, 106.91), ("Bangkok", 13.76, 100.50), ("Vientiane", 17.98, 102.63), ("Phnom Penh", 11.56, 104.92),
                                                      ("Port Moresby", -9.44, 147.18), ("Hong Kong", 22.32, 114.17) })
                Assert.True(At(Land(folder), lat, lon) == "-", $"{folder} {name}: {At(Land(folder), lat, lon)}");
        // ((H1b-2) Malaysia, Singapore and Indonesia belligerent blue land in both Pacific campaigns: fallen to red at Pacific 1985's
        // start, LandFronts.)
        foreach (string folder in new[] { "east_asia_1985", "pacific_1985_red_tide" })
            foreach (var (name, lat, lon) in new[] { ("Kuala Lumpur", 3.14, 101.69), ("Singapore", 1.35, 103.82), ("Jakarta", -6.21, 106.85) })
                Assert.True(At(Land(folder), lat, lon) != "-", $"{folder} {name}: {At(Land(folder), lat, lon)}");
        foreach (string folder in Playable)
        {
            CampaignDefinition definition = Definition(folder);
            Assert.True(Land(folder).Countries.All(c => definition.LandSideOf(c.Name) == c.Side && c.Side != null), $"{folder}: only belligerents, on their sides");
        }
    }

    // (Pacific 1985 and Red Tide alike) Japan, South Korea, Taiwan, the Philippines and Australia blue; the USSR, China, North Korea
    // and Vietnam red; in Hold the Gap NATO's 1972 members blue, the Warsaw Pact red.
    public static void TheSidesAreAsSet()
    {
        foreach (string folder in Pacific)
        {
            LandMap land = Land(folder);
            var expected = new[]
            {
                (35.68, 139.69, "Japan/blue"), (43.06, 141.35, "Japan/blue"), (33.59, 130.40, "Japan/blue"), (26.21, 127.68, "Japan/blue"),
                (37.57, 126.98, "South Korea/blue"), (35.18, 129.08, "South Korea/blue"), (39.02, 125.75, "North Korea/red"), (41.79, 129.78, "North Korea/red"),
                (25.03, 121.56, "Taiwan/blue"), (22.63, 120.30, "Taiwan/blue"), (14.60, 120.98, "Philippines/blue"), (-35.28, 149.13, "Australia/blue"),
                (39.90, 116.40, "China/red"), (26.07, 119.30, "China/red"), (21.03, 105.85, "Vietnam/red"), (10.82, 106.63, "Vietnam/red"),
            };
            foreach (var (lat, lon, want) in expected)
                Assert.True(At(land, lat, lon) == want, $"{folder} {lat}, {lon}: {At(land, lat, lon)}, expected {want}");
            // (US land in the map blue: Hawaii, Alaska and the Aleutians, Guam.)
            foreach (var (lat, lon) in new[] { (21.45, 202.0), (19.6, 204.6), (57.5, 206.5), (53.88, 193.46), (13.45, 144.78) })
                Assert.True(At(land, lat, lon) == "United States/blue", $"{folder} {lat}, {lon}: {At(land, lat, lon)}, expected United States/blue");
        }
        // (The allies whose navies blue lists in Red Tide are blue land there.)
        foreach (var (lat, lon, want) in new[] { (3.14, 101.69, "Malaysia/blue"), (-6.21, 106.85, "Indonesia/blue"), (1.35, 103.82, "Singapore/blue") })
            Assert.True(At(Land("pacific_1985_red_tide"), lat, lon) == want, $"Red Tide {lat}, {lon}: {At(Land("pacific_1985_red_tide"), lat, lon)}, expected {want}");
        LandMap gap = Land(Gap);
        foreach (var (lat, lon, want) in new[] { (51.51, -0.13, "United Kingdom/blue"), (59.91, 10.75, "Norway/blue"), (69.06, 18.54, "Norway/blue"), (55.68, 12.57, "Denmark/blue"),
                                                 (48.86, 2.35, "France/blue"), (41.90, 12.50, "Italy/blue"), (37.98, 23.73, "Greece/blue"), (39.93, 32.86, "Turkey/blue"),
                                                 (64.0, -20.5, "Iceland/blue"), (38.90, -77.04, "United States/blue"), (45.42, -75.70, "Canada/blue"),
                                                 (52.23, 21.01, "Poland/red"), (47.50, 19.04, "Hungary/red"), (44.43, 26.10, "Romania/red"), (42.70, 23.32, "Bulgaria/red"),
                                                 // (Egypt and Syria red; Greenland Danish, Svalbard Norwegian.)
                                                 (30.04, 31.24, "Egypt/red"), (33.51, 36.29, "Syria/red"), (67.0, -50.0, "Denmark/blue"), (72.0, -40.0, "Denmark/blue"),
                                                 (77.7, 16.0, "Norway/blue") })
            Assert.True(At(gap, lat, lon) == want, $"Hold the Gap {lat}, {lon}: {At(gap, lat, lon)}, expected {want}");
        // ("US/Canada mainland only": Canada's Arctic islands left out.)
        Assert.True(At(gap, 70.0, -72.0) == "-", "Baffin Island: no cell");
    }

    // Every base in a cell of its own side, or (reported) on the other side's land at the start (the opening's conquests:
    // Norway, Jutland, the Danish islands, Schleswig-Holstein, the Straits; Okinawa, Taiwan, Chinhae, Luzon and (H1b-2: blue land
    // fallen before the start) Singapore, Malaysia and Indonesia in Pacific 1985), on a
    // neutral's land (Malta, Cyprus; Papua New Guinea), or on no land of the map (Wake, Midway, Kwajalein: atolls under a fifth of a cell). (Gibraltar a British
    // enclave, Greenland Danish, Egypt and Syria red, US land blue: their bases on their own side's cells.)
    public static void EveryBaseIsWhereItShouldBe()
    {
        string[] gapOther = { "haakonsvern", "sola", "trondheim", "orland", "frederikshavn", "aalborg", "kiel", "wilhelmshaven", "nordholz", "schleswig", "tromso", "tromso_field",
                              "bodo", "bodo_harbour", "copenhagen", "kastrup", "bornholm", "ronne_field", "istanbul", "yesilkoy" };
        string[] gapNeutral = { "valletta", "luqa", "akrotiri", "limassol" };
        string[] southEastAsia = { "singapore", "tengah", "kuantan", "lumut", "butterworth", "tanjung_priok", "halim", "surabaya", "iswahjudi", "balikpapan" };
        string[] pacificNeutral = { "port_moresby", "jackson", "wake", "midway", "kwajalein" };
        var expected = new Dictionary<string, (string[] Other, string[] Neutral)>
        {
            [Gap] = (gapOther, gapNeutral),
            ["atlantic_1972_red_storm_rising"] = (new string[0], gapNeutral),
            ["east_asia_1985"] = (new[] { "chinhae", "white_beach", "kadena", "tsoying", "ching_chuan_kang", "subic_bay", "clark" }.Concat(southEastAsia).ToArray(), pacificNeutral),
            ["pacific_1985_red_tide"] = (new string[0], pacificNeutral),
        };
        foreach (string folder in Playable)
        {
            LandMap land = Land(folder);
            var cellOf = land.Cells.SelectMany(c => c.BaseIds.Select(id => (id, c))).ToDictionary(p => p.id, p => p.c);
            var other = new List<string>();
            var none = new List<string>();
            foreach (BaseDefinition b in Definition(folder).bases)
            {
                if (!cellOf.TryGetValue(b.id, out LandCell cell))
                    none.Add(b.id);
                else if (cell.StartSide != b.side)
                    other.Add(b.id);
                else
                    Assert.True(cell.Urban, $"{folder} {b.id}: its cell urban");
            }
            Assert.True(other.OrderBy(x => x).SequenceEqual(expected[folder].Other.OrderBy(x => x)), $"{folder}: on the other side's land: {string.Join(", ", other)}");
            Assert.True(none.OrderBy(x => x).SequenceEqual(expected[folder].Neutral.OrderBy(x => x)), $"{folder}: on no cell: {string.Join(", ", none)}");
            // (The cell's land at the base itself: a base's own pixel, or one within a few km of the shore.)
            foreach (var (id, cell) in cellOf)
            {
                BaseDefinition b = Definition(folder).Base(id);
                Assert.True(GeoPoint.DistanceNm(new GeoPoint(b.lat, b.lon), cell.Centre) < 40, $"{folder} {id}: in a cell near it");
            }
            // (Every key city in a cell: the belligerents' only.)
            foreach (KeyCityDefinition city in Definition(folder).AllKeyCities())
                Assert.True(land.Cells.Count(c => c.Cities.Contains(city.name)) == 1, $"{folder}: key city {city.name} in one cell");
        }
        // (Gibraltar a one-cell British enclave in neutral Spain: both its bases on it, no neighbour.)
        LandCell rock = Land(Gap).Cells.Single(c => c.BaseIds.Contains("gibraltar"));
        Assert.True(rock.Country == "United Kingdom" && rock.BaseIds.Contains("north_front") && rock.Neighbours.Length == 0, $"Gibraltar: {rock}, {rock.Neighbours.Length} neighbours");
    }

    // (The ports each coastal cell is served by, e.g. 150 nm by land-adjacent coast) Every port and naval base in a cell serves
    // its own cell first (0 nm); every served cell is a coast, its ports ports of the campaign, nearest first, within 150 nm; Kiel serves
    // Schleswig-Holstein's coast, Busan's coast is Chinhae's, Sydney's coast Sydney's; most coastal cells near a port are served.
    public static void TheCoastalPortsAreLinked()
    {
        foreach (string folder in Playable)
        {
            LandMap land = Land(folder);
            CampaignDefinition definition = Definition(folder);
            foreach (LandCell cell in land.Cells.Where(c => c.Ports.Length > 0))
            {
                Assert.True(cell.Ports.All(p => definition.Base(p.BaseId) is BaseDefinition b && b.kind != BaseKind.AirBase && p.DistanceNm <= LandMap.ServeNm),
                            $"{folder} {cell}: its ports are ports within {LandMap.ServeNm} nm");
                Assert.True(cell.Ports.Zip(cell.Ports.Skip(1), (a, z) => a.DistanceNm <= z.DistanceNm).All(x => x), $"{folder} {cell}: nearest first");
            }
            foreach (LandCell cell in land.Cells)
                foreach (string id in cell.BaseIds.Where(id => definition.Base(id).kind != BaseKind.AirBase))
                    Assert.True(cell.Ports.Any(p => p.BaseId == id && p.DistanceNm == 0), $"{folder}: {id} serves its own cell");
            Assert.True(land.Cells.Where(c => c.Ports.Length > 0 && c.BaseIds.Length == 0).All(c => c.Coast), $"{folder}: only coasts are served");
        }
        LandMap gap = Land(Gap);
        Assert.True(gap.CellAt(54.38, 10.95)?.Ports.Any(p => p.BaseId == "kiel") == true, "Kiel serves the Baltic coast of Holstein");
        Assert.True(gap.PortsServing(gap.CellAt(54.38, 10.95), "red", id => Definition(Gap).Base(id).side).Any(p => p.BaseId == "kiel"), "Kiel, red's at the start, serves red there");
        LandMap pacific = Land("east_asia_1985");
        Assert.True(pacific.CellAt(35.10, 129.04)?.Ports.Any(p => p.BaseId == "chinhae") == true, "Chinhae serves Busan's coast");
        Assert.True(pacific.CellAt(-33.87, 151.21)?.Ports.FirstOrDefault().BaseId == "sydney", "Sydney serves Sydney first");
    }

    // (Cell ids are stable: the same inputs give the same ids, so saves can reference them) Each id is its hex on the
    // campaign's fixed grid ("q,r", the grid's own hex at its centre); the cells of a few places keep the ids they were first baked with
    // (a changed grid, its origin or its size, renames every cell: this fails).
    public static void IdsAreStable()
    {
        foreach (string folder in Playable)
        {
            LandMap land = Land(folder);
            Assert.True(land.Grid.OriginLat == Definition(folder).landGridOrigin[0] && land.Grid.OriginLon == Definition(folder).landGridOrigin[1], $"{folder}: the grid's origin");
            foreach (LandCell cell in land.Cells)
            {
                GeoPoint centre = land.Grid.Centre(cell.Q, cell.R);
                Assert.True(cell.Id == LandGrid.IdOf(cell.Q, cell.R, cell.Part) && land.Grid.HexAt(centre.Lat, centre.Lon) == (cell.Q, cell.R), $"{folder} {cell}: its id is its hex");
            }
        }
        var golden = new[]
        {
            (Gap, 55.75, 37.62, "58,40"), (Gap, 53.55, 10.00, "9,8"), (Gap, 38.90, -77.04, "-272,100"),
            ("east_asia_1985", 35.68, 139.69, "-43,121"), ("east_asia_1985", 37.57, 126.98, "-94,131"), ("pacific_1985_red_tide", 25.03, 121.56, "-89,69"),
        };
        var moved = golden.Where(g => Land(g.Item1).CellAt(g.Item2, g.Item3)?.Id != g.Item4)
            .Select(g => $"{g.Item1} {g.Item2}, {g.Item3}: {Land(g.Item1).CellAt(g.Item2, g.Item3)?.Id}, first baked {g.Item4}").ToList();
        Assert.True(moved.Count == 0, "renamed: " + string.Join("; ", moved));
    }

    // (The shipped baked files are up to date with the inputs) Each campaign's bake carries the hash of campaign.json's
    // part (LandMap.CampaignInputsHash), of countries.json and of the game's heightmap: one changed since, run tools/LandBake again
    // (docs/ARCHITECTURE.md, Land map). ((Campaign editor on the globe) The Natural Earth borders ship with the mod now, in mod/editor/world:
    // their hash is checked too.)
    public static void TheBakedFilesAreUpToDate()
    {
        // ((Campaign editor on the globe) The world data in mod/editor/world, shipped with the mod; the bake's code in Core.)
        string countries = LandMap.FnvText(RepoFile("mod", "editor", "world", "countries.json")), heightmap = LandMap.FnvFile(TestPaths.Heightmap);
        // (The bake's rules: their numbers are in the campaign's hash (LandMap.CampaignInputsHash), its code in ToolHash: the
        // sources' hash, which the bake carries as LandMap.BakerHash.)
        string tool = LandMap.ToolHashOf(RepoFile());
        Assert.True(tool == LandMap.BakerHash, $"LandMap.BakerHash is {LandMap.BakerHash}, the bake's sources hash to {tool}: put that in LandMap.cs, then run tools/LandBake again");
        var (_, borders) = LandBaker.WorldHashes(RepoFile("mod", "editor", "world"));
        foreach (string folder in Playable)
        {
            LandMap land = Land(folder);
            string stale = land.CampaignHash != LandMap.CampaignInputsHash(Definition(folder))
                    ? "campaign.json (landNations, landGridOrigin, bases, key cities, straits, bounds) or the bake's rules' numbers (LandMap)"
                : land.CountriesHash != countries ? "mod/editor/world/countries.json"
                : land.ToolHash != tool ? "the bake's code (" + string.Join(", ", LandMap.ToolSources) + ")"
                : land.HeightmapHash != heightmap ? "the game's heightmap (lowres.raw: a game update?)"
                : land.BordersHash != borders ? "the Natural Earth borders (mod/editor/world)"
                // ((H TEST 1, K2) The country borders' file of the same bake.)
                : land.Borders.Count == 0 || land.BordersNote != null ? $"the country borders ({land.BordersNote ?? "none"})" : null;
            Assert.True(stale == null, $"{folder}: baked before a change to {stale}: run tools/LandBake again (docs/ARCHITECTURE.md, Land map)");
        }
    }

    // (H TEST 1, K2: thin borders between countries, period-correct for 1972/1985 (two Germanys, the USSR,
    // Czechoslovakia, Yugoslavia), as tools/LandBake defines them, neutral/belligerent borders included) The baked borders: the inner
    // German border there, none inside the USSR, Czechoslovakia or Yugoslavia (no modern republic named), neutral ones too (Switzerland,
    // Sweden); every point of a border between two countries' cells within two pixels of a cell of each; small files, loaded fast.
    public static void TheCountryBordersArePeriodCorrect()
    {
        foreach (string folder in Playable)
        {
            LandMap land = Land(folder);
            var names = new HashSet<string>(land.Borders.SelectMany(b => new[] { b.A, b.B }).Where(n => n != null));
            foreach (string modern in new[] { "Russia", "Ukraine", "Belarus", "Kazakhstan", "Czechia", "Slovakia", "Serbia", "Croatia", "Slovenia", "Germany" })
                Assert.True(!names.Contains(modern), $"{folder}: no modern {modern} border");
            Assert.True(land.Borders.All(b => b.A != b.B && b.X2.Length >= 2), $"{folder}: each between two countries");
            // (Each point of a border between two countries with cells: a cell of each within two pixels.)
            int checkedPoints = 0, off = 0;
            var countries = new HashSet<string>(land.Countries.Select(c => c.Name));
            foreach (LandBorder border in land.Borders.Where(b => countries.Contains(b.A) && countries.Contains(b.B)))
                for (int k = 0; k < border.X2.Length; k++)
                {
                    int col = border.X2[k] / 2, row = border.Y2[k] / 2;
                    var near = new HashSet<string>();
                    for (int dr = -2; dr <= 2; dr++)
                        for (int dc = -2; dc <= 2; dc++)
                            if (land.RasterValue(row + dr, col + dc) is int v && v > 0)
                                near.Add(land.Cells[v - 1].Country);
                    checkedPoints++;
                    if (!near.Contains(border.A) || !near.Contains(border.B))
                        off++;
                }
            long bytes = new FileInfo(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign(folder)), LandBorders.File)).Length;
            LandBorders.Lines lines = LandBorders.Of(land);
            Console.WriteLine($"    {folder}: {land.Borders.Count} borders, {land.Borders.Sum(b => b.X2.Length)} points baked ({bytes / 1024.0:0.0} KB), {lines.Points} drawn "
                              + $"(rounded in {lines.BuildMs:0.0} ms); {checkedPoints} points between two belligerents checked, {off} off");
            // (A point on a tiny island part or a corner may miss one side's cell: a few in a thousand.)
            Assert.True(checkedPoints > 50 && off <= checkedPoints / 50, $"{folder}: the borders where the countries' cells meet ({off} of {checkedPoints} off)");
            Assert.True(bytes < 64 * 1024 && lines.BuildMs < 100, $"{folder}: small and quick ({bytes} bytes, {lines.BuildMs:0} ms)");
        }
        LandMap gap = Land(Gap);
        bool Between(string a, string b) => gap.Borders.Any(x => x.A == a && x.B == b || x.A == b && x.B == a);
        Assert.True(Between("East Germany", "West Germany") && Between("West Germany", "Czechoslovakia") && Between("Czechoslovakia", "USSR"),
                    "the inner German border, the Czech borders, the USSR's");
        Assert.True(Between("Switzerland", "Italy") && Between("Norway", "Sweden") && Between("Austria", "Switzerland"), "neutral borders too");
    }

    // (A damaged bake never stops a campaign: a file cut short, a cell's country or a neighbour out of range, are each an
    // InvalidDataException (or the IOException of a file cut short), and a sim over such a campaign starts without its land map, a warning
    // logged.)
    public static void ADamagedBakeIsRefusedNotFatal()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dcm_land_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string source = Path.GetDirectoryName(TestPaths.Campaign(Gap));
            // (Cut short: half the table.)
            byte[] table = File.ReadAllBytes(Path.Combine(source, LandMap.TableFile));
            File.WriteAllBytes(Path.Combine(dir, LandMap.TableFile), table.Take(table.Length / 2).ToArray());
            File.Copy(Path.Combine(source, LandMap.RasterFile), Path.Combine(dir, LandMap.RasterFile), true);
            Refused(dir, "cut short");
            // (A cell whose country isn't in the list, then one whose neighbour isn't a cell.)
            LandMap good = LandMap.Load(source);
            foreach (string damage in new[] { "country", "neighbour" })
            {
                var map = new LandMap { Grid = good.Grid, Col0 = good.Col0, Row0 = good.Row0, Cols = good.Cols, Rows = good.Rows, CampaignHash = "x", CountriesHash = "x",
                                        HeightmapHash = "x", BordersHash = "x", ToolHash = "x" };
                map.Countries.Add(new LandCountry { Name = "Here", Side = "blue" });
                var cell = new LandCell { Q = 0, R = 0, Country = damage == "country" ? "Nowhere" : "Here", StartSide = "blue", LandPixels = 1 };
                map.Add(cell);
                if (damage == "neighbour")
                    cell.Neighbours = new[] { new LandCell { Index = 7, Id = "9,9" } };
                LandMap.Write(dir, map, new int[good.Cols * good.Rows]);
                Refused(dir, damage);
            }
            // (The sim: a copy of the tests' fixture campaign beside the damaged files starts, without land, the warning given.)
            File.Copy(TestPaths.Fixture, Path.Combine(dir, "campaign.json"), true);
            CampaignDefinition definition = CampaignDefinition.Load(Path.Combine(dir, "campaign.json"));
            Heightmap heights = Heightmap.Made(definition.bounds, (lat, lon) => (short)-100);
            var catalog = new FixedCatalog();
            var sim = new CampaignSim(StateFactory.Create(definition, catalog), new NavGrid(heights, definition.bounds), catalog);
            Assert.True(sim.Land == null && sim.LandWarnings.Count == 1 && sim.LandWarnings[0].Contains("could not be read"), "the campaign starts without land: " + string.Join("; ", sim.LandWarnings));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void Refused(string dir, string damage)
    {
        try
        {
            LandMap.Load(dir);
            Assert.True(false, $"a bake with its {damage} damaged loaded");
        }
        catch (InvalidDataException)
        {
        }
        catch (IOException)
        {
        }
    }

    // (Its load time and memory measured per campaign) A load from the files (not the one kept) well within a second and 32 MB.
    public static void TheLoadIsFastAndSmall()
    {
        foreach (string folder in Playable)
        {
            string dir = Path.GetDirectoryName(TestPaths.Campaign(folder));
            Measure(dir);
            var (ms, bytes, cells, estimate) = Measure(dir);
            Assert.True(ms < 500, $"{folder}: loaded in {ms} ms");
            Assert.True(bytes < 32L << 20, $"{folder}: {bytes / 1048576.0:0.0} MB");
            if (Environment.GetEnvironmentVariable("LANDMAP_SIZES") != null)
                Console.WriteLine($"    {folder}: {cells} cells, {ms} ms, {bytes / 1048576.0:0.0} MB measured, {estimate / 1048576.0:0.0} MB estimated");
        }
    }

    // (A load alone: nothing of it kept past the measure.)
    private static (long Ms, long Bytes, int Cells, long Estimate) Measure(string dir)
    {
        long before = GC.GetTotalMemory(true);
        var timer = Stopwatch.StartNew();
        LandMap land = LandMap.Load(dir);
        long ms = timer.ElapsedMilliseconds;
        long bytes = GC.GetTotalMemory(true) - before;
        GC.KeepAlive(land);
        return (ms, bytes, land.Cells.Count, land.Bytes);
    }

    // (Rework H1b-2: H1's fronts are the land war's regions on these cells) Each region of each campaign holds land cells (its centre's),
    // and every division of its order of battle stands on a land cell or within 30 nm of one.
    public static void TheRegionsLieOnTheLandMap()
    {
        foreach (string folder in Playable)
        {
            CampaignDefinition definition = Definition(folder);
            LandMap land = Land(folder);
            foreach (LandRegionDefinition region in definition.Regions)
            {
                int cells = land.Cells.Count(c => region.Contains(c.Centre.Lat, c.Centre.Lon));
                Assert.True(cells >= 5, $"{folder} {region.id}: {cells} land cells");
                foreach (DivisionDefinition d in region.divisions)
                    Assert.True(land.NearestCell(d.at[0], d.at[1], 30) != null, $"{folder} {region.id}: {d.name} on land");
                if (Environment.GetEnvironmentVariable("LANDMAP_SIZES") != null)
                    Console.WriteLine($"    {folder} {region.id}: {cells} cells");
            }
        }
    }
}
