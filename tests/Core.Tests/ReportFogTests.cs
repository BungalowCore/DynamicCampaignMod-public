using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.23, players (F6): under the fog of war the battle report listed enemy groups never seen and named every enemy loss by its
// type, an aircraft with its callsign. Now: "'Unidentified submarine / ship / aircraft' unless identified, plus a fixed
// line under fog: 'Only what we saw is listed; other enemy forces may have been about'"; counts, value and points still add up.
internal static class ReportFogTests
{
    // DESRON 15 against four enemy groups: the Frunze Group held as a contact, not identified; the East Sea Fleet Destroyer
    // Flotilla identified; the Kamchatka submarines and the Minsk Group never seen. Lost: a Frunze ship, an East Sea ship, a
    // Kamchatka submarine and a DESRON ship.
    private sealed class Fight
    {
        public CampaignSim Sim;
        public BattlePlan Plan;
        public HashSet<string> Destroyed;
        public TaskForce Desron, Frunze, EastSea, Kamchatka, Minsk;
        public int FrunzeShips, EastSeaShips;
    }

    private static Fight Battle(bool fog)
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = fog);
        TaskForce Named(string name) => sim.State.TaskForces.First(t => t.Name == name);
        var f = new Fight
        {
            Sim = sim, Desron = Named("DESRON 15"), Frunze = Named("Frunze Group"), EastSea = Named("East Sea Fleet Destroyer Flotilla"),
            Kamchatka = Named("Kamchatka Submarine Flotilla"), Minsk = Named("Minsk Group"),
        };
        f.Plan = new BattlePlan { Engagement = new Engagement { Id = 901, Point = new GeoPoint(30, 150), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
        foreach (TaskForce t in new[] { f.Desron, f.Frunze, f.EastSea, f.Kamchatka, f.Minsk })
            foreach (Hull hull in t.Ships)
                f.Plan.Units.Add(new BattleUnit
                {
                    Tag = $"t{hull.Id}", SideId = t.SideId, UnitIni = hull.UnitIni, Kind = sim.Catalog.IsSubmarine(hull.UnitIni) ? BattleUnitKind.Submarine : BattleUnitKind.Ship,
                    TaskForce = t, Hull = hull, GroupName = t.Name, GroupId = t.Id,
                });
        f.FrunzeShips = f.Frunze.Ships.Count;
        f.EastSeaShips = f.EastSea.Ships.Count;
        f.Destroyed = new HashSet<string> { $"t{f.Frunze.Ships[1].Id}", $"t{f.EastSea.Ships[0].Id}", $"t{f.Kamchatka.Ships[0].Id}", $"t{f.Desron.Ships[0].Id}" };
        SideIntel intel = sim.State.IntelOf("blue");
        intel.Contacts.Clear();
        intel.Contacts[f.Frunze.Id] = new Contact { MoverId = f.Frunze.Id, Kind = ContactKind.Surface, Count = f.FrunzeShips, LastSeen = sim.State.Now, Position = f.Frunze.Position };
        intel.Contacts[f.EastSea.Id] = new Contact { MoverId = f.EastSea.Id, Kind = ContactKind.Surface, Count = f.EastSeaShips, Identified = true, LastSeen = sim.State.Now, Position = f.EastSea.Position };
        return f;
    }

    // Under the fog: the groups held as contacts (the identified one by name, the other as its contact reads) and the submarine
    // destroyed, unseen until then; not the Minsk Group, never seen. The losses not identified by their kind; the fog line.
    public static void TheReportListsOnlyTheEnemySeen()
    {
        Fight f = Battle(fog: true);
        string frunzeType = f.Frunze.Ships[1].UnitIni, eastSeaType = f.EastSea.Ships[0].UnitIni;
        int desron = f.Desron.Ships.Count;
        f.Sim.Battles.Apply(f.Plan, f.Destroyed, 1);
        BattleReport report = f.Sim.State.Reports.Last();
        List<string> present = report.Enemy.Present;
        Assert.True(present.SequenceEqual(new[] { $"Unidentified surface group, {f.FrunzeShips} ships", $"{f.EastSea.Name}: {f.EastSeaShips} ships", "Submarine contact" }),
                    $"the groups seen: {string.Join(" / ", present)}");
        Assert.True(present.All(p => !p.Contains(f.Frunze.Name) && !p.Contains(f.Kamchatka.Name) && !p.Contains(f.Minsk.Name)), "no name of a group not identified");
        Assert.True(report.Enemy.Lost.SequenceEqual(new[] { "Unidentified ship", eastSeaType, "Unidentified submarine" }) && frunzeType != "Unidentified ship",
                    $"the losses: {string.Join(" / ", report.Enemy.Lost)}");
        Assert.True(report.Fog && report.Player.Present.Single() == $"{f.Desron.Name}: {desron} ships" && report.Player.Lost.Count == 1,
                    $"ours as ever: {string.Join(" / ", report.Player.Present)}");
    }

    // (0.23) A submarine group held as a surface contact (seen surfaced, Detection.Surfaced) is listed as that contact
    // reads, as on the briefing and the DEPLOY tab: "Unidentified surface group", not "Submarine contact", which told what it was.
    public static void AGroupIsListedAsItsContactReads()
    {
        Fight f = Battle(fog: true);
        int boats = f.Kamchatka.Ships.Count;
        f.Sim.State.IntelOf("blue").Contacts[f.Kamchatka.Id] = new Contact { MoverId = f.Kamchatka.Id, Kind = ContactKind.Surface, Count = boats, LastSeen = f.Sim.State.Now,
                                                                            Position = f.Kamchatka.Position };
        f.Sim.Battles.Apply(f.Plan, f.Destroyed, 1);
        List<string> present = f.Sim.State.Reports.Last().Enemy.Present;
        Assert.True(present.Contains(ContactBriefing.Unidentified(ContactKind.Surface, boats)) && !present.Contains("Submarine contact"),
                    $"as its contact reads: {string.Join(" / ", present)}");
    }

    // Without the fog: every group by name, every loss by type, no fog line (the report as before 0.23).
    public static void WithoutFogTheReportListsEveryGroup()
    {
        Fight f = Battle(fog: false);
        int kamchatka = f.Kamchatka.Ships.Count, minsk = f.Minsk.Ships.Count;
        string[] lost = { f.Frunze.Ships[1].UnitIni, f.EastSea.Ships[0].UnitIni, f.Kamchatka.Ships[0].UnitIni };
        f.Sim.Battles.Apply(f.Plan, f.Destroyed, 1);
        BattleReport report = f.Sim.State.Reports.Last();
        Assert.True(report.Enemy.Present.SequenceEqual(new[] { $"{f.Frunze.Name}: {f.FrunzeShips} ships", $"{f.EastSea.Name}: {f.EastSeaShips} ships",
                                                               $"{f.Kamchatka.Name}: {kamchatka} ships", $"{f.Minsk.Name}: {minsk} ships" }),
                    $"every group: {string.Join(" / ", report.Enemy.Present)}");
        Assert.True(report.Enemy.Lost.SequenceEqual(lost) && !report.Fog, $"by type, no fog line: {string.Join(" / ", report.Enemy.Lost)}");
    }

    // The same battle with the fog on and off: the same counts, value, points, renown and war figures; only the names differ.
    public static void FogDoesNotChangeTheScore()
    {
        Fight fogged = Battle(fog: true), clear = Battle(fog: false);
        fogged.Sim.Battles.Apply(fogged.Plan, fogged.Destroyed, 1);
        clear.Sim.Battles.Apply(clear.Plan, clear.Destroyed, 1);
        BattleReport a = fogged.Sim.State.Reports.Last(), b = clear.Sim.State.Reports.Last();
        foreach (string side in new[] { "blue", "red" })
        {
            SideResult x = a.Sides[side], y = b.Sides[side];
            Assert.True(x.Lost.Count == y.Lost.Count && x.ValueLost == y.ValueLost && x.ValueDestroyed == y.ValueDestroyed && x.Points == y.Points
                        && x.Renown == y.Renown && x.Victory == y.Victory,
                        $"{side}: {x.Lost.Count}/{y.Lost.Count} lost, value {x.ValueLost}/{y.ValueLost}, {x.Points}/{y.Points} points, {x.Renown}/{y.Renown} renown");
        }
        Assert.True(a.Enemy.Lost.Count == 3 && a.Enemy.ValueLost > 0, "(the enemy's losses all counted)");
        Assert.True(fogged.Sim.State.War.TheirLosses == clear.Sim.State.War.TheirLosses && fogged.Sim.State.War.OurLosses == clear.Sim.State.War.OurLosses
                    && fogged.Sim.State.PointsOf("blue") == clear.Sim.State.PointsOf("blue") && fogged.Sim.State.RenownOf("blue") == clear.Sim.State.RenownOf("blue"),
                    "the war's figures, points and renown alike");
    }

    // Aircraft, defences ashore and carriers' aircraft under the fog: an enemy flight never identified is "Unidentified aircraft"
    // without its callsign, an identified one by type and callsign; a defence ashore always by type; a carrier's aircraft lost by
    // type only once a carrier flying it is identified. Nothing of the enemy seen: "None seen".
    public static void AnUnseenUnitDestroyedIsNamedAsDecided()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true, new FixedCatalog { AviationCruisers = true });
        SideIntel intel = sim.State.IntelOf("blue");
        intel.Contacts.Clear();
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15"), minsk = sim.State.TaskForces.First(t => t.Name == "Minsk Group");
        var plan = new BattlePlan { Engagement = new Engagement { Id = 902, Point = new GeoPoint(30, 150), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.Add(new BattleUnit { Tag = "b1", SideId = "blue", UnitIni = desron.Ships[0].UnitIni, Kind = BattleUnitKind.Ship, TaskForce = desron, Hull = desron.Ships[0], GroupName = desron.Name, GroupId = desron.Id });
        Flight Raid(string name) => new Flight { Id = sim.State.NextId(), Name = name, SideId = "red", UnitIni = "wp_tu-22m2" };
        Flight raid = Raid("Raid 1"), bears = Raid("Bear 1");
        foreach (var (flight, tag) in new[] { (raid, "r1"), (raid, "r2"), (bears, "k1") })
            plan.Units.Add(new BattleUnit { Tag = tag, SideId = "red", UnitIni = flight.UnitIni, Kind = BattleUnitKind.Aircraft, Flight = flight, GroupName = flight.Name, GroupId = flight.Id });
        plan.Units.Add(new BattleUnit { Tag = "l1", SideId = "red", UnitIni = "wp_sam_test", Kind = BattleUnitKind.Land, GroupName = "Vladivostok defences", GroupId = -100000, BaseId = "vladivostok" });
        plan.Units.Add(new BattleUnit { Tag = "m1", SideId = "red", UnitIni = minsk.Ships[0].UnitIni, Kind = BattleUnitKind.Ship, TaskForce = minsk, Hull = minsk.Ships[0], GroupName = minsk.Name, GroupId = minsk.Id });
        intel.Contacts[bears.Id] = new Contact { MoverId = bears.Id, Kind = ContactKind.Air, Count = 1, Identified = true, LastSeen = sim.State.Now };
        var destroyed = new HashSet<string> { "r1", "k1", "l1" };
        var wing = new List<(string, string)> { ("red", "wp_yak-38") };
        BattleReport Report() => Scoring.Report(plan, destroyed, 1, sim.Catalog, "here", true, airWingLost: wing, sight: Scoring.SightOf(sim.State, plan, destroyed));

        BattleReport report = Report();
        Assert.True(report.Enemy.Lost.SequenceEqual(new[] { "Unidentified aircraft", "wp_tu-22m2 (Bear 1)", "wp_sam_test", "Unidentified aircraft" }),
                    $"the raid's bomber by its kind, the Bear by type and callsign, the defence by type, the Kiev's Yak-38 unseen: {string.Join(" / ", report.Enemy.Lost)}");
        Assert.True(report.Enemy.Present.SequenceEqual(new[] { "Unidentified aircraft, 1", "Bear 1: 1 aircraft", "Vladivostok defences: 1 land unit" }),
                    $"only the bomber destroyed of the raid, no callsign; the Minsk Group not seen: {string.Join(" / ", report.Enemy.Present)}");
        Assert.True(report.Enemy.Lost.Concat(report.Enemy.Present).All(l => !l.Contains("Raid 1")), "no callsign of a flight not identified");
        intel.Contacts[minsk.Id] = new Contact { MoverId = minsk.Id, Kind = ContactKind.Surface, Count = minsk.Ships.Count, Identified = true, LastSeen = sim.State.Now };
        Assert.True(Report().Enemy.Lost.Last() == "wp_yak-38 (air wing)", "its carrier identified: the Yak-38 by type");

        // A surprise: nothing of the enemy seen, nothing destroyed.
        intel.Contacts.Clear();
        plan.Units.RemoveAll(u => u.Kind == BattleUnitKind.Land);
        destroyed.Clear();
        wing.Clear();
        report = Report();
        Assert.True(report.Enemy.Present.SequenceEqual(new[] { Scoring.NoneSeen }) && report.Enemy.Lost.Count == 0 && report.Fog, $"none seen: {string.Join(" / ", report.Enemy.Present)}");
        Assert.True(Scoring.Report(plan, destroyed, 1, sim.Catalog, "here", true).Enemy.Present.Count == 3, "(without a sight: all of it, as an air strike's report)");
    }

    // The words of a contact not identified, the same on the briefing, the DEPLOY tab and the report.
    public static void TheUnidentifiedWordingIsShared()
    {
        Assert.True(ContactBriefing.Unidentified(ContactKind.Surface, 4) == "Unidentified surface group, 4 ships"
                    && ContactBriefing.Unidentified(ContactKind.Surface, 1) == "Unidentified surface group, 1 ship"
                    && ContactBriefing.Unidentified(ContactKind.Air, 4) == "Unidentified aircraft, 4"
                    && ContactBriefing.Unidentified(ContactKind.Submarine, 2) == "Submarine contact", "the wording");
        string root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "UI"));
        string deploy = File.ReadAllText(Path.Combine(root, "Contact", "DeploymentViewModel.cs"));
        Assert.True(deploy.Contains("ContactBriefing.Unidentified(contact.Kind, contact.Count)") && !deploy.Contains("\"Unidentified surface group,"), "the DEPLOY tab's the same");
    }

    // The report shows the fog line under the enemy's column; the Guide says what the report lists under the fog.
    public static void TheReportAndTheGuideSayOnlyWhatWeSaw()
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "UI"));
        string xaml = File.ReadAllText(Path.Combine(root, "Report", "BattleReport.xaml")), model = File.ReadAllText(Path.Combine(root, "Report", "BattleReportViewModel.cs"));
        Assert.True(xaml.Contains("Text=\"{Binding EnemyFog}\" Visibility=\"{Binding EnemyFogVisibility}\"") && model.Contains("report.Fog ? Scoring.FogLine"), "the line under the enemy's column");
        // ((The Guide's rewrite) The Guide quotes the line by Scoring.FogLine itself.)
        string guide = GuideText.Code();
        Assert.True(guide.Contains("{Core.Sim.Scoring.FogLine}") && guide.Contains("\\\"Unidentified submarine\\\"") && guide.Contains("\\\"None seen\\\""),
                    "the Guide's report under the fog");
    }
}
