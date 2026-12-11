using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework F5b) The Commanders tab's roster sorted and filtered (Core/Sim/CommanderView.Query), each
// commander's card by person and career (the posts held with their dates, how each ended), the map's commander markers (Core/Sim/
// CommandMarkers: initials, style by who runs the unit) and the test menu's Commanders group (sink a flagship, fill the reserve).
internal static class CommandersTabTests
{
    private static CampaignSim World()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Command.Sync(sim.State);
        return sim;
    }

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    // Sorted by post (the tree's order), name, grade (most points first), navy, status, each the other way round too; filtered by grade, navy
    // and status (at a post, reserve, lost); the filters together.
    public static void TheRosterSortsAndFilters()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        CommandNode desron = tree.NodeOf(Group(sim, "DESRON 15").Id);
        Commanders.Add(state, Commanders.PersonOf(state, desron), 13);
        Commanders.TestFillReserve(state);
        Commanders.Relieve(state, tree.Nodes.First(n => n.Level == CommandLevel.Base));
        List<CommanderView.RosterLine> all = CommanderView.Roster(state);
        Assert.True(all.Select(l => l.Order).SequenceEqual(Enumerable.Range(0, all.Count)), "the tree's order kept");
        Assert.True(CommanderView.Query(all, new CommanderView.RosterFilter()).Select(l => l.PersonId).SequenceEqual(all.Select(l => l.PersonId)), "by post: as listed");
        List<CommanderView.RosterLine> byName = CommanderView.Query(all, new CommanderView.RosterFilter { Sort = CommanderView.RosterSort.Name });
        Assert.True(byName.Zip(byName.Skip(1), (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) <= 0).All(x => x), "by name");
        List<CommanderView.RosterLine> byGrade = CommanderView.Query(all, new CommanderView.RosterFilter { Sort = CommanderView.RosterSort.Grade });
        Assert.True(byGrade[0].PersonId == Commanders.PersonOf(state, desron).Id && byGrade[0].Grade == "Veteran" && byGrade.Zip(byGrade.Skip(1), (a, b) => a.Xp >= b.Xp).All(x => x),
            "by grade: the most points first");
        List<CommanderView.RosterLine> back = CommanderView.Query(all, new CommanderView.RosterFilter { Sort = CommanderView.RosterSort.Grade, Descending = true });
        Assert.True(back.Select(l => l.PersonId).SequenceEqual(Enumerable.Reverse(byGrade).Select(l => l.PersonId)), "turned round");
        List<CommanderView.RosterLine> byStatus = CommanderView.Query(all, new CommanderView.RosterFilter { Sort = CommanderView.RosterSort.Status });
        Assert.True(byStatus.Zip(byStatus.Skip(1), (a, b) => a.Kind <= b.Kind).All(x => x), "by status");

        Assert.True(CommanderView.Query(all, new CommanderView.RosterFilter { Grade = "Veteran" }).Select(l => l.PersonId).SequenceEqual(new[] { Commanders.PersonOf(state, desron).Id }), "the Veterans");
        List<CommanderView.RosterLine> reserve = CommanderView.Query(all, new CommanderView.RosterFilter { Status = CommanderStatus.Reserve });
        Assert.True(reserve.Count == 4 && reserve.All(l => l.Kind == CommanderStatus.Reserve && l.NodeId == 0), "the reserve: three filled, one relieved");
        Assert.True(CommanderView.Query(all, new CommanderView.RosterFilter { Status = CommanderStatus.Active }).All(l => l.NodeId != 0 && l.CanRelieve), "at their posts");
        string navy = all[0].Navy;
        Assert.True(CommanderView.Query(all, new CommanderView.RosterFilter { Navy = navy }).All(l => l.Navy == navy && !string.IsNullOrEmpty(l.NavyName))
                    && CommanderView.Query(all, new CommanderView.RosterFilter { Navy = "nobody" }).Count == 0, "by navy");
        Assert.True(CommanderView.Query(all, new CommanderView.RosterFilter { Navy = navy, Status = CommanderStatus.Lost, Grade = "Green" }).All(l => l.Navy == navy && l.Kind == CommanderStatus.Lost && l.Grade == "Green"),
            "together");
    }

    // A commander's career: the post they hold open from their taking over; relieved, it ends "relieved" and they are in the reserve (their card
    // by person says so, no Relieve); posted again, a new post opens; lost with their flagship (the test menu's), it ends "lost with" her, the
    // group's post open. The test menu's reserve filled with three.
    public static void ACareerIsKept()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        CommandNode node = tree.NodeOf(Group(sim, "DESRON 15").Id);
        CommanderPerson first = Commanders.PersonOf(state, node);
        Assert.True(first.Career.Count == 1 && first.Career[0].Open && first.Career[0].Post == node.Commander, "their post, held now");
        List<CommanderView.CareerLine> lines = CommanderView.Career(state, first);
        Assert.True(lines.Count == 1 && lines[0].Now && lines[0].Dates.StartsWith("since") && lines[0].Ended == "held now" && lines[0].Post.Contains(node.Commander), "as shown");

        state.Now = state.Now.AddHours(5);
        Assert.True(Commanders.Relieve(state, node) == null && !first.Career[0].Open && first.Career[0].Ended == "relieved" && first.Career[0].To == state.Now, "relieved: closed");
        CommanderView.Card card = CommanderView.CardOfPerson(state, first);
        Assert.True(card != null && !card.CanRelieve && !card.AssignOpen && card.Since.StartsWith("In the reserve pool") && card.Title == Commanders.Title(state, first), "their card from the reserve");
        Assert.True(CommanderView.Career(state, first)[0].Dates.Contains("–"), "from and to");

        int candidate = state.Command.Staff.ReplacementFor(node.Id).Candidates[1];
        Assert.True(Commanders.Pick(state, node, candidate) == null, "a new commander picked");
        CommanderPerson second = Commanders.PersonOf(state, node);
        Assert.True(second.Career.Count == 1 && second.Career[0].Open, "their post opened");
        Assert.True(CommanderView.CardOfPerson(state, second).CanRelieve, "at a post: Relieve on their card");

        TaskForce group = Group(sim, "DESRON 15");
        int ships = group.Ships.Count;
        string said = Commanders.TestSinkFlagship(state, group);
        Assert.True(second.Status == CommanderStatus.Lost && second.Career[0].Ended.StartsWith("lost with") && said.Contains("sunk"), "lost with her: closed");
        Assert.True(ships == 1 ? !state.TaskForces.Contains(group) : group.Ships.Count == ships - 1 && state.Command.Staff.ReplacementFor(node.Id) != null, "she's gone; the post open");
        Assert.True(CommanderView.CardOfPerson(state, second).Since.StartsWith("Lost"), "their card: lost");

        int reserve = state.Command.Staff.Reserve.Count();
        Assert.True(Commanders.TestFillReserve(state).StartsWith("In the reserve pool now") && state.Command.Staff.Reserve.Count() == reserve + 3, "three to the reserve");
        Assert.True(Commanders.TestSinkFlagship(state, null) != null, "nothing selected: said");
    }

    // (The commander's initials on a chevron, filled navy blue when the commander runs it, outlined grey under direct control)
    // One marker per task force of ours (not convoys, not the enemy's) and per base we hold, at its place, with its commander's initials ("?"
    // while vacant), Commander style when released, Direct when not; the fade by zoom.
    public static void MarkersShowWhoRunsEachUnit()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        List<CommandMarkers.Marker> markers = CommandMarkers.Of(state);
        List<TaskForce> ours = state.TaskForces.Where(t => t.SideId == state.PlayerSideId && t.Convoy == null).ToList();
        int bases = state.Definition.bases.Count(b => state.IsPlayerSide(state.OwnerOf(b.id)));
        Assert.True(markers.Count(m => !m.Base) == ours.Count && markers.Count(m => m.Base) == bases && markers.Select(m => m.Key).Distinct().Count() == markers.Count, "every unit of ours, once");
        TaskForce desron = Group(sim, "DESRON 15");
        CommandMarkers.Marker marker = markers.Single(m => m.Key == "tf:" + desron.Id);
        CommandNode node = tree.NodeOf(desron.Id);
        // ((Rework M1f-3) Flags, not initials: none under direct control; released, its commander's rank's flag in his navy's pattern;
        // vacant, its post's rank's.)
        Assert.True(!marker.Flag && marker.At.Lat == desron.Position.Lat && marker.Style == CommandMarkers.Style.Direct && !marker.Ringed && !marker.Player,
                    "at it; under direct control, no flag; no ring outside Career");
        tree.Set(node, Automation.Automatic);
        CommandMarkers.Marker released = CommandMarkers.Of(state).Single(m => m.Key == "tf:" + desron.Id);
        CommanderPerson person = Commanders.PersonOf(state, node);
        Assert.True(released.Style == CommandMarkers.Style.Commander && released.Flag && (released.Kind, released.Stars) == CommandFlags.OfRank(person.RankKey)
                    && released.Pattern == CommandFlags.PatternOf(Commanders.NavyOf(state, person).id), "released: the commander's flag");
        Commanders.Relieve(state, node);
        CommandMarkers.Marker vacant = CommandMarkers.Of(state).Single(m => m.Key == "tf:" + desron.Id);
        Assert.True(vacant.Flag && (vacant.Kind, vacant.Stars) == CommandFlags.OfRank(Commanders.RankKeyOf(state, node)), "vacant: the post's rank's flag");
        Assert.True(CommandMarkers.Opacity(CommandMarkers.FullPpd) == 1 && CommandMarkers.Opacity(CommandMarkers.GonePpd) == 0
                    && CommandMarkers.Opacity((CommandMarkers.FullPpd + CommandMarkers.GonePpd) / 2) is double half && half > 0 && half < 1, "faded far out");
    }
}
