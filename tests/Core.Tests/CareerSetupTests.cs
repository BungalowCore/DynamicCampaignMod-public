using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework M1f-2) What the reworked Career setup screen derives, pure: the service record's
// typed fields (Sim/CareerRecord: the record name, the US grade, the seeded file number, the reputation line), each start's briefing from the
// campaign's own starting forces and sectors (Sim/CareerBrief: no situation is written for the starts, so nothing may be invented), the
// group's balance dots (Sim/CareerForce) and the Orders step's chart frame (Sim/StartMap.ChartFrame: no pin under the briefing card).
internal static class CareerSetupTests
{
    private static readonly string[] Campaigns = { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" };
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Load(string id) =>
        Definitions.TryGetValue(id, out CampaignDefinition d) ? d : Definitions[id] = CampaignDefinition.Load(TestPaths.Campaign(id));

    public static void TheRecordIsTyped()
    {
        Assert.True(CareerRecord.RecordName("Gary Gentry", false) == "GENTRY, Gary", CareerRecord.RecordName("Gary Gentry", false));
        Assert.True(CareerRecord.RecordName("Hayashida Hiroshi", true) == "HAYASHIDA, Hiroshi", "family first");
        Assert.True(CareerRecord.RecordName("John Paul Jones", false) == "JONES, John Paul" && CareerRecord.RecordName("Nelson", false) == "NELSON"
                    && CareerRecord.RecordName("  ", false) == PlayerCommander.Unnamed.ToUpperInvariant(), "several given names; one word; none");
        Assert.True(CareerRecord.Grade("usn", 0) == "O-6" && CareerRecord.Grade("usn", PlayerCommander.AdmiralRank) == "O-10" && CareerRecord.Grade("soviet", 0) == null,
                    "the US grades only");
        Assert.True(CareerRecord.RankWithGrade("Captain", "usn", 0) == "Captain (O-6)" && CareerRecord.RankWithGrade("Kapitan 1-go ranga", "soviet", 0) == "Kapitan 1-go ranga",
                    "the grade beside the title, or the title alone");
        string file = CareerRecord.FileNumber("Gary Gentry", "usn");
        Assert.True(Regex.IsMatch(file, @"^\d{3}-\d{2}-\d{4}$") && file == CareerRecord.FileNumber("gary gentry ", "usn") && file != CareerRecord.FileNumber("Gary Gentry", "rn"),
                    $"the file number seeded by name and navy: {file}");
    }

    // (The reputation line generated from name, branch and trait: simple templates, a few variants) Every trait and branch: the
    // family name in it, a sentence in quotes, no "region"; the variants used across names.
    public static void TheReputationIsGenerated()
    {
        CommanderBook book = Load("east_asia_1985").commanders;
        Assert.True(PlayerCommander.Traits(book).Count > 20, "(the mod's traits)");
        var lines = new HashSet<string>();
        foreach (TraitDefinition trait in PlayerCommander.Traits(book))
            foreach (PlayerCommander.Background background in PlayerCommander.Backgrounds)
                foreach (string name in new[] { "Gary Gentry", "Robert Stroud", "Anne Holloway", "James Harlan" })
                {
                    string line = CareerRecord.Reputation("Capt.", name, false, background.Id, trait);
                    string family = name.Split(' ')[1];
                    Assert.True(line.StartsWith("\"") && line.EndsWith(".\"") && line.Contains(family) && !Regex.IsMatch(line, @"\bregion", RegexOptions.IgnoreCase), line);
                    Assert.True(trait.kind != CommanderBook.Flaw || !line.Contains("school"), $"a flaw is no school: {line}");
                    lines.Add(Regex.Replace(line, family, "X"));
                }
        Assert.True(lines.Count > PlayerCommander.Traits(book).Count * 2, $"the variants ({lines.Count} lines)");
        Assert.True(CareerRecord.Reputation("Adm.", "Hayashida Hiroshi", true, "aviator", null).Contains("Adm. Hayashida"), "family first; no trait");
        Assert.True(PlayerCommander.Backgrounds.All(b => b.Branch != null && b.Effect.StartsWith("+1 crew step") && b.SuitsShort.StartsWith("Suits")), "the branch cards' lines");
    }

    // (Derived honestly from what exists) Every start of the three campaigns: the enemy at sea only the enemy's forces deployed at
    // sea within 300 nm, the air threat the enemy's squadrons within 500 nm, the friendly cover the side's own within 300 nm; at most four
    // chips, each from them; the situation line and the paragraph written; the sector the baked map's, with its fleet.
    public static void TheBriefingIsDerived()
    {
        int enemies = 0, sectors = 0;
        foreach (string id in Campaigns)
        {
            CampaignDefinition d = Load(id);
            var catalog = new CareerStartsTests.StartsCatalog(d);
            SectorMap map = SectorMap.For(d);
            foreach (string nation in CareerStarts.Nations(d))
                foreach (CareerStartDefinition start in CareerStarts.For(d, nation))
                {
                    CareerBrief.Brief brief = CareerBrief.Of(d, catalog, start, nation, map == null ? null : (lat, lon) => map.SectorAt(lat, lon));
                    string sideId = CareerStarts.SideOf(d, nation).id;
                    var at = StartMap.PointOf(d, start).Value;
                    var here = new GeoPoint(at.Lat, at.Lon);
                    string where = $"{id} {start.id} {nation}";
                    Assert.True(brief.Situation.Length > 10 && brief.Text.Length > 20 && brief.Chips.Count <= CareerBrief.ChipsMost, $"{where}: {brief.Situation} / {brief.Chips.Count} chips");
                    foreach (CareerBrief.Group g in brief.EnemyAtSea)
                    {
                        ForceDefinition force = d.forces.First(f => f.name == g.Name && f.at != null && f.side != sideId);
                        Assert.True(g.Nm <= CareerBrief.SeaNm + 1e-6 && System.Math.Abs(GeoPoint.DistanceNm(here, new GeoPoint(force.at[0], force.at[1])) - g.Nm) < 1e-6, $"{where}: {g.Name} at {g.Nm:0} nm");
                    }
                    foreach (CareerBrief.Group g in brief.FriendlyAtSea)
                        Assert.True(g.Nm <= CareerBrief.CoverNm + 1e-6 && d.forces.Any(f => f.name == g.Name && f.side == sideId), $"{where}: friendly {g.Name}");
                    Assert.True(brief.EnemyAir.All(s => s.Nm <= CareerBrief.AirNm + 1e-6) && brief.FriendlyAir.All(s => s.Nm <= CareerBrief.CoverNm + 1e-6), $"{where}: the squadrons' reach");
                    // ((The fog: areas only) No enemy group's name or class in what the player reads: surface groups counted,
                    // submarines only "reported", a direction and a band; aircraft by type within a band; one rough area a group, off it but near
                    // it, the same each visit.)
                    string read = string.Join(" | ", new[] { brief.Situation, brief.Text, brief.EnemyCell, brief.AirCell }.Concat(brief.Chips));
                    foreach (CareerBrief.Group g in brief.EnemyAtSea)
                        Assert.True(!read.Contains(g.Name) && g.Classes.All(c => !read.Contains(c.Class)), $"{where}: {g.Name} named in \"{read}\"");
                    Assert.True(brief.Chips.All(c => Regex.IsMatch(c, @"^(\d+ surface groups?|submarines reported|nothing reported.*|.+ within (100|200|300|400|500) nm)$")),
                                $"{where}: the chips ({string.Join(", ", brief.Chips)})");
                    Assert.True(brief.SurfaceGroups == brief.EnemyAtSea.Count(g => !g.Submarine) && brief.Submarines == brief.EnemyAtSea.Any(g => g.Submarine)
                                && brief.Areas.Count == brief.SurfaceGroups + (brief.Submarines ? 1 : 0),
                                $"{where}: the counts and areas (one zone for all the submarines, M1f-3)");
                    Assert.True(brief.Areas.Take(brief.SurfaceGroups).All(a => a.RadiusNm >= CareerBrief.AreaLeastNm && a.RadiusNm <= CareerBrief.AreaLeastNm + CareerBrief.AreaSpreadNm
                                                     && brief.EnemyAtSea.Any(g => !g.Submarine && GeoPoint.DistanceNm(new GeoPoint(a.Lat, a.Lon), new GeoPoint(g.Lat, g.Lon)) <= CareerBrief.AreaOffsetNm + 1)),
                                $"{where}: each surface area near a group, rough");
                    List<CareerBrief.Group> boats = brief.EnemyAtSea.Where(g => g.Submarine).ToList();
                    var boatsMiddle = new GeoPoint(boats.Count == 0 ? 0 : boats.Average(g => g.Lat), boats.Count == 0 ? 0 : boats.Average(g => g.Lon));
                    Assert.True(boats.Count == 0 || brief.Areas.Skip(brief.SurfaceGroups).All(a => a.RadiusNm >= CareerBrief.AreaLeastNm && a.RadiusNm <= CareerBrief.SubAreaMostNm
                                && GeoPoint.DistanceNm(new GeoPoint(a.Lat, a.Lon), boatsMiddle) <= CareerBrief.AreaOffsetNm + 1
                                && (a.RadiusNm >= CareerBrief.SubAreaMostNm - 1e-9 || boats.All(g => GeoPoint.DistanceNm(new GeoPoint(a.Lat, a.Lon), new GeoPoint(g.Lat, g.Lon)) <= a.RadiusNm + 1e-6))),
                                $"{where}: the submarines' zone round their middle, every boat in it (unless capped)");
                    CareerBrief.Brief again = CareerBrief.Of(d, catalog, start, nation, map == null ? null : (lat, lon) => map.SectorAt(lat, lon));
                    Assert.True(again.Text == brief.Text && again.Areas.Select(a => (a.Lat, a.Lon, a.RadiusNm)).SequenceEqual(brief.Areas.Select(a => (a.Lat, a.Lon, a.RadiusNm))),
                                $"{where}: the same report each visit");
                    Assert.True(brief.EnemyAtSea.Count == 0 || Regex.IsMatch(brief.Situation, @"reported (to the [a-z-]+|all round you), within (100|150|200|300) nm\.$"), $"{where}: {brief.Situation}");
                    Assert.True(brief.EnemyCell != null && brief.AirCell != null && brief.CoverCell != null, $"{where}: the three cells always filled");
                    Assert.True((brief.Sector == null) == (brief.SectorCell == null) && (brief.Sector == null || d.sectors.Any(s => s.name == brief.Sector)), $"{where}: the sector {brief.Sector}");
                    Assert.True(!Regex.IsMatch(brief.Text + brief.Situation, @"\bregion", RegexOptions.IgnoreCase), $"{where}: no region");
                    enemies += brief.EnemyAtSea.Count;
                    if (brief.Sector != null)
                        sectors++;
                }
        }
        Assert.True(enemies > 0 && sectors > 10, $"enemy groups found ({enemies}), sectors named ({sectors})");
        // (Pacific 1985's Tokara start: the Midway group at sea 130 nm north-east, on the same side.)
        CampaignDefinition pacific = Load("east_asia_1985");
        CareerBrief.Brief tokara = CareerBrief.Of(pacific, new CareerStartsTests.StartsCatalog(pacific), pacific.careerStarts.Start("pac_us_tokara"), "US");
        Assert.True(tokara.FriendlyAtSea.Any(g => g.Name == "CVBG Midway" && g.Bearing == "north-east") && tokara.Sector == null && tokara.SectorCell == null,
                    "a friendly group named with its bearing; no sector without the map");
        Assert.True(CareerBrief.Of(pacific, null, null, "US").Situation == "" && CareerBrief.Nm(126) == "130 nm", "no start, no briefing; distances rounded to 10 nm");
        Assert.True(CareerBrief.Band(120, new[] { 100.0, 150, 200, 300 }) == 150 && CareerBrief.Band(100, new[] { 100.0, 150 }) == 100 && CareerBrief.Band(900, new[] { 100.0, 500 }) == 500, "the bands");
        Assert.True(CareerRecord.Article("Adams") == "an" && CareerRecord.Article("Knox") == "a" && CareerRecord.Article("ASW specialist") == "an"
                    && CareerRecord.Article("SH-3") == "an" && CareerRecord.Article("F-4") == "an" && CareerRecord.Article("CG") == "a", "a or an by the sound");
    }

    // (The group's AAW/ASW/surface balance dots, the rule explained in code) The sum of the ships' ratings: 3+ one dot, 8+ two,
    // 14+ three; the role tag the best area; the note names the thinnest area and what the points still buy.
    public static void TheBalanceFollowsItsRule()
    {
        Assert.True(CareerForce.Dots(0) == 0 && CareerForce.Dots(2) == 0 && CareerForce.Dots(3) == 1 && CareerForce.Dots(8) == 2 && CareerForce.Dots(14) == 3 && CareerForce.Dots(40) == 3, "the thresholds");
        var adams = (Aaw: 6, Asuw: 2, Asw: 4);
        var knox = (Aaw: 2, Asuw: 1, Asw: 6);
        Assert.True(CareerForce.Balance(new[] { adams, knox }) == (2, 2, 1), $"an Adams and a Knox: {CareerForce.Balance(new[] { adams, knox })}");
        Assert.True(CareerForce.Balance(new (int, int, int)[0]) == (0, 0, 0), "none");
        Assert.True(CareerForce.RoleTag(adams) == CareerForce.Aaw && CareerForce.RoleTag(knox) == CareerForce.Asw && CareerForce.RoleTag((0, 5, 5)) == CareerForce.Asw
                    && CareerForce.RoleTag((0, 0, 0)) == null, "the best area, ties AAW, ASW, ASuW");
        Assert.True(CareerForce.BalanceNote((2, 2, 1), 2, 70, "a Knox (76)") == "Thinnest in anti-ship punch; the points left still buy a Knox (76)."
                    && CareerForce.BalanceNote((2, 3, 2), 3, 0, null) == "A balanced group; the budget takes no more."
                    && CareerForce.BalanceNote((0, 0, 0), 0, 245, null).StartsWith("Nothing picked yet"), "the notes");
        Assert.True(CareerForce.RoleInGroup("Carriers", false, (3, 3, 3)).Contains("air wing") && CareerForce.RoleInGroup("Destroyers", false, adams).StartsWith("Area air defence")
                    && CareerForce.RoleInGroup("Submarines", true, (0, 6, 4)).Contains("unseen"), "the role in the group");
    }

    // ((Rework M1g-1) The game's commander setup's two name boxes: the one name split in the navy's order and joined back; every
    // trait of the mod's in a group of its list; the game's rank insignia and navy emblems where it has them (the drawn board else); the
    // difficulty as the game's stars.
    public static void TheOfficerStepDerivesItsParts()
    {
        CommanderBook book = Load("east_asia_1985").commanders;
        foreach (TraitDefinition trait in PlayerCommander.Traits(book))
        {
            string group = CareerRecord.TraitGroup(trait.id);
            Assert.True((trait.kind == CommanderBook.Flaw ? CareerRecord.FlawGroups : CareerRecord.StrengthGroups).Contains(group), $"{trait.id} in a group of its list ({group})");
        }
        Assert.True(CareerRecord.TraitGroup("a_mods_trait") == CareerRecord.OtherGroup && CareerRecord.TraitGroup("aggressive") == "Command" && CareerRecord.TraitGroup("poor_planner") == "Staff work",
                    "the designed groups; another trait under Other");
        Assert.True(CareerRecord.InsigniaPath("usn", 0) == "ui/campaign/officer_ranks/usa/insignia_capt.png" && CareerRecord.InsigniaPath("rn", 1) == "ui/campaign/officer_ranks/uk/insignia_cdre.png"
                    && CareerRecord.InsigniaPath("bundesmarine", 0) == "ui/campaign/officer_ranks/germany/insignia_kptzs_of5.png" && CareerRecord.InsigniaPath("jmsdf", 1) == null
                    && CareerRecord.InsigniaPath("soviet", 0) == null && CareerRecord.InsigniaPath("usn", PlayerCommander.AdmiralRank) == "ui/campaign/officer_ranks/usa/insignia_adm.png"
                    && CareerRecord.InsigniaPath("usn", 9) == null, "the game's insignia, none where it has none");
        Assert.True(CareerRecord.EmblemPath("usn") == "ui/campaign/navy_emblems/usn_emblem.png" && CareerRecord.EmblemPath("bundesmarine") == "ui/campaign/navy_emblems/bundesmarine.png"
                    && CareerRecord.EmblemPath("plan") == null, "the game's emblems");
        Assert.True(CareerRecord.Stars(CareerDifficulty.Easy) == 1 && CareerRecord.Stars(CareerDifficulty.Medium) == 2 && CareerRecord.Stars(CareerDifficulty.Hard) == 3
                    && CareerRecord.Stars(null) == 2 && CareerRecord.StarsMost == 3, "the stars");
    }

    // ((Rework M1g-1: one strength and one optional flaw) Made with both, each kept only of its kind; an older character's one
    // trait read as his strength, or as his flaw when it is one; shown together; the reputation names the flaw after the strength.
    public static void TheCharacterIsAStrengthAndAnOptionalFlaw()
    {
        CampaignDefinition d = Load("east_asia_1985");
        CommanderBook book = d.commanders;
        PlayerCharacter both = PlayerCommander.Make(d, CampaignMode.Career, "US", "Gary Gentry", "surface", "aggressive", null, "poor_planner");
        Assert.True(both.Trait == "aggressive" && both.Flaw == "poor_planner", "both kept");
        Assert.True(PlayerCommander.CharacterText(book, both) == "Aggressive · Poor planner", PlayerCommander.CharacterText(book, both));
        PlayerCharacter swapped = PlayerCommander.Make(d, CampaignMode.Career, "US", "A B", "surface", "poor_planner", null, "aggressive");
        Assert.True(swapped.Trait == null && swapped.Flaw == null, "a flaw as the strength and a strength as the flaw: neither kept");
        PlayerCharacter strengthOnly = PlayerCommander.Make(d, CampaignMode.Career, "US", "A B", "surface", "cautious");
        Assert.True(strengthOnly.Trait == "cautious" && strengthOnly.Flaw == null && PlayerCommander.Flaw(book, strengthOnly) == null, "the flaw optional");
        // (Older characters: the one Trait field.)
        var oldFlaw = new PlayerCharacter { Trait = "reckless" };
        var oldStrength = new PlayerCharacter { Trait = "methodical" };
        Assert.True(PlayerCommander.Strength(book, oldFlaw) == null && PlayerCommander.Flaw(book, oldFlaw)?.id == "reckless"
                    && PlayerCommander.Strength(book, oldStrength)?.id == "methodical" && PlayerCommander.Flaw(book, oldStrength) == null, "an older character's trait read by its kind");
        Assert.True(PlayerCommander.CharacterText(book, new PlayerCharacter()) == "", "none");
        string line = CareerRecord.Reputation("Capt.", "Gary Gentry", false, "surface", book.Trait("aggressive"), book.Trait("poor_planner"));
        Assert.True(line.StartsWith("\"") && line.EndsWith(".\"") && line.Contains("Gentry") && line.Contains("though also for improvising where others plan"), line);
        Assert.True(CareerRecord.Reputation("Capt.", "Gary Gentry", false, "surface", book.Trait("aggressive"), null)
                    == CareerRecord.Reputation("Capt.", "Gary Gentry", false, "surface", book.Trait("aggressive")), "no flaw: as before");
        Assert.True(CareerRecord.Reputation("Capt.", "Gary Gentry", false, "surface", null, book.Trait("rigid")).Contains("Gentry"), "a flaw alone");
    }

    // ((Rework M1g-1: the builder's name box with Random) A navy-style name for each nation's group, the same for the same draw;
    // submarines a submarine template's; the box's text cleaned; the earlier odd brief wording gone.
    public static void TheForceStepNamesItsGroup()
    {
        foreach (string id in Campaigns)
        {
            CampaignDefinition d = Load(id);
            var catalog = new CareerStartsTests.StartsCatalog(d);
            SectorMap map = SectorMap.For(d);
            foreach (string nation in CareerStarts.Nations(d))
            {
                for (int draw = 0; draw < 60; draw += 7)
                {
                    string ships = CareerStarts.SuggestedName(d, nation, false, draw), boats = CareerStarts.SuggestedName(d, nation, true, draw);
                    Assert.True(!string.IsNullOrWhiteSpace(ships) && !ships.Contains("{") && ships == CareerStarts.SuggestedName(d, nation, false, draw)
                                && !string.IsNullOrWhiteSpace(boats) && !boats.Contains("{"), $"{id} {nation}: {ships} / {boats}");
                }
                foreach (CareerStartDefinition start in CareerStarts.For(d, nation))
                {
                    CareerBrief.Brief brief = CareerBrief.Of(d, catalog, start, nation, map == null ? null : (lat, lon) => map.SectorAt(lat, lon));
                    string read = string.Join(" | ", new[] { brief.Situation, brief.Text, brief.EnemyCell, brief.AirCell, brief.CoverCell }.Concat(brief.Chips));
                    Assert.True(!read.Contains("  ") && !brief.Situation.Contains("near;"), $"{id} {start.id}: {brief.Situation}");
                }
            }
        }
        // ((M1g-1) Never a name a group of the side starts under, case aside.)
        foreach (string id in Campaigns)
        {
            CampaignDefinition d = Load(id);
            foreach (string nation in CareerStarts.Nations(d))
            {
                HashSet<string> taken = CareerStarts.TakenNames(d, CareerStarts.SideOf(d, nation).id);
                for (int draw = 0; draw < 200; draw += 3)
                    Assert.True(!taken.Contains(CareerStarts.SuggestedName(d, nation, false, draw)) && !taken.Contains(CareerStarts.SuggestedName(d, nation, true, draw)),
                                $"{id} {nation}: a starting group's name suggested");
            }
        }
        CampaignDefinition atlantic = Load("atlantic_1972_hold_the_gap");
        string first = atlantic.forces.First(f => f.side == "blue" && !string.IsNullOrWhiteSpace(f.name)).name;
        Assert.True(CareerStarts.TakenNames(atlantic, "blue").Contains(first.ToUpperInvariant()), "taken, case aside");
        Assert.True(Enumerable.Range(0, 40).Select(i => CareerStarts.SuggestedName(atlantic, "US", false, i)).Distinct().Count() > 5, "Random draws different names");
        Assert.True(CareerStarts.CleanGroupName("  DESRON   12 ") == "DESRON 12" && CareerStarts.CleanGroupName(" ") == null
                    && CareerStarts.CleanGroupName(new string('x', 50)).Length == CareerStarts.NameMost, "the box's text cleaned");
    }

    // ((Rework M1g-1) The briefing card under the chart: no room kept on its right (BriefRoom 0).) Every nation's starts on the chart,
    // inside it; the frame inside the campaign's bounds.
    public static void TheChartKeepsThePinsClearOfTheBriefing()
    {
        foreach (string id in Campaigns)
        {
            CampaignDefinition d = Load(id);
            foreach (string nation in CareerStarts.Nations(d))
            {
                var points = CareerStarts.For(d, nation).Select(s => StartMap.PointOf(d, s)).Where(p => p != null).Select(p => p.Value).ToList();
                StartMap.Frame f = StartMap.ChartFrame(points, d.bounds);
                Assert.True(f.LonMin >= d.bounds.lonMin - 1e-6 && f.LatMin >= d.bounds.latMin - 1e-6 && f.LatMax <= d.bounds.latMax + 1e-6,
                            $"{id} {nation}: the frame {f.LonMin:0.0}-{f.LonMax:0.0} starts inside {d.bounds.lonMin}-{d.bounds.lonMax}");
                int beyond = Enumerable.Range(0, StartMap.ChartWidth).Count(x => StartMap.BeyondTheatre(f, d.bounds, x));
                Assert.True(!StartMap.BeyondTheatre(f, d.bounds, 0) && (beyond == 0) == (f.LonMax <= d.bounds.lonMax + 0.2) && beyond <= StartMap.BriefRoom,
                            $"{id} {nation}: beyond the theatre only past the bounds, under the briefing ({beyond} columns)");
                foreach (var p in points)
                {
                    (double x, double y) = StartMap.Place(f, p.Lat, p.Lon, StartMap.ChartWidth, StartMap.ChartHeight);
                    Assert.True(x >= 8 && y >= 8 && y <= StartMap.ChartHeight - 8 && x <= StartMap.ChartWidth - StartMap.BriefRoom + 8, $"{id} {nation}: a pin at {x:0},{y:0}");
                }
            }
        }
    }
}
