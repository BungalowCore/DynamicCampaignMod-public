using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Front AI FA5) Capitals and big ports off the fronts held by real divisions.
internal static class FrontAiGuardTests
{
    private const string Folder = "east_asia_1985";

    private static (CampaignState State, LandFronts Land) NewGame()
    {
        CampaignState state = LandFrontTests.NewState(Folder);
        LandCombatTests.NoOpening(state);
        return (state, LandFrontTests.LandOf(state));
    }

    private static void Step(CampaignState state, LandFronts land)
    {
        state.Now = state.Now.AddHours(1);
        land.Update();
    }

    private static void ToNextMark(CampaignState state, LandFronts land)
    {
        do
            Step(state, land);
        while (state.Now.Hour % LandBattle.TransferHours != 0);
    }

    public static void TheNumbersAreAsSet()
    {
        Assert.True(LandBattle.CapitalGuard == 3 && LandBattle.PortGuard == 1 && LandBattle.GuardPortValue == 30 && LandBattle.GuardCallCells == 8, "the answers");
    }

    // Capitals and big ports off the fronts; nothing inside a front, nothing of the enemy's.
    public static void PostsAreCapitalsAndBigPortsOffTheFronts()
    {
        var (state, land) = NewGame();
        land.Battle.GuardsOff = true;
        land.Update();
        foreach (string side in state.Definition.sides.Select(s => s.id))
        {
            byte me = (byte)land.SideIndex(side);
            var posts = land.Battle.PostsOf(side);
            Assert.True(posts.Count > 0, $"{side}: posts");
            foreach (var post in posts)
            {
                Assert.True(land.Owner[post.Cell] == me && land.Battle.TheatreAt(post.Cell) == null, $"{side}: {post.Cell} its own, off the fronts");
                Assert.True(post.Capital ? post.Wanted == LandBattle.CapitalGuard : post.Wanted == LandBattle.PortGuard && post.Value >= LandBattle.GuardPortValue, $"{side}: {post}");
            }
            Assert.True(posts.TakeWhile(p => p.Capital).Count() == posts.Count(p => p.Capital), "capitals first");
        }
    }

    // A new game: its posts filled before the first hour, by infantry, and the rest of the rear left alone.
    public static void ANewGamesPostsAreFilledAtTheStart()
    {
        var (state, land) = NewGame();
        land.Update();
        foreach (string side in state.Definition.sides.Select(s => s.id))
        {
            List<DivisionState> guards = state.Fronts.Divisions.Where(d => d.SideId == side && d.GuardOf != null).ToList();
            Console.WriteLine($"    {side}: {guards.Count} guards, of {state.Fronts.Divisions.Count(d => d.SideId == side)} divisions");
            Assert.True(guards.Count > 0, $"{side}: guards");
            Assert.True(guards.All(d => d.CellId == d.GuardOf && d.MarchTo == null), "at their posts at once");
            Assert.True(guards.All(d => d.Territorial || d.Type == "infantry"), $"territorials and infantry only: {string.Join(", ", guards.Select(d => d.Type))}");
        }
    }

    // A guard that isn't placed marches, and the most worn goes first.
    public static void AfterTheStartAGuardMarchesToItsPost()
    {
        var (state, land) = NewGame();
        land.Battle.GuardsOff = true;
        land.Update();
        land.Battle.GuardsOff = false;
        ToNextMark(state, land);
        List<DivisionState> guards = state.Fronts.Divisions.Where(d => d.GuardOf != null).ToList();
        Assert.True(guards.Count > 0 && guards.Where(d => d.CellId != d.GuardOf).All(d => d.MarchTo == d.GuardOf), "marching to their posts");
        // ((The new start) Pacific 1985's divisions now start where the start data places them, every guard already at its post by
        // the first mark: one taken off its post to a neighbouring cell of its side's is sent back at the next mark.)
        if (guards.All(d => d.CellId == d.GuardOf))
        {
            DivisionState off = guards.OrderBy(d => d.Id, StringComparer.Ordinal).First();
            LandCell post = land.Map.Cell(off.GuardOf);
            LandCell next = post.Neighbours.Where(c => land.OwnerOf(c) == off.SideId && !land.Contact[c.Index]).OrderBy(c => c.Index).First();
            off.CellId = next.Id;
            ToNextMark(state, land);
            Assert.True(off.GuardOf == post.Id && (off.MarchTo == post.Id || off.CellId == post.Id), $"taken off its post, it marches back ({off.CellId}, {off.MarchTo}, {off.GuardOf})");
        }
    }

