using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// Our groups at sea together (0.20: the right-click menu on another of our groups at sea: merge, follow,
// rendezvous; merging opens a panel to sort their ships out or merge them all): Missions Follow, Rendezvous, Join;
// Orders.MoveShips and MergeAll at sea; CampaignState.PendingMerge.
internal static class AtSeaGroupTests
{
    // Mid Sea of Japan, open sea.
    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    // The test world without Red at sea (no contacts): Kitty Hawk's group at sea at OpenSea, sailing east (`sailing`) or
    // holding, DESRON 15 `off` nm north of it (both at 20 kn in the test world: the carrier sails only 40 nm, then holds).
    // (A group of the same speed sailing away is never caught: a chase from abeam would never meet it.)
    private static (CampaignSim Sim, TaskForce Desron, TaskForce Carrier) World(double off, bool sailing)
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = System.DateTime.MaxValue;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15"), carrier = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        sim.Orders.Sortie(desron);
        sim.Orders.Sortie(carrier);
        carrier.Position = OpenSea;
        carrier.Route.Clear();
        desron.Position = GeoPoint.Offset(OpenSea, 0, off);
        desron.Route.Clear();
        if (sailing)
            Assert.True(sim.Orders.SetCourse(carrier, GeoPoint.Offset(OpenSea, 90, 40), append: false) == null, "(the carrier sails east)");
        return (sim, desron, carrier);
    }

    private static void Run(CampaignSim sim, double hours)
    {
        System.DateTime until = sim.State.Now.AddHours(hours);
        while (sim.State.Now < until && sim.State.PendingMerge == null)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
    }

    // Following: FollowNm astern of the other as it sails, and over (told) once it is gone.
    public static void FollowKeepsStationAstern()
    {
        var (sim, desron, carrier) = World(off: 40, sailing: true);
        Assert.True(sim.Missions.Follow(desron, carrier) == null && desron.Mission?.Kind == MissionKind.Follow, "following");
        Assert.True(sim.Missions.Describe(desron) == "following CVBG Kitty Hawk", sim.Missions.Describe(desron));
        Run(sim, 4);
        double nm = GeoPoint.DistanceNm(desron.Position, carrier.Position), bearing = GeoPoint.BearingDeg(carrier.Position, desron.Position);
        Assert.True(System.Math.Abs(nm - Missions.FollowNm) < 2 && bearing > 240 && bearing < 340, $"{nm:0.0} nm astern, bearing {bearing:0}° from it");
        sim.State.TaskForces.Remove(carrier);
        Run(sim, 0.2);
        Assert.True(desron.Mission == null && sim.State.Messages.Any(m => m.Text == "DESRON 15: the other group is gone, following a group of ours over."), "over once it is gone");
    }

    // Rendezvous: aimed where the other will be, holding once within MeetNm (no merge waiting).
    public static void RendezvousMeetsAndHolds()
    {
        var (sim, desron, carrier) = World(off: 60, sailing: true);
        Assert.True(sim.Missions.Rendezvous(desron, carrier) == null, "sailing to meet it");
        Assert.True(GeoPoint.BearingDeg(desron.Position, desron.Route.Last().Point) is double aim && aim > 90 && aim < 180, "aimed ahead of it, south-east");
        Run(sim, 6);
        Assert.True(desron.Mission == null && desron.Route.Count == 0 && sim.State.PendingMerge == null
                    && sim.State.Messages.Any(m => m.Text == "DESRON 15 has met CVBG Kitty Hawk."), "met, holding");
    }

    // Join: sailing to meet it, then the two wait for the player (the clock stopped); ships moved one way, then the rest
    // merged into the clicked group, which keeps its name and course.
    public static void JoinWaitsForThePlayerThenMerges()
    {
        var (sim, desron, carrier) = World(off: 30, sailing: true);
        Assert.True(sim.Missions.Join(desron, carrier) == null && desron.Mission?.Kind == MissionKind.Join, "sailing to join");
        Run(sim, 6);
        Assert.True(sim.State.PendingMerge?.FromId == desron.Id && sim.State.PendingMerge.IntoId == carrier.Id, "met: waiting for the player");
        System.DateTime stopped = sim.State.Now;
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.State.Now == stopped, "the clock stands still");
        int desronShips = desron.Ships.Count, carrierShips = carrier.Ships.Count;
        Assert.True(sim.Orders.MoveShips(new[] { (carrier, carrier.Ships.Count - 1) }, desron) == null && desron.Ships.Count == desronShips + 1, "a frigate the other way");
        var route = carrier.Route.Select(p => p.Point).ToList();
        Assert.True(sim.Orders.MergeAll(desron, carrier) == null, "merged");
        Assert.True(!sim.State.TaskForces.Contains(desron) && carrier.Ships.Count == desronShips + carrierShips && carrier.Name == "CVBG Kitty Hawk"
                    && carrier.Route.Select(p => p.Point).SequenceEqual(route) && sim.State.PendingMerge == null, "all in Kitty Hawk's group, its name and course kept");
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.State.Now > stopped, "the clock runs again");
    }

    // Already together: the two wait at once. Done sorting (EndMerge): the clock runs on, both groups kept.
    public static void JoinWhenTogetherWaitsAtOnce()
    {
        var (sim, desron, carrier) = World(off: 3, sailing: false);
        Assert.True(sim.Missions.Join(desron, carrier) == null && sim.State.PendingMerge?.FromId == desron.Id && desron.Mission == null, "waiting at once");
        sim.Orders.EndMerge();
        System.DateTime now = sim.State.Now;
        sim.Advance(now.AddMinutes(10));
        Assert.True(sim.State.Now > now && sim.State.TaskForces.Contains(desron) && sim.State.TaskForces.Contains(carrier), "on, both kept");
    }

    // Ships change group at sea only between groups together, and a merge waiting for groups gone or apart is dropped.
    public static void ShipsChangeGroupAtSeaOnlyTogether()
    {
        var (sim, desron, carrier) = World(off: 30, sailing: false);
        Assert.True(sim.Orders.MoveShips(new[] { (desron, 0) }, carrier) is string apart && apart.Contains("together"), "30 nm apart: refused");
        Assert.True(sim.Missions.Join(desron, desron) != null, "not with itself");
        TaskForce inPort = sim.State.TaskForces.First(t => t.SideId == "blue" && !t.AtSea);
        Assert.True(sim.Missions.Join(desron, inPort) != null && sim.Orders.MoveShips(new[] { (desron, 0) }, inPort) != null, "nor with a group in port");
        sim.State.PendingMerge = new PendingMerge { FromId = desron.Id, IntoId = carrier.Id };
        Assert.True(sim.Missions.Join(carrier, desron) is string waiting && waiting.Contains("Another merge"), "not a second merge while one waits");
        System.DateTime now = sim.State.Now;
        sim.Advance(now.AddMinutes(10));
        Assert.True(sim.State.PendingMerge == null && sim.State.Now > now && sim.State.Messages.Any(m => m.Text.StartsWith("The merge is called off: Ships can only change task force at sea")),
            "apart: the merge called off (told), the clock runs");
    }

    // Splitting at sea (0.21: a task force can split at sea): some of a group's ships form a new task force
    // where it is, stopped with no orders, under its rules; never all of them, never none, never a convoy's; and the clock
    // held while the player sorts (CampaignSim.Held) stands still.
    public static void SplitAtSeaFormsANewGroup()
    {
        var (sim, desron, carrier) = World(off: 40, sailing: true);
        carrier.Rules = Rules.AvoidContact;
        int before = carrier.Ships.Count;
        Assert.True(before >= 3, "(the carrier group has escorts)");
        Assert.True(sim.Orders.SplitAtSea(carrier, Enumerable.Range(0, before).ToList(), null).Refused != null, "not all of them");
        Assert.True(sim.Orders.SplitAtSea(carrier, new int[0], null).Refused != null, "not none");
        Hull escort = carrier.Ships[1], other = carrier.Ships[2];
        var (split, refused) = sim.Orders.SplitAtSea(carrier, new[] { 1, 2 }, "  Screen  ");
        Assert.True(refused == null && split != null && sim.State.TaskForces.Contains(split), refused);
        Assert.True(split.Name == "Screen" && split.Ships.SequenceEqual(new[] { escort, other }) && carrier.Ships.Count == before - 2
                    && !carrier.Ships.Contains(escort), "the two escorts in the new group, out of the old");
        Assert.True(split.AtSea && split.Position.Equals(carrier.Position) && split.Route.Count == 0 && split.Mission == null
                    && split.Rules == Rules.AvoidContact && split.SideId == carrier.SideId && split.SpeedKnots > 0, "where it was, stopped, its rules");
        Assert.True(carrier.Route.Count > 0, "the old group sails on");
        var (unnamed, _) = sim.Orders.SplitAtSea(carrier, new[] { carrier.Ships.Count - 1 }, "");
        Assert.True(unnamed != null && unnamed.Name.StartsWith("Task Force "), unnamed?.Name);
        sim.Held = true;
        System.DateTime now = sim.State.Now;
        sim.Advance(now.AddHours(1));
        Assert.True(sim.State.Now == now, "the clock held");
        sim.Held = false;
        sim.Advance(now.AddHours(1));
        Assert.True(sim.State.Now == now.AddHours(1), "and running again");
        TaskForce convoy = sim.State.TaskForces.FirstOrDefault(t => t.Convoy != null);
        if (convoy != null)
            Assert.True(sim.Orders.SplitAtSea(convoy, new[] { 0 }, null).Refused != null, "not a convoy");
    }

    // The sorting panel's Confirm (0.21, Orders.Sort): both groups set at once, so a swap that empties neither works, and
    // the group left with none is merged away; ships not the two groups' refused, nothing changed then.
    public static void SortingTwoGroupsAtSeaIsAtomic()
    {
        var (sim, desron, carrier) = World(off: 2, sailing: false);
        Hull flagship = carrier.Ships[0], escort = carrier.Ships[1], destroyer = desron.Ships[0];
        var carrierShips = carrier.Ships.ToList();
        var desronShips = desron.Ships.ToList();
        // A swap: the carrier's escort for DESRON 15's destroyer.
        var left = desronShips.Where(s => s != destroyer).Append(escort).ToList();
        var right = carrierShips.Where(s => s != escort).Append(destroyer).ToList();
        Assert.True(sim.Orders.Sort(desron, carrier, left, right) == null, "sorted");
        Assert.True(desron.Ships.Contains(escort) && !desron.Ships.Contains(destroyer) && carrier.Ships.Contains(destroyer) && !carrier.Ships.Contains(escort)
                    && carrier.Ships[0] == flagship && desron.Ships.Count == desronShips.Count && carrier.Ships.Count == carrierShips.Count, "swapped, the carrier still leading");
        // Everything into the carrier's group: DESRON 15 is gone.
        Assert.True(sim.Orders.Sort(desron, carrier, new Hull[0], carrier.Ships.Concat(desron.Ships).ToList()) == null && !sim.State.TaskForces.Contains(desron)
                    && carrier.Ships.Count == carrierShips.Count + desronShips.Count, "merged away");
        // A ship of another group: refused, nothing changed.
        TaskForce other = sim.State.TaskForces.First(t => t != carrier && t.Convoy == null && t.Ships.Count > 0);
        var before = carrier.Ships.ToList();
        Assert.True(sim.Orders.Sort(carrier, other, carrier.Ships.Take(1).Append(other.Ships[0]).ToList(), carrier.Ships.Skip(1).ToList()) != null
                    && carrier.Ships.SequenceEqual(before), "refused, unchanged");
    }

    // A reported course (0.21): the bearing to where the group will be some hours along its route, not to its first turn.
    public static void ReportedCourseLooksAhead()
    {
        var (sim, _, carrier) = World(off: 40, sailing: false);
        carrier.SpeedKnots = 10;
        carrier.Route.Add(new RoutePoint { Point = GeoPoint.Offset(OpenSea, 180, 5) });
        carrier.Route.Add(new RoutePoint { Point = GeoPoint.Offset(GeoPoint.Offset(OpenSea, 180, 5), 90, 200) });
        var ahead = Admiralty.AheadOf(carrier, Admiralty.HeadingHours);
        double bearing = GeoPoint.BearingDeg(carrier.Position, ahead.Value);
        Assert.True(bearing > 90 && bearing < 110, $"east-south-east, along the long leg ({bearing:0}°), not south");
        carrier.Route.Clear();
        Assert.True(Admiralty.AheadOf(carrier, 6) == null, "no route, no course");
    }
}
