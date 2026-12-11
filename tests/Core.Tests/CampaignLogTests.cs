using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.25, Batch 10) The campaign's log unit by unit (State/CampaignLog, Sim/CampaignLogs): the loss log, the kill log and our units'
// honours, written where results are applied (a battle played or auto-resolved, an air strike on a base, our units lost outside a
// battle), every unit of ours kept by its own id. The campaign stats used to drop a sunk unit when a
// unit was respawned with the exact same name (the recap's top units were kept by name: a rebuilt Knox FF-1052 took the sunk one's
// kills over, and she left the list).
internal static class CampaignLogTests
{
    private static Dictionary<string, Dictionary<string, int>> Fired(string tag, string ammo, int n) =>
        new Dictionary<string, Dictionary<string, int>> { [tag] = new Dictionary<string, int> { [ammo] = n } };

    // A battle of one ship of each side against each other (the enemy's lost when `theirsLost`, ours when `oursLost`), our ship firing
    // `ssm` anti-ship missiles.
    private static void Duel(CampaignSim sim, TaskForce ourGroup, Hull our, TaskForce theirGroup, Hull their, bool oursLost, bool theirsLost, int ssm)
    {
        var plan = new BattlePlan { Engagement = new Engagement { Id = sim.State.NextId(), Point = ourGroup.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.Add(new BattleUnit { Tag = $"o{our.Id}", SideId = "blue", UnitIni = our.UnitIni, Kind = BattleUnitKind.Ship, Hull = our, TaskForce = ourGroup,
                                        GroupName = ourGroup.Name, GroupId = ourGroup.Id, Position = ourGroup.Position });
        plan.Units.Add(new BattleUnit { Tag = $"e{their.Id}", SideId = "red", UnitIni = their.UnitIni, Kind = BattleUnitKind.Ship, Hull = their, TaskForce = theirGroup,
                                        GroupName = theirGroup.Name, GroupId = theirGroup.Id, Position = theirGroup.Position });
        var destroyed = new HashSet<string>();
        if (oursLost)
            destroyed.Add($"o{our.Id}");
        if (theirsLost)
            destroyed.Add($"e{their.Id}");
        sim.Battles.Apply(plan, destroyed, 1, ssm > 0 ? Fired($"o{our.Id}", "ssm", ssm) : null);
    }

    // The bug: a Knox sinks a ship, is sunk, and a Knox is built again under her very name, which sinks a ship too. Both are in the
    // record, each with her own kill: the sunk one marked so, in the loss log, the new one afloat with a record of her own; the recap's
    // top units list both (by name before: one line, "Knox FF-1052: 2 kills", the sunk one gone).
    public static void ARebuiltShipOfTheSameNameIsANewEntry()
    {
        var (sim, plan) = RecapTests.Battle();
        BattleUnit knox = RecapTests.Ships(plan, "blue").First(u => u.UnitIni.StartsWith("usn_ff_knox"));
        TaskForce desron = knox.TaskForce;
        Hull first = knox.Hull;
        string name = first.Name;
        TaskForce eastSea = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        sim.State.Now = new DateTime(1985, 5, 12, 10, 0, 0, DateTimeKind.Utc);

        // She sinks one, then is sunk.
        Duel(sim, desron, first, eastSea, eastSea.Ships[0], oursLost: false, theirsLost: true, ssm: 4);
        Duel(sim, desron, first, eastSea, eastSea.Ships[0], oursLost: true, theirsLost: false, ssm: 0);
        Assert.True(!desron.Ships.Contains(first), "(she is gone)");

        // Built again: the yard named her after the sunk one (her hull was free again: Shipyards.NameHull) until rework A4 (a sunk
        // ship's name is not given again, Sim/HullNames); an older save's sunk one, from before names were remembered, still may be.
        sim.State.Now = sim.State.Now.AddDays(10);
        var again = new Hull { Id = sim.State.NextShipId(), UnitIni = first.UnitIni };
        Shipyards.NameHull(sim.State, sim.Catalog, again, "blue");
        Assert.True(again.Name != name, $"(rework A4) not her name again ({again.Name})");
        // ((1.0.5 fix, a game not in English) A save made in a Russian game before the fix remembers her under the game's Russian name of
        // that hull, while the catalog names hulls in English now and keeps the game's own name beside it (ShipSpec.LocalHullNames): her
        // name is still not given again. (Only where the class takes the game's hulls' names: with a list of ours the names were English.)
        ShipSpec knoxClass = sim.Catalog.Ship(first.UnitIni);
        if (HullNames.ListFor(sim.State, sim.Catalog, "blue", again) == null && knoxClass.Hulls.Any(h => h.Name == name))
        {
            string variant = knoxClass.Hulls.First(h => h.Name == name).Variant;
            List<string> remembered = sim.State.HullNamesGiven.ToList();
            sim.State.HullNamesGiven.Clear();
            HullNames.Given(sim.State, "blue", new Hull { UnitIni = first.UnitIni, Name = "Нокс FF-1052" });
            try
            {
                Shipyards.NameHull(sim.State, sim.Catalog, again, "blue", preview: true);
                Assert.True(again.Name == name, $"(her Russian name alone does not hold the English one: {again.Name})");
                FixedCatalog.LocalKnoxNames[variant] = "Нокс FF-1052";
                Shipyards.NameHull(sim.State, sim.Catalog, again, "blue", preview: true);
                Assert.True(again.Name != name, $"a Russian save's sunk ship: not her name again, in English either ({again.Name})");
            }
            finally
            {
                FixedCatalog.LocalKnoxNames.Clear();
                sim.State.HullNamesGiven.Clear();
                foreach (string key in remembered)
                    sim.State.HullNamesGiven.Add(key);
            }
        }
        else
            Assert.True(false, "(this test's Knox takes the game's hulls' names: the Russian-save case is checked on her)");
        sim.State.HullNamesGiven.Clear();
        Shipyards.NameHull(sim.State, sim.Catalog, again, "blue");
        Assert.True(again.Name == name && again.Id != first.Id, $"the same name, an older save's ({again.Name}, {name})");
        Logistics.Fill(again, sim.Catalog.Ship(again.UnitIni));
        desron.Ships.Add(again);
        Duel(sim, desron, again, eastSea, eastSea.Ships[0], oursLost: false, theirsLost: true, ssm: 4);

        CampaignLog log = sim.State.Log;
        UnitHonours sunk = log.Honours[CampaignLogs.KeyOf(first)], afloat = log.Honours[CampaignLogs.KeyOf(again)];
        Assert.True(sunk != afloat && sunk.Name == name && afloat.Name == name, "two records of that name");
        Assert.True(sunk.Kills == 1 && sunk.Battles == 2 && sunk.LostAt == new DateTime(1985, 5, 12, 10, 0, 0, DateTimeKind.Utc) && sunk.Weapons["ssm"] == 4,
                    $"the sunk one kept, lost ({sunk.Kills} kills, {sunk.Battles} battles, {sunk.LostAt})");
        Assert.True(afloat.Kills == 1 && afloat.Battles == 1 && afloat.LostAt == null, $"the new one her own ({afloat.Kills} kills, {afloat.Battles} battles)");
        List<LogEntry> lost = log.Losses.Where(e => e.Name == name).ToList();
        Assert.True(lost.Count == 1 && lost[0].UnitKey == CampaignLogs.KeyOf(first) && lost[0].Kind == RecapKind.Ship && lost[0].Unit == desron.Name,
                    "the loss stays in the loss log, hers alone");
        Assert.True(log.Kills.Sum(e => e.Count) == 2 && log.Kills.All(e => e.Credit == name), $"two kills, each to a ship of that name ({string.Join(" / ", log.Kills.Select(e => e.Credit))})");
        string top = Recaps.Text(sim.State).Top;
        Assert.True(top.Contains($"{name} (sunk 12 May): 1 kill") && top.Split('\n').Contains($"{name}: 1 kill"), $"both in the top units: {top}");
        Assert.True(CampaignLogs.Ranked(log).Count(h => h.Name == name) == 2, "and in the honours table");
    }

    // A battle's result in the logs: our ship lost (name, class, group, place, the battle), the enemy's ships destroyed by class with
    // who got the kills, the honours of each ship of ours in it (the battle, the weapons fired, the kills, lost or not).
    public static void APlayedBattleIsLogged()
    {
        var (sim, plan) = RecapTests.Battle();
        List<BattleUnit> ours = RecapTests.Ships(plan, "blue"), theirs = RecapTests.Ships(plan, "red");
        BattleUnit shooter = ours[0], lost = ours[ours.Count - 1];
        var fired = new Dictionary<string, Dictionary<string, int>> { [shooter.Tag] = new Dictionary<string, int> { ["ssm"] = 6, ["torp"] = 2, ["shell"] = 100 } };
        sim.Battles.Apply(plan, new HashSet<string> { theirs[0].Tag, theirs[1].Tag, lost.Tag }, 1, fired);

        CampaignLog log = sim.State.Log;
        string place = sim.Battles.Where(plan.Engagement.Point);
        LogEntry loss = log.Losses.Single();
        Assert.True(loss.Name == lost.Hull.Name && loss.Class == sim.Catalog.DisplayName(lost.UnitIni) && loss.Unit == lost.GroupName && loss.Place == place
                    && loss.Event == "Battle" && loss.When == sim.State.Now && loss.UnitKey == CampaignLogs.KeyOf(lost.Hull), $"our loss: {loss.Name}, {loss.Class}, {loss.Place}, {loss.Event}");
        Assert.True(log.Kills.Sum(k => k.Count) == 2 && log.Kills.All(k => k.Kind == RecapKind.Ship && k.Place == place && k.Credit.StartsWith(shooter.Hull.Name)),
                    $"theirs: {string.Join(" / ", log.Kills.Select(k => $"{CampaignLogs.Units(k)} {k.Credit}"))}");
        Assert.True(log.Kills.Select(k => k.Name).All(n => n == sim.Catalog.DisplayName(theirs[0].UnitIni) || n == sim.Catalog.DisplayName(theirs[1].UnitIni)), "by class: no fog");
        UnitHonours honours = log.Honours[CampaignLogs.KeyOf(shooter.Hull)];
        Assert.True(honours.Kills == 2 && honours.Battles == 1 && honours.Weapons.Count == 2 && honours.Weapons["ssm"] == 6 && honours.Fought.Single() == $"{TimeText.Day(sim.State.Now)}: Battle, {place}",
                    $"her honours: {honours.Kills}, {honours.Battles}, {string.Join(", ", honours.Weapons)}, {string.Join(" / ", honours.Fought)}");
        Assert.True(ours.All(u => log.Honours[CampaignLogs.KeyOf(u.Hull)].Battles == 1) && log.Honours[CampaignLogs.KeyOf(lost.Hull)].LostAt == sim.State.Now,
                    "every ship of ours in it counted, the lost one marked");
        Assert.True(CampaignLogs.Ranked(log)[0] == honours && CampaignLogs.WeaponsOf(honours, 1) == "6 × ssm, + 1 more" && log.Counted == 1, "ranked first");
    }

    // ((Allied battle AI, package 4: allies marked, the game's credit) In a battle played with an allied
    // side, both groups firing as many rounds: each kill line names those the game credits it to, an ally's ship as "<name> (allied)", the
    // honours following (and so the battle report's Kills credited rows, which are these lines); a kill no one is credited with shared by the
    // rounds fired as before. With no list read, or no ally in the battle, the lines and honours are exactly as before.
    public static void TheKillLogFollowsTheGamesCreditBesideAllies()
    {
        (CampaignSim Sim, BattlePlan Plan) Fought(Dictionary<int, bool> killedBy, bool allies = true)
        {
            CampaignSim sim = AwardsTests.World();
            TaskForce desron = AwardsTests.Group(sim, "DESRON 15"), other = AwardsTests.Group(sim, "Escort Flotilla 3");
            BattlePlan plan = allies
                ? AwardsTests.Fight(sim, desron, new[] { 0, 1 }, also: other, shooters: new[] { desron, other }, killedBy: killedBy)
                : AwardsTests.Fight(sim, desron, new[] { 0, 1 }, shooters: new[] { desron }, killedBy: killedBy);
            return (sim, plan);
        }
        UnitHonours Honours(CampaignSim sim, BattlePlan plan, string group) => sim.State.Log.Honours[CampaignLogs.KeyOf(plan.Units.First(u => u.TaskForce?.Name == group).Hull)];
        List<LogEntry> Lines(CampaignSim sim, BattlePlan plan) => sim.State.Log.Kills.Where(k => k.Engagement == plan.Engagement.Id).ToList();
        string Shown(CampaignSim sim, BattlePlan plan) =>
            string.Join(" / ", Lines(sim, plan).Select(k => $"{k.Credit} | {k.Count} {k.Name}")) + " ; " + string.Join(", ", sim.State.Log.Honours.Values.OrderBy(h => h.Key).Select(h => $"{h.Name} {h.Kills}"));

        var (sim1, split) = Fought(new Dictionary<int, bool> { [0] = false, [1] = true });
        string his = Honours(sim1, split, "DESRON 15").Name, ally = Honours(sim1, split, "Escort Flotilla 3").Name;
        List<LogEntry> lines = Lines(sim1, split);
        Assert.True(lines.Sum(k => k.Count) == 2 && lines.Any(k => k.Credit == his && k.Count == 1) && lines.Any(k => k.Credit == $"{ally} (allied)" && k.Count == 1),
                    $"one his, one the ally's, each named apart, the ally marked: {Shown(sim1, split)}");
        Assert.True(Honours(sim1, split, "DESRON 15").Kills == 1 && Honours(sim1, split, "Escort Flotilla 3").Kills == 1, $"the honours the same: {Shown(sim1, split)}");

        var (sim2, theirs) = Fought(new Dictionary<int, bool> { [0] = true, [1] = true });
        Assert.True(Lines(sim2, theirs).All(k => k.Credit == $"{ally} (allied) × 2") && Honours(sim2, theirs, "DESRON 15").Kills == 0 && Honours(sim2, theirs, "Escort Flotilla 3").Kills == 2,
                    $"both the ally's: none named his: {Shown(sim2, theirs)}");

        var (sim3, unknown) = Fought(new Dictionary<int, bool> { [0] = true });
        Assert.True(Lines(sim3, unknown).Any(k => k.Credit == $"{ally} (allied)") && Lines(sim3, unknown).Sum(k => k.Count) == 2
                    && Honours(sim3, unknown, "DESRON 15").Kills + Honours(sim3, unknown, "Escort Flotilla 3").Kills == 2,
                    $"one the ally's, the other no one's (shared by the rounds fired, among both): {Shown(sim3, unknown)}");

        // No list read beside the ally, and no ally in the battle with a list: as before, no "(allied)" anywhere.
        var (sim4, unread) = Fought(null);
        Assert.True(Lines(sim4, unread).All(k => !k.Credit.Contains("(allied)")) && Honours(sim4, unread, "DESRON 15").Kills + Honours(sim4, unread, "Escort Flotilla 3").Kills == 2,
                    $"none read: shared by the rounds fired, as before: {Shown(sim4, unread)}");
        var (sim5, alone) = Fought(new Dictionary<int, bool> { [0] = true, [1] = true }, allies: false);
        var (sim6, aloneBefore) = Fought(null, allies: false);
        Assert.True(Shown(sim5, alone) == Shown(sim6, aloneBefore)
                    && Lines(sim5, alone).All(k => k.Credit == $"{his} × 2"),$"no ally: the list changes nothing:\n{Shown(sim5, alone)}\n{Shown(sim6, aloneBefore)}");
    }

    // ((Allied battle AI, package 4: tied now) A carrier's aircraft launched in the battle (no
    // campaign tag) shot down beside an ally: three MiG-23s of the enemy carrier "cv-red" lost, the game crediting one to the allies and one to
    // his taskforce, both groups firing 4 SAMs: one line "<ally> (allied)", one his ship's, the third shared by the rounds fired; the
    // honours the same. Without the list, or with no ally in the battle, every line as before.
    public static void LaunchedAircraftFollowTheGamesCreditBesideAllies()
    {
        const string carrier = "cv-red", type = "vvs_mig-23";
        (CampaignSim Sim, BattlePlan Plan, List<LogEntry> Lines) Downed(bool allies, bool list)
        {
            CampaignSim sim = AwardsTests.World();
            TaskForce desron = AwardsTests.Group(sim, "DESRON 15"), other = AwardsTests.Group(sim, "Escort Flotilla 3");
            BattlePlan plan = allies
                ? AwardsTests.Fight(sim, desron, new int[0], also: other, killedBy: new Dictionary<int, bool>())
                : AwardsTests.Fight(sim, desron, new int[0], killedBy: new Dictionary<int, bool>());
            plan.WingKilledBy = list ? new Dictionary<(string, string), (int, int)> { [(carrier, type)] = (1, 1) } : null;
            var fired = new Dictionary<string, Dictionary<string, int>> { [plan.Units.First(u => u.TaskForce == desron).Tag] = new Dictionary<string, int> { ["sam"] = 4 } };
            if (allies)
                fired[plan.Units.First(u => u.TaskForce == other).Tag] = new Dictionary<string, int> { ["sam"] = 4 };
            var wingLost = Enumerable.Repeat(("red", carrier, type), 3).ToList();
            Recaps.Count(sim.State, sim.Catalog, plan, new HashSet<string>(), wingLost: wingLost, fired: fired, happened: "Air battle");
            return (sim, plan, sim.State.Log.Kills.Where(k => k.Engagement == plan.Engagement.Id && k.Kind == RecapKind.Aircraft).ToList());
        }
        UnitHonours Of(CampaignSim sim, BattlePlan plan, string group) => sim.State.Log.Honours[CampaignLogs.KeyOf(plan.Units.First(u => u.TaskForce?.Name == group).Hull)];
        string Shown(List<LogEntry> lines) => string.Join(" / ", lines.Select(k => $"{k.Credit} | {k.Count} {k.Name}"));

        var (sim1, plan1, lines1) = Downed(true, true);
        string his = Of(sim1, plan1, "DESRON 15").Name, ally = Of(sim1, plan1, "Escort Flotilla 3").Name;
        Assert.True(lines1.Sum(k => k.Count) == 3 && lines1.Any(k => k.Credit == $"{ally} (allied)") && lines1.Any(k => k.Credit == his) && lines1.Count == 3,
                    $"one the allies', one his, one shared by the rounds fired: {Shown(lines1)}");
        int hisKills = Of(sim1, plan1, "DESRON 15").Kills, allyKills = Of(sim1, plan1, "Escort Flotilla 3").Kills;
        Assert.True(hisKills + allyKills == 3 && hisKills >= 1 && allyKills >= 1, $"the honours the same: {hisKills} and {allyKills}");
        var (_, _, lines2) = Downed(true, false);
        Assert.True(lines2.Sum(k => k.Count) == 3 && lines2.Select(k => k.Credit).Distinct().Count() == 1, $"no list: all three shared as before: {Shown(lines2)}");
        var (_, _, alone) = Downed(false, true);
        var (_, _, aloneBefore) = Downed(false, false);
        Assert.True(Shown(alone) == Shown(aloneBefore) && alone.All(k => !k.Credit.Contains("(allied)")), $"no ally: the list changes nothing:\n{Shown(alone)}\n{Shown(aloneBefore)}");

        // (A record one of his units and one of the allies' share (a squadron with a flight on each side; here an allied
        // ship given his ship's hull, so that both are kept by one record): a kill the game gives the allies, fired for by the allied unit
        // alone, is named "(allied)" by its share; in the share of no one's the shared record keeps its plain name.)
        {
            CampaignSim sim = AwardsTests.World();
            TaskForce desron = AwardsTests.Group(sim, "DESRON 15"), other = AwardsTests.Group(sim, "Escort Flotilla 3");
            BattlePlan plan = AwardsTests.Fight(sim, desron, new int[0], also: other, killedBy: new Dictionary<int, bool>());
            BattleUnit mine = plan.Units.First(u => u.TaskForce == desron), theirs = plan.Units.First(u => u.TaskForce == other);
            theirs.Hull = mine.Hull;
            plan.WingKilledBy = new Dictionary<(string, string), (int, int)> { [(carrier, type)] = (1, 0) };
            var fired = new Dictionary<string, Dictionary<string, int>> { [theirs.Tag] = new Dictionary<string, int> { ["sam"] = 4 } };
            Recaps.Count(sim.State, sim.Catalog, plan, new HashSet<string>(), wingLost: Enumerable.Repeat(("red", carrier, type), 2).ToList(), fired: fired, happened: "Air battle");
            List<LogEntry> lines = sim.State.Log.Kills.Where(k => k.Engagement == plan.Engagement.Id && k.Kind == RecapKind.Aircraft).ToList();
            string shared = sim.State.Log.Honours[CampaignLogs.KeyOf(mine.Hull)].Name;
            Assert.True(lines.Any(k => k.Credit == $"{shared} (allied)") && lines.Any(k => k.Credit == shared),
                        $"the allies' kill named \"(allied)\" by its share, the one of no one's plain: {Shown(lines)}");
        }
    }

    // ((Allied battle AI, package 4: Career only) The allies' sentence in the notes under the Victory
    // recap and the kill log in Career only; in Theatre Commander the notes word for word as before this work (the parent commit ef9ecbfc's).
    public static void TheNotesNameTheAlliesInCareerOnly()
    {
        CampaignSim theatre = AwardsTests.World(career: false), career = AwardsTests.World();
        const string recapBefore = "The game does not say who sank what: a kill is shared among our units that fired weapons able to hit that kind of target, "
                                   + "by the rounds fired. Weapons are counted for all our units in an auto-resolved battle, and in a battle played for "
                                   + "those still afloat or flying when it ended; not for guns, countermeasures or a carrier's air wing in a battle left to "
                                   + "auto-resolve.";
        const string logBefore = "Each unit is kept by its own record: a ship built under the name of one lost is a ship of her own. Enemy losses are named as the battle's "
                                 + "report named them: \"Unidentified\" until identified. Aircraft are listed by event, squadron and type. Kills are those of battles and "
                                 + "air strikes, shared among our units that fired weapons able to hit that kind of target, by the rounds fired, as in the recap.";
        Assert.True(Recaps.Text(theatre.State).Note == recapBefore, $"Theatre Commander, the recap's note as before: {Recaps.Text(theatre.State).Note}");
        Assert.True(CampaignLogs.Note(theatre.State) == logBefore, $"Theatre Commander, the log's note as before: {CampaignLogs.Note(theatre.State)}");
        Assert.True(Recaps.Text(career.State).Note.Contains("In a battle played beside allies the game's own credit comes first") && !Recaps.Text(career.State).Note.Contains("The game does not say"),
                    $"Career, the recap's note: {Recaps.Text(career.State).Note}");
        Assert.True(CampaignLogs.Note(career.State).Contains("their units marked \"(allied)\""), $"Career, the log's note: {CampaignLogs.Note(career.State)}");
    }

    // An auto-resolved battle goes through the same place: as many lines as the resolver destroyed, named so.
    public static void AnAutoResolvedBattleIsLogged()
    {
        var (sim, plan) = RecapTests.Battle();
        AutoResolve.Outcome outcome = null;
        for (int seed = 1; seed <= 400; seed++)
        {
            outcome = AutoResolve.Resolve(plan, sim.Catalog, seed);
            if (plan.Units.Any(u => u.SideId == "red" && outcome.Destroyed.Contains(u.Tag)) && plan.Units.Any(u => u.SideId == "blue" && outcome.Destroyed.Contains(u.Tag)))
                break;
        }
        int theirLost = plan.Units.Count(u => u.SideId == "red" && u.Kind != BattleUnitKind.Field && outcome.Destroyed.Contains(u.Tag)) + outcome.AirWingLost.Count(l => l.SideId == "red");
        int ourLost = plan.Units.Count(u => u.SideId == "blue" && u.Kind != BattleUnitKind.Field && outcome.Destroyed.Contains(u.Tag)) + outcome.AirWingLost.Count(l => l.SideId == "blue");
        Assert.True(theirLost > 0 && ourLost > 0, "(a seed with losses on both sides)");
        sim.Battles.Apply(plan, outcome.Destroyed, outcome.Hours, outcome.Fired, autoResolved: true, damage: outcome.Damage, airWingLost: outcome.AirWingLost, wingUsed: outcome.WingUsed);
        CampaignLog log = sim.State.Log;
        Assert.True(log.Kills.Sum(k => k.Count) == theirLost && log.Losses.Sum(k => k.Count) == ourLost, $"as the resolver left it ({log.Kills.Sum(k => k.Count)}/{theirLost}, {log.Losses.Sum(k => k.Count)}/{ourLost})");
        Assert.True(log.Kills.Concat(log.Losses).All(e => e.Event == "Battle (auto-resolved)"), "named auto-resolved");
        Assert.True(log.Kills.Sum(k => k.Count) == sim.State.Recap.Kills.Values.Sum() && log.Losses.Sum(k => k.Count) == sim.State.Recap.Losses.Values.Sum(), "as the recap counts them");
        Assert.True(log.Honours.Values.Sum(h => h.Kills) <= theirLost && log.Honours.Values.All(h => h.Battles == 1) && log.Counted == 1,
                    "the kills credited no more than were made, each of ours in it counted once");
    }

    // ((Sunk enemies become identified in the kill stats, so that the player can see them) Under the fog
    // of war the battle's report names the enemy's losses as they were seen ("Unidentified ship" until identified); the kill log names
    // every ship and submarine sunk by her class all the same, with her unit file (the table's profile) and her flag, still not her
    // group, and keeps beside it what the report called her (SeenAs) where the report did not identify her.
    public static void SunkEnemiesAreNamedInTheKillLogWhateverTheFog()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        TaskForce Named(string name) => sim.State.TaskForces.First(t => t.Name == name);
        TaskForce desron = Named("DESRON 15"), frunze = Named("Frunze Group"), eastSea = Named("East Sea Fleet Destroyer Flotilla"), kamchatka = Named("Kamchatka Submarine Flotilla");
        var plan = new BattlePlan { Engagement = new Engagement { Id = 901, Point = new GeoPoint(30, 150), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
        foreach (TaskForce t in new[] { desron, frunze, eastSea, kamchatka })
            foreach (Hull hull in t.Ships)
                plan.Units.Add(new BattleUnit { Tag = $"t{hull.Id}", SideId = t.SideId, UnitIni = hull.UnitIni, Kind = sim.Catalog.IsSubmarine(hull.UnitIni) ? BattleUnitKind.Submarine : BattleUnitKind.Ship,
                                                TaskForce = t, Hull = hull, GroupName = t.Name, GroupId = t.Id });
        var destroyed = new HashSet<string> { $"t{frunze.Ships[1].Id}", $"t{eastSea.Ships[0].Id}", $"t{kamchatka.Ships[0].Id}" };
        SideIntel intel = sim.State.IntelOf("blue");
        intel.Contacts.Clear();
        intel.Contacts[frunze.Id] = new Contact { MoverId = frunze.Id, Kind = ContactKind.Surface, Count = frunze.Ships.Count, LastSeen = sim.State.Now, Position = frunze.Position };
        intel.Contacts[eastSea.Id] = new Contact { MoverId = eastSea.Id, Kind = ContactKind.Surface, Count = eastSea.Ships.Count, Identified = true, LastSeen = sim.State.Now, Position = eastSea.Position };
        string frunzeType = sim.Catalog.DisplayName(frunze.Ships[1].UnitIni);
        string eastSeaUnit = eastSea.Ships[0].UnitIni;
        // (The three sunk, taken before the result takes them out of their groups.)
        var sunk = new[] { frunze.Ships[1], eastSea.Ships[0], kamchatka.Ships[0] };
        sim.Battles.Apply(plan, destroyed, 1);
        BattleReport report = sim.State.Reports.Last();
        List<string> logged = sim.State.Log.Kills.SelectMany(k => Enumerable.Repeat(k.Name, k.Count)).OrderBy(n => n).ToList();
        // (The report as before: the Frunze Group's ship, a contact not identified, and the submarine never held, unnamed.)
        Assert.True(report.Enemy.Lost.Contains("Unidentified ship") && report.Enemy.Lost.Contains("Unidentified submarine"),
                    $"the report shows what was seen: {string.Join(" / ", report.Enemy.Lost)}");
        Assert.True(logged.SequenceEqual(sunk.Select(h => sim.Catalog.DisplayName(h.UnitIni)).OrderBy(n => n)) && logged.Contains(frunzeType),
                    $"the kill log names all three by class: {string.Join(" / ", logged)}");
        Assert.True(sim.State.Log.Kills.All(k => k.UnitIni != null && sunk.Any(h => h.UnitIni == k.UnitIni) && !string.IsNullOrEmpty(k.Nation)),
                    $"each with her unit file and flag, for the table: {string.Join(" / ", sim.State.Log.Kills.Select(k => $"{k.UnitIni} {k.Nation}"))}");
        Assert.True(sim.State.Log.Kills.Single(k => k.UnitIni == eastSeaUnit).SeenAs == null
                    && sim.State.Log.Kills.Where(k => k.UnitIni != eastSeaUnit).All(k => k.SeenAs == "Unidentified ship" || k.SeenAs == "Unidentified submarine"),
                    $"what the report called them: {string.Join(" / ", sim.State.Log.Kills.Select(k => k.SeenAs ?? "(as named)"))}");
        Assert.True(sim.State.Log.Kills.All(k => string.IsNullOrEmpty(k.Unit) && string.IsNullOrEmpty(k.Class)), "but not their groups");
    }

    // Our strike on a base: the parked aircraft destroyed are kills credited to the raiders' squadron, by its own record; the raiders
    // shot down are losses of that squadron, a line by type ("2 × B-52G"); its record counts the strike and the bombs dropped.
    // ((1.0.1, the squadron rule for every side) As RecapTests.AStrikeOnABaseIsCounted: the first of a few worlds, each with one more id spent
    // first, whose strike does something of each.)
    public static void AStrikeOnABaseIsLogged()
    {
        bool done = false;
        for (int spent = 0; spent < 8 && !done; spent++)
        RecapTests.InWorld(sim =>
        {
            for (int i = 0; i < spent; i++)
                sim.State.NextId();
            foreach (BaseDefinition b in sim.Invasions.Place(sim.State.Definition.Base("longtian")))
            {
                sim.State.StockOf(b.id).Clear();
                sim.State.StockOf(b.id).Add(sim.State.TargetOf(b.id));
            }
            Flight flight = RecapTests.Bombers(sim, "longtian", 3, "StrikeHeavy");
            Squadron wing = sim.State.Squadron(flight.SquadronId);
            Squadron fighters = sim.State.Squadrons.First(s => s.BaseId == "longtian");
            int parked = fighters.Airframes.Count, stored = sim.Invasions.StoredAt(sim.State.Definition.Base("longtian")).Count;
            Assert.True(sim.Missions.StrikeBase(flight, sim.State.Definition.Base("longtian")) == null, "strike ordered");
            int destroyed = parked - fighters.Airframes.Count, downed = 4 - flight.Airframes.Count;
            CampaignLog log = sim.State.Log;
            string name = sim.State.Definition.Base("longtian").name;
            if (destroyed == 0 || downed == 0)
                return;
            done = true;
            // (And its stored defenders the strike destroyed, by their kind.)
            int defenders = stored - sim.Invasions.StoredAt(sim.State.Definition.Base("longtian")).Count;
            Assert.True(log.Kills.Sum(k => k.Count) == destroyed + defenders && log.Kills.Where(k => k.Kind != RecapKind.Land).All(k => k.Kind == RecapKind.Aircraft && k.Event == $"Our air strike on {name}" && k.Place == name
                                                                                  && k.Credit == (destroyed == 1 ? wing.Name : $"{wing.Name} × {destroyed}")),
                        $"the kills: {string.Join(" / ", log.Kills.Select(k => $"{CampaignLogs.Units(k)}: {k.Credit}"))}");
            LogEntry loss = log.Losses.Single();
            Assert.True(loss.Count == downed && loss.Name == sim.Catalog.DisplayName("usaf_b-52g") && loss.Unit == wing.Name && loss.UnitKey == CampaignLogs.KeyOf(wing),
                        $"the raiders: {CampaignLogs.Units(loss)} ({loss.Unit})");
            UnitHonours honours = log.Honours[CampaignLogs.KeyOf(wing)];
            Assert.True(honours.Kills == destroyed + defenders && honours.Battles == 1 && honours.Weapons.GetValueOrDefault("bomb") == 12 * flight.Airframes.Count && honours.LostAt == null,
                        $"its record: {honours.Kills}, {honours.Battles}, {string.Join(", ", honours.Weapons)}");
        });
        Assert.True(done, "(something of each in one of the worlds)");
    }

    // Our units lost outside a battle: not a flight run dry (it turns home), a group trapped in a port that fell (by ship), a squadron with no field left
    // (its record marked lost).
    public static void LossesOutsideABattleAreLogged()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron squadron = sim.State.Squadrons.First(s => s.SideId == "blue" && s.Airframes.Count >= 2);
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = "Dry 1", SideId = "blue", Nation = "US", SquadronId = squadron.Id, UnitIni = squadron.Airframes[0].UnitIni,
            Position = new GeoPoint(30, 140), SpeedKnots = 400, FuelNm = 0, MaxFuelNm = 1000,
        };
        foreach (Airframe a in squadron.Airframes.Where(a => a.UnitIni == flight.UnitIni).Take(2))
        {
            a.Status = AirframeStatus.Airborne;
            flight.Airframes.Add(a);
        }
        sim.State.Flights.Add(flight);
        sim.Air.UpdateFlight(flight, 1, 0.1, false);
        // ((Aircraft no longer run out of fuel on the campaign map: they always reach the base when they RTB) Not
        // lost, nothing logged: it turns home.)
        Assert.True(sim.State.Flights.Contains(flight) && flight.Returning && flight.FuelNm == 0 && sim.State.Log.Losses.Count == 0, "a dry flight turns home, not lost");

        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        Hull ship = desron.Ships[0];
        CampaignLogs.ShipHonours(sim.State, sim.Catalog, ship);
        CampaignLogs.ShipLost(sim.State, sim.Catalog, desron, ship, "Trapped when Yokosuka fell", "Yokosuka");
        LogEntry trapped = sim.State.Log.Losses.Last();
        Assert.True(trapped.Name == ship.Name && trapped.UnitKey == CampaignLogs.KeyOf(ship) && sim.State.Log.Honours[CampaignLogs.KeyOf(ship)].LostAt == sim.State.Now
                    && sim.State.Log.Honours[CampaignLogs.KeyOf(ship)].LostIn.Contains("Trapped"), "a ship trapped: logged, her record marked");

        CampaignLogs.SquadronHonours(sim.State, sim.Catalog, squadron, squadron.Airframes[0].UnitIni);
        int left = squadron.Airframes.Count;
        CampaignLogs.SquadronLost(sim.State, sim.Catalog, squadron, "Misawa AB fell, no airfield left", "Misawa AB");
        Assert.True(sim.State.Log.Losses.Where(e => e.Event.StartsWith("Misawa")).Sum(e => e.Count) == left && sim.State.Log.Honours[CampaignLogs.KeyOf(squadron)].LostAt != null,
                    "a squadron lost whole: its aircraft by type, its record marked");
        Assert.True(CampaignLogs.Label(sim.State.Log.Honours[CampaignLogs.KeyOf(squadron)]).EndsWith($"(lost {TimeText.Day(sim.State.Now)})")
                    && CampaignLogs.Label(sim.State.Log.Honours[CampaignLogs.KeyOf(ship)]).EndsWith($"(sunk {TimeText.Day(sim.State.Now)})"), "shown lost and sunk");

        // The enemy's losses outside a battle are not ours to log.
        Flight red = new Flight { Id = sim.State.NextId(), Name = "Red 1", SideId = "red", UnitIni = flight.UnitIni };
        int before = sim.State.Log.Losses.Count;
        CampaignLogs.AircraftLost(sim.State, sim.Catalog, red, 2, "Ran out of fuel");
        Assert.True(sim.State.Log.Losses.Count == before, "not the enemy's");
    }

    // The Victory panel's tabs are wired: the objectives in their tab, the three logs bound to the view model's lists, the filter and
    // the pages, each tab's content shown by its tab.
    public static void TheVictoryPanelHasTheLogTabs()
    {
        string ui = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "UI", "Strategy"));
        // ((Rework Q1.0) The Victory panel a full window of its own (Panels/VictoryWindow.xaml), its tabs in the shared header (Kit/StripHeader.xaml,
        // the view model's PanelHeader over its Tabs).)
        string victory = System.IO.File.ReadAllText(System.IO.Path.Combine(ui, "Panels", "VictoryWindow.xaml"));
        Assert.True(victory.Contains("<!-- include: StripHeader.xaml") && System.IO.File.ReadAllText(System.IO.Path.Combine(ui, "..", "Kit", "StripHeader.xaml")).Contains("Content=\"{Binding Tabs}\"")
                    && System.IO.File.ReadAllText(System.IO.Path.Combine(ui, "VictoryPanelViewModel.cs")).Contains("new PanelHeader(\"Victory\", StripGlyphs.Cup, \"\", Tabs)"),
                    "its tabs in the window's header");
        // ((Rework Q1.4, view 6) The four log tabs: one table look, the kind and nation switches, the page control; the Note cut (its (i)).
        // tests/UI.Tests/VictoryViewModelTests runs them.)
        foreach (string binding in new[] { "{Binding ObjectivesVisibility}", "{Binding WarWillVisibility}", "{Binding LossesTab.Visibility}", "{Binding KillsTab.Visibility}",
                                           "{Binding HonoursTab.Visibility}", "{Binding BattlesTab.Visibility}", "{Binding Losses}", "{Binding Kills}", "{Binding Honours}", "{Binding Battles}",
                                           "{Binding KindChoices}", "{Binding NationChoices}", "{Binding NewerCommand}", "{Binding OlderCommand}", "{Binding LogTip}" })
            Assert.True(victory.Contains(binding), $"bound: {binding}");
        Assert.True(!victory.Contains("{Binding Log.Note}") && !victory.Contains("{Binding Recap}") && !victory.Contains("{Binding FilterItems}"), "the cuts: the Note, the recap, the old filter bar");
        string model = System.IO.File.ReadAllText(System.IO.Path.Combine(ui, "VictoryPanelViewModel.cs")) + System.IO.File.ReadAllText(System.IO.Path.Combine(ui, "CampaignLogViewModel.cs"));
        foreach (string property in new[] { "PanelTab FirstTab", "PanelTab LossesTab", "PanelTab KillsTab", "PanelTab HonoursTab", "PanelTab BattlesTab", "CampaignLogViewModel Log",
                                            "Visibility LogVisibility", "ObservableCollection<LogLine> Losses", "ObservableCollection<LogLine> Kills", "ObservableCollection<HonoursLine> Honours",
                                            "ObservableCollection<BattleLine> Battles", "List<SwitchChoice> KindChoices" })
            Assert.True(model.Contains(property), $"the view model has {property}");
    }

    // Our convoy lost in port when its depot falls: each ship in the loss log; a merchant has no honours record
    // (she fights nothing), in a battle either.
    public static void AConvoyLostInPortIsLogged()
    {
        // (Yokosuka a depot with convoys of its own, as SupplyFleetTests' world.)
        CampaignSim sim = TestWorld.NewSim(campaign =>
        {
            campaign.Base("yokosuka").depot = true;
            campaign.Base("yokosuka").convoys = 2;
            campaign.convoys.merchants["US"] = new List<string> { "civ_ms_freighter_a" };
            campaign.convoys.escorts["US"] = "usn_ff_knox_84";
        });
        BaseDefinition yokosuka = sim.State.Definition.Base("yokosuka");
        // ((Rework N2) No standing fleets: a named convoy formed there and kept in port.)
        TaskForce formed = sim.Supply.Sail("blue", yokosuka, sim.State.Definition.Base("guam"), new BaseStock());
        formed.PortId = "yokosuka";
        formed.Position = sim.State.Position(yokosuka);
        formed.Route.Clear();
        formed.Convoy.Phase = ConvoyPhase.InPort;
        formed.Convoy.ToBaseId = "yokosuka";
        List<TaskForce> convoys = sim.State.TaskForces.Where(t => t.Convoy != null && t.SideId == "blue" && t.PortId == "yokosuka" && t.Convoy.FromBaseId == "yokosuka").ToList();
        int ships = convoys.Sum(c => c.Ships.Count);
        Assert.True(ships > 0, "(convoys of ours in port at Yokosuka, its depot)");
        Hull merchant = convoys.SelectMany(c => c.Ships).First(h => sim.Catalog.Ship(h.UnitIni).Merchant);
        Assert.True(CampaignLogs.ShipHonours(sim.State, sim.Catalog, merchant) == null && !sim.State.Log.Honours.ContainsKey(CampaignLogs.KeyOf(merchant)), "no record for a merchant");
        sim.Invasions.Capture(yokosuka, "red", new List<GroundUnit>());
        List<LogEntry> lost = sim.State.Log.Losses.Where(e => e.Event == $"Lost in port when {yokosuka.name} fell").ToList();
        Assert.True(lost.Count == ships && lost.All(e => e.Place == yokosuka.name && e.Count == 1) && lost.Any(e => e.UnitKey == CampaignLogs.KeyOf(merchant)),
                    $"each ship of them ({lost.Count} of {ships}): {string.Join(" / ", lost.Select(e => e.Name))}");
    }

    // A squadron folded into another (a detachment back with its squadron; a squadron moved whole to its
    // detachment): its record goes into the other's, kills, battles and weapons added up; or becomes the other's when that has none.
    public static void AFoldedSquadronsRecordGoesIntoTheOther()
    {
        CampaignSim sim = TestWorld.NewSim();
        const string f15 = "usaf_f-15c";
        var hawks = new Squadron { Id = sim.State.NextId(), Name = "Hawks", SideId = "blue", BaseId = "atsugi" };
        for (int i = 0; i < 4; i++)
            hawks.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = f15, Status = AirframeStatus.Ready });
        sim.State.Squadrons.Add(hawks);
        void Land(Squadron from, int count, string field) =>
            sim.Air.LandSortie(from, f15, sim.Catalog.Aircraft(f15).Loadouts[0].Name, from.Airframes.Take(count).ToList(), new Dictionary<string, int>(), field);
        Land(hawks, 2, "misawa");
        Squadron det = sim.State.Squadrons.Single(s => s.ParentId == hawks.Id);
        UnitHonours parent = CampaignLogs.SquadronHonours(sim.State, sim.Catalog, hawks, f15), detached = CampaignLogs.SquadronHonours(sim.State, sim.Catalog, det, f15);
        parent.Kills = 3;
        parent.Battles = 2;
        parent.Fought.AddRange(new[] { "1 May: Battle, a", "2 May: Battle, b" });
        parent.Weapons["AIM-7M"] = 4;
        detached.Kills = 2;
        detached.Battles = 1;
        detached.Fought.Add("3 May: Battle, c");
        detached.Weapons["AIM-7M"] = 2;
        detached.Weapons["AIM-9L"] = 1;
        sim.State.Log.Losses.Add(new LogEntry { Name = "F-15C", Unit = det.Name, UnitKey = CampaignLogs.KeyOf(det), Event = "Battle" });
        // The rest of the squadron joins its detachment: the squadron moves, the detachment folded into it.
        Land(hawks, 2, "misawa");
        Assert.True(!sim.State.Squadrons.Contains(det) && hawks.BaseId == "misawa", "(folded)");
        CampaignLog log = sim.State.Log;
        Assert.True(!log.Honours.ContainsKey(CampaignLogs.KeyOf(det)) && log.Honours[CampaignLogs.KeyOf(hawks)] == parent, "one record left, the squadron's");
        Assert.True(parent.Kills == 5 && parent.Battles == 3 && parent.Weapons["AIM-7M"] == 6 && parent.Weapons["AIM-9L"] == 1 && parent.Fought.Count == 3,
                    $"added up ({parent.Kills}, {parent.Battles}, {string.Join(", ", parent.Weapons)}, {parent.Fought.Count})");
        Assert.True(log.Losses.Single().UnitKey == CampaignLogs.KeyOf(hawks) && log.Losses.Single().Unit == "Hawks det.", "its loss lines kept by the squadron now, under the name they had");
        Assert.True(CampaignLogs.Ranked(log).Count(h => h.Name.StartsWith("Hawks")) == 1, "one line in the honours table");

        // A detachment emptied into another field's detachment with no record: its record becomes that one's.
        Land(hawks, 1, "chitose");
        Squadron atChitose = sim.State.Squadrons.Single(s => s.ParentId == hawks.Id);
        UnitHonours chitose = CampaignLogs.SquadronHonours(sim.State, sim.Catalog, atChitose, f15);
        chitose.Kills = 1;
        Land(atChitose, 1, "atsugi");
        Squadron atAtsugi = sim.State.Squadrons.Single(s => s.ParentId == hawks.Id);
        Assert.True(!sim.State.Squadrons.Contains(atChitose) && log.Honours.TryGetValue(CampaignLogs.KeyOf(atAtsugi), out UnitHonours moved) && moved == chitose
                    && moved.Name == atAtsugi.Name && moved.Key == CampaignLogs.KeyOf(atAtsugi) && !log.Honours.ContainsKey(CampaignLogs.KeyOf(atChitose)), "renamed to the one it went into");
    }

    // A carrier air wing's stand-off missiles (its flight of no squadron): the salvo knows her, and its kills over
    // the base are the wing's, its weapons too.
    public static void ACarrierWingsSalvoIsCreditedToTheWing()
    {
        RecapTests.InWorld(sim =>
        {
            Hull carrier = sim.State.TaskForces.SelectMany(t => t.Ships).First(h => h.UnitIni == "usn_cvn_enterprise");
            BaseDefinition longtian = sim.State.Definition.Base("longtian");
            Flight flight = RecapTests.Bombers(sim, "longtian", 300, "LandAttack");
            flight.SquadronId = 0;
            flight.CarrierHullId = carrier.Id;
            int missiles = flight.Weapons["tlam"];
            sim.Strikes.Release(flight, longtian);
            Salvo salvo = sim.State.Salvos.Single();
            Assert.True(salvo.CarrierHullId == carrier.Id && salvo.SquadronId == 0, "the salvo knows her");
            UnitHonours wing = sim.State.Log.Honours[CampaignLogs.WingKeyOf(carrier.Id)];
            Assert.True(wing.Weapons.GetValueOrDefault("tlam") == missiles && wing.Name == $"{Hull.ShortName(carrier.Name)} air wing", $"its weapons ({wing.Name}: {string.Join(", ", wing.Weapons)})");
            sim.Strikes.Arrive(salvo);
            int kills = sim.State.Recap.Kills.Values.Sum();
            // (A credit is by kind of kill, the stored defenders destroyed one of them.)
            Assert.True(wing.Battles == 1 && wing.Kills == kills && sim.State.Log.Kills.All(k => k.Credit.StartsWith(wing.Name, StringComparison.Ordinal)),
                        $"the strike and its kills ({wing.Battles}, {wing.Kills} of {kills})");
        });
    }

    // A long campaign's log is kept to CampaignLog.MaxEntries a log, the oldest dropped and the panel told.
    public static void TheLogIsBounded()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignLog log = sim.State.Log;
        for (int i = 0; i < CampaignLog.MaxEntries + 5; i++)
            log.Add(log.Kills, new LogEntry { When = sim.State.Now, Kind = RecapKind.Aircraft, Name = $"MiG {i}" });
        Assert.True(log.Kills.Count == CampaignLog.MaxEntries && log.KillsDropped == 5 && log.Kills[0].Name == "MiG 5" && log.Losses.Count == 0, "the oldest dropped");
        Assert.True(CampaignLogs.Newest(log.Kills, null)[0].Name == $"MiG {CampaignLog.MaxEntries + 4}" && CampaignLogs.Note(sim.State).Contains("Only the last"), "newest first, and said");
        Assert.True(CampaignLogs.Newest(log.Kills, RecapKind.Ship).Count == 0, "filtered by kind");
    }

    // Saved and read back as it was; an older save's opens empty, the panel saying its earlier battles are not in it.
    public static void TheLogIsSavedAndAnOlderSaveStartsEmpty()
    {
        var (sim, plan) = RecapTests.Battle();
        List<BattleUnit> ours = RecapTests.Ships(plan, "blue"), theirs = RecapTests.Ships(plan, "red");
        sim.Battles.Apply(plan, new HashSet<string> { theirs[0].Tag, ours[ours.Count - 1].Tag }, 1, Fired(ours[0].Tag, "ssm", 4));
        string saved = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Log",
                                                                              SavedAt = new DateTime(2026, 10, 13, 12, 0, 0), CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId });
        CampaignState back = CampaignSave.Read(saved, TestWorld.Campaign, out _, out string refused);
        Assert.True(back != null, $"read ({refused})");
        CampaignLog a = sim.State.Log, b = back.Log;
        Assert.True(b.Losses.Count == a.Losses.Count && b.Kills.Count == a.Kills.Count && b.Honours.Count == a.Honours.Count && b.Counted == 1 && b.Next == a.Next,
                    "the same lines and records");
        UnitHonours shooter = b.Honours[CampaignLogs.KeyOf(ours[0].Hull)];
        Assert.True(shooter.Kills == 1 && shooter.Weapons["ssm"] == 4 && shooter.Fought.Count == 1 && b.Losses[0].Name == a.Losses[0].Name && b.Losses[0].When == a.Losses[0].When
                    && b.Kills[0].Credit == a.Kills[0].Credit, "as it was");

        // ((Rework P1) The 0.21.1 save this read went with the saves from before the enemy rework, refused now; the panel's sentence for
        // battles the log lacks stays, checked on an empty log with battles counted.)
        CampaignSim opened = TestWorld.NewSim();
        Assert.True(opened.State.Log != null && opened.State.Log.Losses.Count == 0 && opened.State.Log.Kills.Count == 0 && opened.State.Log.Honours.Count == 0, "empty, not missing");
        opened.State.War.Battles = 3;
        Assert.True(CampaignLogs.Note(opened.State).Contains("before this log was added"), "said so");
    }
}