    // A guard isn't free for a transfer between fronts.
    public static void AGuardIsNoFrontsSpare()
    {
        var (state, land) = NewGame();
        land.Update();
        DivisionState guard = state.Fronts.Divisions.First(d => d.GuardOf != null);
        Assert.True(guard.GuardOf != null && land.Battle.PostsOf(guard.SideId).Any(p => land.Map.Cells[p.Cell].Id == guard.GuardOf), "on a live post");
        ToNextMark(state, land);
        Assert.True(guard.GuardOf != null, "still on guard after the transfers");
    }

    // A post that comes inside a front is dropped: its guard joins the front.
    public static void APostInsideAFrontIsDropped()
    {
        var (state, land) = NewGame();
        land.Update();
        while ((state.Now.Hour + 1) % LandBattle.TransferHours != 0)
            Step(state, land);
        DivisionState guard = state.Fronts.Divisions.First(d => d.GuardOf != null);
        LandCell post = land.Map.Cell(guard.GuardOf);
        string enemy = state.Definition.sides.Select(s => s.id).First(s => s != guard.SideId);
        foreach (LandCell next in post.Neighbours)
            land.SetOwner(next, enemy);
        land.Battle.Prepare();
        Assert.True(land.Battle.TheatreAt(post.Index) != null, "inside a front now");
        Step(state, land);
        Assert.True(guard.GuardOf != post.Id, "no longer a post");
    }

    // A landing within 8 cells calls its guard away; gone, the guard goes back.
    public static void ALandingCallsTheGuardAndItGoesBack()
    {
        var (state, land) = NewGame();
        land.Update();
        DivisionState guard = state.Fronts.Divisions.Where(d => d.GuardOf != null && land.Map.Cell(d.GuardOf) is LandCell p && !p.Neighbours.Any(n => land.Owner[n.Index] == LandFronts.None)).OrderBy(d => d.Id, StringComparer.Ordinal).First();
        byte me = (byte)land.SideIndex(guard.SideId);
        string enemy = state.Definition.sides.Select(s => s.id).First(s => s != guard.SideId);
        LandCell post = land.Map.Cell(guard.GuardOf);
        // Eight cells away over the side's own ground: within the call, beyond the front the landing makes (TheatreHops from its contact cells), which takes in what stands nearer.
        var seen = new HashSet<int> { post.Index };
        var ring = new List<int> { post.Index };
        for (int hop = 0; hop < LandBattle.GuardCallCells; hop++)
            ring = ring.SelectMany(c => land.Next[c]).Where(x => land.Owner[x] == me && seen.Add(x)).Distinct().ToList();
        LandCell beach = land.Map.Cells[ring.OrderBy(c => c).First()];
        land.SetOwner(beach, enemy);
        state.Fronts.Beachheads.Add(new Beachhead { SideId = enemy, CellId = beach.Id, Name = "test" });
        land.Battle.Prepare();
        Step(state, land);
        // ((A march ends once inside the theatre it was sent to: it may be there already.)
        Assert.True(guard.CellId != post.Id || guard.MarchTo != null && guard.MarchTo != guard.GuardOf, $"called away: at {guard.CellId}, marching to {guard.MarchTo}");
        Assert.True(guard.GuardOf == post.Id, "keeps its post");
        // The landing beaten: at the next mark it goes back.
        LandFrontTests_Back(state, land, guard, beach, post);
    }

    private static void LandFrontTests_Back(CampaignState state, LandFronts land, DivisionState guard, LandCell beach, LandCell post)
    {
        LandBattle.EndMarch(guard);
        guard.MovingTo = null;
        guard.Attacking = null;
        state.Fronts.Beachheads.Clear();
        land.SetOwner(beach, guard.SideId);
        land.Battle.Prepare();
        ToNextMark(state, land);
        Assert.True(guard.GuardOf == post.Id && (guard.CellId == post.Id || guard.MarchTo == post.Id), $"back to its post: at {guard.CellId}, marching to {guard.MarchTo}, post {guard.GuardOf}");
    }

