using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.5, A4; package A's rule sheet, rule 4, first half: kept safe, breaks off early: "a
// carrier or battleship group stays out of reach of enemy ships, known submarines and enemy air bases, and fights with her aircraft and
// missiles from range") His side's AI commanders' capital groups (AI/AlliedCapital): what they keep clear of, how they move away and say so,
// their stations, the strike from range, no back and forth, what is not theirs, the save.
internal static class AlliedCapitalTests
{
    // (The deck catalogue with one battleship type, 45,000 t: a capital ship that is no carrier. A test value, not a rule's.)
    internal sealed class BigGunCatalog : IUnitCatalog
    {
        public const string Battleship = "usn_bb_iowa", Cvs = "wp_pkr_moskva";
        private readonly CarrierAirTests.DeckCatalog _deck = new CarrierAirTests.DeckCatalog();

        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _deck.Ship(unitIni);
            if (unitIni == Battleship && spec != null)
                spec.DisplacementT = 45000;
            // (A helicopter cruiser: the CVS role, as the game's Moskva and Kiev have it.)
            if (unitIni == Cvs && spec != null)
            {
                spec.DisplacementT = 15000;
                spec.Roles.Add("CVS");
            }
            return spec;
        }

        public WeaponSpec Weapon(string ammo) => _deck.Weapon(ammo);
        public AircraftSpec Aircraft(string unitIni) => _deck.Aircraft(unitIni);
        public string DisplayName(string unitIni) => _deck.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _deck.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _deck.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _deck.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _deck.AmmoCategory(ammo);
    }

    private static CampaignDefinition _pacific;

    private static CampaignDefinition Pacific => _pacific ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // Open Pacific south of Honshu, far from every red air base.
    private static readonly GeoPoint OpenSea = new GeoPoint(30.0, 140.0);

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static void Put(TaskForce t, CampaignSim sim, GeoPoint at)
    {
        if (!t.AtSea)
            sim.Orders.Sortie(t);
        t.Position = at;
        t.Route.Clear();
        t.LeavingPortUntil = default;
    }

    private static List<string> Told(CampaignSim sim, int from) => sim.State.Messages.Skip(from).Select(m => m.Text).ToList();

    private static SideAiState Ai(CampaignSim sim) => sim.State.Command.Memory;

    // The fixture's world on the deck catalogue, red asleep with nothing at sea and its aircraft all at Yelizovo; CVBG Kitty Hawk (or, with
    // `battleship`, DESRON 15 with its first ship a battleship: a capital group with no carrier) at sea at `at`, its node on Automatic, on
    // Hold, on a free hand of its commander's.
    private static (CampaignSim Sim, TaskForce Group, CommandNode Node) Scene(GeoPoint at, bool fog = false, bool battleship = false, bool cvs = false)
    {
        var catalog = new BigGunCatalog();
        CampaignDefinition campaign = TestWorld.Campaign;
        if (fog)
        {
            campaign = CampaignDefinition.Load(TestPaths.Fixture);
            campaign.fogOfWar = true;
        }
        var sim = new CampaignSim(StateFactory.Create(campaign, catalog), TestWorld.Nav, catalog);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        foreach (Squadron squadron in sim.State.Squadrons.Where(s => s.SideId == "red"))
            squadron.BaseId = "yelizovo";
        TaskForce group = Group(sim, battleship || cvs ? "DESRON 15" : "CVBG Kitty Hawk");
        if (battleship)
        {
            group.Ships[0].UnitIni = BigGunCatalog.Battleship;
            Assert.True(!Commander.HasCarrier(sim.Catalog, group), "(a capital group with no carrier)");
        }
        if (cvs)
            group.Ships[0].UnitIni = BigGunCatalog.Cvs;
        Put(group, sim, at);
        CommandTree tree = sim.State.Command;
        CommandNode node = tree.NodeOf(group.Id);
        tree.Set(node, Automation.Automatic);
        node.Steering.Stance = Stance.Hold;
        tree.Sync(sim.State);
        return (sim, group, node);
    }

    private static string What(CampaignSim sim, TaskForce group) =>
        $"{Ai(sim)?.TaskOf(group.Id)?.Describe(sim.State)} / {sim.State.Command.NodeOf(group.Id)?.Doing}; lines: "
        + string.Join(" | ", sim.State.Messages.Select(m => m.Text).Where(m => !m.StartsWith("Sitrep") && m.Length < 300).TakeLast(8));

    // (Rule 4: "keeps 150 nm from enemy surface groups ... now applies to every capital group and reads the commander's truth view"; A1: "for an
    // enemy his side does NOT hold, no name, class, strength or exact position"; carriers keep 150 nm, battleship groups fight as
    // before) A carrier group 110 nm from the Minsk Group, which his side holds no contact on: it opens the range to past 150 nm, said once as
    // A1's intelligence report, no name; its Doing begins "opening the range from a reported contact". Before A4 a carrier opened the range only
    // from a contact his side held.
    public static void ACarrierGroupOpensTheRangeOnAReport()
    {
        var (sim, group, node) = Scene(OpenSea, fog: true);
        TaskForce red = Group(sim, "Minsk Group");
        Put(red, sim, GeoPoint.Offset(group.Position, 90, 110));
        sim.State.Intel.Clear();
        int told = sim.State.Messages.Count;
        sim.AI.CommandNow();
        Assert.True(Ai(sim)?.TaskOf(group.Id) is CommandMoveTask move && GeoPoint.DistanceNm(move.Point, red.Position) >= CommandRules.CarrierStandOffNm,
                    $"it opens the range past 150 nm ({What(sim, group)})");
        Assert.True(node.Doing?.StartsWith("opening the range from a reported contact") == true, $"its Doing ({node.Doing})");
        string where = Commander.IntelWhere(sim.State, red.Position);
        List<string> lines = Told(sim, told);
        Assert.True(lines.Count(m => m == $"{group.Name} ({Commanders.TitleOr(sim.State, node)}): opening the range on an intelligence report of a contact {where}.") == 1,
                    $"said once as a report ({string.Join(" | ", lines)})");
        Assert.True(lines.All(m => !m.Contains(red.Name)), "no name");
        // (A round on, the same cause: nothing said again.)
        told = sim.State.Messages.Count;
        sim.State.Now = sim.State.Now.AddMinutes(30);
        Ai(sim).Tasks.RemoveAll(t => t.MoverId == group.Id);
        sim.AI.CommandNow();
        Assert.True(Told(sim, told).All(m => !m.StartsWith(group.Name + " (")), $"not said twice ({string.Join(" | ", Told(sim, told))})");
    }

    // (Fights as before) A battleship group (no deck): a weak enemy surface group 80 nm off, held, it intercepts it at
    // even odds as before A4 (no stand-off); a held submarine contact 30 nm off, it keeps clear of it; every red regiment at Knevichi, a patrol
    // 120 nm off it is refused or drawn short of the air's cut.
    public static void ABattleshipGroupFightsAsBefore()
    {
        var (sim, group, node) = Scene(OpenSea, battleship: true);
        TaskForce red = Group(sim, "Minsk Group");
        Commander c = sim.AI.Commander;
        while (red.Ships.Count > 1 && !CommandRules.Accepts(Stance.Hold, c.Strength(group), c.Strength(red)))
            red.Ships.RemoveAt(0);
        Put(red, sim, GeoPoint.Offset(group.Position, 90, 80));
        Assert.True(CommandRules.Accepts(Stance.Hold, c.Strength(group), c.Strength(red)), $"(even odds: {c.Strength(group):0} to {c.Strength(red):0})");
        sim.AI.CommandNow();
        Assert.True(Ai(sim)?.TaskOf(group.Id) is CommandChaseTask chase && chase.TargetId == red.Id, $"it intercepts him, no stand-off ({What(sim, group)})");

        var (boat, bb, bbNode) = Scene(OpenSea, battleship: true);
        TaskForce kilo = Group(boat, "Sovgavan Submarine Brigade");
        Put(kilo, boat, GeoPoint.Offset(bb.Position, 45, 30));
        boat.AI.CommandNow();
        Assert.True(Ai(boat)?.TaskOf(bb.Id) is CommandMoveTask { KeepingClear: true } clear && clear.Why.StartsWith("keeping clear of a submarine contact")
                    && GeoPoint.DistanceNm(clear.Point, kilo.Position) >= DynamicCampaignMod.Core.Sim.Lanes.CorridorNm, $"it keeps clear of the held boat ({What(boat, bb)})");

        GeoPoint knevichi = new GeoPoint(43.40, 132.15);
        var (air, big, bigNode) = Scene(SeaOff(knevichi, 120, 135, 150, 120, 165), battleship: true);
        foreach (Squadron s in air.State.Squadrons.Where(s => s.SideId == "red"))
            s.BaseId = "knevichi";
        Assert.True(Threat(air, big.Position) >= RouteDanger.Gauntlet, "(past the air's cut there)");
        bool fits = air.AI.PlayerCommander.CapitalPatrolFits(air.AI.PlayerCommander.ViewFor(air.AI.View("blue"), bigNode), air.AI.Context, bigNode, big, big.Position, Missions.AreaNm, out GeoPoint place);
        Assert.True(!fits || Threat(air, place) < RouteDanger.Gauntlet, $"the air's cut holds for it ({Threat(air, place):0.00})");
    }

    // (Hunts submarines) A helicopter cruiser group (the CVS role) in the Sea of Japan on Automatic, a Kilo 60 nm
    // off it, held: its sector gives it the hunt, and while it holds it no submarine contact moves it (not the Kilo, nor a second boat 30 nm
    // off). A fleet carrier in its place takes no submarine hunt.
    public static void AHelicopterCruiserHuntsSubmarines()
    {
        (CampaignSim, TaskForce, CommandNode) Sector(bool cvs)
        {
            var catalog = new BigGunCatalog();
            CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Fixture);
            campaign.fleets = Pacific.fleets;
            campaign.sectors = Pacific.sectors;
            campaign.fogOfWar = false;
            var sim = new CampaignSim(StateFactory.Create(campaign, catalog), TestWorld.Nav, catalog);
            sim.Weather.Sample = (p, utc) => default;
            sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
            sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
            foreach (Squadron s in sim.State.Squadrons.Where(s => s.SideId == "red"))
                s.BaseId = "yelizovo";
            sim.State.Sectors = SectorMap.For(Pacific);
            CommandTree tree = sim.State.Command;
            tree.Sync(sim.State);
            foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null).ToList())
                tree.AssignToSector(sim.State, t.Id, null);
            foreach (CommandNode b in tree.Nodes.Where(n => n.Level == CommandLevel.Base))
                tree.Set(b, Automation.Manual);
            TaskForce group = Group(sim, cvs ? "DESRON 15" : "CVBG Kitty Hawk");
            if (cvs)
                group.Ships[0].UnitIni = BigGunCatalog.Cvs;
            GeoPoint at = new GeoPoint(39.5, 134.5);
            Put(group, sim, at);
            CommandNode sector = tree.SectorAt(sim.State, at);
            tree.AssignToSector(sim.State, group.Id, sector.SectorId);
            sector.Steering.Stance = Stance.Hold;
            CommandTree.PlayerSteers(sector, CommandRules.StanceKey);
            tree.Set(sector, Automation.Automatic);
            tree.Sync(sim.State);
            tree.NodeOf(group.Id).ReassignedAt = default;
            Put(Group(sim, "Sovgavan Submarine Brigade"), sim, GeoPoint.Offset(at, 0, 60));
            return (sim, group, tree.NodeOf(group.Id));
        }
        var (sim, cruiser, node) = Sector(cvs: true);
        TaskForce kilo = Group(sim, "Sovgavan Submarine Brigade");
        Assert.True(Commander.HasCarrier(sim.Catalog, cruiser), "(a helicopter cruiser group)");
        sim.AI.CommandNow();
        Assert.True(node.Job == $"{Commander.InterceptJob}{kilo.Id}", $"its sector gives it the hunt ({node.Job}; {What(sim, cruiser)})");
        TaskForce second = Group(sim, "Kamchatka Submarine Flotilla");
        Put(second, sim, GeoPoint.Offset(cruiser.Position, 180, 30));
        for (int i = 0; i < 4; i++)
        {
            sim.Advance(sim.State.Now.AddMinutes(30));
            if (sim.State.PendingEngagement != null)
                break;
            Assert.True(!(Ai(sim)?.TaskOf(cruiser.Id) is CommandMoveTask { KeepingClear: true }) && node.Doing?.Contains("submarine contact") != true,
                        $"round {i + 1}: on its hunt, no submarine moves it ({node.Job}; {What(sim, cruiser)})");
        }

        var (carrierSim, hawk, hawkNode) = Sector(cvs: false);
        carrierSim.AI.CommandNow();
        Assert.True(hawkNode.Job?.StartsWith(Commander.InterceptJob) != true, $"a fleet carrier takes no submarine hunt ({hawkNode.Job})");

        // (A free helicopter cruiser group (a free hand, no sector) that meets a held boat 40 nm off hunts it
        // itself (its chase), not backing away first; on a lane cover it keeps clear of it as a carrier does.)
        var (free, own, ownNode) = Scene(OpenSea, cvs: true);
        // (Three escorts with her, as a carrier's commander wants before he chases: Steering.CarrierEscorts.)
        TaskForce more = Group(free, "Escort Flotilla 2");
        own.Ships.AddRange(more.Ships.Take(2));
        more.Ships.RemoveRange(0, 2);
        TaskForce boat = Group(free, "Sovgavan Submarine Brigade");
        Put(boat, free, GeoPoint.Offset(own.Position, 45, 40));
        free.AI.CommandNow();
        Assert.True(Ai(free)?.TaskOf(own.Id) is CommandChaseTask hunt && hunt.TargetId == boat.Id, $"free: it hunts the boat ({What(free, own)})");
    }

    // The fixture's world with East Asia's fleets and sectors on the deck catalogue, red asleep with nothing at sea, its aircraft at Yelizovo,
    // his bases under his direct control, no group of ours under a sector; `names` at sea at `at` (the first made a battleship group with
    // `battleship`), under the sector there, which is on Automatic on `stance`.
    private static (CampaignSim Sim, CommandNode Sector) SectorWorld(GeoPoint at, Stance stance, bool battleship, params string[] names)
    {
        var catalog = new BigGunCatalog();
        CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Fixture);
        campaign.fleets = Pacific.fleets;
        campaign.sectors = Pacific.sectors;
        campaign.fogOfWar = false;
        var sim = new CampaignSim(StateFactory.Create(campaign, catalog), TestWorld.Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        foreach (Squadron s in sim.State.Squadrons.Where(s => s.SideId == "red"))
            s.BaseId = "yelizovo";
        sim.State.Sectors = SectorMap.For(Pacific);
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        foreach (CommandNode b in tree.Nodes.Where(n => n.Level == CommandLevel.Base))
            tree.Set(b, Automation.Manual);
        CommandNode sector = tree.SectorAt(sim.State, at);
        for (int i = 0; i < names.Length; i++)
        {
            TaskForce group = Group(sim, names[i]);
            if (i == 0 && battleship)
                group.Ships[0].UnitIni = BigGunCatalog.Battleship;
            Put(group, sim, GeoPoint.Offset(at, 90 * i, 10 * i));
            tree.AssignToSector(sim.State, group.Id, sector.SectorId);
        }
        sector.Steering.Stance = stance;
        CommandTree.PlayerSteers(sector, CommandRules.StanceKey);
        tree.Set(sector, Automation.Automatic);
        tree.Sync(sim.State);
        foreach (string name in names)
            tree.NodeOf(Group(sim, name).Id).ReassignedAt = default;
        return (sim, sector);
    }

    // (A2's edge bar for the decks' groups alone.) A battleship group alone in the Sea of Japan on Attack,
    // where the side toward the enemy comes first: it takes that station (a battleship group fights as before); a carrier group there does not
    // (RegionCommandTests.ACapitalGroupKeepsOffTheEnemysSide).
    public static void ABattleshipGroupMayTakeTheEnemysSide()
    {
        GeoPoint off = new GeoPoint(35.97, 135.38);
        var (sim, sector) = SectorWorld(off, Stance.Attack, true, "DESRON 15");
        sim.AI.CommandNow();
        CommandNode node = sim.State.Command.NodeOf(Group(sim, "DESRON 15").Id);
        Assert.True(node.Job == $"{Commander.PatrolJob}edge:0", $"the side toward the enemy ({node.Job}; {node.Doing})");
    }

    // (Forward, where safe.) The Sea of Japan on Hold (its bases' approaches come first), Kitty Hawk and
    // a small group (a single of Escort Flotilla 2) at sea off Maizuru: the carrier takes a lane or the middle, the station farthest toward the
    // enemy that passes for her, the small group a base's approaches. With the order as before she took an approach. Then the Frunze Group moves
    // back and forth every half hour between 5 and 35 nm past what her station's box needs kept (150 nm plus its orbit) for twelve hours (the
    // second past the 30 nm more a new station needs): she keeps her station throughout.
    public static void ACarrierPatrolsForwardWhereSafe()
    {
        GeoPoint off = new GeoPoint(35.97, 135.38);
        var (sim, sector) = SectorWorld(off, Stance.Hold, false, "CVBG Kitty Hawk", "Escort Flotilla 2");
        sim.AI.CommandNow();
        TaskForce hawk = Group(sim, "CVBG Kitty Hawk"), small = Group(sim, "Escort Flotilla 2");
        CommandNode node = sim.State.Command.NodeOf(hawk.Id), smallNode = sim.State.Command.NodeOf(small.Id);
        string station = Commander.PatrolStation(node.Job);
        Console.WriteLine($"    Kitty Hawk: {node.Job} ({node.Doing}); the small group: {smallNode.Job}");
        Assert.True(station != null && (station.StartsWith("lane:") || station == "middle"), $"a lane or the middle ({node.Job}; {node.Doing})");
        Assert.True(Commander.PatrolStation(smallNode.Job)?.StartsWith("approach:") == true, $"the small group the approaches ({smallNode.Job})");
        GeoPoint at = node.Work.Point;
        string job = node.Job;
        double keep = CommandRules.CarrierStandOffNm + Missions.AreaOf(node.Work) * Math.Sqrt(2);
        TaskForce frunze = Group(sim, "Frunze Group");
        DateTime start = sim.State.Now, until = start.AddHours(12);
        while (sim.State.Now < until)
        {
            int half = (int)((sim.State.Now - start).TotalMinutes / 30);
            Put(frunze, sim, GeoPoint.Offset(at, 0, half % 2 == 0 ? keep + 35 : keep + 5));
            sim.Advance(sim.State.Now.AddMinutes(10));
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
            Assert.True(node.Job == job, $"{sim.State.Now:HH:mm}: her station kept ({node.Job}; {node.Doing})");
        }
    }

    // (The effect kept out of AlliedSurgeTests, shown plainly.) An allied carrier beside him: CVBG Kitty Hawk on her
    // commander's free hand 35 nm off his own group (DESRON 15 under his direct control), the Frunze Group coming at them from 200 nm beyond her
    // (put 5 nm nearer her each step, 30 kn of map time: the enemy's commander asleep). She opens to 150 nm off it with one line, and her air wing strikes it
    // ("standing off Frunze Group; her air wing strikes.", a flight really launched). The timeline is printed: hours, her distance from him and
    // from the enemy, her Doing, the lines she says. (Theatre Commander: in Career every group outside his post answers to its own superior and
    // the Career's allied war moves it, and its lines are not his: CVBG Midway beside him there was sent home by her commander, then damaged.)
    // (He closes 4 nm every 10 minutes, 24 kn of map time: slower than she sails. At her own speed she could only hold the range, not open it.)
    // ((She withdraws his way and keeps striking) She falls back behind his group (the far side of it
    // from the enemy), never by a way that passes inside the enemy's 150 nm (as he is when she picks it; his nearest after she turns printed),
    // and she ends on the far side of his group, not 300 nm away; while he keeps coming her wing strikes him again without the 24 h wait (the
    // first strike "standing off ...", the next the plain "air strike on ..."). The column "behind him" is the angle at his group between her
    // and the enemy: 180° is straight behind him. (At 30 kn, his own speed, printed only: ACarrierBesideHimAtHerSpeed.)
    private const double RedStepNm = 4;

    public static void ACarrierBesideHimStandsOffAndStrikes()
    {
        var r = BesideHim(RedStepNm);
        Assert.True(r.Stood, "she opens the range from Frunze Group");
        Assert.True(r.TurnedAt >= CommandRules.CarrierStandOffNm, $"she turns before he crosses her 150 nm ({r.TurnedAt:0} nm)");
        // (No longer asserted: she withdraws toward his group, not straight away, so a
        // pursuer at 24 kn closes inside her 150 nm (to the pair's contact ring, about 130 nm); printed.)
        Console.WriteLine($"    (printed only) at 24 kn: nearest after she turns {r.ClosestAfter:0} nm");
        // (What is promised now: never still a round with him inside 150 nm, no way out longer than 1.3 x its straight
        // line, on her way to port within a round once he is inside 150 nm and still closing (the port named truly), no zigzag.)
        AssertWatch(r.Watch);
        // (Every port shown in her Doing was named in a line of hers.)
        foreach (string port in r.PortsShown)
            Assert.True(r.Lines.Any(m => m.StartsWith(r.Name + " (") && (m.Contains($", making for {port}") || m.Contains($"; home to {port} "))),
                        $"the port in her Doing ({port}) was named in a line ({string.Join(" | ", r.Lines.Where(m => m.StartsWith(r.Name + " (")))})");
        Console.WriteLine($"    ports shown in her Doing: {string.Join(", ", r.PortsShown)}; her lines: {string.Join(" | ", r.Lines.Where(m => m.StartsWith(r.Name + " (")))}");
        Console.WriteLine($"    she ends {r.EndFromRed:0} nm from the enemy, {r.EndFromHim:0} nm from his group ({r.Watch.Summary})");
        // ((Rule 2) One line for the turn, one at most for the port decision.)
        Assert.True(r.Lines.Count(m => m.StartsWith(r.Name + " (") && m.Contains("opening the range from Frunze Group") && !m.Contains(", making for ") && !m.Contains("; home to ")) == 1
                    && r.Lines.Count(m => m.StartsWith(r.Name + " (") && m.Contains(", making for ")) <= 1,
                    $"one line as she opens the range ({string.Join(" | ", r.Lines.Where(m => m.StartsWith(r.Name)))})");
        Assert.True(r.Lines.Any(m => m.StartsWith(r.Name + " (") && m.Contains("opening the range from Frunze Group") && m.Contains("falling back behind DESRON 15")),
                    "the line says she falls back behind his group");
        Assert.True(r.Lines.Count(m => m.EndsWith(": standing off Frunze Group; her air wing strikes.")) == 1 && r.Launched,
                    $"her wing strikes him, said once and flown (launched {r.Launched}; {string.Join(" | ", r.Lines.Where(m => m.Contains("strike")))})");
    }

    public static void ACarrierBesideHimAtHerSpeed()
    {
        var r = BesideHim(5);
        Console.WriteLine($"    (printed only) at 30 kn: nearest after she turns {r.ClosestAfter:0} nm, strikes said {r.Lines.Count(m => m.Contains("strike"))}; {r.Watch.Summary}");
        AssertWatch(r.Watch);
    }

    private sealed class BesideHimRun
    {
        public string Name;
        public bool Stood, Launched;
        public double TurnedAt, ClosestAfter = double.MaxValue, EndFromRed, HisFromRed, EndFromHim;
        public List<string> Lines;
        public KeptWatch Watch;
        public readonly HashSet<string> PortsShown = new HashSet<string>(StringComparer.Ordinal);
    }

    // (What a kept-safe carrier now promises, watched step by step against one enemy group: never still more than
    // a round with him inside 150 nm; no way out longer than Commander.ReachMargin (1.3) times its straight line (by the nav grid from where
    // she is when it is given, 5 nm of slack for the grid); once he is inside 150 nm and still closing, on her way to port within a round
    // (four 10-minute steps) with the port named truly; and no zigzag: the bearing to where her route ends changes by more than 60 degrees
    // from one round to the next only with a decision of hers (a line about her, or her task or her port changed).)
    private sealed class KeptWatch
    {
        public int Still, StillMost, Closing, ClosingMost, Rounds, Heard = -1, Ways;
        public DateTime LastPlan;
        public GeoPoint? RoundFrom, LastPoint;
        public double? Heading;
        public string Decision;
        public double PrevRange = double.MaxValue, LongestWay;
        public readonly List<string> Faults = new List<string>(), Log = new List<string>();
        public string Summary => $"longest still {StillMost * 10} min, ways out {Ways} (longest {LongestWay:0.00} x straight), closing inside 150 nm before making for port {ClosingMost * 10} min, rounds {Rounds}";
    }

    private static void Watch(CampaignSim sim, TaskForce her, TaskForce enemy, KeptWatch w, GeoPoint before)
    {
        CampaignState state = sim.State;
        if (w.Heard < 0)
            w.Heard = state.Messages.Count;
        double range = GeoPoint.DistanceNm(her.Position, enemy.Position);
        AiTask task = Ai(sim)?.TaskOf(her.Id);
        w.Still = her.AtSea && GeoPoint.DistanceNm(before, her.Position) < 0.5 && range < CommandRules.CarrierStandOffNm ? w.Still + 1 : 0;
        w.StillMost = Math.Max(w.StillMost, w.Still);
        if (w.Still > 3)
            w.Faults.Add($"{state.Now:HH:mm} still {w.Still * 10} min with him {range:0} nm off");
        if (task is CommandMoveTask { KeepingClear: true } m && (w.LastPoint == null || GeoPoint.DistanceNm(m.Point, w.LastPoint.Value) > 1))
        {
            w.LastPoint = m.Point;
            w.Ways++;
            List<GeoPoint> path = sim.Orders.Nav.FindPath(her.Position, m.Point);
            double straight = GeoPoint.DistanceNm(her.Position, m.Point), length = 0;
            if (path != null && path.Count > 0)
            {
                length = GeoPoint.DistanceNm(her.Position, path[0]);
                for (int i = 1; i < path.Count; i++)
                    length += GeoPoint.DistanceNm(path[i - 1], path[i]);
            }
            if (straight > 1)
                w.LongestWay = Math.Max(w.LongestWay, length / straight);
            if (length > Commander.ReachMargin * straight + 5)
                w.Faults.Add($"{state.Now:HH:mm} a way out of {length:0} nm for {straight:0} nm straight");
        }
        bool closing = her.AtSea && range < CommandRules.CarrierStandOffNm && range < w.PrevRange - 0.5;
        w.Closing = task is ReturnTask { KeptClearOf: > 0 } || !her.AtSea ? 0 : closing ? w.Closing + 1 : 0;
        w.ClosingMost = Math.Max(w.ClosingMost, w.Closing);
        if (w.Closing > 4)
            w.Faults.Add($"{state.Now:HH:mm} he inside 150 nm and closing ({range:0} nm) for {w.Closing * 10} min, she not making for port");
        w.PrevRange = range;
        List<string> lines = state.Messages.Skip(w.Heard).Select(x => x.Text).ToList();
        foreach (string line in lines.Where(x => x.StartsWith(her.Name + " (") && x.Contains(", making for ")))
        {
            string named = line.Substring(line.LastIndexOf(", making for ", StringComparison.Ordinal) + ", making for ".Length).TrimEnd('.');
            if (named != "port" && named != state.Base(her.DestinationPortId)?.name)
                w.Faults.Add($"{state.Now:HH:mm} named {named}, heading for {state.Base(her.DestinationPortId)?.name ?? "none"}");
        }
        if (Ai(sim) is SideAiState ai && ai.NextPlan != w.LastPlan)
        {
            w.LastPlan = ai.NextPlan;
            w.Rounds++;
            // (Her heading here is the bearing to where her route ends: the way there may wind round a coast, the end is what she decided.)
            if (her.AtSea && her.Route.Count > 0 && GeoPoint.DistanceNm(her.Position, her.Route[her.Route.Count - 1].Point) > 3)
            {
                double heading = GeoPoint.BearingDeg(her.Position, her.Route[her.Route.Count - 1].Point);
                // (A decision: a line about her, or her task's kind or her port changed since the last round: a way home led round him, the return
                // dropped once clear, a new way out.)
                string decision = $"{task?.GetType().Name}|{her.DestinationPortId}";
                bool said = lines.Any(x => x.Contains(her.Name) && !x.StartsWith("Contact:")) || decision != w.Decision;
                if (w.Heading is double was && Off(heading, was) > 60 && !said)
                    w.Faults.Add($"{state.Now:HH:mm} heading for her route's end {was:0} -> {heading:0} with no decision of hers");
                w.Heading = heading;
                w.Log.Add($"{state.Now:HH:mm} {heading:0}° {task?.Describe(state) ?? "no task"} (route {her.Route.Count}, to {(her.Route.Count > 0 ? GeoPoint.BearingDeg(her.Position, her.Route[her.Route.Count - 1].Point).ToString("0") : "-")}°, {range:0} nm off him)");
            }
            w.RoundFrom = her.Position;
            w.Heard = state.Messages.Count;
            w.Decision = $"{task?.GetType().Name}|{her.DestinationPortId}";
        }
    }

    private static void AssertWatch(KeptWatch w) =>
        Assert.True(w.Faults.Count == 0, $"what she promises ({w.Summary}): {string.Join("; ", w.Faults.Take(6))} || rounds: {string.Join(" | ", w.Log)}");

    private static BesideHimRun BesideHim(double redStepNm)
    {
        var (sim, hawk, node) = Scene(new GeoPoint(27.5, 125.0));
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        bool Open(GeoPoint p) => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM);
        TaskForce his = Group(sim, "DESRON 15");
        GeoPoint beside = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(hawk.Position, i * 15, 35)).First(Open);
        Put(his, sim, beside);
        tree.Set(tree.NodeOf(his.Id), Automation.Manual);
        tree.Sync(state);
        double away = GeoPoint.BearingDeg(his.Position, hawk.Position);
        TaskForce red = Group(sim, "Frunze Group");
        Put(red, sim, Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(hawk.Position, away + i * 15, 200)).First(Open));
        var hulls = new HashSet<int>(hawk.Ships.Select(h => h.Id));
        int told = state.Messages.Count, heard = told;
        var run = new BesideHimRun { Name = hawk.Name, Watch = new KeptWatch() };
        int strikes = 0;
        var flown = new HashSet<AirMissionTask>();
        var timeline = new List<string>();
        DateTime t0 = state.Now, until = t0.AddHours(8);
        while (state.Now < until)
        {
            if (red.AtSea && GeoPoint.DistanceNm(red.Position, hawk.Position) > 40)
            {
                red.Position = GeoPoint.Offset(red.Position, GeoPoint.BearingDeg(red.Position, hawk.Position), redStepNm);
                red.Route.Clear();
            }
            GeoPoint before = hawk.Position;
            sim.Advance(state.Now.AddMinutes(10));
            Watch(sim, hawk, red, run.Watch, before);
            // (Every port her Doing shows she is making for.)
            if (node.Doing is string doing && doing.Contains(", making for ") && doing.Substring(doing.LastIndexOf(", making for ", StringComparison.Ordinal) + ", making for ".Length) is string shown && shown != "port")
                run.PortsShown.Add(shown);
            double range = GeoPoint.DistanceNm(hawk.Position, red.Position);
            foreach (AirMissionTask t in state.Command.Memory?.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Strike && hulls.Contains(t.CarrierHullId) && t.MoverId != 0) ?? Enumerable.Empty<AirMissionTask>())
                if (flown.Add(t))
                    strikes++;
            run.Launched |= strikes > 0;
            bool standing = state.Command.Memory?.TaskOf(hawk.Id) is CommandMoveTask { KeepingClear: true, FromId: var from } && from == red.Id;
            if (standing && !run.Stood)
                run.TurnedAt = range;
            run.Stood |= standing;
            if (run.Stood)
                run.ClosestAfter = Math.Min(run.ClosestAfter, range);
            if ((state.Now - t0).TotalMinutes % 30 < 1)
            {
                List<string> said = state.Messages.Skip(heard).Select(m => m.Text)
                    .Where(m => m.StartsWith(hawk.Name + " (") || hawk.Ships.Any(h => h.Name != null && m.StartsWith(h.Name + " (") && !m.Contains("airborne") && !m.Contains("returning") && !m.Contains("landed"))).ToList();
                heard = state.Messages.Count;
                double behind = Math.Abs(((GeoPoint.BearingDeg(his.Position, hawk.Position) - GeoPoint.BearingDeg(his.Position, red.Position)) % 360 + 540) % 360 - 180);
                timeline.Add($"      {(state.Now - t0).TotalHours,4:0.0} h  from him {GeoPoint.DistanceNm(hawk.Position, his.Position),4:0} nm  behind him {behind,3:0}°  from {red.Name} {range,4:0} nm  [{node.Doing}]  {string.Join(" | ", said)}");
            }
            if (state.PendingEngagement != null)
                TestWorld.Pass(sim);
            if (!red.AtSea || red.Ships.Count == 0)
                break;
        }
        run.EndFromRed = GeoPoint.DistanceNm(hawk.Position, red.Position);
        run.HisFromRed = GeoPoint.DistanceNm(his.Position, red.Position);
        run.EndFromHim = GeoPoint.DistanceNm(hawk.Position, his.Position);
        Console.WriteLine($"    {hawk.Name} beside him, {red.Name} coming at them at {redStepNm * 6:0} nm an hour; she turns at {run.TurnedAt:0} nm, nearest after {run.ClosestAfter:0} nm, strikes flown {strikes}:");
        foreach (string row in timeline)
            Console.WriteLine(row);
        run.Lines = state.Messages.Skip(told).Select(m => m.Text).ToList();
        return run;
    }

    // ((1.0.5, A4: what guards a base whose only group is a carrier) CVBG Kitty Hawk alone in the Sea of Japan,
    // 20 nm off Maizuru, its bases' commanders on Automatic; the Frunze Group 150 nm off and coming at Maizuru at 24 kn for 8 h, the sector on
    // Hold. Since dc8acc46 a deck's group takes no guard against a surface group (CapitalJob): she does not guard. With the coast behind her
    // she may sail round between the pair's contact ring and 150 nm; cornered, she makes for port (never sitting still).
    // Before the route check she sailed west past him at 24 nm. What acts is printed each half hour: her place, job and
    // Doing, any guard of Maizuru, the strikes flown on him and from where (her deck or a field), the timed attacks (A3).
    public static void ACarrierAloneAtAThreatenedBase()
    {
        GeoPoint maizuru = new GeoPoint(35.48, 135.38);
        var (sim, sea) = SectorWorld(GeoPoint.Offset(maizuru, 0, 20), Stance.Hold, false, "CVBG Kitty Hawk");
        CommandTree tree = sim.State.Command;
        maizuru = sim.State.Position(sim.State.Base("maizuru"));
        foreach (CommandNode b in tree.Nodes.Where(n => n.Level == CommandLevel.Base))
            tree.Set(b, Automation.Automatic);
        TaskForce hawk = Group(sim, "CVBG Kitty Hawk");
        Put(hawk, sim, GeoPoint.Offset(maizuru, 0, 20));
        TaskForce red = Group(sim, "Frunze Group");
        Put(red, sim, GeoPoint.Offset(maizuru, 300, 150));
        tree.Sync(sim.State);
        var hulls = new HashSet<int>(hawk.Ships.Select(h => h.Id));
        var strikes = new HashSet<AirMissionTask>();
        bool guarded = false;
        int still = 0, stillMost = 0, searches0 = sim.AI.PlayerCommander.KeepClearSearches, rounds = 0, named = sim.State.Messages.Count;
        var watch = new KeptWatch();
        double closest = double.MaxValue;
        DateTime lastPlan = default;
        DateTime t0 = sim.State.Now;
        int heard = sim.State.Messages.Count;
        Console.WriteLine($"    {hawk.Name} alone 20 nm off Maizuru ({tree.SectorOf(tree.NodeOf(hawk.Id))?.SectorId}), {red.Name} 150 nm off coming at 24 kn:");
        while (sim.State.Now < t0.AddHours(8))
        {
            if (red.AtSea && GeoPoint.DistanceNm(red.Position, maizuru) > 20)
            {
                red.Position = GeoPoint.Offset(red.Position, GeoPoint.BearingDeg(red.Position, maizuru), 4);
                red.Route.Clear();
            }
            GeoPoint before = hawk.Position;
            sim.Advance(sim.State.Now.AddMinutes(10));
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
            Watch(sim, hawk, red, watch, before);
            CommandNode node = tree.NodeOf(hawk.Id);
            guarded |= node?.Job?.StartsWith("guard:maizuru") == true;
            // (The port named is the one she heads for.)
            AssertNamedPort(sim, hawk, sim.State.Messages.Skip(named).Select(m => m.Text));
            named = sim.State.Messages.Count;
            // (Still while he is within 150 nm and she at sea: counted in steps.)
            still = hawk.AtSea && GeoPoint.DistanceNm(hawk.Position, before) < 0.5 && GeoPoint.DistanceNm(red.Position, hawk.Position) < CommandRules.CarrierStandOffNm ? still + 1 : 0;
            stillMost = Math.Max(stillMost, still);
            if (hawk.AtSea)
                closest = Math.Min(closest, GeoPoint.DistanceNm(red.Position, hawk.Position));
            if (Ai(sim).NextPlan != lastPlan)
                (rounds, lastPlan) = (rounds + 1, Ai(sim).NextPlan);
            var from = new List<string>();
            foreach (AirMissionTask t in Ai(sim)?.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Strike && t.TargetId == red.Id && t.MoverId != 0) ?? Enumerable.Empty<AirMissionTask>())
                if (strikes.Add(t))
                    from.Add(hulls.Contains(t.CarrierHullId) ? "her deck" : t.CarrierHullId != 0 ? $"deck {t.CarrierHullId}" : $"field {t.BaseId ?? "?"}");
            if ((sim.State.Now - t0).TotalMinutes % 30 < 1 || from.Count > 0)
            {
                List<string> said = sim.State.Messages.Skip(heard).Select(m => m.Text).Where(m => !m.StartsWith("Sitrep") && !m.StartsWith("Contact:") && m.Length < 300).ToList();
                heard = sim.State.Messages.Count;
                string guards = string.Join(", ", sim.State.TaskForces.Where(t => tree.NodeOf(t.Id)?.Job?.StartsWith("guard:maizuru") == true).Select(t => t.Name));
                Console.WriteLine($"      {(sim.State.Now - t0).TotalHours,4:0.0} h  him {GeoPoint.DistanceNm(red.Position, maizuru),4:0} nm off Maizuru, {GeoPoint.DistanceNm(red.Position, hawk.Position),4:0} nm off her;"
                                  + $" she {GeoPoint.DistanceNm(hawk.Position, maizuru),4:0} nm {GeoPoint.BearingDeg(maizuru, hawk.Position),3:0}° off Maizuru  job {node?.Job ?? "-"} [{node?.Doing}] ({(hawk.AtSea ? "at sea" : "in " + sim.State.Base(hawk.PortId)?.name)}; {Ai(sim)?.TaskOf(hawk.Id)?.Describe(sim.State) ?? "no task"}{(Ai(sim)?.TaskOf(hawk.Id) is CommandMoveTask mv ? $", its point {GeoPoint.DistanceNm(mv.Point, hawk.Position):0} nm on, {GeoPoint.DistanceNm(mv.Point, red.Position):0} nm from him, route end {(hawk.Route.Count > 0 ? GeoPoint.DistanceNm(hawk.Route[hawk.Route.Count - 1].Point, mv.Point).ToString("0") : "-")} nm from it, mission {hawk.Mission?.Kind.ToString() ?? "none"}, needs port {CommanderTraits.NeedsPort(sim.AI.Context, node, hawk) ?? "no"}, kept safe {sim.AI.PlayerCommander.KeptSafe(node, hawk)}" : "")})"
                                  + $"  guards [{guards}]  strikes [{string.Join(", ", from)}]  timed attacks {Ai(sim)?.Rhythm?.Attacks.Count ?? 0}  | {string.Join(" | ", said)}");
            }
        }
        Console.WriteLine($"    strikes flown on {red.Name}: {strikes.Count} ({strikes.Count(t => hulls.Contains(t.CarrierHullId))} from her deck); ships left {red.Ships.Count};"
                          + $" her air missions now: {string.Join(", ", Ai(sim)?.Tasks.OfType<AirMissionTask>().Where(t => hulls.Contains(t.CarrierHullId)).Select(t => t.Mission.ToString()) ?? Enumerable.Empty<string>())}");
        int searches = sim.AI.PlayerCommander.KeepClearSearches - searches0;
        Console.WriteLine($"    nearest he came while she was at sea {closest:0} nm; longest still with him inside 150 nm {stillMost * 10} min; way-out searches {searches} in {rounds} rounds");
        Assert.True(!guarded, "a deck's group takes no guard against a surface group");
        // (Never sitting still with him inside 150 nm (a round at most: 3 steps), and one way-out search a
        // round at most.)
        Assert.True(stillMost <= 3, $"not sitting still with him inside 150 nm ({stillMost * 10} min)");
        Assert.True(searches <= rounds + 1, $"one way-out search a round at most ({searches} in {rounds} rounds)");
        // (Rule 1 proved here: the point snapped across Honshu, reached the long way round, is refused.)
        Console.WriteLine($"    {watch.Summary}");
        AssertWatch(watch);
    }

    // (Every "..., making for <port>." line of hers just said names the port her course is set to.
    private static void AssertNamedPort(CampaignSim sim, TaskForce group, IEnumerable<string> lines)
    {
        foreach (string line in lines.Where(m => m.StartsWith(group.Name + " (") && m.Contains(", making for ")))
        {
            string named = line.Substring(line.LastIndexOf(", making for ", StringComparison.Ordinal) + ", making for ".Length).TrimEnd('.');
            Assert.True(named == "port" || named == sim.State.Base(group.DestinationPortId)?.name,
                        $"the port named is the one she heads for ({line}; heading for {sim.State.Base(group.DestinationPortId)?.name ?? "none"})");
        }
    }

    // (Cornered: CVBG Kitty Hawk on a free hand in open sea with three enemy surface groups 110 nm round her
    // (every way out passes into another's 150 nm). She makes for port (a ReturnTask, "opening the range from <enemy>, making for <port>.",
    // once), never sits still, and her commander searches a way out once a round at most; with the enemy gone she takes work again.
    public static void ACorneredCarrierMakesForPort()
    {
        var (sim, hawk, node) = Scene(new GeoPoint(30.0, 132.0));
        CampaignState state = sim.State;
        List<TaskForce> reds = state.TaskForces.Where(t => t.SideId == "red" && t.Convoy == null && t.Ships.Count > 0 && !t.Ships.All(h => sim.Catalog.IsSubmarine(h.UnitIni)))
            .OrderBy(t => t.Id).Take(3).ToList();
        Assert.True(reds.Count == 3, $"(three enemy surface groups: {reds.Count})");
        for (int i = 0; i < 3; i++)
            Put(reds[i], sim, GeoPoint.Offset(hawk.Position, 120 * i, 110));
        state.Command.Sync(state);
        int told = state.Messages.Count, searches0 = sim.AI.PlayerCommander.KeepClearSearches, rounds = 0, still = 0, stillMost = 0;
        DateTime lastPlan = default;
        sim.AI.CommandNow();
        Assert.True(Ai(sim).TaskOf(hawk.Id) is ReturnTask { KeptClearOf: > 0 }, $"cornered: she makes for port ({What(sim, hawk)})");
        // (The port named is the one she heads for; "making for port." when it is not known yet.)
        AssertNamedPort(sim, hawk, Told(sim, told));
        DateTime t0 = state.Now;
        while (state.Now < t0.AddHours(3))
        {
            // (They keep their places round her: still cornered.)
            for (int i = 0; i < 3; i++)
            {
                reds[i].Position = GeoPoint.Offset(hawk.Position, 120 * i, 110);
                reds[i].Route.Clear();
            }
            GeoPoint before = hawk.Position;
            sim.Advance(state.Now.AddMinutes(10));
            if (state.PendingEngagement != null)
                TestWorld.Pass(sim);
            still = hawk.AtSea && GeoPoint.DistanceNm(before, hawk.Position) < 0.5 ? still + 1 : 0;
            stillMost = Math.Max(stillMost, still);
            if (Ai(sim).NextPlan != lastPlan)
                (rounds, lastPlan) = (rounds + 1, Ai(sim).NextPlan);
        }
        int searches = sim.AI.PlayerCommander.KeepClearSearches - searches0;
        List<string> lines = Told(sim, told).Where(m => m.StartsWith(hawk.Name + " (")).ToList();
        Console.WriteLine($"    cornered: {string.Join(" | ", lines)}; longest still {stillMost * 10} min; way-out searches {searches} in {rounds} rounds; now {What(sim, hawk)}");
        Assert.True(lines.Count(m => m.Contains(", making for ")) == 1, $"said once ({string.Join(" | ", lines)})");
        Assert.True(!state.Messages.Any(m => m.Text.Contains("holding where she is")), "no hold any more");
        Assert.True(stillMost <= 1 || !hawk.AtSea, $"never sitting still at sea ({stillMost * 10} min)");
        Assert.True(searches <= rounds + 1, $"one way-out search a round at most ({searches} in {rounds} rounds)");
        // (The enemy gone: the return dropped, her work by the usual rules.)
        if (hawk.AtSea)
        {
            foreach (TaskForce r in reds)
                r.Position = GeoPoint.Offset(r.Position, 0, 2000);
            sim.AI.CommandNow();
            Assert.True(!(Ai(sim).TaskOf(hawk.Id) is ReturnTask { KeptClearOf: > 0 }), $"clear again: the return dropped ({What(sim, hawk)})");
        }
    }

    // ((An enemy that keeps coming) The 24 h strike wait waived only for an enemy closing on her or one she
    // sails away from: the Frunze Group held 170 nm off her and not closing keeps it (no strike from her deck within 3 h of the last); the
    // same group coming on at 24 kn does not.
    public static void TheStrikeWaitWaivedOnlyForAnEnemyThatKeepsComing()
    {
        int Strikes(bool closing)
        {
            var (sim, hawk, node) = Scene(new GeoPoint(27.5, 125.0));
            TaskForce red = Group(sim, "Frunze Group");
            double bearing = Enumerable.Range(0, 24).Select(i => i * 15.0).First(b => TestWorld.Nav.IsOpenWater(GeoPoint.Offset(hawk.Position, b, 170), NavGrid.OpenWaterDepthM));
            Put(red, sim, GeoPoint.Offset(hawk.Position, bearing, 170));
            sim.State.Command.Sync(sim.State);
            var hulls = new HashSet<int>(hawk.Ships.Select(h => h.Id));
            sim.AI.CommandNow();
            Ai(sim).Struck[red.Id] = sim.State.Now;
            Ai(sim).Tasks.RemoveAll(t => t is AirMissionTask a && a.TargetId == red.Id);
            var flown = new HashSet<AirMissionTask>();
            DateTime t0 = sim.State.Now;
            double range = 170;
            while (sim.State.Now < t0.AddHours(3))
            {
                range = closing ? Math.Max(60, range - 4) : 170;
                red.Position = GeoPoint.Offset(hawk.Position, bearing, range);
                red.Route.Clear();
                sim.Advance(sim.State.Now.AddMinutes(10));
                if (sim.State.PendingEngagement != null)
                    TestWorld.Pass(sim);
                foreach (AirMissionTask t in Ai(sim).Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Strike && t.TargetId == red.Id && hulls.Contains(t.CarrierHullId)))
                    flown.Add(t);
            }
            return flown.Count;
        }
        int passing = Strikes(false), coming = Strikes(true);
        Console.WriteLine($"    strikes from her deck within 3 h of the last: him held at 170 nm {passing}, him coming on {coming}");
        Assert.True(passing == 0, $"one passing at 170 nm and not closing keeps the 24 h wait ({passing})");
        Assert.True(coming > 0, $"one that keeps coming does not ({coming})");
    }

    // (A job's way that starts inside an enemy group's 150 nm keeps to the same floor as her way out: Kitty Hawk
    // 120 nm from the Frunze Group, a patrol 280 nm beyond him (its way straight past him) refused; the same patrol 280 nm the other way given.
    public static void AWayFromInsideHisCircleKeepsOutOfHisRing()
    {
        var (sim, hawk, node) = Scene(new GeoPoint(27.5, 125.0));
        double bearing = Enumerable.Range(0, 24).Select(i => i * 15.0).First(b => TestWorld.Nav.IsOpenWater(GeoPoint.Offset(hawk.Position, b, 400), NavGrid.OpenWaterDepthM)
                                                                                 && TestWorld.Nav.IsOpenWater(GeoPoint.Offset(hawk.Position, b, 120), NavGrid.OpenWaterDepthM)
                                                                                 && TestWorld.Nav.IsOpenWater(GeoPoint.Offset(hawk.Position, b + 180, 280), NavGrid.OpenWaterDepthM));
        TaskForce red = Group(sim, "Frunze Group");
        Put(red, sim, GeoPoint.Offset(hawk.Position, bearing, 120));
        sim.State.Command.Sync(sim.State);
        Commander c = sim.AI.PlayerCommander;
        SideView view = c.ViewFor(sim.AI.View("blue"), node);
        bool past = c.CapitalPatrolFits(view, sim.AI.Context, node, hawk, GeoPoint.Offset(hawk.Position, bearing, 400), Missions.AreaNm, out _);
        bool away = c.CapitalPatrolFits(view, sim.AI.Context, node, hawk, GeoPoint.Offset(hawk.Position, bearing + 180, 280), Missions.AreaNm, out _);
        Console.WriteLine($"    a patrol beyond him: {(past ? "given" : "refused")}; the other way: {(away ? "given" : "refused")}");
        Assert.True(!past, "its way straight past him refused");
        Assert.True(away, "the way away from him given");
    }

    // ((Rule 1) A way out that runs round land is refused: CVBG Kitty Hawk off Maizuru (the coast behind her, the
    // Pacific beyond Honshu), the Frunze Group standing 100 nm north-west of Maizuru (inside her 150 nm, not closing). Each place she is put,
    // her way out as sailed (the nav grid) is at most Commander.ReachMargin (1.3) times its straight line (without the rule, 20 nm off Maizuru,
    // she took a point across Honshu: 201 nm sailed for 111 straight).
    public static void AWayOutRoundLandIsRefused()
    {
        GeoPoint maizuru = new GeoPoint(35.48, 135.38);
        var worst = new List<string>();
        foreach (var (bearing, nm) in new[] { (0.0, 20.0), (61.0, 39.0), (21.0, 48.0), (22.0, 78.0), (26.0, 108.0) })
        {
            var (sim, sea) = SectorWorld(GeoPoint.Offset(maizuru, 0, 20), Stance.Hold, false, "CVBG Kitty Hawk");
            GeoPoint port = sim.State.Position(sim.State.Base("maizuru"));
            TaskForce hawk = Group(sim, "CVBG Kitty Hawk");
            GeoPoint at = GeoPoint.Offset(port, bearing, nm);
            if (!sim.Orders.Nav.IsOpenWater(at, NavGrid.OpenWaterDepthM))
                continue;
            Put(hawk, sim, at);
            Put(Group(sim, "Frunze Group"), sim, GeoPoint.Offset(port, 300, 100));
            sim.State.Command.Sync(sim.State);
            sim.AI.CommandNow();
            if (!(Ai(sim).TaskOf(hawk.Id) is CommandMoveTask { KeepingClear: true } m))
            {
                worst.Add($"{bearing:0}°/{nm:0} nm: {What(sim, hawk)}");
                continue;
            }
            List<GeoPoint> path = sim.Orders.Nav.FindPath(hawk.Position, m.Point);
            double straight = GeoPoint.DistanceNm(hawk.Position, m.Point), length = GeoPoint.DistanceNm(hawk.Position, path[0]);
            for (int i = 1; i < path.Count; i++)
                length += GeoPoint.DistanceNm(path[i - 1], path[i]);
            worst.Add($"{bearing:0}°/{nm:0} nm: way out {length:0} nm for {straight:0} straight ({length / straight:0.00})");
            Assert.True(length <= Commander.ReachMargin * straight + 5, $"no way out round land ({bearing:0}°/{nm:0} nm: {length:0} nm for {straight:0} straight)");
        }
        Console.WriteLine($"    {string.Join("; ", worst)}");
    }
    private static double Threat(CampaignSim sim, params GeoPoint[] way) => RouteDanger.Threat(sim.AI.Context, "blue", way);

    private static GeoPoint SeaOff(GeoPoint from, double nm, params double[] bearings) =>
        bearings.Select(b => GeoPoint.Offset(from, b, nm)).First(p => TestWorld.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));

    // (The rule: "keeps clear of enemy air bases by the danger map its routes already use (RouteDanger)")
    // Under the fog with nothing of Sakhalin looked at, a patrol 100 nm off Sokol: an unscouted field weighs what RouteDanger assumes
    // (AirfieldThreat 0.5 + AssumedAircraft / AircraftUnit = 1.5), well short of its Gauntlet: Kitty Hawk may take it where it is. Without the
    // fog, every red regiment at Knevichi: a patrol 120 nm off it is past the Gauntlet, refused there; with room to draw back (a 150 nm box) it
    // is drawn to a point short of the Gauntlet and of lower threat.
    public static void AnAirBaseIsWeighedAsItsRoutesAre()
    {
        GeoPoint sokol = new GeoPoint(47.25, 142.77), knevichi = new GeoPoint(43.40, 132.15);
        var (fog, hawk, node) = Scene(SeaOff(sokol, 100, 135, 150, 120, 165, 90), fog: true);
        fog.State.Intel.Clear();
        GeoPoint near = hawk.Position;
        Assert.True(Threat(fog, near) < RouteDanger.Gauntlet, $"(an unscouted field alone short of the Gauntlet: {Threat(fog, near):0.00})");
        SideView view = fog.AI.PlayerCommander.ViewFor(fog.AI.View("blue"), node);
        Assert.True(fog.AI.PlayerCommander.CapitalPatrolFits(view, fog.AI.Context, node, hawk, near, Missions.AreaNm, out GeoPoint place) && GeoPoint.DistanceNm(place, near) < 1,
                    "100 nm off an unscouted field: her patrol where it is (no circle)");

        var (sim, group, gNode) = Scene(SeaOff(knevichi, 120, 135, 150, 120, 165));
        foreach (Squadron s in sim.State.Squadrons.Where(s => s.SideId == "red"))
            s.BaseId = "knevichi";
        GeoPoint station = group.Position;
        double at = Threat(sim, station);
        Assert.True(at >= RouteDanger.Gauntlet, $"(every regiment at Knevichi: past the Gauntlet there, {at:0.00})");
        SideView v = sim.AI.PlayerCommander.ViewFor(sim.AI.View("blue"), gNode);
        bool small = sim.AI.PlayerCommander.CapitalPatrolFits(v, sim.AI.Context, gNode, group, station, Missions.AreaNm, out GeoPoint smallPlace);
        Assert.True(!small || Threat(sim, smallPlace) < RouteDanger.Gauntlet, $"a 40 nm box: refused, or drawn short of the Gauntlet ({Threat(sim, smallPlace):0.00})");
        sim.AI.PlayerCommander.CapitalPatrolFits(v, sim.AI.Context, gNode, group, station, Missions.Sizes.Max(), out GeoPoint drawn);
        Assert.True(GeoPoint.DistanceNm(drawn, station) > 1 && Threat(sim, drawn) < RouteDanger.Gauntlet && Threat(sim, drawn) < at,
                    $"a 150 nm box: drawn to a point short of the Gauntlet, of lower threat ({Threat(sim, drawn):0.00} against {at:0.00}, {GeoPoint.DistanceNm(drawn, station):0} nm)");
    }

    // (The fix round, item 1; "a capital group's station, patrol box ... and its way there keep out of the danger"; "the job goes to a non-capital
    // group") Misawa taken by red; Kitty Hawk in port at Ominato, DESRON 15 at Yokosuka, their sector on Automatic. Misawa empty of red aircraft,
    // Ominato's approaches pass and she takes them (no circle). Then every red regiment lands at Misawa: past the Gauntlet there, she lets the
    // station go, saying "keeping clear of the air base at Misawa AB; leaving its station." once, and plan after plan whatever work she gets is
    // short of the cut, her way there not past it. With the rule off she stays.
    public static void ACapitalStationIsNeverPastTheAirCut()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.fogOfWar = false;
        }, evenOdds: true);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        RhythmTests.AllHome(sim);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        foreach (CommandNode b in tree.Nodes.Where(n => n.Level == CommandLevel.Base))
            tree.Set(b, Automation.Manual);
        sim.State.SetOwner("misawa", "red");
        foreach (Squadron s in sim.State.Squadrons.Where(s => s.SideId == "red"))
            s.BaseId = "yelizovo";
        BaseDefinition ominato = sim.State.Base("ominato");
        string sectorId = sim.State.Sectors.SectorAt(sim.State.Position(ominato));
        CommandNode sector = tree.SectorNode(sectorId);
        TaskForce hawk = Group(sim, "CVBG Kitty Hawk"), desron = Group(sim, "DESRON 15");
        foreach (TaskForce t in new[] { hawk, desron })
        {
            BaseDefinition port = t == hawk ? ominato : sim.State.Base("yokosuka");
            t.PortId = port.id;
            t.Position = sim.State.Position(port);
            t.Route.Clear();
            tree.AssignToSector(sim.State, t.Id, sectorId);
        }
        sector.Steering.Stance = Stance.Hold;
        CommandTree.PlayerSteers(sector, CommandRules.StanceKey);
        tree.Set(sector, Automation.Automatic);
        tree.Sync(sim.State);
        foreach (TaskForce t in new[] { hawk, desron })
            tree.NodeOf(t.Id).ReassignedAt = default;
        CommandNode node = tree.NodeOf(hawk.Id);
        string approaches = $"{Commander.PatrolJob}approach:ominato:0";
        // ((A carrier is offered the stations forward first, so she does not take the approaches herself any more) Ominato's
        // approaches given to her as a held station of her sector's, Misawa empty: it passes, she keeps it (no circle).)
        hawk.Route.Clear();
        sim.Orders.Sortie(hawk);
        hawk.Position = sim.Missions.GuardPoint(ominato).Value;
        hawk.LeavingPortUntil = default;
        Assert.True(sim.Missions.Patrol(hawk, hawk.Position, Missions.AreaNm, null) == null, "(on Ominato's approaches)");
        node.Work = CommandRules.Copy(hawk.Mission);
        node.TaskedBy = sector.Id;
        node.Job = approaches;
        node.FreeHand = false;
        sim.Advance(sim.State.Now.AddMinutes(30));
        Assert.True(node.Job == approaches, $"(Misawa empty: Ominato's approaches kept, no circle: {node.Job}; {node.Doing})");
        foreach (Squadron s in sim.State.Squadrons.Where(s => s.SideId == "red"))
            s.BaseId = "misawa";
        GeoPoint off = sim.Missions.GuardPoint(ominato).Value;
        Assert.True(Threat(sim, off) >= RouteDanger.Gauntlet + RouteDanger.RiseThreat, $"(every regiment at Misawa: past the cut at Ominato's approaches, {Threat(sim, off):0.00})");
        int told = sim.State.Messages.Count;
        for (int i = 0; i < 6; i++)
        {
            sim.Advance(sim.State.Now.AddMinutes(30));
            Assert.True(node.Job != approaches, $"round {i + 1}: Ominato's approaches let go ({node.Job}; {node.Doing})");
            if (node.Work is GroupMission w && w.Point is GeoPoint p)
                Assert.True(Threat(sim, p) < RouteDanger.Gauntlet + RouteDanger.RiseThreat, $"round {i + 1}: her work short of the cut ({node.Job}, {Threat(sim, p):0.00})");
            var way = new List<GeoPoint> { hawk.Position };
            way.AddRange(hawk.Route.Select(r => r.Point));
            if (way.Count > 1 && node.Work != null)
                Assert.True(Threat(sim, way.ToArray()) < RouteDanger.Gauntlet || Threat(sim, way.ToArray()) - Threat(sim, way[0]) < RouteDanger.RiseThreat,
                            $"round {i + 1}: her way not past the cut ({Threat(sim, way.ToArray()):0.00})");
        }
        string name = sim.State.Base("misawa").name;
        Assert.True(Told(sim, told).Count(m => m == $"{hawk.Name} ({Commanders.TitleOr(sim.State, node)}): keeping clear of the air base at {name}; leaving its station.") == 1,
                    $"said once ({string.Join(" | ", Told(sim, told).Where(m => m.StartsWith(hawk.Name + " (")))})");
    }
    // (Rule 4: "of submarines its side has DETECTED (an undetected boat stays a threat, as the enemy must find his boats)") Kitty Hawk under the
    // fog, a Kilo 40 nm off her: not held, she does nothing about it; once his side holds it as a contact, she keeps clear (past Lanes.CorridorNm,
    // 50 nm), said once, placed as the contact is.
    public static void AHeldSubmarineIsAvoidedAnUnfoundOneIsNot()
    {
        var (sim, group, node) = Scene(OpenSea, fog: true);
        TaskForce kilo = Group(sim, "Sovgavan Submarine Brigade");
        Put(kilo, sim, GeoPoint.Offset(group.Position, 45, 40));
        sim.State.Intel.Clear();
        sim.AI.CommandNow();
        Assert.True(!(Ai(sim)?.TaskOf(group.Id) is CommandMoveTask) && node.Doing?.Contains("submarine") != true, $"an unfound boat: nothing ({What(sim, group)})");
        sim.State.IntelOf("blue").Contacts[kilo.Id] = new Contact { MoverId = kilo.Id, Kind = ContactKind.Submarine, Position = kilo.Position, LastSeen = sim.State.Now, Count = kilo.Ships.Count, SideId = "red" };
        int told = sim.State.Messages.Count;
        sim.State.Now = sim.State.Now.AddMinutes(30);
        sim.AI.CommandNow();
        string where = Commander.IntelWhere(sim.State, kilo.Position);
        Assert.True(Ai(sim)?.TaskOf(group.Id) is CommandMoveTask move && GeoPoint.DistanceNm(move.Point, kilo.Position) >= DynamicCampaignMod.Core.Sim.Lanes.CorridorNm,
                    $"held: she keeps clear of it ({What(sim, group)})");
        Assert.True(Told(sim, told).Count(m => m == $"{group.Name} ({Commanders.TitleOr(sim.State, node)}): keeping clear of a submarine contact {where}.") == 1,
                    $"said once ({string.Join(" | ", Told(sim, told))})");
    }

    // (Rule 4: it fights with its aircraft and missiles; a standing-off carrier still strikes) The Frunze Group 120 nm off Kitty
    // Hawk, held: she opens the range and her wing strikes it in the same round; one line, "standing off Frunze Group; her air wing strikes."
    public static void AStandingOffCarrierStillStrikes()
    {
        var (sim, group, node) = Scene(new GeoPoint(27.5, 125.0));
        TaskForce frunze = Group(sim, "Frunze Group");
        Put(frunze, sim, GeoPoint.Offset(group.Position, 90, 120));
        int told = sim.State.Messages.Count;
        sim.AI.CommandNow();
        Assert.True(Ai(sim).TaskOf(group.Id) is CommandMoveTask { FromId: var from } && from == frunze.Id, $"standing off Frunze ({What(sim, group)})");
        Assert.True(Ai(sim).Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Strike && t.TargetId == frunze.Id), "her wing strikes it");
        Assert.True(Told(sim, told).Count(m => m.EndsWith(": standing off Frunze Group; her air wing strikes.")) == 1 && Told(sim, told).All(m => !m.EndsWith("air strike on Frunze Group.")),
                    $"one line for both ({string.Join(" | ", Told(sim, told))})");
    }

    // (The brief: "No dithering: a capital group must not flip between a station and a safe point round after round"; "its way there") Kitty
    // Hawk on a job of her sector's (a patrol 500 nm east), the Frunze Group parked 80 nm off her straight way there, the job's place itself
    // clear: through the full game loop for a day she never sails into his reach and stands off at most once; her way to the job entering his
    // range, she lets the job go, saying why, instead of sailing on (with her route not looked at she sailed on until his ring opened a contact
    // with her at 129 nm).
    public static void NoBackAndForthOverManyRounds()
    {
        var (sim, group, node) = Scene(OpenSea);
        GeoPoint station = GeoPoint.Offset(group.Position, 90, 500);
        TaskForce frunze = Group(sim, "Frunze Group");
        Put(frunze, sim, GeoPoint.Offset(GeoPoint.Offset(group.Position, 90, 250), 0, 80));
        Assert.True(GeoPoint.DistanceNm(station, frunze.Position) >= CommandRules.CarrierStandOffNm + Missions.AreaNm * Math.Sqrt(2) + Commander.StandOffMarginNm,
                    "(the job's place clear of him)");
        node.TaskedBy = sim.State.Command.Root.Id;
        node.Job = $"{Commander.PatrolJob}middle:0";
        node.Work = new GroupMission { Kind = MissionKind.Patrol, Point = station, AreaNm = Missions.AreaNm };
        var standOffs = new HashSet<AiTask>();
        var trace = new List<string>();
        DateTime until = sim.State.Now.AddHours(24);
        while (sim.State.Now < until)
        {
            sim.Advance(sim.State.Now.AddMinutes(10));
            if (Ai(sim)?.TaskOf(group.Id) is CommandMoveTask { FromId: var from } move && from == frunze.Id)
                standOffs.Add(move);
            trace.Add($"{sim.State.Now:HH:mm} {GeoPoint.DistanceNm(group.Position, frunze.Position):0} {Ai(sim)?.TaskOf(group.Id)?.GetType().Name} {group.Mission?.Kind} {node.Job}");
            // (Her wing striking him from range opens contacts of its own (she fights them from her deck, Battles.Link): passed over; never one she
            // opens herself.)
            if (sim.State.PendingEngagement is Engagement contact)
            {
                Assert.True(contact.HisId != group.Id && GeoPoint.DistanceNm(group.Position, frunze.Position) > CommandRules.CarrierStandOffNm - Commander.StandOffMarginNm, $"never a contact of her own, never near him ({GeoPoint.DistanceNm(group.Position, frunze.Position):0} nm; {string.Join("; ", trace.TakeLast(14))}; {What(sim, group)})");
                TestWorld.Pass(sim);
            }
        }
        Assert.True(standOffs.Count <= 1,$"stood off once ({standOffs.Count}; {string.Join("; ", trace.Where((x, i) => i % 6 == 0))}; {What(sim, group)})");
        // (Said once in the feed; her Doing after that her air wing's, as every carrier's: BaseCommand.Doing.)
        Assert.True(node.Work == null && sim.State.Messages.Count(m => m.Text == $"{group.Name} ({Commanders.TitleOr(sim.State, node)}): opening the range from Frunze Group; leaving its station.") == 1,
                    $"the job let go, why said once ({node.Doing}; {string.Join(" | ", sim.State.Messages.Select(m => m.Text).Where(m => m.StartsWith(group.Name + " (")))})");
    }

    // (The brief: "Groups the player commands himself (Manual nodes, his own orders, operations he runs) are NEVER moved by this item") Kitty Hawk
    // under his direct control with the Frunze Group 100 nm off: nothing of her commander's. A battleship group on Automatic on a patrol of his
    // own giving, a held Kilo 30 nm off and Knevichi's regiment 200 nm off: not moved by this rule (a battleship on his mission was never kept
    // back).
    public static void HisOwnCapitalGroupsAreUntouched()
    {
        var (sim, group, node) = Scene(OpenSea);
        sim.State.Command.Set(node, Automation.Manual);
        sim.State.Command.Sync(sim.State);
        Put(Group(sim, "Frunze Group"), sim, GeoPoint.Offset(group.Position, 90, 100));
        sim.AI.CommandNow();
        Assert.True(Ai(sim)?.TaskOf(group.Id) == null && group.Route.Count == 0, $"under his direct control: untouched ({What(sim, group)})");

        GeoPoint knevichi = new GeoPoint(43.40, 132.15);
        GeoPoint at = new[] { 135.0, 150, 120, 165 }.Select(b => GeoPoint.Offset(knevichi, b, 200)).First(p => TestWorld.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
        var (own, bb, bbNode) = Scene(at, battleship: true);
        own.State.Squadrons.First(s => s.Name == "Backfire Regiment").BaseId = "knevichi";
        TaskForce kilo = Group(own, "Sovgavan Submarine Brigade");
        Put(kilo, own, GeoPoint.Offset(bb.Position, 180, 30));
        own.State.IntelOf("blue").Contacts[kilo.Id] = new Contact { MoverId = kilo.Id, Kind = ContactKind.Submarine, Position = kilo.Position, LastSeen = own.State.Now, Count = 2, SideId = "red" };
        Assert.True(own.Missions.Patrol(bb, bb.Position, Missions.AreaNm, null) == null, "(his patrol given)");
        bbNode.Work = CommandRules.Copy(bb.Mission);
        bbNode.TaskedBy = 0;
        bbNode.FreeHand = false;
        own.AI.CommandNow();
        Assert.True(!(Ai(own)?.TaskOf(bb.Id) is CommandMoveTask { KeepingClear: true }) && bbNode.Doing?.Contains("keeping clear") != true, $"on his own patrol: not moved by this rule ({What(own, bb)})");
    }

    // (The brief: "The enemy side (the game master) must behave exactly as before") The game master's commander never keeps a group safe by
    // this rule (ForPlayer), and none of his tasks is one of its moves: the Minsk Group 100 nm off a blue group, red awake, plans as before.
    public static void TheEnemysCapitalGroupsAreAsBefore()
    {
        var (sim, group, node) = Scene(OpenSea);
        TaskForce minsk = Group(sim, "Minsk Group");
        Put(minsk, sim, GeoPoint.Offset(group.Position, 90, 100));
        Assert.True(!sim.AI.Commander.KeptSafe(node, minsk) && !sim.AI.Commander.KeptSafe(node, group), "the game master's commander: never");
        Assert.True(sim.AI.PlayerCommander.KeptSafe(node, group), "(his side's: Kitty Hawk kept safe)");
        sim.AI.Memory("red").NextPlan = sim.State.Now;
        sim.AI.Memory("red").NextReact = sim.State.Now;
        sim.Advance(sim.State.Now.AddMinutes(30));
        Assert.True(!sim.AI.Memory("red").Tasks.Any(t => t is CommandMoveTask), "no move of this rule among his tasks");
    }

    // (The brief: "save and load in the middle") Kitty Hawk standing off the Frunze Group: saved and loaded, her stand-off (its enemy) and the
    // causes she has said as they were; saved again, the same.
    public static void AStandOffSavesAndLoads()
    {
        var (sim, group, node) = Scene(new GeoPoint(27.5, 125.0));
        TaskForce frunze = Group(sim, "Frunze Group");
        Put(frunze, sim, GeoPoint.Offset(group.Position, 90, 120));
        sim.AI.CommandNow();
        Assert.True(Ai(sim).TaskOf(group.Id) is CommandMoveTask { FromId: var from } && from == frunze.Id && node.Cautions.Contains($"surface:{frunze.Id}"), $"(standing off: {What(sim, group)})");
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "A4", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        Assert.True(loaded.Command.Memory.TaskOf(group.Id) is CommandMoveTask { FromId: var back } && back == frunze.Id, "her stand-off as it was");
        Assert.True(loaded.Command.NodeOf(group.Id).Cautions.SequenceEqual(node.Cautions), "her causes said as they were");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
    }

    // (The fix round, item 6: "no FindPath and no ClearPoint search for a stationary capital group on an unchanged round") The region's two
    // questions of Kitty Hawk for a patrol whose station, 250 nm off the Frunze Group, has its 150 nm box inside his reach (so it is drawn back), asked as in
    // a round: the first searches its drawn-back point and its way; a second round with nothing moved (a new view, as each round's) searches
    // neither; Frunze moved, the drawn-back point is searched again.
    public static void NoSearchOnAnUnchangedRound()
    {
        var (sim, group, node) = Scene(OpenSea);
        Commander c = sim.AI.PlayerCommander;
        GeoPoint station = GeoPoint.Offset(group.Position, 90, 200);
        TaskForce frunze = Group(sim, "Frunze Group");
        Put(frunze, sim, GeoPoint.Offset(station, 90, 250));
        SideView View() => c.ViewFor(sim.AI.View("blue"), node);
        Assert.True(c.CapitalPatrolFits(View(), sim.AI.Context, node, group, station, Missions.Sizes.Max(), out GeoPoint place) && GeoPoint.DistanceNm(place, station) > 1,
                    "(drawn back, its way clear)");
        int clears = c.ClearPointSearches, ways = c.CapitalWaySearches;
        Assert.True(clears > 0 && ways > 0, $"(searched once: {clears}, {ways})");
        for (int i = 0; i < 3; i++)
        {
            sim.State.Now = sim.State.Now.AddMinutes(30);
            c.CapitalPatrolFits(View(), sim.AI.Context, node, group, station, Missions.Sizes.Max(), out _);
        }
        Assert.True(c.ClearPointSearches == clears && c.CapitalWaySearches == ways, $"three unchanged rounds: no search ({c.ClearPointSearches - clears} drawn-back, {c.CapitalWaySearches - ways} ways)");
        Put(frunze, sim, GeoPoint.Offset(frunze.Position, 0, 30));
        c.CapitalPatrolFits(View(), sim.AI.Context, node, group, station, Missions.Sizes.Max(), out _);
        Assert.True(c.ClearPointSearches == clears + 1, $"Frunze moved: drawn back again ({c.ClearPointSearches - clears})");
    }

    // (The fix round, item 5: "a kept-safe capital group's ReturnTask must not cross the 150 nm of an enemy surface group ... when a way round
    // exists") Kitty Hawk sent home from the open Pacific, the Frunze Group 60 nm off her way to Yokosuka, halfway: through the full game loop she
    // never comes within his 150 nm and says once why her way home changed; with the rule off she sailed through him.
    public static void HerWayHomeKeepsClear()
    {
        var (sim, group, node) = Scene(OpenSea);
        sim.AI.CommandNow();
        GeoPoint yokosuka = sim.State.Position(sim.State.Base("yokosuka"));
        TaskForce frunze = Group(sim, "Frunze Group");
        double toward = GeoPoint.BearingDeg(group.Position, yokosuka);
        Put(frunze, sim, GeoPoint.Offset(GeoPoint.Offset(group.Position, toward, GeoPoint.DistanceNm(group.Position, yokosuka) / 2), toward + 90, 60));
        // (Low on fuel: home, as any group under 30 % (AiTask.NeedsPort), by her commander's own ReturnTask.)
        foreach (Hull h in group.Ships)
            h.Fuel = 0.25;
        var homeTrace = new List<string>();
        sim.State.Now = sim.State.Now.AddMinutes(30);
        sim.AI.CommandNow();
        Assert.True(Ai(sim).TaskOf(group.Id) is ReturnTask, $"(sent home: {What(sim, group)})");
        int told = sim.State.Messages.Count;
        double closest = double.MaxValue;
        DateTime until = sim.State.Now.AddHours(48);
        while (sim.State.Now < until && group.AtSea)
        {
            sim.Advance(sim.State.Now.AddMinutes(10));
            homeTrace.Add($"{sim.State.Now:dd HH:mm} {group.Position.Lat:0.0},{group.Position.Lon:0.0} r{group.Route.Count} {group.DestinationPortId} {Ai(sim).TaskOf(group.Id)?.GetType().Name}");
            if (group.AtSea)
                closest = Math.Min(closest, GeoPoint.DistanceNm(group.Position, frunze.Position));
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
        }
        Assert.True(closest >= CommandRules.CarrierStandOffNm - 1, $"never within his 150 nm on her way home ({closest:0} nm; {What(sim, group)})");
        // (In: a step on, her task over.)
        if (!group.AtSea)
            sim.Advance(sim.State.Now.AddMinutes(10));
        string line = Told(sim, told).FirstOrDefault(m => m.StartsWith($"{group.Name} (") && m.Contains("opening the range from Frunze Group; home to"));
        Assert.True(line != null && Told(sim, told).Count(m => m == line) == 1, $"said once ({string.Join(" | ", Told(sim, told).Where(m => m.StartsWith(group.Name + " (")))})");
        // (Another port "instead": she enters that one and her task ends (its PortId stays null: home, any port).)
        if (line.EndsWith(" instead."))
        {
            string portName = line.Substring(line.IndexOf("home to ", StringComparison.Ordinal) + 8).Replace(" instead.", "");
            BaseDefinition port = sim.State.Definition.bases.First(b => b.name == portName);
            Assert.True(!group.AtSea && group.PortId == port.id && !(Ai(sim).TaskOf(group.Id) is ReturnTask),
                        $"in {port.name}, her task over (at sea {group.AtSea}, in {group.PortId}, {Ai(sim).TaskOf(group.Id)?.Describe(sim.State)}; at {group.Position.Lat:0.00},{group.Position.Lon:0.00}, {GeoPoint.DistanceNm(group.Position, sim.State.Position(port)):0} nm off it, route {group.Route.Count}, bound for {group.DestinationPortId}; {string.Join("; ", homeTrace.Where((x, i) => i % 3 == 0).Take(30))})");
        }
    }

    // (The fix round, item 7: "a moving enemy that crosses the stand-off line and comes back") Kitty Hawk on a patrol of her sector's, the
    // Frunze Group moving back and forth every half hour between 140 and 240 nm off her station for twelve hours (across his 150 nm, the 207 nm her box needs
    // and the 237 nm a new station needs): her job changes at most once, she stands off at most once and says at most two lines (with the rule off,
    // the carrier stand-off of before A4 said "opening the range" each time he came back).
    public static void AMovingEnemyMakesNoBackAndForth()
    {
        var (sim, group, node) = Scene(OpenSea);
        GeoPoint station = group.Position;
        node.TaskedBy = sim.State.Command.Root.Id;
        node.Job = $"{Commander.PatrolJob}middle:0";
        Assert.True(sim.Missions.Patrol(group, station, Missions.AreaNm, null) == null, "(on her patrol)");
        node.Work = CommandRules.Copy(group.Mission);
        TaskForce frunze = Group(sim, "Frunze Group");
        int told = sim.State.Messages.Count, changes = 0;
        string job = node.Job;
        // ((She looks again on her way out and sets a new point while he still comes on) Stand-offs counted as
        // episodes, each a run of steps on a stand-off after one without, not as the tasks she sets within one.)
        var standOffs = new List<DateTime>();
        bool wasStanding = false;
        DateTime start = sim.State.Now, until = start.AddHours(12);
        while (sim.State.Now < until)
        {
            int half = (int)((sim.State.Now - start).TotalMinutes / 30);
            Put(frunze, sim, GeoPoint.Offset(station, 90, half % 2 == 0 ? 240 : 140));
            sim.Advance(sim.State.Now.AddMinutes(10));
            if (node.Job != job)
            {
                changes++;
                job = node.Job;
            }
            bool standing = Ai(sim)?.TaskOf(group.Id) is CommandMoveTask { KeepingClear: true };
            if (standing && !wasStanding)
                standOffs.Add(sim.State.Now);
            wasStanding = standing;
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
        }
        List<string> lines = Told(sim, told).Where(m => m.StartsWith(group.Name + " (")).ToList();
        Assert.True(changes <= 1 && standOffs.Count <= 1 && lines.Count <= 2, $"no back and forth: {changes} job changes, {standOffs.Count} stand-offs ({string.Join(", ", standOffs.Select(t => t.ToString("HH:mm")))}), lines: {string.Join(" | ", lines)}");
    }

    // (Forward, where safe.) East Asia 1985 for blue,
    // Pacific 1985 Red Tide for red, Hold the Gap for blue: the fog on, the enemy AWAKE (his commanders plan and move), every fleet, sector and
    // task force of his side on Automatic, three days of game time through the full game loop. Each capital group his commanders keep safe is
    // printed: its station (kind and key) at the end, its distance from its home port, its hours at sea and in port, and how often its job
    // changed. None waits for want of a clear station; none changes job more than MostChanges times. (Slow: the full loop, three days, three
    // campaigns; about half a minute on this machine. Filter: AlliedCapitalTests.OnTheRealMaps.) Each kept-safe group's nearest enemy
    // surface group in the three days is printed too, with what stood then, the range each half hour round it ("?" not held by his side,
    // "*n" sailing clear of him n nm short of her point, "c" cornered, "R" making for port cornered by him, r route points, kn, m nm sailed,
    // @ degrees off straight away), every time she was at sea inside the pair's contact ring, the contacts that opened with her in them,
    // and the cause beside each job change. (9, as measured: the Novorossiysk Group in Red Tide changes job 9
    // times in three days, each change with its cause printed: four jobs given by her sector commander (each with its line), two let go
    // opening the range from a reported contact (A1), one let go keeping clear of TG 70.2 (its line said once before, so quiet), one sector
    // reassignment with its line, one move between two stations off Cam Ranh Bay while she keeps clear of DESRON 4. Not raised again
    // without that.) ((After the bases stopped flying over submarine groups the same run went another way: 7 jobs given and
    // 4 let go for Novorossiysk, every one with its cause. The count is now of jobs GIVEN, since each let-go is the stand-off that the
    // next job answers; the bound stays 9 and is a guard against a group handed job after job, not a figure to tune to.))
    private const int MostChanges = 9;

    private static double Off(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);

    public static void OnTheRealMapsCapitalGroupsGoToSea()
    {
        foreach (var (id, side) in new[] { ("east_asia_1985", "blue"), ("pacific_1985_red_tide", "red"), ("atlantic_1972_hold_the_gap", "blue") })
        {
            CampaignDefinition d = CampaignDefinition.Load(TestPaths.Campaign(id));
            d.fogOfWar = true;
            IUnitCatalog catalog = RatingsTests.CatalogOf(d.start.Year < 1980 ? 1972 : 1985);
            var sim = new CampaignSim(StateFactory.Create(d, catalog, new StartOptions { PlayerSideId = side }), RhythmTests.Nav(id), catalog);
            sim.Weather.Sample = (p, utc) => default;
            CampaignState state = sim.State;
            state.Sectors ??= SectorMap.For(d);
            CommandTree tree = state.Command;
            tree.Sync(state);
            foreach (CommandNode n in tree.Nodes.Where(n => n.Level is CommandLevel.Fleet or CommandLevel.Sector or CommandLevel.TaskForce).ToList())
                tree.Set(n, Automation.Automatic);
            tree.Sync(state);
            Commander c = sim.AI.PlayerCommander;
            // (Its home port: the port it starts in, else its side's naval base nearest it.)
            var home = new Dictionary<int, BaseDefinition>();
            var startCapitals = state.TaskForces.Where(t => t.SideId == side && t.Ships.Any(h => BattleImportance.IsCapital(catalog, h))).Select(t => (t.Id, t.Name)).ToList();
            Console.WriteLine($"    {id} ({side}) at the start, its capital groups: {string.Join("; ", state.TaskForces.Where(t => t.SideId == side && t.Ships.Any(h => BattleImportance.IsCapital(catalog, h))).Select(t => $"{t.Name} ({string.Join(", ", t.Ships.Select(h => h.UnitIni))}){(tree.NodeOf(t.Id) is CommandNode n1 ? "" : " no node")}"))}");
            foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == side && t.Convoy == null))
                home[t.Id] = state.Base(t.PortId) ?? state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == side)
                    .OrderBy(b => GeoPoint.DistanceNm(state.Position(b), t.Position)).FirstOrDefault();
            var atSea = new Dictionary<int, double>();
            var inPort = new Dictionary<int, double>();
            var changes = new Dictionary<int, int>();
            var lastJob = new Dictionary<int, string>();
            var history = new Dictionary<int, List<string>>();
            var seen = new HashSet<int>();
            var nearestEver = new Dictionary<int, (double Nm, string What)>();
            var nearestId = new Dictionary<int, int>();
            var nearestAt = new Dictionary<int, DateTime>();
            var ranges = new Dictionary<(int, int), List<string>>();
            DateTime until = state.Now.AddDays(3);
            var prev = new Dictionary<int, GeoPoint>();
            // (Each kept-safe group's ships at the start, the contacts that opened with her in them (the test passes them:
            // no battle is fought here), and the cause beside each job change: her own and her commanders' lines about her that half hour.)
            var shipsAtStart = state.TaskForces.Where(t => t.SideId == side).ToDictionary(t => t.Id, t => t.Ships.Count);
            var contacts = new Dictionary<int, List<string>>();
            var underRing = new Dictionary<int, List<string>>();
            var jobHours = new Dictionary<int, double>();
            // (Hours without a job: ready in port (ready to sail, not on a way home's port stay), refuelling,
            // rearming or repairing in port, at sea; and the longest run ready in port without a job, in half-hour samples.)
            var readyIdle = new Dictionary<int, double>();
            var waitingEnemy = new Dictionary<int, double>();
            var refitting = new Dictionary<int, double>();
            var seaIdle = new Dictionary<int, double>();
            var readyRun = new Dictionary<int, int>();
            var readyRunMost = new Dictionary<int, (int Samples, DateTime Since)>();
            // ((1.0.5, B3) Every group of his side its commanders run, by its job's kind, in group-hours over the three days and at the end:
            // printed only, to show what moves to the lanes.)
            string JobKind(string job) => job == null ? "none" : job.StartsWith(Commander.PatrolJob) ? "patrol station" : job.StartsWith("cover:") ? "lane cover"
                : job.StartsWith(Commander.LaneHuntJob) ? "lane hunt (no contact)" : job.StartsWith(Commander.InterceptJob) ? "intercept/hunt" : job.StartsWith("guard:") ? "guard" : "other";
            // ((1.0.5, B3's real-map run; B4: the same for the end-of-run "waiting" guard) A reasoned wait: in port, her
            // Doing "waiting in <port>: no station clear of the enemy", and an enemy surface group within CommandRules.CarrierStandOffNm + 30 nm
            // of her port: that group's distance from the port; null otherwise.)
            double? EnemyOffHerPort(TaskForce t)
            {
                if (t.AtSea || !(tree.NodeOf(t.Id)?.Doing is string doing) || !doing.StartsWith("waiting in ") || !doing.EndsWith(": no station clear of the enemy")
                    || !(state.Base(t.PortId) is BaseDefinition herPort))
                    return null;
                double nearest = state.TaskForces.Where(e => e.SideId != side && e.AtSea && e.Convoy == null && e.Ships.Count > 0 && !e.Ships.All(h => catalog.IsSubmarine(h.UnitIni)))
                    .Select(e => GeoPoint.DistanceNm(e.Position, state.Position(herPort))).DefaultIfEmpty(double.MaxValue).Min();
                return nearest <= CommandRules.CarrierStandOffNm + 30 ? nearest : (double?)null;
            }
            var census = new SortedDictionary<string, double>(StringComparer.Ordinal);
            void Census(Dictionary<string, double> into = null)
            {
                foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == side && t.Convoy == null && t.Ships.Count > 0))
                    if (tree.NodeOf(t.Id) is CommandNode jn && tree.Automatic(jn))
                    {
                        string kind = JobKind(jn.Job);
                        if (into != null)
                            into[kind] = (into.TryGetValue(kind, out double v0) ? v0 : 0) + 1;
                        else
                            census[kind] = (census.TryGetValue(kind, out double v) ? v : 0) + 0.5;
                    }
            }
            while (state.Now < until)
            {
                prev = state.TaskForces.ToDictionary(t => t.Id, t => t.Position);
                int heardAt = state.Messages.Count;
                sim.Advance(state.Now.AddMinutes(30));
                Census();
                var contactNow = new HashSet<int>();
                if (state.PendingEngagement is Engagement met)
                {
                    contactNow.UnionWith(met.Contacts.Select(m => m.Id).Concat(met.Linked));
                    foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == side && (met.Contacts.Any(m => m.Id == t.Id) || met.Linked.Contains(t.Id)) && tree.NodeOf(t.Id) is CommandNode kn && c.KeptSafe(kn, t)))
                        (contacts.TryGetValue(t.Id, out List<string> cl) ? cl : contacts[t.Id] = new List<string>())
                            .Add($"{state.Now:dd HH:mm} with {string.Join(", ", met.Contacts.OfType<TaskForce>().Where(m => m.SideId != side).Select(m => $"{m.Name} {GeoPoint.DistanceNm(m.Position, t.Position):0} nm"))}{(met.Contacts.OfType<TaskForce>().Any(m => m.SideId != side) ? "" : "enemy aircraft")}");
                    TestWorld.Pass(sim);
                }
                string CauseOf(TaskForce t) => string.Join(" | ", state.Messages.Skip(heardAt).Select(m => m.Text)
                    .Where(m => m.Contains(t.Name) && !m.StartsWith("Contact:") && !m.Contains("airborne") && !m.Contains("returning") && !m.Contains("landed") && !m.StartsWith("Sitrep")).Take(3));
                foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == side && tree.NodeOf(t.Id) is CommandNode n && c.KeptSafe(n, t)))
                {
                    seen.Add(t.Id);
                    var hours = t.AtSea ? atSea : inPort;
                    hours[t.Id] = (hours.TryGetValue(t.Id, out double h) ? h : 0) + 0.5;
                    string job = tree.NodeOf(t.Id).Job;
                    if (job != null)
                        jobHours[t.Id] = (jobHours.TryGetValue(t.Id, out double jh) ? jh : 0) + 0.5;
                    bool readyHere = job == null && !t.AtSea && AiTask.ReadyToSail(sim.AI.Context, t) && !(Ai(sim)?.TaskOf(t.Id) is ReturnTask);
                    // ((1.0.5, B3's real-map run) A reasoned wait, not idling: in port, her Doing "waiting in <port>: no
                    // station clear of the enemy" and an enemy surface group within CommandRules.CarrierStandOffNm + 30 nm of her port. Its own
                    // column, outside the "ready in port without a job" guard; nothing else excluded.)
                    bool enemyOff = readyHere && EnemyOffHerPort(t) != null;
                    if (enemyOff)
                    {
                        waitingEnemy[t.Id] = (waitingEnemy.TryGetValue(t.Id, out double we) ? we : 0) + 0.5;
                        readyHere = false;
                    }
                    var idle = job != null ? null : t.AtSea ? seaIdle : readyHere ? readyIdle : enemyOff ? null : refitting;
                    if (idle != null)
                        idle[t.Id] = (idle.TryGetValue(t.Id, out double ih) ? ih : 0) + 0.5;
                    readyRun[t.Id] = readyHere ? (readyRun.TryGetValue(t.Id, out int rr) ? rr : 0) + 1 : 0;
                    if (readyRun[t.Id] > (readyRunMost.TryGetValue(t.Id, out var rm) ? rm.Samples : 0))
                        readyRunMost[t.Id] = (readyRun[t.Id], readyRun[t.Id] == 1 ? state.Now : rm.Since);
                    if (lastJob.TryGetValue(t.Id, out string was) && was != job)
                    {
                        // (A job GIVEN is a decision to do something else; a job let go is the other half of the stand-off or the way home
                        // that caused it, printed below with its cause but not counted twice.)
                        if (job != null)
                            changes[t.Id] = (changes.TryGetValue(t.Id, out int k) ? k : 0) + 1;
                        (history.TryGetValue(t.Id, out List<string> hl) ? hl : history[t.Id] = new List<string>()).Add($"{state.Now:dd HH:mm} {job ?? "-"} (cause: {(CauseOf(t) is string why && why.Length > 0 ? why : "no line; Doing " + tree.NodeOf(t.Id).Doing)}; her task: {Ai(sim)?.TaskOf(t.Id)?.Describe(state) ?? "none"}{(t.AtSea ? "" : ", in port")}; she keeps clear of: {(tree.NodeOf(t.Id).Cautions.Count == 0 ? "nothing" : string.Join(", ", tree.NodeOf(t.Id).Cautions.Select(k => k.StartsWith("surface:") || k.StartsWith("strike:") ? k.Split(':')[0] + ":" + (state.TaskForces.FirstOrDefault(x => x.Id.ToString() == k.Split(':')[1])?.Name ?? k) : k)))}; nearest enemy surface group {state.TaskForces.Where(e => e.SideId != side && e.AtSea && e.Convoy == null && e.Ships.Count > 0 && !e.Ships.All(h => catalog.IsSubmarine(h.UnitIni))).Select(e => GeoPoint.DistanceNm(e.Position, t.Position)).DefaultIfEmpty(9999).Min():0} nm)");
                    }
                    lastJob[t.Id] = job;
                    // ((Nearest enemy surface group ever) The nearest any enemy surface group came while she
                    // was kept safe, and what stood then: where she was, her Doing, whether his side held him, how far he was from his own port.)
                    foreach (TaskForce e in state.TaskForces.Where(e => e.SideId != side && e.AtSea && e.Convoy == null && e.Ships.Count > 0 && !e.Ships.All(h => catalog.IsSubmarine(h.UnitIni))))
                    {
                        double enm = GeoPoint.DistanceNm(e.Position, t.Position);
                        double ring = ContactRings.PlanningNm(catalog, e, t, ContactRings.WatersT(sim.Orders.Nav.CoastDistanceNm(t.Position)));
                        if (t.AtSea && enm < ring)
                            (underRing.TryGetValue(t.Id, out List<string> ul) ? ul : underRing[t.Id] = new List<string>()).Add($"{state.Now:dd HH:mm} {e.Name} {enm:0} nm (ring {ring:0}; she sailed {(prev.TryGetValue(t.Id, out GeoPoint pr) ? GeoPoint.DistanceNm(pr, t.Position) : 0):0} nm; her task {Ai(sim)?.TaskOf(t.Id)?.GetType().Name ?? "none"}; contact this step {contactNow.Contains(t.Id)})");
                        if (enm < 300)
                            (ranges.TryGetValue((t.Id, e.Id), out List<string> rl) ? rl : ranges[(t.Id, e.Id)] = new List<string>())
                                .Add($"{state.Now:dd HH:mm} {enm:0}{(state.IntelOf(side).Contacts.ContainsKey(e.Id) ? "" : "?")}{(Ai(sim)?.TaskOf(t.Id) is CommandMoveTask { FromId: var f } mt && f == e.Id ? $"*{GeoPoint.DistanceNm(mt.Point, t.Position):0}{(mt.KeepingClear ? "" : "c")}/r{t.Route.Count}/{t.SpeedKnots:0}kn{(prev.TryGetValue(t.Id, out GeoPoint p0) ? $"/m{GeoPoint.DistanceNm(p0, t.Position):0}@{Off(GeoPoint.BearingDeg(p0, t.Position), GeoPoint.BearingDeg(e.Position, t.Position)):0}" : "")}"
                                    + $"/pt@{Off(GeoPoint.BearingDeg(t.Position, mt.Point), GeoPoint.BearingDeg(e.Position, t.Position)):0}{(t.Route.Count > 0 ? $"/end{GeoPoint.DistanceNm(t.Route[t.Route.Count - 1].Point, mt.Point):0}" : "")}"
                                    : Ai(sim)?.TaskOf(t.Id) is ReturnTask { KeptClearOf: var kc } && kc == e.Id ? $"R({(t.AtSea ? $"m{(prev.TryGetValue(t.Id, out GeoPoint p1) ? GeoPoint.DistanceNm(p1, t.Position) : 0):0}" : "in port")})" : "")}");
                        if (nearestEver.TryGetValue(t.Id, out var ne) && ne.Nm <= enm)
                            continue;
                        bool held = state.IntelOf(side).Contacts.ContainsKey(e.Id);
                        double fromPort = state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == e.SideId).Select(b => GeoPoint.DistanceNm(state.Position(b), e.Position)).DefaultIfEmpty(9999).Min();
                        double sheFromPort = t.AtSea ? state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == side).Select(b => GeoPoint.DistanceNm(state.Position(b), t.Position)).DefaultIfEmpty(9999).Min() : 0;
                        string moved = prev.TryGetValue(e.Id, out GeoPoint ep) && prev.TryGetValue(t.Id, out GeoPoint tp)
                            ? $"in the last half hour he sailed {GeoPoint.DistanceNm(ep, e.Position):0} nm, she {GeoPoint.DistanceNm(tp, t.Position):0} nm, the range was {GeoPoint.DistanceNm(ep, tp):0} nm; " : "";
                        nearestId[t.Id] = e.Id;
                        nearestAt[t.Id] = state.Now;
                        nearestEver[t.Id] = (enm, $"{e.Name} {enm:0} nm on {state.Now:dd HH:mm} ({moved}she {(t.AtSea ? $"at sea, {sheFromPort:0} nm off her nearest port" : $"in {state.Base(t.PortId)?.name}")}; "
                                                + $"{(held ? "held" : "not held")} by his side; he {fromPort:0} nm off his nearest port; her task: {Ai(sim)?.TaskOf(t.Id)?.Describe(state) ?? "none"}; her Doing: {tree.NodeOf(t.Id)?.Doing}; needs port: {CommanderTraits.NeedsPort(sim.AI.Context, tree.NodeOf(t.Id), t) ?? "no"})");
                    }
                }
            }
            var atEnd = new Dictionary<string, double>();
            Census(atEnd);
            Console.WriteLine($"    {id} ({side}) JOBS group-hours over three days: {string.Join(", ", census.Select(x => $"{x.Key} {x.Value:0}"))} | groups at the end: {string.Join(", ", atEnd.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key} {x.Value:0}"))}");
            Console.WriteLine($"    {id} ({side}), three days, the enemy awake: {seen.Count} capital groups kept safe");
            Console.WriteLine("      group | station (kind: key) | from home port | hours at sea / in port | job changes | nearest enemy surface group | doing");
            var waiting = new List<string>();
            var flipping = new List<string>();
            var idlers = new List<string>();
            // (The nearest enemy surface group at sea (the truth), so a stand-off shows beside "no job".)
            string Nearest(TaskForce t) => state.TaskForces.Where(e => e.SideId != side && e.AtSea && e.Convoy == null && e.Ships.Count > 0 && !e.Ships.All(h => catalog.IsSubmarine(h.UnitIni)))
                .Select(e => (e.Name, Nm: GeoPoint.DistanceNm(e.Position, t.Position))).OrderBy(e => e.Nm).Select(e => $"{e.Name} {e.Nm:0} nm").FirstOrDefault() ?? "none at sea";
            foreach (TaskForce t in state.TaskForces.Where(t => seen.Contains(t.Id)).OrderBy(t => t.Name, StringComparer.Ordinal))
            {
                CommandNode n = tree.NodeOf(t.Id);
                string station = Commander.PatrolStation(n.Job) is string s ? $"{(s.StartsWith("approach:") ? "approaches" : s.StartsWith("lane:") ? "lane" : s == "middle" ? "middle" : s == "edge" ? "edge" : "patrol")}: {s}"
                    : n.Job != null ? $"job: {n.Job}" : t.AtSea ? "no job, at sea" : "no job, in port";
                BaseDefinition port = home.TryGetValue(t.Id, out BaseDefinition b) ? b : null;
                double nm = port == null ? 0 : GeoPoint.DistanceNm(t.AtSea ? (n.Work?.Point ?? t.Position) : t.Position, state.Position(port));
                int k = changes.TryGetValue(t.Id, out int ch) ? ch : 0;
                Console.WriteLine($"      {t.Name} | {station} | {nm:0} nm from {port?.name} | {(atSea.TryGetValue(t.Id, out double a) ? a : 0):0} h / {(inPort.TryGetValue(t.Id, out double p) ? p : 0):0} h | {k} | {Nearest(t)} | {n.Doing}");
                // ((B4) Not a failure when the enemy lies off her port (EnemyOffHerPort, the same rule as the idle guard's): printed with his
                // distance instead.)
                if (n.Doing?.Contains("no station clear of the enemy") == true)
                {
                    if (EnemyOffHerPort(t) is double off)
                        Console.WriteLine($"        waiting with the enemy off her port: an enemy surface group {off:0} nm from {state.Base(t.PortId)?.name} (within {CommandRules.CarrierStandOffNm + 30:0} nm)");
                    else
                        waiting.Add($"{t.Name} in {state.Base(t.PortId)?.name} ({tree.SectorOf(n)?.Commander})");
                }
                if (k > MostChanges)
                    flipping.Add($"{t.Name}: {k}");
                // ((Must-fix 1) Never ready in port without a job for more than two rounds.)
                if (readyRunMost.TryGetValue(t.Id, out var idleMost) && idleMost.Samples > 2)
                    idlers.Add($"{t.Name} {idleMost.Samples * 0.5:0.0} h from {idleMost.Since:dd HH:mm} ({n.Doing})");
                if (history.TryGetValue(t.Id, out List<string> his))
                    Console.WriteLine($"        its jobs: {string.Join("; ", his)}");
                double portNm = state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == side).Select(b => GeoPoint.DistanceNm(state.Position(b), t.Position)).DefaultIfEmpty(9999).Min();
                Console.WriteLine($"        hours with a job {(jobHours.TryGetValue(t.Id, out double withJob) ? withJob : 0):0}, without {(atSea.TryGetValue(t.Id, out double sea1) ? sea1 : 0) + (inPort.TryGetValue(t.Id, out double port1) ? port1 : 0) - (jobHours.TryGetValue(t.Id, out double withJob2) ? withJob2 : 0):0}"
                                  + $" (ready in port {(readyIdle.TryGetValue(t.Id, out double ri) ? ri : 0):0.0}, waiting, enemy off her port {(waitingEnemy.TryGetValue(t.Id, out double wo) ? wo : 0):0.0}, refuelling/rearming/repairing in port {(refitting.TryGetValue(t.Id, out double rf) ? rf : 0):0.0}, at sea {(seaIdle.TryGetValue(t.Id, out double si) ? si : 0):0.0});"
                                  + $" longest ready in port without a job {(readyRunMost.TryGetValue(t.Id, out var most) ? most.Samples * 0.5 : 0):0.0} h{(readyRunMost.TryGetValue(t.Id, out var most2) ? $" from {most2.Since:dd HH:mm}" : "")}; she ends {(t.AtSea ? $"at sea {portNm:0} nm from her nearest port" : $"in {state.Base(t.PortId)?.name}")}");
                Console.WriteLine($"        at sea inside the pair's contact ring: {(underRing.TryGetValue(t.Id, out List<string> ur) ? string.Join("; ", ur.Take(12)) : "never")}");
                Console.WriteLine($"        contacts with her in them: {(contacts.TryGetValue(t.Id, out List<string> met2) ? string.Join("; ", met2) : "none")}; ships {(shipsAtStart.TryGetValue(t.Id, out int s0) ? s0 : 0)} at the start, {t.Ships.Count} at the end");
                Console.WriteLine($"        nearest enemy surface group ever: {(nearestEver.TryGetValue(t.Id, out var ever) ? ever.What : "none at sea")}");
                Console.WriteLine($"        its stand-off lines: {string.Join(" | ", state.Messages.Select(m => m.Text).Where(m => m.StartsWith(t.Name + " (") && m.Contains("opening the range")).Take(8))}");
                // (Its range under 300 nm each half hour: "?" his side held no contact on him, "*n" she was sailing clear of him, n nm short of
                // her point (0: holding where she is), "c" cornered.)
                if (nearestId.TryGetValue(t.Id, out int eid) && ranges.TryGetValue((t.Id, eid), out List<string> series))
                {
                    int at = Math.Max(0, series.FindIndex(r => r.StartsWith($"{nearestAt[t.Id]:dd HH:mm} ")) - 16);
                    Console.WriteLine($"        its range to him under 300 nm, the 12 h round the nearest: {string.Join(", ", series.Skip(at).Take(24))}");
                }
            }
            // (Every capital group of his side not kept safe at the end, and why (Commander.KeptSafeWhyNot: the
            // rule's own tests), with those sunk or merged away since the start.)
            Console.WriteLine("      not kept safe at the end:");
            foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == side && t.Ships.Any(h => BattleImportance.IsCapital(catalog, h)) && !(tree.NodeOf(t.Id) is CommandNode n0 && c.KeptSafe(n0, t)))
                         .OrderBy(t => t.Name, StringComparer.Ordinal))
                Console.WriteLine($"        {t.Name} ({string.Join(", ", t.Ships.Where(h => BattleImportance.IsCapital(catalog, h)).Select(h => h.UnitIni))}): {c.KeptSafeWhyNot(tree.NodeOf(t.Id), t)}{(t.AtSea ? "" : $", in {state.Base(t.PortId)?.name}")}");
            foreach (var (gid, name) in startCapitals.Where(x => !state.TaskForces.Any(t => t.Id == x.Id && t.Ships.Count > 0)))
                Console.WriteLine($"        {name}: gone (sunk, or merged into another group)");
            Assert.True(waiting.Count == 0, $"{id}: none waits for want of a clear station ({string.Join("; ", waiting)})");
            Assert.True(idlers.Count == 0, $"{id}: no kept-safe group ready in port without a job for more than two rounds ({string.Join("; ", idlers)})");
            Assert.True(flipping.Count == 0, $"{id}: none changes job more than {MostChanges} times ({string.Join("; ", flipping)})");
        }
    }

    // (The fix round, item 8: "which real classes count as capital by IsCapital in each campaign") Every class in the campaigns' forces and
    // shipyards that BattleImportance.IsCapital reads as capital, printed by campaign and kind (a fleet carrier, a CVS, a big hull: 20,000 t or
    // more and neither), with its roles and whether it carries troops (the campaign's lift: Landing keeps such a group out of KeptSafe).
    public static void TheCapitalClassesOfEachCampaign()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
        {
            CampaignDefinition d = CampaignDefinition.Load(TestPaths.Campaign(id));
            IUnitCatalog catalog = RatingsTests.CatalogOf(d.start.Year < 1980 ? 1972 : 1985);
            var units = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var f in d.forces)
                foreach (string u in f.units ?? new List<string>())
                    units.Add(u.Split(' ')[0]);
            foreach (var e in d.catalogue ?? new List<CatalogueEntry>())
                units.Add(e.unit);
            Console.WriteLine($"    {id}:");
            foreach (string u in units)
            {
                ShipSpec spec;
                try { spec = catalog.Ship(u); }
                catch (KeyNotFoundException) { continue; }
                if (spec == null || !BattleImportance.IsCapital(catalog, new Hull { UnitIni = u }))
                    continue;
                string kind = spec.HasRole("Carrier") ? "carrier" : spec.HasRole("CVS") ? "CVS" : "big hull";
                bool lift = d.ground?.lift != null && d.ground.lift.TryGetValue(u, out int l) && l > 0;
                Console.WriteLine($"      {kind}: {u} ({catalog.DisplayName(u)}), {spec.DisplacementT:0} t, roles {string.Join("/", spec.Roles)}{(lift ? ", lift" : "")}");
            }
        }
    }

    // (The fix round, item 4: "handed operations get done or are refused plainly") A barrier handed down to 7th Fleet North in the Sea of Japan,
    // the only group of the sector there Kitty Hawk, the Frunze Group 120 nm off the phase's area: nobody takes it, and after
    // Admiralty.HandedShortHours he is told once, with the true reason: "... no group of his is free for Operation TRIDENT, phase 1 (CVBG Kitty
    // Hawk is kept clear of Frunze Group)."
    public static void AHandedPhaseRefusedForSafetyIsToldPlainly()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.fogOfWar = false;
        }, evenOdds: true);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        sim.State.NextOperation = sim.State.NextAdmiraltyOrder = sim.State.Now.AddDays(30);
        foreach (CommandNode fleet in tree.Fleets)
            fleet.NextOperation = sim.State.Now.AddDays(30);
        foreach (CommandNode b in tree.Nodes.Where(n => n.Level == CommandLevel.Base))
            tree.Set(b, Automation.Manual);
        GeoPoint area = new GeoPoint(39.5, 134.5);
        CommandNode north = tree.FleetNode("7th_fleet_north");
        tree.Set(north, Automation.Automatic);
        tree.Sync(sim.State);
        CommandNode sector = tree.SectorAt(sim.State, area);
        TaskForce hawk = Group(sim, "CVBG Kitty Hawk");
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && t != hawk).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        tree.AssignToSector(sim.State, hawk.Id, sector.SectorId);
        Put(hawk, sim, GeoPoint.Offset(area, 270, 250));
        tree.Sync(sim.State);
        tree.NodeOf(hawk.Id).ReassignedAt = default;
        Put(Group(sim, "Frunze Group"), sim, GeoPoint.Offset(area, 90, 120));
        CampaignState state = sim.State;
        var operation = new AdmiraltyOperation
        {
            Id = state.NextId(), SideId = "blue", Name = "TRIDENT", Template = OperationTemplate.Barrier, Status = OrderStatus.Active, Summary = "hold the sea.", Issued = state.Now,
            Offered = state.Now, BonusPoints = 80, BonusRenown = 60, PenaltyRenown = 40, Planned = true,
        };
        var phase = new AdmiraltyOrder
        {
            Id = state.NextId(), SideId = "blue", OperationId = operation.Id, Phase = 1, Status = OrderStatus.Active, Kind = OrderKind.Barrier, Title = "Barrier", Briefing = "Hold.",
            DurationHours = 96, Area = area, AreaNm = 50, Required = 24, RewardPoints = 40, RewardRenown = 30, Issued = state.Now, Deadline = state.Now.AddHours(96),
        };
        state.AdmiraltyOrders.Add(phase);
        operation.Phases.Add(phase.Id);
        state.Operations.Add(operation);
        Assert.True(sim.Admiralty.HandDown(operation, north.Id) == null, "(handed down)");
        int told = state.Messages.Count;
        DateTime until = state.Now.AddHours(Admiralty.HandedShortHours + 1);
        while (state.Now < until)
        {
            sim.Advance(state.Now.AddMinutes(30));
            if (state.PendingEngagement != null)
                TestWorld.Pass(sim);
        }
        Assert.True(!tree.Nodes.Any(n => n.Job?.StartsWith($"hand:{operation.Id}:") == true), "(nobody on it)");
        List<string> lines = Told(sim, told).Where(m => m.Contains("no group of his is free for Operation TRIDENT")).ToList();
        Assert.True(lines.Count == 1 && lines[0].EndsWith($"phase 1 ({hawk.Name} is kept clear of Frunze Group)."), $"told once, why ({string.Join(" | ", lines)})");
        // ((1.0.5: says so at once) And at the first round, the same reason.)
        List<string> atOnce = Told(sim, told).Where(m => m.Contains("No group can go yet")).ToList();
        Assert.True(atOnce.Count == 1 && atOnce[0].EndsWith($"Operation TRIDENT is mine. No group can go yet ({hawk.Name} is kept clear of Frunze Group)."), $"said at once ({string.Join(" | ", atOnce)})");
    }

    // (The deck catalogue with every surface ship's legs cut to `legs` nm: a test value, to put a sector's stations out of a group's reach.)
    private sealed class ShortLegsCatalog : IUnitCatalog
    {
        private readonly BigGunCatalog _big = new BigGunCatalog();
        private readonly double _legs;

        public ShortLegsCatalog(double legs) => _legs = legs;

        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _big.Ship(unitIni);
            if (spec != null && !_big.IsSubmarine(unitIni))
                spec.EnduranceNm = _legs;
            return spec;
        }

        public WeaponSpec Weapon(string ammo) => _big.Weapon(ammo);
        public AircraftSpec Aircraft(string unitIni) => _big.Aircraft(unitIni);
        public string DisplayName(string unitIni) => _big.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _big.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _big.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _big.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _big.AmmoCategory(ammo);
    }

    // ((A4: "waiting in <port>: no station in reach" could last) Kitty Hawk under the Sea of Japan's commander, ready in
    // Yokosuka (the Japan Pacific sector, the same fleet), her ships' legs cut to 300 nm so that no Sea of Japan station is in her reach from
    // there: the fleet gives her to the Japan Pacific's commander, whose station she takes; the same from Sasebo the other way. With the rule
    // off (WhereSheLies taken out) she stayed under her sector in both, saying "waiting in Yokosuka: her stations are out of reach from here"
    // ("... Sasebo ..."), round after round.
    public static void AKeptSafeCarrierOutOfHerSectorsReachJoinsTheSectorSheLiesIn()
    {
        foreach (var (port, legs, sector, lies) in new[] { ("yokosuka", 300.0, "sea_of_japan", "japan_pacific"), ("sasebo", 200.0, "japan_pacific", "sea_of_japan") })
        {
            var r = Lies(port, legs, sector);
            Console.WriteLine($"    Kitty Hawk in {port}, legs {legs} nm, under {sector}: now under {r.Under}, job {r.Job}, Doing \"{r.Doing}\"");
            Assert.True(r.Under == lies, $"{port}: given to the sector she lies in ({r.Under}; {r.Doing})");
            Assert.True(r.Job != null, $"{port}: and takes its work ({r.Doing})");
        }
    }

    // Kitty Hawk ready in `port`, her ships' legs cut to `legs` nm, under `sector`'s commander (7th Fleet North, all on Automatic, red asleep
    // with nothing at sea and its aircraft at Yelizovo), after two of her commanders' rounds: the sector she is under, her job, her Doing.
    private static (string Under, string Job, string Doing) Lies(string port, double legs, string sector)
    {
        var catalog = new ShortLegsCatalog(legs);
        CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Fixture);
        campaign.fleets = Pacific.fleets;
        campaign.sectors = Pacific.sectors;
        campaign.fogOfWar = false;
        var sim = new CampaignSim(StateFactory.Create(campaign, catalog), TestWorld.Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        foreach (Squadron s in sim.State.Squadrons.Where(s => s.SideId == "red"))
            s.BaseId = "yelizovo";
        sim.State.Sectors = SectorMap.For(Pacific);
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        sim.State.NextOperation = sim.State.NextAdmiraltyOrder = sim.State.Now.AddDays(30);
        foreach (CommandNode fleet in tree.Fleets)
            fleet.NextOperation = sim.State.Now.AddDays(30);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        foreach (CommandNode b in tree.Nodes.Where(n => n.Level == CommandLevel.Base))
            tree.Set(b, Automation.Manual);
        TaskForce hawk = Group(sim, "CVBG Kitty Hawk");
        hawk.PortId = port;
        hawk.Position = sim.State.Position(sim.State.Base(port));
        hawk.Route.Clear();
        CommandNode north = tree.FleetNode("7th_fleet_north");
        tree.Set(north, Automation.Automatic);
        tree.AssignToSector(sim.State, hawk.Id, sector);
        tree.Sync(sim.State);
        CommandNode node = tree.NodeOf(hawk.Id);
        node.ReassignedAt = default;
        sim.AI.CommandNow();
        sim.AI.CommandNow();
        return (tree.SectorOf(node)?.SectorId, node.Job, node.Doing);
    }

}
