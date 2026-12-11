using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P: the enemy commanders stay coherent with the game master's cast) The enemy's
// named commanders (Sim/EnemyCommanders) with units the game master's cast (AI/Cast) adds and removes: known faces come back (one the player
// has met first, then the most experienced, then a new draw), only to their own kind of command and navy, their rank never lower, rested three
// days after their group left the map; a group the cast adds has its commander from the first minute, a post vacated by a loss still waits the
// hour; the quiet removal tells nothing; and no dead or captured man shown at a post again in the order of battle (a returned name).
internal static class EnemyCommanderCastTests
{
    private static CampaignDefinition _pacific;
    private static CampaignDefinition Pacific => _pacific ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // The frozen campaign with East Asia's fleets and sectors, under the fog; the red AI's planning held.
    private static CampaignSim World()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = true;
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
        });
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        return sim;
    }

    // A big red group (four of `unit`) added by the cast at Petropavlovsk now, as F7's test row adds one.
    private static TaskForce Arrive(CampaignSim sim, string unit = "wp_skr_krivak1")
    {
        SideAiState ai = sim.AI.Memory("red");
        var arrival = new Arrival { Id = ++ai.ArrivalsMade, SideId = "red", Purpose = ArrivalPurpose.Test, Decided = sim.State.Now, Due = sim.State.Now, PortId = "petropavlovsk" };
        arrival.Classes.AddRange(Enumerable.Repeat(unit, EnemyCommanders.BigShips));
        ai.Arrivals.Add(arrival);
        TaskForce group = sim.AI.Cast.Place(arrival, force: true);
        Assert.True(group != null && EnemyCommanders.Big(sim.State, sim.Catalog, group), $"(a big group of {unit} placed)");
        return group;
    }

    // The group gone from the map (as the cast's quiet removal leaves it) and the hourly sync after it.
    private static void Leave(CampaignSim sim, TaskForce group)
    {
        sim.State.TaskForces.Remove(group);
        EnemyCommanders.Sync(sim.State, sim.Catalog);
    }

    private static CommanderPerson Reserve(CampaignSim sim, string navy, string kind, double xp, string rank = CommanderBook.Captain)
    {
        CommanderPerson p = Commanders.Draw(sim.State, EnemyCommanders.Of(sim.State).Staff, "test/reserve", Commanders.Book(sim.State).Navy(navy), rank, false, CommanderStatus.Reserve);
        p.CommandKind = kind;
        p.Xp = xp;
        return p;
    }

    // (Known faces come back in this order: one the player has met (a dossier with Met), then the most experienced, then a new
    // draw, their record against him growing; aboard on arrival) A group the cast adds has its commander at once (no vacant hour); the next
    // ones take the met man first (his record kept and growing), then the most experienced, then a new draw.
    public static void KnownFacesComeBackMetFirstThenTheMostExperienced()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        EnemyCommand command = EnemyCommanders.Of(state);
        Assert.True(command.Staff.People.All(p => p.Status == CommanderStatus.Active), "(no one in the reserve at the start)");
        TaskForce first = Arrive(sim);
        EnemyPost post = command.PostOfGroup(first.Id);
        CommanderPerson aboard = EnemyCommanders.OfGroup(state, first.Id);
        Assert.True(post != null && aboard != null && post.VacantSince == default && aboard.CommandKind == EnemyCommanders.SurfaceCommand && aboard.Post == first.Name,
            $"aboard from the first minute, no vacancy ({aboard?.CommandKind})");
        string navy = aboard.Navy;
        CommanderPerson met = Reserve(sim, navy, EnemyCommanders.SurfaceCommand, 1);
        CommanderPerson seasoned = Reserve(sim, navy, EnemyCommanders.SurfaceCommand, 20);
        IntelReports.Meet(state, "blue", met, "battle", "Old Group");
        Dossier dossier = state.IntelReports.Of("blue").Dossiers[met.Id];
        dossier.Battles = 2;
        dossier.HisLosses = 1;
        TaskForce second = Arrive(sim);
        Assert.True(EnemyCommanders.OfGroup(state, second.Id) == met && met.Status == CommanderStatus.Active, "the man the player met comes back first, before a more experienced one");
        Assert.True(state.IntelReports.Of("blue").Dossiers[met.Id] == dossier && dossier.Battles == 2 && dossier.HisLosses == 1, "his record against us kept");
        // His record goes on growing: a battle against his new group.
        var plan = new BattlePlan { Engagement = new Engagement { Id = 77, Point = second.Position, PlayerSideId = "blue", EnemySideId = "red", At = state.Now } };
        plan.Units.Add(new BattleUnit { Tag = "r", SideId = "red", TaskForce = second, Hull = second.Ships[1], UnitIni = second.Ships[1].UnitIni, Kind = BattleUnitKind.Ship });
        EnemyCommanders.RecordAgainstUs(state, plan, new HashSet<string> { "r" });
        Assert.True(dossier.Battles == 3 && dossier.HisLosses == 2, $"his record grows ({dossier.Battles}, {dossier.HisLosses})");
        TaskForce third = Arrive(sim);
        Assert.True(EnemyCommanders.OfGroup(state, third.Id) == seasoned, "then the most experienced");
        int people = command.Staff.People.Count;
        TaskForce fourth = Arrive(sim);
        CommanderPerson drawn = EnemyCommanders.OfGroup(state, fourth.Id);
        Assert.True(drawn != null && command.Staff.People.Count == people + 1 && drawn != met && drawn != seasoned && drawn != aboard, "then a new draw");
    }

    // (His own kind of command, in his own navy; his rank never goes down; rested: not back at sea within three days of his last
    // group leaving the map) A commander whose group left: in the reserve, ashore from then, nothing told; back only after three days, only to a
    // group of his kind, at the higher of his rank and the post's (and kept so at the hourly sync); a submarine commander only to submarines.
    public static void ARestedManReturnsToHisOwnKindAtHisRank()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        EnemyCommand command = EnemyCommanders.Of(state);
        TaskForce first = Arrive(sim);
        CommanderPerson him = EnemyCommanders.OfGroup(state, first.Id);
        int told = state.Messages.Count, reports = state.IntelReports.Of("blue").Reports.Count;
        Leave(sim, first);
        Assert.True(him.Status == CommanderStatus.Reserve && him.AshoreSince == state.Now && command.PostOfGroup(first.Id) == null, "his group gone: in the reserve, ashore now");
        Assert.True(state.Messages.Count == told && state.IntelReports.Of("blue").Reports.Count == reports && !state.IntelReports.Of("blue").Dossiers.ContainsKey(him.Id),
            "quiet: no message, no report, no dossier");
        him.RankKey = CommanderBook.Flag1;
        CommanderPerson boatman = Reserve(sim, him.Navy, EnemyCommanders.SubmarineCommand, 50);
        boatman.AshoreSince = state.Now.AddDays(-10);
        // Two days on: not him (resting), not the submarine man (not his kind).
        state.Now = state.Now.AddDays(2);
        TaskForce second = Arrive(sim);
        CommanderPerson other = EnemyCommanders.OfGroup(state, second.Id);
        Assert.True(other != him && other != boatman && him.Status == CommanderStatus.Reserve && boatman.Status == CommanderStatus.Reserve,
            "within three days he rests; the submarine man never takes a surface group");
        // Three days on: him, still a Commodore at a Captain's post, and so after the hourly sync.
        state.Now = state.Now.AddDays(1.01);
        TaskForce third = Arrive(sim);
        Assert.True(EnemyCommanders.OfGroup(state, third.Id) == him && EnemyCommanders.RankKeyOf(state, sim.Catalog, command.PostOfGroup(third.Id), third) == CommanderBook.Captain,
            "rested: back, at a Captain's post");
        EnemyCommanders.Sync(state, sim.Catalog);
        Assert.True(him.RankKey == CommanderBook.Flag1 && him.Career.Last().RankKey == CommanderBook.Flag1, $"his rank never goes down ({him.RankKey})");
        // A submarine group: the submarine man.
        TaskForce boats = Arrive(sim, "wp_ss_kilo");
        Assert.True(EnemyCommanders.CommandKindOf(state, sim.Catalog, boats) == EnemyCommanders.SubmarineCommand && EnemyCommanders.OfGroup(state, boats.Id) == boatman,
            "a submarine group: the submarine commander");
        Assert.True(EnemyCommanders.Higher(CommanderBook.Captain, CommanderBook.RearAdmiral) == CommanderBook.RearAdmiral && EnemyCommanders.Higher(CommanderBook.Flag1, CommanderBook.Captain) == CommanderBook.Flag1
                    && EnemyCommanders.Higher(null, CommanderBook.Captain) == CommanderBook.Captain, "the higher of two ranks");
        // Saved and loaded: his kind, his time ashore, a post's vacated flag.
        Leave(sim, third);
        EnemyPost lost = command.PostOfGroup(second.Id);
        EnemyCommanders.Lose(state, lost, "Test");
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "P13", CampaignTime = state.Now, PlayerSideId = "blue" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, header), state.Definition, out _, out string refused);
        CommanderPerson back = loaded?.EnemyCommand.Staff.Person(him.Id);
        Assert.True(back != null && back.CommandKind == EnemyCommanders.SurfaceCommand && back.AshoreSince == state.Now && back.RankKey == CommanderBook.Flag1
                    && loaded.EnemyCommand.PostOfGroup(second.Id)?.Vacated == true, $"saved and loaded ({refused})");
    }

    // (The relief in port was replaced: a beaten group leaves once home and its commander rests with it: RhythmTests.
    // ABeatenGroupLeavesOnceHome.)

    // (Known faces come back, names return; MetAt is set only at the first meeting) The order of battle's last man met
    // at a post goes by when his post was last learnt (Dossier.PostAt), not when he was first met; and a man we met there before another
    // is no longer "at sea" with that group.
    public static void TheLastManMetAtAPostGoesByTheLatestMeeting()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        EnemyCommand command = EnemyCommanders.Of(state);
        state.IntelReports.Of("blue").Dossiers.Clear();
        state.IntelOf("blue").Contacts.Clear();
        TaskForce group = Arrive(sim);
        string title = group.Name;
        CommanderPerson navyOf = EnemyCommanders.OfGroup(state, group.Id);
        CommanderPerson first = Reserve(sim, navyOf.Navy, EnemyCommanders.SurfaceCommand, 1);
        CommanderPerson second = Reserve(sim, navyOf.Navy, EnemyCommanders.SurfaceCommand, 1);
        IntelReports.Meet(state, "blue", first, "battle", title);
        state.Now = state.Now.AddDays(1);
        IntelReports.Meet(state, "blue", second, "battle", title);
        state.Now = state.Now.AddDays(1);
        int revision = state.IntelReports.Revision;
        IntelReports.Meet(state, "blue", first, "contact", title);
        Assert.True(state.IntelReports.Revision > revision, "the panel told: the last man met at the post changed");
        group.PortId = null;
        group.Position = new GeoPoint(45, 160);
        var seen = new Contact { MoverId = group.Id, Kind = ContactKind.Surface, Identified = true, Position = group.Position, LastSeen = state.Now, Count = group.Ships.Count };
        seen.Remember(group);
        state.IntelOf("blue").Contacts[group.Id] = seen;
        IntelBoard.OrbatLine line = IntelBoard.Orbat(state).Single(l => l.Key == command.PostOfGroup(group.Id).Key);
        Assert.True(line.PersonId == first.Id, $"the man met there last, though first met earlier ({line.Line})");
        Assert.True(IntelBoard.DossierOf(state, first.Id, sim.Catalog).StatusLine.StartsWith("At sea"), "he is at sea with it");
        string other = IntelBoard.DossierOf(state, second.Id, sim.Catalog).StatusLine;
        Assert.True(!other.StartsWith("At sea"), $"the other man met there before him is not ({other})");
    }

    // (No vacant post for the replacement delay, which is for a commander lost in battle) A post new at the hourly sync (a group just
    // grown big) is filled in that sync; one whose commander went down with his flagship waits the hour as before.
    public static void ANewPostIsFilledAtOnceALostOneWaitsTheHour()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        EnemyCommand command = EnemyCommanders.Of(state);
        TaskForce group = state.TaskForces.First(t => t.SideId == "red" && command.PostOfGroup(t.Id) != null);
        EnemyPost old = command.PostOfGroup(group.Id);
        CommanderPerson was = EnemyCommanders.PersonOf(state, old);
        command.Posts.Remove(old);
        was.Status = CommanderStatus.Reserve;
        EnemyCommanders.Sync(state, sim.Catalog);
        EnemyPost post = command.PostOfGroup(group.Id);
        Assert.True(post != null && EnemyCommanders.PersonOf(state, post) != null && !post.Vacated, "a new post: filled in the same sync");
        EnemyCommanders.Lose(state, post, "Test");
        Assert.True(post.Vacated && post.PersonId == 0, "lost: vacated");
        state.Now = state.Now.AddMinutes(40);
        EnemyCommanders.Sync(state, sim.Catalog);
        Assert.True(post.PersonId == 0, "vacant within the hour");
        state.Now = state.Now.AddMinutes(21);
        EnemyCommanders.Sync(state, sim.Catalog);
        Assert.True(post.PersonId != 0 && !post.Vacated, "filled after the hour");
    }

    // (No dead man at a returned name: a commander the player's own battle lost or captured is never shown at a post again) A
    // man we met at the head of a group goes down with his flagship; a new group of the same name is identified: its line reads "commander
    // unknown" (not the dead man), he is listed with the others met, and his dossier does not put him at sea with the new group. A fleet's
    // admiral captured: the fleet line no longer shows him.
    public static void NoDeadManAtAReturnedName()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        EnemyCommand command = EnemyCommanders.Of(state);
        state.IntelReports.Of("blue").Dossiers.Clear();
        state.IntelOf("blue").Contacts.Clear();
        TaskForce first = Arrive(sim);
        string name = first.Name;
        CommanderPerson dead = EnemyCommanders.OfGroup(state, first.Id);
        IntelReports.Meet(state, "blue", dead, "battle");
        EnemyCommanders.Lose(state, command.PostOfGroup(first.Id), first.Ships[0].Name);
        state.TaskForces.Remove(first);
        EnemyCommanders.Sync(state, sim.Catalog);
        Assert.True(dead.Status == CommanderStatus.Lost, "(lost with his flagship)");
        // The same name again, identified.
        TaskForce again = Arrive(sim);
        again.Name = name;
        EnemyCommanders.Sync(state, sim.Catalog);
        again.PortId = null;
        again.Position = new GeoPoint(45, 160);
        var seen = new Contact { MoverId = again.Id, Kind = ContactKind.Surface, Identified = true, Position = again.Position, LastSeen = state.Now, Count = again.Ships.Count };
        seen.Remember(again);
        state.IntelOf("blue").Contacts[again.Id] = seen;
        List<IntelBoard.OrbatLine> lines = IntelBoard.Orbat(state);
        IntelBoard.OrbatLine line = lines.Single(l => l.Key == command.PostOfGroup(again.Id).Key);
        Assert.True(line.Name == name && line.Line.StartsWith("commander unknown") && line.PersonId != dead.Id, $"the returned name's line: not the dead man ({line.Line})");
        Assert.True(lines.Any(l => l.Key == $"met:{dead.Id}" && l.Rest), "he is listed with the others met");
        IntelBoard.DossierView view = IntelBoard.DossierOf(state, dead.Id, sim.Catalog);
        Assert.True(view != null && !view.StatusLine.StartsWith("At sea"), $"his dossier does not put him with the new group ({view?.StatusLine})");
        // A fleet's admiral met, then captured: no longer at the fleet's line.
        EnemyPost fleet = command.Posts.First(p => p.Kind == EnemyPost.FleetKind);
        CommanderPerson admiral = EnemyCommanders.PersonOf(state, fleet);
        IntelReports.Meet(state, "blue", admiral, "report B2", fleet.Title);
        Assert.True(IntelBoard.Orbat(state).Single(l => l.Key == fleet.Key).PersonId == admiral.Id, "(met at his fleet)");
        EnemyCommanders.Capture(state, admiral, "blue", "Kirov");
        IntelBoard.OrbatLine fl = IntelBoard.Orbat(state).Single(l => l.Key == fleet.Key);
        Assert.True(fl.PersonId != admiral.Id && fl.Line == "commander unknown", $"captured: never at his post again ({fl.Line})");
        Assert.True(IntelBoard.Orbat(state).Any(l => l.Key == $"met:{admiral.Id}" && l.Captured), "listed with the others met, CAPTURED");
    }
}