    // Two landings close together: each reaches its full 8 cells, whatever the other has already taken in.
    public static void TwoLandingsEachReachEightCells()
    {
        var (state, land) = NewGame();
        land.Update();
        LandCell a = land.Map.Cells.First(c => land.Next[c.Index].Length >= 5 && land.Battle.TheatreAt(c.Index) == null && land.Owner[c.Index] == land.SideIndex("blue"));
        int walk = a.Index;
        for (int k = 0; k < 4; k++)
            walk = land.Next[walk].OrderByDescending(x => GeoPoint.DistanceNm(land.Map.Cells[x].Centre, a.Centre)).ThenBy(x => x).First();
        LandCell b = land.Map.Cells[walk];
        state.Fronts.Beachheads.Add(new Beachhead { SideId = "red", CellId = a.Id, Name = "A" });
        state.Fronts.Beachheads.Add(new Beachhead { SideId = "red", CellId = b.Id, Name = "B" });
        var seen = new HashSet<int> { b.Index };
        var ring = new List<int> { b.Index };
        for (int hop = 0; hop < LandBattle.GuardCallCells; hop++)
            ring = ring.SelectMany(c => land.Next[c]).Where(seen.Add).Distinct().ToList();
        HashSet<int> near = land.Battle.NearBeachheads("blue");
        Assert.True(seen.IsSubsetOf(near), $"{seen.Count - seen.Intersect(near).Count()} cells within 8 of the second landing left out");
    }

    // A guard no longer joined to its post by land lets it go, so the rear on the post's side can fill it.
    public static void AGuardCutOffFromItsPostLetsItGo()
    {
        var (state, land) = NewGame();
        land.Update();
        DivisionState guard = state.Fronts.Divisions.First(d => d.GuardOf != null);
        byte me = (byte)land.SideIndex(guard.SideId);
        LandCell post = land.Map.Cell(guard.GuardOf);
        LandCell elsewhere = land.Map.Cells.First(c => land.Owner[c.Index] == me && land.Comp[c.Index] != land.Comp[post.Index]);
        guard.CellId = elsewhere.Id;
        guard.MarchTo = null;
        land.Battle.Prepare();
        ToNextMark(state, land);
        Assert.True(guard.GuardOf != post.Id, "its post let go");
    }

    // A landing within reach calls a guard to the line next to it, not to a second landing further off on the same land.
    public static void ACalledGuardGoesToItsOwnLanding()
    {
        var (state, land) = NewGame();
        land.Update();
        DivisionState guard = state.Fronts.Divisions.Where(d => d.GuardOf != null).OrderBy(d => d.Id, StringComparer.Ordinal).First();
        byte me = (byte)land.SideIndex(guard.SideId);
        string enemy = state.Definition.sides.Select(s => s.id).First(s => s != guard.SideId);
        LandCell post = land.Map.Cell(guard.GuardOf);
        var from = new Dictionary<int, int> { [post.Index] = 0 };
        var queue = new Queue<int>();
        queue.Enqueue(post.Index);
        while (queue.Count > 0 && from.Count < 6000)
        {
            int at = queue.Dequeue();
            foreach (int x in land.Next[at])
                if (land.Owner[x] == me && !from.ContainsKey(x))
                {
                    from[x] = from[at] + 1;
                    queue.Enqueue(x);
                }
        }
        LandCell near = land.Map.Cells[from.Where(x => x.Value == LandBattle.GuardCallCells - 1).OrderBy(x => x.Key).First().Key];
        LandCell far = land.Map.Cells[from.Where(x => x.Value >= 3 * LandBattle.GuardCallCells).OrderBy(x => x.Value).ThenBy(x => x.Key).First().Key];
        foreach (LandCell beach in new[] { near, far })
        {
            land.SetOwner(beach, enemy);
            state.Fronts.Beachheads.Add(new Beachhead { SideId = enemy, CellId = beach.Id, Name = "test" });
        }
        land.Battle.Prepare();
        land.Battle.CallGuards();
        Assert.True(guard.MarchTo != null, "called");
        LandCell to = land.Map.Cell(guard.MarchTo);
        Assert.True(to.Neighbours.Contains(near), $"to the line next to the landing near it: {guard.MarchTo}, landing at {near.Id}");
    }

