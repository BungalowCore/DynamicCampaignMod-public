using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework M1e, Career mode) The player's awards: the ladder and its national names
// (mod/career/awards.json), the deeds judged against the size of his command, only his command's battles, the points and the provisional
// promotion table, the service record saved, the fast-forward stop, Theatre Commander's renown untouched.
internal static class AwardsTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Pacific =>
        Definitions.TryGetValue("p", out CampaignDefinition d) ? d : Definitions["p"] = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    private static readonly GeoPoint OpenSea = new GeoPoint(30.0, 132.0);

    // A Career campaign with Pacific 1985's fleets and sectors (as CareerTests), red's AI asleep, DESRON 15 the player's post; or Theatre
    // Commander with a commander made on the setup screen (`career` false).
    internal static CampaignSim World(bool career = true)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.ranks = Pacific.ranks;
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea && t.Name != "East Sea Fleet Destroyer Flotilla");
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Player = PlayerCommander.Make(sim.State.Definition, career ? CampaignMode.Career : CampaignMode.TheatreCommander, "US", "James Harlan", "surface");
        if (career)
        {
            sim.State.Mode = CampaignMode.Career;
            sim.State.Command.Sync(sim.State);
            string refused = Career.SetPlayerNode(sim.State, sim.State.Command.NodeOf(Group(sim, "DESRON 15").Id), tell: false);
            Assert.True(refused == null, refused);
        }
        return sim;
    }

    internal static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static int _engagement = 7000;

    // `ours` fights the East Sea Fleet flotilla in open sea; `sunk` of its ships (by index) destroyed, and `lost` of ours.
    // `also`: another group of ours in it; `shooter`: the group whose first ship fired 8 anti-ship missiles (none: nothing fired is passed).
    // ((Allied battle AI, package 4) `shooters`: more groups whose first ship fired 8 anti-ship missiles each; `killedBy`: the enemy's ships (by
    // index) the game credits to the allies (true) or to the player's own taskforce (false), as a played battle with an allied side reads them
    // (BattlePlan.KilledByAllies); none: not read. `leave`: the battle left by the exit's own way (BattleExit.Leave), its readback carrying
    // the list, nothing of it in a position to fight on. `otherRounds`: what each of `shooters` but `ours` fired, 8 by default.)
    internal static BattlePlan Fight(CampaignSim sim, TaskForce ours, int[] sunk, int[] lost = null, TaskForce also = null, TaskForce shooter = null, bool autoResolved = false,
                                    TaskForce[] shooters = null, Dictionary<int, bool> killedBy = null, bool leave = false, int otherRounds = 8, string shot = "ssm",
                                    Action<BattlePlan, HashSet<string>> before = null, IReadOnlyDictionary<string, double> damage = null)
    {
        // ((1.0.1 medals) `shot`: what `shooter` fired ("chaff": a countermeasure); `before`: the plan and its destroyed
        // tags changed before it is applied.)
        TaskForce enemy = Group(sim, "East Sea Fleet Destroyer Flotilla");
        if (!ours.AtSea)
            sim.Orders.Sortie(ours);
        if (!enemy.AtSea)
            sim.Orders.Sortie(enemy);
        ours.Position = OpenSea;
        ours.Route.Clear();
        enemy.Position = GeoPoint.Offset(OpenSea, 90, 40);
        var engagement = new Engagement { Id = ++_engagement, Point = OpenSea, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        engagement.Contacts.Add(ours);
        engagement.Contacts.Add(enemy);
        var deployment = new Deployment();
        deployment.TaskForces.Add(ours);
        if (also != null)
        {
            if (!also.AtSea)
                sim.Orders.Sortie(also);
            also.Position = GeoPoint.Offset(OpenSea, 270, 5);
            also.Route.Clear();
            engagement.Contacts.Add(also);
            deployment.TaskForces.Add(also);
        }
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        var destroyed = new HashSet<string>(sunk.Select(i => plan.Units.First(u => u.TaskForce == enemy && u.ShipIndex == i).Tag)
            .Concat((lost ?? new int[0]).Select(i => plan.Units.First(u => u.TaskForce == ours && u.ShipIndex == i).Tag)));
        Dictionary<string, Dictionary<string, int>> fired = shooter == null ? null
            : new Dictionary<string, Dictionary<string, int>> { [plan.Units.First(u => u.TaskForce == shooter).Tag] = new Dictionary<string, int> { [shot] = 8 } };
        before?.Invoke(plan, destroyed);
        foreach (TaskForce group in shooters ?? new TaskForce[0])
            (fired ??= new Dictionary<string, Dictionary<string, int>>())[plan.Units.First(u => u.TaskForce == group).Tag] = new Dictionary<string, int> { ["ssm"] = group == ours ? 8 : otherRounds };
        Dictionary<string, bool> by = killedBy?.ToDictionary(k => plan.Units.First(u => u.TaskForce == enemy && u.ShipIndex == k.Key).Tag, k => k.Value);
        if (leave)
        {
            BattleExit.Leave(sim, plan, new BattleExit.Readback
            {
                Hours = 2, Alive = new Dictionary<string, GeoPoint>(), Destroyed = destroyed, Fired = fired ?? new Dictionary<string, Dictionary<string, int>>(), KilledByAllies = by,
            });
            return plan;
        }
        plan.KilledByAllies = by;
        sim.Battles.Apply(plan, destroyed, 2, fired, autoResolved, damage);
        return plan;
    }

    // --- The ladder ---------------------------------------------------------------------------------------------------------

    // The file has every award the rules give, their points, the game's art for the US ladder, and the navies' own names: a
    // Soviet player's Navy Cross is the Order of the Red Banner, his Bronze Star the Order of the Red Star; a navy not listed takes the generic
    // names; the US Navy the ladder's own.
    public static void TheLadderHasRound85sPointsAndNationalNames()
    {
        AwardBook book = Pacific.awards;
        Assert.True(book != AwardBook.Builtin, "mod/career/awards.json read");
        var points = new Dictionary<string, int>
        {
            [AwardBook.Ids.NavyCross] = 40, [AwardBook.Ids.DistinguishedService] = 35, [AwardBook.Ids.SilverStar] = 25, [AwardBook.Ids.MeritoriousService] = 15,
            [AwardBook.Ids.BronzeStar] = 12, [AwardBook.Ids.Commendation] = 8, [AwardBook.Ids.Achievement] = 4, [AwardBook.Ids.CombatAction] = 2,
            // (The unit awards at half: 10, 5, 3.)
            [AwardBook.Ids.PresidentialUnit] = 10, [AwardBook.Ids.NavyUnit] = 5, [AwardBook.Ids.MeritoriousUnit] = 3, [AwardBook.Ids.SeaService] = 3,
        };
        foreach (var (id, p) in points)
            Assert.True(book.Award(id)?.points == p, $"{id}: {p} points ({book.Award(id)?.points})");
        Assert.True(book.awards.Where(a => a.kind == AwardBook.Allied).All(a => a.points >= 3 && a.points <= 10), "allied awards 3-10");
        Assert.True(book.Award(AwardBook.Ids.NavyCross).medal == "medals/navy_cross_medal.png" && book.Award(AwardBook.Ids.NavyCross).ribbon == "ribbons/navy_cross_ribbon.png", "the game's art");
        AwardDefinition cross = book.Award(AwardBook.Ids.NavyCross), bronze = book.Award(AwardBook.Ids.BronzeStar);
        Assert.True(book.NameIn("soviet", cross) == "Order of the Red Banner" && book.NameIn("soviet", bronze) == "Order of the Red Star", "Soviet names");
        Assert.True(book.NameIn("usn", cross) == "Navy Cross" && book.NameIn("plan", cross) == "Special-Class Merit", "US and PLA Navy names");
        Assert.True(book.NameIn("a_navy_not_listed", cross) == "Cross for Gallantry", "a navy not listed: the generic names");
        // (Every navy of navies.json listed, with its wording and its own name for every award but the allies'.)
        foreach (NavyDefinition navy in Pacific.commanders.navies)
        {
            NavyAwards own = book.Navy(navy.id);
            Assert.True(own != null && !string.IsNullOrWhiteSpace(own.issuer) && !string.IsNullOrWhiteSpace(own.issuance) && !string.IsNullOrWhiteSpace(own.signatory),
                $"awards.json lists {navy.id} with its citation's wording");
            foreach (AwardDefinition award in book.awards.Where(a => a.kind != AwardBook.Allied))
                Assert.True(own.names.TryGetValue(award.id, out string name) && !string.IsNullOrWhiteSpace(name), $"{navy.id} names {award.id}");
        }
        Assert.True(book.awards.Select(a => a.precedence).Distinct().Count() == book.awards.Count, "one precedence each: the rack's order is fixed");
    }

    // --- The rules (pure) ---------------------------------------------------------------------------------------------------

    // Each personal decoration on its deed, the highest only; judged against the size of the command (a sector needs three warships sunk for
    // the Bronze Star a Captain's task force earns with one; a fleet two capital ships for the Navy Cross).
    public static void EachDeedEarnsItsAwardAgainstTheCommandsSize()
    {
        string Id(Awards.Facts f, int scale = 1) => Awards.Judge(f, scale)?.AwardId;
        Assert.True(Id(new Awards.Facts()) == null, "nothing done: nothing");
        Assert.True(Id(new Awards.Facts { CapitalsSunk = 1, WarshipsSunk = 1, CapitalName = "Minsk" }) == AwardBook.Ids.NavyCross, "a capital ship sunk: the Navy Cross");
        Assert.True(Id(new Awards.Facts { CapitalsSunk = 1, WarshipsSunk = 1 }, Awards.Scale(CommandLevel.Fleet)) == null
                    && Id(new Awards.Facts { CapitalsSunk = 2, WarshipsSunk = 2 }, Awards.Scale(CommandLevel.Fleet)) == AwardBook.Ids.NavyCross, "a fleet: one capital ship is not enough, two are");
        Assert.True(Id(new Awards.Facts { Won = true, EnemyLost = 2, OurStrength = 100, TheirStrength = 210 }) == AwardBook.Ids.NavyCross, "won against twice our strength");
        Assert.True(Id(new Awards.Facts { Won = true, EnemyLost = 2, OurStrength = 100, TheirStrength = 130 }) == AwardBook.Ids.SilverStar, "won outnumbered");
        Assert.True(Id(new Awards.Facts { Won = false, EnemyLost = 2, OurStrength = 100, TheirStrength = 300 }) == null, "outnumbered and not won: nothing");
        // (1.0.1, medals: fired, hit or lost) Only with his command in action in it.
        Assert.True(Id(new Awards.Facts { Won = true, HeldBase = "Sasebo", InAction = true }) == AwardBook.Ids.DistinguishedService
                    && Id(new Awards.Facts { Won = true, HeldBase = "Sasebo" }) == null, "a base held against a landing, his command in action; not without");
        Assert.True(Id(new Awards.Facts { CrippledName = "Kidd" }) == AwardBook.Ids.SilverStar, "a crippled ship brought through, a Captain");
        Assert.True(Id(new Awards.Facts { CrippledName = "Kidd" }, Awards.Scale(CommandLevel.Sector)) == null, "a sector: not for one ship");
        // (Only in a victory or a draw.)
        Assert.True(Id(new Awards.Facts { CrippledName = "Kidd", Lost = true }) == null && Id(new Awards.Facts { CrippledName = "Kidd", Won = true }) == AwardBook.Ids.SilverStar,
                    "a crippled ship in a defeat: nothing; in a victory: the Silver Star");
        Assert.True(Id(new Awards.Facts { WarshipsSunk = 1 }) == AwardBook.Ids.BronzeStar, "a warship sunk");
        Assert.True(Id(new Awards.Facts { WarshipsSunk = 2 }, Awards.Scale(CommandLevel.Sector)) == null && Id(new Awards.Facts { WarshipsSunk = 3 }, Awards.Scale(CommandLevel.Sector)) == AwardBook.Ids.BronzeStar,
            "a sector: three");
        Assert.True(Id(new Awards.Facts { Won = true, EnemyLost = 2, OurValueLost = 1, TheirValueLost = 10 }) == AwardBook.Ids.Commendation, "won at under a fifth of the enemy's losses");
        Assert.True(Id(new Awards.Facts { Won = true, EnemyLost = 2, OurValueLost = 3, TheirValueLost = 10 }) == null, "not under a fifth");
        Assert.True(Id(new Awards.Facts { AircraftDowned = 4 }) == AwardBook.Ids.Achievement && Id(new Awards.Facts { AircraftDowned = 4, OurAircraftLost = 1 }) == null, "a kill streak, without loss");
        Assert.True(Id(new Awards.Facts { MerchantsSunk = 2 }) == AwardBook.Ids.Achievement, "a merchant raid");
        Assert.True(Id(new Awards.Facts { CapitalsSunk = 1, WarshipsSunk = 3, Won = true, EnemyLost = 3, OurStrength = 100, TheirStrength = 130 }) == AwardBook.Ids.NavyCross, "the highest only");
        Assert.True(Awards.UnitAwardFor(AwardBook.Ids.NavyCross) == AwardBook.Ids.PresidentialUnit && Awards.UnitAwardFor(AwardBook.Ids.SilverStar) == AwardBook.Ids.NavyUnit
                    && Awards.UnitAwardFor(AwardBook.Ids.BronzeStar) == AwardBook.Ids.MeritoriousUnit && Awards.UnitAwardFor(AwardBook.Ids.Commendation) == null, "the unit awards");
        Assert.True(Awards.Scale(CommandLevel.TaskForce) == 1 && Awards.Scale(CommandLevel.Base) == 1 && Awards.Scale(CommandLevel.TaskGroup) == 2
                    && Awards.Scale(CommandLevel.Sector) == 3 && Awards.Scale(CommandLevel.Fleet) == 4 && Awards.Scale(CommandLevel.Theatre) == 6, "the scale");
    }

    // --- Battles ------------------------------------------------------------------------------------------------------------

    // A battle of his command: one personal decoration at most, the Combat Action Ribbon for the first, its unit award to his task force, each
    // told as a fast-forward stop; his record counts it. The next battle gives no second Combat Action Ribbon.
    public static void HisBattleEarnsAwards()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        Fight(sim, desron, new[] { 0, 1 });
        List<Award> awards = sim.State.Service.Awards;
        Assert.True(awards.Count(a => a.Kind == AwardBook.Personal && a.AwardId != AwardBook.Ids.CombatAction) == 1, $"one decoration ({string.Join(", ", awards.Select(a => a.AwardId))})");
        Assert.True(awards.Count(a => a.AwardId == AwardBook.Ids.CombatAction) == 1, "the Combat Action Ribbon, the first battle");
        Award personal = awards.First(a => a.Kind == AwardBook.Personal && a.AwardId != AwardBook.Ids.CombatAction);
        Assert.True(Awards.UnitAwardFor(personal.AwardId) is not string unit || awards.Any(a => a.AwardId == unit && a.UnitIds.Contains(desron.Id) && a.UnitNames == "DESRON 15"),
            "its unit award to his task force");
        Assert.True(personal.Deed.Contains("DESRON 15") && personal.Recipient.EndsWith("James Harlan") && personal.Issuer == "The United States of America", personal.Deed);
        Assert.True(sim.State.Messages.Count(m => m.Stop == FastForwardStop.Award) == awards.Count, "each told as a stop");
        Assert.True(FastForwardStops.Always(FastForwardStop.Award), "an award always stops a fast-forward");
        ServiceRecord record = sim.State.Service;
        Assert.True(record.Battles == 1 && record.ShipsSunk == 2, $"his record ({record.Battles} battles, {record.ShipsSunk} sunk)");
        Assert.True(Awards.UnitAwardsOf(sim.State, desron.Id).All(a => a.Kind == AwardBook.Unit), "the task force's awards");

        int before = awards.Count;
        Fight(sim, desron, new int[0]);
        Assert.True(awards.Skip(before).All(a => a.AwardId != AwardBook.Ids.CombatAction), "no second Combat Action Ribbon");
        Assert.True(record.Battles == 2, "two battles");
    }

    // (1.0.1, medals: fired, hit or lost) The Combat Action Ribbon needs his command in action: a battle where it fired
    // nothing, was not hit and lost nothing gives none (and doesn't use it up); the next where it fires does; one where it only loses a ship too.
    public static void TheCombatActionRibbonNeedsAction()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        Fight(sim, desron, new int[0]);
        List<Award> awards = sim.State.Service.Awards;
        Assert.True(awards.Count == 0 && sim.State.Service.Battles == 1, $"nothing fired, hit or lost: no ribbon ({string.Join(", ", awards.Select(a => a.AwardId))})");
        // (Chaff, decoys, sonobuoys or drop tanks are not fired at anyone.)
        Fight(sim, desron, new int[0], shooter: desron, shot: "chaff");
        Assert.True(awards.Count == 0 && !Awards.Shot(sim.Catalog, "chaff") && Awards.Shot(sim.Catalog, "ssm") && Awards.Shot(sim.Catalog, "torp"),
                    $"only chaff: no ribbon ({string.Join(", ", awards.Select(a => a.AwardId))})");
        Fight(sim, desron, new int[0], shooter: desron);
        Assert.True(awards.Count(a => a.AwardId == AwardBook.Ids.CombatAction) == 1, "fired: the ribbon, his command's first action");
        CampaignSim lost = World();
        Fight(lost, Group(lost, "DESRON 15"), new int[0], lost: new[] { 0 });
        Assert.True(lost.State.Service.Awards.Count(a => a.AwardId == AwardBook.Ids.CombatAction) == 1, "a ship lost: in action too");
        // (His post a sector: a field of his destroyed in the battle is his command hit, though his ships did
        // nothing. A runway hit too, even one out longer already (its end unchanged: the strike window counts it).)
        foreach (string how in new[] { "destroyed", "runway" })
        {
            CampaignSim sector = World();
            CommandTree tree = sector.State.Command;
            TaskForce flotilla = Group(sector, "DESRON 15");
            CommandNode post = tree.SectorOf(tree.NodeOf(flotilla.Id));
            Assert.True(post != null && Career.SetPlayerNode(sector.State, post, tell: false) == null, "(his post: DESRON 15's sector)");
            BaseDefinition field = sector.State.Definition.bases.First(b => b.kind == BaseKind.AirBase && Career.CommandsBase(sector.State, b.id));
            string tag = "field-" + field.id;
            // ((1.0.1 package 5, Awards.HisOwn's rule) A field he runs himself: one left to its commander (Automatic) is his record's,
            // not his awards'.)
            tree.Set(tree.NodeOfBase(field.id), Automation.Manual);
            void AddField(BattlePlan plan, HashSet<string> destroyed, bool hit)
            {
                plan.Units.Add(new BattleUnit { Tag = tag, Kind = BattleUnitKind.Field, SideId = "blue", BaseId = field.id, Position = sector.State.Position(field) });
                if (hit && how == "destroyed")
                    destroyed.Add(tag);
            }
            Fight(sector, flotilla, new int[0], before: (plan, destroyed) => AddField(plan, destroyed, false));
            Assert.True(sector.State.Service.Awards.Count == 0, "his field there, untouched: no ribbon");
            DateTime longer = sector.State.Now.AddHours(1000);
            sector.State.RunwayDamagedUntil[field.id] = longer;
            Fight(sector, flotilla, new int[0], before: (plan, destroyed) => AddField(plan, destroyed, true),
                  damage: how == "runway" ? new Dictionary<string, double> { [tag] = 0.3 } : null);
            Assert.True(sector.State.Service.Awards.Count(a => a.AwardId == AwardBook.Ids.CombatAction) == 1
                        && (how != "runway" || sector.State.RunwayDamagedUntil[field.id] == longer), $"his field {how}: in action ({field.name})");
        }
    }

    // ((Rework G, the battle report's PROMOTION tile) A battle's awards carry its report's engagement, played or auto-resolved, the report kept before they are given, and after a save too.
    public static void ABattlesAwardsCarryItsReportsEngagement()
    {
        foreach (bool autoResolved in new[] { false, true })
        {
            CampaignSim sim = World();
            BattlePlan plan = Fight(sim, Group(sim, "DESRON 15"), new[] { 0, 1 }, autoResolved: autoResolved);
            BattleReport report = sim.State.Reports.Single(r => r.EngagementId == plan.Engagement.Id);
            Assert.True(report.EngagementId != 0 && report.AutoResolved == autoResolved, $"(the report: {report.EngagementId}, {report.AutoResolved})");
            List<Award> awards = sim.State.Service.Awards;
            Assert.True(awards.Count == 3 && awards.All(a => a.Battle == report.EngagementId) && awards.Any(a => a.AwardId == AwardBook.Ids.CombatAction), string.Join(", ", awards.Select(a => $"{a.AwardId}@{a.Battle}")));
            var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "G13", PlayerSideId = "blue", CampaignTime = sim.State.Now };
            CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
            Assert.True(loaded != null, refused);
            Assert.True(loaded.Service.Awards.Count == 3 && loaded.Service.Awards.All(a => a.Battle == loaded.Reports.Last().EngagementId && a.Battle == report.EngagementId), "after a save");
        }
    }

    // ((Rework G) In Career renown is kept but never told; in Theatre Commander as it was. After a battle, an airliner shot down, a spy ship sunk.)
    public static void CareerMessagesNeverTellRenown()
    {
        foreach (bool career in new[] { true, false })
        {
            CampaignSim sim = World(career);
            string mode = career ? "Career" : "Theatre Commander";
            BattlePlan plan = Fight(sim, Group(sim, "DESRON 15"), new[] { 0, 1 });
            BattleReport report = sim.State.Reports.Last(r => r.EngagementId == plan.Engagement.Id);
            string told = sim.State.Messages.Last(m => m.Text.StartsWith(report.Outcome + ": ")).Text;
            Assert.True(told == $"{report.Outcome}: +{report.Player.Points} points" + (career ? "." : $", +{report.Player.Renown} renown."), $"{mode}: {told}");
            int renown = sim.State.RenownOf("blue");
            Assert.True(report.Player.Renown > 0 && renown == report.Player.Renown, $"{mode}: the renown still kept ({renown})");

            plan.Neutrals.Add(new NeutralUnit { Kind = NeutralKind.Airliner, UnitIni = "civ_707", Tag = "airliner-1" });
            sim.Battles.AirlinersDown(plan, new[] { ("airliner-1", "blue", "Nippon 707") });
            string line = report.Airliners.Last(), alert = sim.State.Messages.Last(m => m.Text.Contains("was shot down by our forces")).Text;
            Assert.True(line == "Nippon 707, an airliner, shot down by us" + (career ? "" : $": -{Battles.AirlinerRenown} renown"), $"{mode}: {line}");
            Assert.True(alert.EndsWith(career ? "An international outcry." : $"An international outcry: -{Battles.AirlinerRenown} renown."), $"{mode}: {alert}");
            Assert.True(sim.State.RenownOf("blue") == Math.Max(0, renown - Battles.AirlinerRenown), $"{mode}: the renown still taken");

            renown = sim.State.RenownOf("blue");
            plan.Neutrals.Add(new NeutralUnit { Kind = NeutralKind.Spy, UnitIni = "wp_skr_krivak1", SideId = "red", Nation = "Soviet", Tag = "spy-1" });
            sim.Battles.SpiesSunk(plan, new[] { "spy-1" });
            int points = SpyShips.PointsFor(true);
            line = report.Airliners.Last();
            told = sim.State.Messages.Last(m => m.Text.Contains("shadowing the battle")).Text;
            string renownToo = career ? "" : $", +{SpyShips.Renown} renown";
            Assert.True(line.EndsWith($" sunk: +{points} points{renownToo}") && line.Contains("spy ship"), $"{mode}: {line}");
            Assert.True(told.EndsWith($" was sunk: +{points} points{renownToo}."), $"{mode}: {told}");
            Assert.True(sim.State.RenownOf("blue") == renown + SpyShips.Renown, $"{mode}: its renown still paid");
        }
    }

    // The classic rules' end-of-war page: no "Renown:" line in Career.)
    public static void TheClassicWarEndPageTellsRenownOutsideCareerOnly()
    {
        foreach (bool career in new[] { true, false })
        {
            CampaignSim sim = World(career);
            CampaignState state = sim.State;
            state.NewRules = false;
            state.Victor = state.PlayerSideId;
            state.VictoryAt = state.Now;
            state.Renown[state.PlayerSideId] = 1320;
            List<string> lines = WarEndPage.Of(state).Right.SelectMany(b => b.Lines).ToList();
            Assert.True(lines.Contains("Renown: 1320.") == !career && lines.Last().StartsWith(career ? "Bases held:" : "Renown:"), string.Join(" | ", lines));
        }
    }

    // (The player plays only their command's battles: each award fires only for the player's command.) A battle of
    // another commander's group: nothing given, nothing counted.
    public static void AnotherCommandersBattleGivesNothing()
    {
        CampaignSim sim = World();
        Fight(sim, Group(sim, "Escort Flotilla 3"), new[] { 0, 1, 2 });
        Assert.True(sim.State.Service.Awards.Count == 0 && sim.State.Service.Battles == 0, "not his");
    }

    // A ship of his lost: no Meritorious Service run; four days engaged (two battles) without a loss: the Meritorious Service Medal.
    public static void FourDaysEngagedWithoutALoss()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        Awards.Tick(sim.State);
        Fight(sim, desron, new int[0]);
        Fight(sim, desron, new int[0]);
        ServiceRecord record = sim.State.Service;
        Assert.True(record.StreakBattles == 2, "two battles in the run");
        record.StreakFrom = sim.State.Now.AddDays(-Awards.MeritDays);
        Awards.Tick(sim.State);
        Assert.True(record.Awards.Any(a => a.AwardId == AwardBook.Ids.MeritoriousService), "the Meritorious Service Medal");
        Fight(sim, desron, new int[0], lost: new[] { 2 });
        Assert.True(record.StreakFrom == sim.State.Now && record.StreakBattles == 0, "a ship lost: the run starts again");
    }

    // (In Theatre Commander renown and medals still unlock the catalogue tiers.) Awards given in Theatre Commander, judged at
    // the Theatre's scale, the renown exactly the battle's; an older save's default commander gets none (it plays as before).
    public static void TheatreCommanderAwardsLeaveRenownAlone()
    {
        CampaignSim sim = World(career: false);
        Assert.True(Awards.On(sim.State) && Awards.LevelOf(sim.State) == CommandLevel.Theatre, "Theatre Commander: the Theatre's scale");
        int renown = sim.State.RenownOf("blue");
        Fight(sim, Group(sim, "DESRON 15"), new[] { 0, 1, 2 });
        BattleReport report = sim.State.Reports.Last();
        Assert.True(sim.State.RenownOf("blue") == renown + report.Player.Renown, "renown: the battle's only");
        Assert.True(sim.State.Service.Awards.Any(a => a.AwardId == AwardBook.Ids.CombatAction), "awards given all the same");

        CampaignSim old = TestWorld.NewSim();
        Assert.True(!Awards.On(old.State), "an older save's default commander: no awards");
        Fight(old, Group(old, "DESRON 15"), new[] { 0 });
        Assert.True(old.State.Service.Awards.Count == 0 && old.State.Messages.All(m => m.Stop != FastForwardStop.Award), "none, nothing told");
    }

    // --- Bases, lanes, time -------------------------------------------------------------------------------------------------

    // A base taken with his task force there: the Distinguished Service Medal and the Navy Unit Commendation; far off, nothing. The enemy's lane
    // shipping his group sinks: an Achievement Medal each 20,000 t; another's group: nothing.
    public static void BasesTakenAndLaneRaids()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        BaseDefinition shanghai = sim.State.Base("shanghai");
        sim.Orders.Sortie(desron);
        desron.Position = GeoPoint.Offset(sim.State.Position(shanghai), 90, Awards.CaptureNm + 30);
        TaskForce other = Group(sim, "Escort Flotilla 3");
        Assert.True(Awards.Captured(sim.State, shanghai, "blue", other).Count == 0, "another commander's landing, his group far off: nothing");
        Assert.True(Awards.Captured(sim.State, shanghai, "blue", null).Count == 0, "no landing (a front's capture): nothing");
        desron.Position = GeoPoint.Offset(sim.State.Position(shanghai), 90, 20);
        List<Award> taken = Awards.Captured(sim.State, shanghai, "blue", other);
        Assert.True(taken.Select(a => a.AwardId).SequenceEqual(new[] { AwardBook.Ids.DistinguishedService, AwardBook.Ids.NavyUnit }), string.Join(", ", taken.Select(a => a.AwardId)));
        Assert.True(Awards.Captured(sim.State, shanghai, "red", other).Count == 0, "taken by the enemy: nothing");

        LaneAttack Raid(TaskForce by, double tonnes, ICollection<string> destroyed = null) => new LaneAttack { Attacker = by, Tonnes = tonnes, Destroyed = destroyed,
            Plan = new BattlePlan { Engagement = new Engagement() } };
        Assert.True(Awards.LaneAttack(sim.State, Raid(other, 50000)) == null, "another commander's group");
        Assert.True(Awards.LaneAttack(sim.State, Raid(desron, 12000)) == null && Awards.LaneAttack(sim.State, Raid(desron, 9000))?.AwardId == AwardBook.Ids.Achievement,
            "20,000 t of his raids");
        Assert.True(Math.Abs(sim.State.Service.RaidTonnes - 1000) < 1e-6, "the rest carried");
        LaneAttack sunk = Raid(desron, 0, new HashSet<string> { "lane-a1" });
        sunk.Plan.Units.Add(new BattleUnit { Tag = "lane-a1", SideId = "blue", Kind = BattleUnitKind.Ship, TaskForce = desron, Hull = desron.Ships[0] });
        sim.State.Service.StreakBattles = 3;
        Awards.LaneAttack(sim.State, sunk);
        Assert.True(sim.State.Service.ShipsLost == 1 && sim.State.Service.StreakBattles == 0, "his raider sunk: a ship lost, the no-loss run begun again");
    }

    // A land front's capture gives nothing (Invasions.TakenFromTheSea is a landing's only); in Theatre
    // Commander no capture medal at all.
    public static void FrontCapturesAndTheatreCommanderGiveNoCaptureMedal()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        BaseDefinition shanghai = sim.State.Base("shanghai");
        sim.Orders.Sortie(desron);
        desron.Position = GeoPoint.Offset(sim.State.Position(shanghai), 90, 20);
        int before = sim.State.Service.Awards.Count;
        sim.Invasions.Capture(shanghai, "blue", new List<GroundUnit>(), new Invasions.FrontFall { Place = new List<BaseDefinition> { shanghai }, FrontName = "Test" });
        Assert.True(sim.State.Service.Awards.Count == before, "a front's capture: nothing");
        sim.State.BaseOwner["shanghai"] = "red";
        sim.Invasions.Capture(shanghai, "blue", new List<GroundUnit>(), landing: desron);
        Assert.True(sim.State.Service.Awards.Any(a => a.AwardId == AwardBook.Ids.DistinguishedService), "his landing's capture: the DSM");

        CampaignSim theatre = World(career: false);
        TaskForce group = Group(theatre, "DESRON 15");
        theatre.Orders.Sortie(group);
        group.Position = GeoPoint.Offset(theatre.State.Position(theatre.State.Base("shanghai")), 90, 20);
        Assert.True(Awards.Captured(theatre.State, theatre.State.Base("shanghai"), "blue", group).Count == 0, "Theatre Commander: no capture medal");
    }

    // ((Only kills by his own units are credited) Another commander's group in his battle: the kills are his only as far as his
    // units fired; with no shooter known, none; his alone in it, all his. An air strike of his sinking a capital ship: the Navy Cross, no battle
    // counted. A record begun in a war under way (an older save) gives no Combat Action Ribbon.
    public static void OnlyHisKillsAreCredited()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15"), other = Group(sim, "Escort Flotilla 3");
        Awards.Open(sim.State);
        Fight(sim, desron, new[] { 0, 1 }, also: other);
        Assert.True(sim.State.Service.Awards.All(a => a.AwardId != AwardBook.Ids.BronzeStar && a.AwardId != AwardBook.Ids.NavyCross) && sim.State.Service.ShipsSunk == 0,
            $"no shooter known: nothing credited ({string.Join(", ", sim.State.Service.Awards.Select(a => a.AwardId))})");
        Fight(sim, desron, new[] { 0 }, also: other, shooter: other);
        Assert.True(sim.State.Service.ShipsSunk == 0, "the other group fired: not his");
        Fight(sim, desron, new[] { 0 }, also: other, shooter: desron);
        Assert.True(sim.State.Service.ShipsSunk == 1, "his group fired: his");

        Assert.True(Awards.JudgeStrike(new Awards.Facts { CapitalsSunk = 1, WarshipsSunk = 1 }, 1)?.AwardId == AwardBook.Ids.NavyCross
                    && Awards.JudgeStrike(new Awards.Facts { WarshipsSunk = 1 }, 1)?.AwardId == AwardBook.Ids.BronzeStar
                    && Awards.JudgeStrike(new Awards.Facts { WarshipsSunk = 1, Won = true, EnemyLost = 5, OurStrength = 1, TheirStrength = 10 }, 3) == null, "a strike: sinkings only");

        CampaignSim old = World();
        old.State.War.Battles = 4;
        old.State.Service.Opened = false;
        Awards.Open(old.State);
        Fight(old, Group(old, "DESRON 15"), new int[0]);
        Assert.True(old.State.Service.Inherited && old.State.Service.Awards.All(a => a.AwardId != AwardBook.Ids.CombatAction), "a record begun mid-war: no Combat Action Ribbon");
    }

    // ((Allied battle AI, package 4: the battle report lists the allies' kills under their own names; they do
    // not count for the player's medals and service record; the battle is won or lost together and the side's renown and points stay as they were)
    // Another commander's group fighting beside DESRON 15 as an ally, both groups firing: a kill the game credits to the allies is never his
    // (no medal, nothing in his record), one it credits to his own taskforce is his whole; the battle's outcome, renown and points are the same
    // whoever sank what; and with no allied unit in the battle the list changes nothing.
    public static void AnAllysKillIsNeverHis()
    {
        var outcomes = new List<(string Outcome, int Points, int Renown)>();
        (ServiceRecord Record, BattlePlan Plan) Battle(bool allies, Dictionary<int, bool> killedBy, int otherRounds = 8)
        {
            CampaignSim sim = World();
            Awards.Open(sim.State);
            TaskForce desron = Group(sim, "DESRON 15"), other = Group(sim, "Escort Flotilla 3");
            int points = sim.State.PointsOf("blue"), renown = sim.State.RenownOf("blue");
            BattlePlan plan = allies
                ? Fight(sim, desron, new[] { 0, 1 }, also: other, shooters: new[] { desron, other }, killedBy: killedBy, otherRounds: otherRounds)
                : Fight(sim, desron, new[] { 0, 1 }, shooters: new[] { desron }, killedBy: killedBy);
            BattleReport report = sim.State.Reports.Last(r => r.EngagementId == plan.Engagement.Id);
            if (allies)
                outcomes.Add((report.Outcome, sim.State.PointsOf("blue") - points, sim.State.RenownOf("blue") - renown));
            return (sim.State.Service, plan);
        }
        int Decorations(ServiceRecord record) => record.Awards.Count(a => a.Kind == AwardBook.Personal && a.AwardId != AwardBook.Ids.CombatAction);

        var (theirs, plan) = Battle(true, new Dictionary<int, bool> { [0] = true, [1] = true });
        Assert.True(plan.Units.Any(u => u.TaskForce?.Name == "Escort Flotilla 3") && plan.Units.Where(u => u.TaskForce?.Name == "Escort Flotilla 3").All(u => u.Allied)
                    && plan.Units.Any(u => u.TaskForce?.Name == "DESRON 15") && plan.Units.Where(u => u.TaskForce?.Name == "DESRON 15").All(u => !u.Allied),
            "Escort Flotilla 3 is an ally in his battle, DESRON 15 his own");
        Assert.True(theirs.ShipsSunk == 0 && Decorations(theirs) == 0,
            $"both sunk by the allies, though he fired as many rounds: nothing his ({theirs.ShipsSunk} sunk; {string.Join(", ", theirs.Awards.Select(a => a.AwardId))})");
        var (his, _) = Battle(true, new Dictionary<int, bool> { [0] = false, [1] = false });
        Assert.True(his.ShipsSunk == 2 && Decorations(his) == 1,
            $"both sunk by his own taskforce, though the allies fired as many: both his, and a decoration ({his.ShipsSunk} sunk; {string.Join(", ", his.Awards.Select(a => a.AwardId))})");
        var (split, _) = Battle(true, new Dictionary<int, bool> { [0] = false, [1] = true });
        Assert.True(split.ShipsSunk == 1, $"one each: one his ({split.ShipsSunk})");
        var (unread, _) = Battle(true, null);
        Assert.True(unread.ShipsSunk == 1, $"none read: shared by the rounds fired, as before ({unread.ShipsSunk})");
        // (The one no one is credited with is shared by the rounds fired over that loss alone: his 8 rounds against the
        // allies' 24 make a quarter of it, none of it his. Shared over both losses, as before, his quarter of two ships rounded to a whole one.)
        var (unknown, _) = Battle(true, new Dictionary<int, bool> { [0] = true }, otherRounds: 24);
        Assert.True(unknown.ShipsSunk == 0,
            $"one the allies', the other no one's (8 of 32 rounds his): no whole ship of his by rounding ({unknown.ShipsSunk})");
        var (unreadQuarter, _) = Battle(true, null, otherRounds: 24);
        Assert.True(unreadQuarter.ShipsSunk == 1, $"(none read, 8 of 32 rounds his: as before, one of the two by the share's rounding, {unreadQuarter.ShipsSunk})");
        Assert.True(outcomes.Select(o => o).Distinct().Count() == 1,
            $"the outcome, points and renown the same whoever sank what: {string.Join(" | ", outcomes.Select(o => $"{o.Outcome} {o.Points} {o.Renown}"))}");
        // (The list read in a played battle reaches the awards by the exit's own way: its readback into the plan, BattleExit.Leave.)
        foreach (bool alliesKill in new[] { true, false })
        {
            CampaignSim left = World();
            Awards.Open(left.State);
            BattlePlan leftPlan = Fight(left, Group(left, "DESRON 15"), new[] { 0, 1 }, also: Group(left, "Escort Flotilla 3"),
                shooters: new[] { Group(left, "DESRON 15"), Group(left, "Escort Flotilla 3") }, killedBy: new Dictionary<int, bool> { [0] = alliesKill, [1] = alliesKill }, leave: true);
            Assert.True(leftPlan.KilledByAllies?.Count == 2 && left.State.Service.ShipsSunk == (alliesKill ? 0 : 2),
                $"left by the exit, both {(alliesKill ? "the allies'" : "his")}: {left.State.Service.ShipsSunk} his");
        }

        var (alone, alonePlan) = Battle(false, new Dictionary<int, bool> { [0] = true, [1] = true });
        var (aloneBefore, _) = Battle(false, null);
        Assert.True(alonePlan.Units.All(u => !u.Allied) && alone.ShipsSunk == 2 && aloneBefore.ShipsSunk == 2 && Decorations(alone) == Decorations(aloneBefore)
                    && alone.Awards.Select(a => a.AwardId).SequenceEqual(aloneBefore.Awards.Select(a => a.AwardId)),
            $"no ally in his battle: the list changes nothing ({alone.ShipsSunk} and {aloneBefore.ShipsSunk} sunk)");
    }

    // The service ribbon every 7 days at sea (a task force post): not in port.
    public static void SevenDaysAtSeaGiveTheServiceRibbon()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        Awards.Tick(sim.State);
        Assert.True(!desron.AtSea, "in port at the start");
        sim.State.Now = sim.State.Now.AddDays(8);
        Awards.Tick(sim.State);
        Assert.True(sim.State.Service.Awards.All(a => a.AwardId != AwardBook.Ids.SeaService), "in port: no sea service");
        sim.Orders.Sortie(desron);
        sim.State.Now = sim.State.Now.AddDays(7);
        Awards.Tick(sim.State);
        Assert.True(sim.State.Service.Awards.Count(a => a.AwardId == AwardBook.Ids.SeaService) == 1, "7 days at sea");
        Assert.True(sim.State.Service.Posts.Count == 1 && sim.State.Service.Posts[0].Name.StartsWith("DESRON 15") && sim.State.Service.Posts[0].To == null, "his post in the record");
    }

    // --- Points, saves, the stop ----------------------------------------------------------------------------------------------

    // The points are the awards'; the next rank's threshold is the table's ((Rework M1b) re-tuned; (rework G4) each step 30 longer: 90 for the
    // first), none past the ladder's top. (1.0.1: x2 from 150, x2.5 from fleet to theatre, the last x1.2, multipliers only: 0, 150, 450, 1050,
    // 2550, 4350; past the ladder each step the last times 1.2.)
    // (1.0.4: fleet command reached relatively fast, then slower to theatre: 0, 75, 175, 300, 1800, 3200.)
    public static void PointsAndTheNextRank()
    {
        CampaignSim sim = World();
        Assert.True(Awards.Points(sim.State) == 0 && Awards.Next(sim.State) == (1, 75),
            $"a Captain: 75 for the next rank (rank {PlayerCommander.RankIndex(sim.State)}, next {Awards.Next(sim.State)}, ranks {Shipyards.RanksOf(sim.State, "blue").Count})");
        Assert.True(Awards.PromotionPoints.SequenceEqual(new[] { 0, 75, 175, 300, 1800, 3200 }) && Promotions.StepTo(1) == 75 && Promotions.StepTo(4) == 1500 && Promotions.StepTo(5) == 1400,
                    $"the ladder: {string.Join(", ", Awards.PromotionPoints)}");
        Assert.True(Promotions.StepTo(6) == 1680 && Promotions.StepTo(7) == 2016, $"past the ladder: x1.2 a step ({Promotions.StepTo(6)}, {Promotions.StepTo(7)})");
        Awards.Give(sim.State, AwardBook.Ids.NavyCross, "test", null, 0);
        Awards.Give(sim.State, AwardBook.Ids.CombatAction, "test", null, 0);
        Assert.True(Awards.Points(sim.State) == 42, "40 + 2");
        Assert.True(Awards.PromotionPoints.Zip(Awards.PromotionPoints.Skip(1), (a, b) => b > a).All(x => x), "rising");
        Assert.True(Awards.PostOf(1).StartsWith("a task group") && Awards.PostOf(2).StartsWith("a sector"), "the post it brings");
    }

    // The service record saved and loaded: awards (their citation and whether read), posts, figures; the citation queue (oldest unread first).
    public static void TheRecordIsSaved()
    {
        CampaignSim sim = World();
        Awards.Tick(sim.State);
        Award first = Awards.Give(sim.State, AwardBook.Ids.BronzeStar, "an enemy warship sunk", "east of Okinawa", 12);
        Award unit = Awards.Give(sim.State, AwardBook.Ids.MeritoriousUnit, "an enemy warship sunk", "east of Okinawa", 12, new List<TaskForce> { Group(sim, "DESRON 15") });
        Assert.True(sim.State.Service.NextUnshown == first, "the oldest first");
        Awards.Read(sim.State, first);
        Assert.True(sim.State.Service.NextUnshown == unit, "then the next");
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "M1e", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        ServiceRecord record = loaded.Service;
        Assert.True(record.Awards.Count == 2 && record.Awards[0].Shown && !record.Awards[1].Shown && record.Awards[1].UnitIds.SequenceEqual(unit.UnitIds)
                    && record.Awards[0].Deed == first.Deed && record.NextAwardId == 3 && record.Posts.Count == 1, "kept");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
    }

    // ((Rework M1g-2: the Career panel as the game's service record, the citation as the game's) The panel's derivations: the
    // service log (awards, promotions and reliefs, posts; newest first, the later of one moment first; an award's line its points and award),
    // today's points, the days in command, the nation as the record names it; the citation's text under "FOR" (the deed without its "For", in
    // capitals) and the log's short date.
    public static void TheServiceRecordsDerivations()
    {
        CampaignSim sim = World();
        Awards.Tick(sim.State);
        ServiceRecord record = sim.State.Service;
        Assert.True(record.Posts.Count == 1 && Awards.Log(record).Count == 1 && Awards.Log(record)[0].Kind == ServiceLogEntry.Post
                    && Awards.Log(record)[0].Text == $"Took command: {record.Posts[0].Name}", "his first post in the log");
        sim.State.Now = sim.State.Now.AddDays(2).AddHours(3);
        Award star = Awards.Give(sim.State, AwardBook.Ids.BronzeStar, "an enemy warship sunk", "east of Okinawa", 12);
        Award unit = Awards.Give(sim.State, AwardBook.Ids.MeritoriousUnit, "an enemy warship sunk", "east of Okinawa", 12, new List<TaskForce> { Group(sim, "DESRON 15") });
        record.Events.Add(new ServiceEvent { At = sim.State.Now.AddHours(-30), Kind = "promotion", Text = "Promoted Commodore" });
        List<ServiceLogEntry> log = Awards.Log(record);
        Assert.True(log.Count == 4 && log[0].Award == unit && log[1].Award == star && log[2].Kind == "promotion" && log[3].Kind == ServiceLogEntry.Post,
                    $"newest first, the later award first: {string.Join(" | ", log.Select(e => e.Text))}");
        Assert.True(log[0].Text == $"{unit.Name} (to DESRON 15)" && log[0].Points == unit.Points && log[1].Text == star.Name && log[2].Points == 0 && log[2].Award == null,
                    "an award's name, its task forces, its points");
        Assert.True(Awards.PointsToday(sim.State) == star.Points + unit.Points, "today's points: today's awards");
        sim.State.Now = sim.State.Now.AddDays(1);
        Assert.True(Awards.PointsToday(sim.State) == 0, "none the next day");
        int days = (int)Math.Floor((sim.State.Now - record.Posts[0].From).TotalDays);
        Assert.True(Awards.DaysInCommand(record, sim.State.Now) == days && days >= 3, $"days in command: the post he holds to now ({days})");
        record.Posts[0].To = record.Posts[0].From.AddDays(1.5);
        Assert.True(Awards.DaysInCommand(record, sim.State.Now) == 1 && Awards.DaysInCommand(null, sim.State.Now) == 0, "a post ended: its own days");

        Assert.True(star.Deed.StartsWith("For heroic achievement") && Awards.CitationBody(star.Deed) == star.Deed.Substring(4).ToUpperInvariant()
                    && Awards.CitationBody(null) == "" && Awards.CitationBody("Steadfast service") == "STEADFAST SERVICE", "the citation's text: without its For, in capitals");
        Assert.True(Awards.ShortDate(new DateTime(1972, 5, 22)) == "22 May 72", "the log's date, its year");
        Assert.True(CareerRecord.NationName("US") == "United States" && CareerRecord.NationName("South_Korea") == "South Korea" && CareerRecord.NationName("Japan") == "Japan"
                    && CareerRecord.NationName(null) == "", "the nation as the record names it");
    }

    // --- The UI (Noesis only in the game: its XAML and wiring read as text) -----------------------------------------------------

    private static string UiRoot => System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "UI"));

    private static string Ui(params string[] path) => System.IO.File.ReadAllText(System.IO.Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));

    private static string Between(string code, string from, string to)
    {
        int start = code.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, $"missing: {from}");
        int end = code.IndexOf(to, start + from.Length, StringComparison.Ordinal);
        return end < 0 ? code.Substring(start) : code.Substring(start, end - start);
    }

    // Every binding of a view a public member of its models (`sources`).
    private static void Bound(string xaml, string view, params string[] sources)
    {
        string models = string.Concat(sources);
        foreach (System.Text.RegularExpressions.Match binding in System.Text.RegularExpressions.Regex.Matches(xaml, @"\{Binding (\w+)(\.(\w+))?"))
        {
            // ((Rework M1f-3) A binding to another element (RelativeSource: the top bar's card given its owner's model) isn't a model's.)
            int end = xaml.IndexOf('}', binding.Index);
            if (end > 0 && xaml.Substring(binding.Index, end - binding.Index).Contains("RelativeSource"))
                continue;
            foreach (string path in new[] { binding.Groups[1].Value, binding.Groups[3].Value }.Where(p => p.Length > 0))
                Assert.True(System.Text.RegularExpressions.Regex.IsMatch(models, $@"public [\w<>\.]+ {path}\b"), $"{view}: no public {path}");
        }
    }

    // The citation (the pop-up and the panel's), the Career panel, the top bar's portrait and the task force's unit awards: every binding a
    // public member of their models; the root's foreground the game's; the pop-up held, shown and put away as an outcome paper; the panel
    // from the top bar; pictures freed when their window closes; player-facing text says "sector", never "region", and marks no choice "●".
    public static void TheCitationAndTheCareerPanelAreWired()
    {
        string citation = Ui("Honours", "Citation.xaml"), panel = Ui("Honours", "CareerPanel.xaml");
        string citationModel = Ui("Honours", "CitationViewModel.cs") + Ui("Honours", "RibbonModel.cs"), panelModel = Ui("Honours", "CareerPanelViewModel.cs");
        // ((Rework M1f-2) The portrait tile now with the setup screen's other rows.)
        string tile = Ui("Start", "CareerSetupRows.cs");
        foreach (string view in new[] { citation, panel })
        {
            System.Xml.Linq.XDocument doc = System.Xml.Linq.XDocument.Parse(view);
            Assert.True(doc.Root.Attributes().Any(a => a.Name.LocalName == "TextElement.Foreground" && a.Value == "{DynamicResource Brush.Foreground.Highlight}"), "the game's foreground");
            Assert.True(!view.Contains("●") && view.IndexOf("region", StringComparison.OrdinalIgnoreCase) < 0, "no dot, no region");
        }
        // ((Rework M1f-2) The recipient's portrait beside the medal: a portrait tile.)
        Bound(citation, "Citation.xaml", citationModel, tile);
        Bound(panel, "CareerPanel.xaml", panelModel, citationModel, tile);
        string bar = Ui("TopBar", "TopBar.xaml");
        Bound(Between(bar, "Rework M1e", "</Button>"), "TopBar.xaml", Ui("TopBar", "TopBarViewModel.cs"), tile);
        Bound(Between(Ui("Details", "TaskForceDetails.xaml"), "Rework M1e", "</StackPanel>"), "TaskForceDetails.xaml", Ui("Details", "TaskForceDetailsViewModel.cs"));

        string ui = Ui("CampaignUI.cs"), career = Ui("CampaignUI.Career.cs");
        Assert.True(Between(ui, "public bool OutcomeHolds", ";").Contains("AwardHolds"), "an unread award holds the clock");
        Assert.True(Between(ui, "public void Tick()", "_convoys.Hidden").Contains("AwardTick();") && Between(ui, "private void ClosePapers()", "\n        }\n").Contains("HideAward()"),
            "shown each tick, put away by what opens over it");
        Assert.True(Between(ui, "private string OutcomeBlocker()", ";").Contains("_awardShown != null"), "an outcome paper waits for an open citation");
        Assert.True(ui.Contains("_topBar.CareerRequested = ToggleCareer;"), "the top bar's portrait opens the panel");
        Assert.True(Between(career, "private void CloseAward()", "\n        }\n").Contains("MedalArt.Release(CitationViewModel.PopupOwner)")
                    && Between(career, "private void CloseCareer()", "\n        }\n").Contains("MedalArt.Release(CareerPanelViewModel.Owner)")
                    && Between(career, "private void CareerWindowsTick()", "\n        }\n").Contains("CloseCareer()"), "pictures freed as their windows close");
        // (An outcome paper read never runs the clock under an unread citation; a battle's launch puts the citation away
        // unread and frees every picture (CloseAll, and the campaign screen's teardown); the citation marked shown only once its window is up;
        // the fast-forward menu names the stop.)
        Assert.True(Between(ui, "private void CloseOutcome()", "\n        }\n").Contains("next == null && !OutcomeHolds"), "an outcome read: the clock stays held for a citation");
        Assert.True(System.Text.RegularExpressions.Regex.Matches(ui, @"ForgetCareerWindows\(\);\s+(//[^\n]*\n\s+)?_peaceShown = 0;\s+WindowService\.CloseAll\(\);").Count == 2, "put away before a battle's launch");
        string windows = Ui("Kit", "WindowService.cs");
        Assert.True(Between(windows, "public static void CloseAll()", "\n        }\n").Contains("MedalArt.ReleaseAll()") && Between(windows, "public static void ForgetAll()", "\n        }\n").Contains("MedalArt.ReleaseAll()"),
            "every picture freed with every window");
        string show = Between(career, "private void ShowAward()", "\n        }\n");
        Assert.True(show.IndexOf("WindowService.Show(", StringComparison.Ordinal) < show.IndexOf("_awardShown = next;", StringComparison.Ordinal), "shown, then marked");
        Assert.True(Ui("TopBar", "FastForwardMenuViewModel.cs").Contains("your commander decorated"), "the menu names the stop");
        Assert.True(Ui("Kit", "MedalArt.cs").Contains("Graphics.ConvertTexture") && Ui("Kit", "MedalArt.cs").Contains("\"user\", \"original\""),
            "the game's art read small, a mod's override first");
        foreach (string code in new[] { citationModel, panelModel, career, File(System.IO.Path.Combine(UiRoot, "..", "Core", "Sim", "Awards.cs")) })
            Assert.True(!System.Text.RegularExpressions.Regex.IsMatch(code, "\"[^\"]*\\bregion\\b[^\"]*\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "sector, never region");
    }

    private static string File(string path) => System.IO.File.ReadAllText(path);

    // A fast-forward stops on an award, whatever the player's stops; the simulation's
    // frame ends on its step (the game pauses there).
    public static void AnAwardStopsTheFastForward()
    {
        CampaignSim sim = World(career: false);
        Awards.Tick(sim.State);
        sim.State.Service.ServiceHours = Awards.ServiceDays * 24 - 0.5;
        FastForward run = FastForward.Start(sim, new FastForwardStops { ImportantBattle = false, Admiralty = false, BaseThreatened = false, CommanderNeedsOrders = false },
            FastForwardTarget.Date, sim.State.Now.AddHours(12), 0, out string refused);
        Assert.True(run != null, refused);
        run.Run(0, null, 2000);
        Assert.True(run.Record.Stop == FastForwardStop.Award, $"stopped on the award ({run.Record.Stop}: {run.Record.StopText})");

        CampaignSim frame = World(career: false);
        Awards.Tick(frame.State);
        frame.State.Service.ServiceHours = Awards.ServiceDays * 24 - 0.25;
        DateTime from = frame.State.Now;
        frame.Run(3600 * 4);
        Assert.True(frame.State.Service.Awards.Count == 1 && frame.State.Now < from.AddHours(1), $"the frame ended on the award's step ({(frame.State.Now - from).TotalMinutes:0} min)");
    }
}