    // ((LAND-10) A port taken from the sea within reach calls a guard as a beachhead does, for PortLandingHours (48);
    // older than that it calls none and is forgotten.)
    public static void APortTakenFromTheSeaCallsTheGuards()
    {
        foreach (bool old in new[] { false, true })
        {
            var (state, land) = NewGame();
            land.Update();
            DivisionState guard = state.Fronts.Divisions.Where(d => d.GuardOf != null).OrderBy(d => d.Id, StringComparer.Ordinal).First();
            byte me = (byte)land.SideIndex(guard.SideId);
            string enemy = state.Definition.sides.Select(s => s.id).First(s => s != guard.SideId);
            LandCell post = land.Map.Cell(guard.GuardOf);
            var from = new Dictionary<int, int> { [post.Index] = 0 };
            var queue = new Queue<int>();
            queue.Enqueue(post.Index);
            while (queue.Count > 0 && from.Count < 2000)
            {
                int at = queue.Dequeue();
                foreach (int x in land.Next[at])
                    if (land.Owner[x] == me && !from.ContainsKey(x))
                    {
                        from[x] = from[at] + 1;
                        queue.Enqueue(x);
                    }
            }
            LandCell port = land.Map.Cells[from.Where(x => x.Value == LandBattle.GuardCallCells - 1).OrderBy(x => x.Key).First().Key];
            land.SetOwner(port, enemy);
            state.Fronts.PortLandings.Add(new PortLanding { SideId = enemy, CellId = port.Id, At = state.Now.AddHours(old ? -LandBattle.PortLandingHours - 1 : -1) });
            land.Battle.Prepare();
            land.Battle.CallGuards();
            if (!old)
                Assert.True(guard.MarchTo != null && land.Map.Cell(guard.MarchTo).Neighbours.Contains(port), $"called to the line next to the port {port.Id}: {guard.MarchTo}");
            else
                Assert.True(guard.MarchTo == null && state.Fronts.PortLandings.Count == 0, $"two days on: not called ({guard.MarchTo}), forgotten");
        }
    }

    // Another line nearer the guard than the landing isn't where it goes: it goes for the landing.
    public static void ACalledGuardPassesANearerLineForTheLanding()
    {
        var (state, land) = NewGame();
        land.Update();
        DivisionState guard = state.Fronts.Divisions.Where(d => d.GuardOf != null).OrderBy(d => d.Id, StringComparer.Ordinal).First();
        byte me = (byte)land.SideIndex(guard.SideId);
        string enemy = state.Definition.sides.Select(s => s.id).First(s => s != guard.SideId);
        LandCell post = land.Map.Cell(guard.GuardOf);
        var from = new Dictionary<int, int> { [post.Index] = 0 };
        var queue = new Queue<int>();
        queue.Enqueue(post.Index);
        while (queue.Count > 0 && from.Count < 2000)
        {
            int at = queue.Dequeue();
            foreach (int x in land.Next[at])
                if (land.Owner[x] == me && !from.ContainsKey(x))
                {
                    from[x] = from[at] + 1;
                    queue.Enqueue(x);
                }
        }
        LandCell near = land.Map.Cells[from.Where(x => x.Value == LandBattle.GuardCallCells - 1).OrderBy(x => x.Key).First().Key];
        // (Two cells from the post, on the landing's side, an enemy-held cell with no beachhead: a line of its own, well inside the landing's reach.)
        LandCell decoy = land.Map.Cells[from.Where(x => x.Value == 2).OrderBy(x => GeoPoint.DistanceNm(land.Map.Cells[x.Key].Centre, near.Centre)).ThenBy(x => x.Key).First().Key];
        land.SetOwner(near, enemy);
        land.SetOwner(decoy, enemy);
        state.Fronts.Beachheads.Add(new Beachhead { SideId = enemy, CellId = near.Id, Name = "test" });
        land.Battle.Prepare();
        land.Battle.CallGuards();
        Assert.True(guard.MarchTo != null, "called");
        Assert.True(land.Map.Cell(guard.MarchTo).Neighbours.Contains(near), $"next to the landing {near.Id}, not the nearer line by {decoy.Id}: {guard.MarchTo}");
    }

    // Too far from the landing: it stays.
    public static void ALandingFarOffCallsNobody()
    {
        var (state, land) = NewGame();
        land.Update();
        DivisionState guard = state.Fronts.Divisions.First(d => d.GuardOf != null);
        byte me = (byte)land.SideIndex(guard.SideId);
        string enemy = state.Definition.sides.Select(s => s.id).First(s => s != guard.SideId);
        LandCell post = land.Map.Cell(guard.GuardOf);
        var seen = new HashSet<int> { post.Index };
        var ring = new List<int> { post.Index };
        for (int hop = 0; hop <= LandBattle.GuardCallCells + 1; hop++)
            ring = ring.SelectMany(c => land.Next[c]).Where(x => seen.Add(x)).Distinct().ToList();
        LandCell beach = land.Map.Cells[ring.Where(c => land.Owner[c] == me).OrderBy(c => c).First()];
        land.SetOwner(beach, enemy);
        state.Fronts.Beachheads.Add(new Beachhead { SideId = enemy, CellId = beach.Id, Name = "test" });
        land.Battle.Prepare();
        Step(state, land);
        Assert.True(guard.MarchTo == null && guard.CellId == post.Id, "stays at its post");
    }
}
