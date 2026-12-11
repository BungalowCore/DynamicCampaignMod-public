using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Front AI) The land war's front AI after HoI4's. FA3: a side's level on a front from its strength
// ratio (careful / balanced / rush, HoI4's bars), kept with a band; a clearly stronger defender going over to the offensive into the
// enemy's ground; a worn front resting before it opens new attacks; the level saved with the front.
internal static class FrontAiTests
{
    // Red Tide's Korea alone on the map, no opening offensive, no reinforcements.
    private static (CampaignState State, LandFronts Land) Korea(Action<CampaignState> setUp = null, Func<string, BaseDefinition, double> ports = null)
    {
        CampaignState state = LandFrontTests.NewState("pacific_1985_red_tide");
        var names = new HashSet<string>(state.Definition.Region("korea").divisions.Select(d => d.name));
        state.Fronts.Divisions.RemoveAll(d => !names.Contains(d.Name));
        LandCombatTests.NoOpening(state);
        foreach (FrontReinforcementDefinition entry in state.Definition.Regions.SelectMany(r => r.reinforcements).Concat(state.Definition.landWar.pools))
            state.Fronts.Reinforcements[entry.name] = new FrontReinforcementState { Arrived = entry.count };
        LandCombatTests.NoProduction(state);
        setUp?.Invoke(state);
        return (state, ports == null ? LandFrontTests.LandOf(state) : LandFrontTests.LandOf(state, ports));
    }

    // The thresholds (careful under 0.6, rush over 1.5, over 1.2 against a worn enemy) and the band that keeps a level until the ratio is
    // 0.1 past its threshold the other way; and HoI4's bars for each.
    public static void TheLevelFollowsTheRatioWithABand()
    {
        FrontAggression L(FrontAggression now, double ratio, double enemyOrg = 1) => LandBattle.Level(now, ratio, enemyOrg);
        Assert.True(L(FrontAggression.Balanced, 0.5) == FrontAggression.Careful, "under 0.6: careful");
        Assert.True(L(FrontAggression.Balanced, 1.0) == FrontAggression.Balanced, "1.0: balanced");
        Assert.True(L(FrontAggression.Balanced, 1.6) == FrontAggression.Rush, "over 1.5: rush");
        Assert.True(L(FrontAggression.Balanced, 1.3) == FrontAggression.Balanced && L(FrontAggression.Balanced, 1.3, 0.45) == FrontAggression.Rush,
                    "1.3: rush only against a worn enemy");
        // ((FA3) The easy target's band: rushing a worn enemy at 1.3, its organisation swinging about half keeps it rushing
        // up to 60 %; not rushing, 55 % is no easy target.)
        Assert.True(L(FrontAggression.Rush, 1.3, 0.55) == FrontAggression.Rush && L(FrontAggression.Rush, 1.3, 0.65) == FrontAggression.Balanced
                    && L(FrontAggression.Balanced, 1.3, 0.55) == FrontAggression.Balanced, "the easy target kept within its band");
        Assert.True(L(FrontAggression.Rush, 1.15, 0.45) == FrontAggression.Rush && L(FrontAggression.Rush, 1.05, 0.45) == FrontAggression.Balanced,
                    "rushing a worn enemy kept down to 1.1");
        Assert.True(L(FrontAggression.Rush, 1.45) == FrontAggression.Rush && L(FrontAggression.Rush, 1.35) == FrontAggression.Balanced, "rush kept down to 1.4");
        Assert.True(L(FrontAggression.Careful, 0.65) == FrontAggression.Careful && L(FrontAggression.Careful, 0.75) == FrontAggression.Balanced, "careful kept up to 0.7");
        Assert.True(L(FrontAggression.Rush, 0.3) == FrontAggression.Careful && L(FrontAggression.Careful, 2) == FrontAggression.Rush, "a big swing goes straight through");
        Assert.True(LandBattle.Bars(FrontAggression.Careful) == (0.85, 60, 1.5) && LandBattle.Bars(FrontAggression.Balanced) == (0.7, 50, 1.0)
                    && LandBattle.Bars(FrontAggression.Rush) == (0.45, 30, 0.7), "HoI4's bars");
    }

    // (Full offensive) Korea's defender at full strength against two of the North's divisions: it rushes, pushes, and within five
    // days holds ground the North started with.
    public static void AClearlyStrongerDefenderGoesOverToTheOffensive()
    {
        var (state, land) = Korea(s =>
        {
            LandCombatTests.FullRok(s);
            var red = s.Fronts.Divisions.Where(d => d.SideId == "red").OrderBy(d => d.Id, StringComparer.Ordinal).Skip(2).ToList();
            s.Fronts.Divisions.RemoveAll(red.Contains);
        });
        LandCombatTests.Run(state, land, 1);
        Assert.True(land.Battle.AggressionOf("korea", "blue") == FrontAggression.Rush && land.Battle.PostureOf("korea", "blue") == FrontPosture.Push,
                    $"blue {land.Battle.AggressionOf("korea", "blue")}, {land.Battle.PostureOf("korea", "blue")}");
        Assert.True(land.Battle.AggressionOf("korea", "red") == FrontAggression.Careful, $"red {land.Battle.AggressionOf("korea", "red")}");
        LandCombatTests.Run(state, land, 5 * 24);
        int taken = land.Map.Cells.Count(c => land.StartOwnerOf(c) == "red" && land.OwnerOf(c) == "blue" && land.FrontOf(c) == "korea");
        Console.WriteLine($"    five days: blue holds {taken} of the North's cells");
        Assert.True(taken > 0, "it takes the North's ground");
    }

    // (Not when rushing) A side not rushing whose divisions all stand under its bar (60 % organisation, balanced's 70 %) opens
    // no attack; rested, the same side does.
    public static void AWornFrontRestsBeforeNewAttacks()
    {
        int Attacking(double orgShare, out FrontAggression level)
        {
            var (state, land) = Korea(s =>
            {
                LandCombatTests.FullRok(s);
                foreach (DivisionState d in s.Fronts.Divisions.Where(d => d.SideId == "red"))
                    d.Organisation = orgShare * s.Definition.DivisionTemplate(d.Nation, d.Type).organisation;
            });
            LandCombatTests.Run(state, land, 1);
            level = land.Battle.AggressionOf("korea", "red");
            return state.Fronts.Divisions.Count(d => d.SideId == "red" && d.Attacking != null);
        }
        int worn = Attacking(0.6, out FrontAggression wornLevel);
        int rested = Attacking(1, out FrontAggression restedLevel);
        Console.WriteLine($"    red {wornLevel} worn: {worn} attacking; {restedLevel} rested: {rested}");
        Assert.True(wornLevel != FrontAggression.Rush && restedLevel != FrontAggression.Rush, "a test of a side not rushing");
        Assert.True(worn == 0 && rested > 0, $"worn {worn} attacking, rested {rested}");
    }

    // ((FA3) The pause itself, not the bars: red, not rushing, with a third of its divisions fresh and one attack under way
    // (from a worn division still above its break-off share) opens no new target in its hour, the attack under way going on or called off
    // on its odds only; with two thirds fresh, the same front opens new ones.)
    public static void ARestingFrontOpensNoNewTarget()
    {
        (HashSet<string> Targets, string Going, FrontAggression Level) After(int freshOf3)
        {
            string going = null;
            var (state, land) = Korea(s =>
            {
                LandCombatTests.FullRok(s);
                var red = s.Fronts.Divisions.Where(d => d.SideId == "red").OrderBy(d => d.Id, StringComparer.Ordinal).ToList();
                for (int n = 0; n < red.Count; n++)
                {
                    double full = s.Definition.DivisionTemplate(red[n].Nation, red[n].Type).organisation;
                    red[n].Organisation = (n % 3 < freshOf3 ? 1 : 0.6) * full;
                }
            });
            land.Update();
            // ((FA3: else the leak goes unseen) A worn red division put with a fresh one on a line cell with two blue cells
            // or more next to it, attacking the last of them: the other stays free for the fresh division to open a new attack on.)
            double Full(DivisionState d) => state.Definition.DivisionTemplate(d.Nation, d.Type).organisation;
            var ordered = state.Fronts.Divisions.Where(d => d.SideId == "red").OrderBy(d => d.Id, StringComparer.Ordinal).ToList();
            DivisionState worn = ordered.First(d => d.Organisation < 0.7 * Full(d));
            foreach (DivisionState fresh in ordered.Where(d => d != worn && d.Organisation >= 0.7 * Full(d) && d.MovingTo == null))
            {
                var blues = land.Map.Cell(fresh.CellId).Neighbours.Where(c => land.OwnerOf(c) == "blue").OrderBy(c => c.Index).ToList();
                if (blues.Count < 2)
                    continue;
                worn.CellId = fresh.CellId;
                worn.MovingTo = null;
                worn.Attacking = blues[blues.Count - 1].Id;
                going = worn.Attacking;
                break;
            }
            state.Now = state.Now.AddHours(1);
            land.Update();
            var targets = new HashSet<string>(state.Fronts.Divisions.Where(d => d.SideId == "red" && d.Attacking != null).Select(d => d.Attacking));
            return (targets, going, land.Battle.AggressionOf("korea", "red"));
        }
        var resting = After(1);
        var ready = After(2);
        Console.WriteLine($"    a third fresh ({resting.Level}): targets {string.Join(",", resting.Targets)} (under way {resting.Going}); "
                          + $"two thirds ({ready.Level}): {string.Join(",", ready.Targets)}");
        Assert.True(resting.Going != null && resting.Level != FrontAggression.Rush && ready.Level != FrontAggression.Rush, "a test of a side not rushing, an attack under way");
        Assert.True(resting.Targets.All(x => x == resting.Going), "resting: no new target");
        Assert.True(ready.Targets.Any(x => x != ready.Going), "ready: new targets");
    }

    // (Front AI FA1: any nation on the side, thin line only, most valuable at risk) Hold the Gap, three days: divisions go between
    // fronts, every 12 h; a front never gives below its thin line; for a front's thin line any front gives (a higher-ranked one too), beyond it
    // only to a front ranked above it (or from more than it wants); never a territorial, nor one moved in the last two days; and the marches
    // are over within their 12 h.
    public static void DivisionsMoveBetweenFrontsAndKeepTheThinLine()
    {
        CampaignState state = LandFrontTests.NewState("atlantic_1972_hold_the_gap");
        LandFronts land = LandFrontTests.LandOf(state);
        land.Update();
        // (Day 3, the other fronts built up: red's Central Front stripped to a third, its rear and pools gone: only its other fronts over the
        // same land, Turkey, Greece and Norway, with more than they want, can help.)
        void Strip()
        {
            foreach (FrontReinforcementDefinition entry in state.Definition.Regions.SelectMany(r => r.reinforcements).Concat(state.Definition.landWar.pools))
                state.Fronts.Reinforcements[entry.name] = new FrontReinforcementState { Arrived = entry.count };
            LandCombatTests.NoProduction(state);
            foreach (var country in state.Definition.landWar.countries)
                state.Fronts.Territorials[country.Key] = country.Value.territorials;
            var others = new HashSet<string> { "Turkey", "Greece", "Norway", "Syria", "Denmark" };
            var central = state.Fronts.Divisions.Where(d => d.SideId == "red" && land.FrontOf(land.Map.Cell(d.CellId)) == "central_front").OrderBy(d => d.Id, StringComparer.Ordinal).ToList();
            state.Fronts.Divisions.RemoveAll(d => d.SideId == "red" && (central.Contains(d) ? central.IndexOf(d) >= central.Count / 3 : !others.Contains(land.FrontOf(land.Map.Cell(d.CellId)))));
        }
        var lastSent = new Dictionary<DivisionState, DateTime>();
        int sent = 0;
        bool sawComing = false, sawDownward = false;
        var routes = new SortedDictionary<string, int>();
        for (int hour = 1; hour <= 96; hour++)
        {
            if (hour == 66)
                Strip();
            state.Now = state.Now.AddHours(1);
            land.Update();
            if (state.Now.Hour % LandBattle.TransferHours != 0)
                continue;
            // (Most valuable at risk: those with enemy divisions facing them first, by the value of their ground, then the most outnumbered.)
            foreach (string side in new[] { "blue", "red" })
            {
                var needs = land.Battle.NeedsOf(side);
                for (int r = 1; r < needs.Count; r++)
                {
                    var (a, b) = (needs[r - 1], needs[r]);
                    double Band(double value) => Math.Round(value / LandBattle.ValueBand);
                    // ((Fix: LandBattle.FirstNeedsOn) An empty or new front first, then the rest in this order.)
                    Assert.True(a.First || !b.First, $"{side}: {a.Front} ranked over {b.Front}, empty or new");
                    if (a.First != b.First)
                        continue;
                    Assert.True(a.Enemy > 0 || b.Enemy <= 0, $"{side}: {a.Front} not at risk ranked over {b.Front}, at risk");
                    Assert.True((a.Enemy > 0) != (b.Enemy > 0) || Band(a.Value) > Band(b.Value) || Band(a.Value) == Band(b.Value) && a.Enemy - a.Have >= b.Enemy - b.Have - 1e-9,
                                $"{side}: {a.Front} (value {a.Value:0}, enemy {a.Enemy:0.#}, has {a.Have:0.#}) ranked over {b.Front} (value {b.Value:0}, enemy {b.Enemy:0.#}, has {b.Have:0.#})");
                }
            }
            // ((1.0.1 package 5) "Thin line only" whatever the run: after a round no front stays under its thin line while a front ranked above it,
            // on its land, has a free division above its own (the first pass gives downward too). The run's own occasion, sawDownward below, went
            // with the unopposed walk-ins: the Pact's Turkey front no longer fell under its thin line in these four days.)
            foreach (string side in new[] { "blue", "red" })
            {
                var needs = land.Battle.NeedsOf(side);
                for (int low = 1; low < needs.Count; low++)
                    if (needs[low].Have < needs[low].Minimum - 1e-9)
                        for (int high = 0; high < low; high++)
                            Assert.True(needs[high].Piece != needs[low].Piece || needs[high].Free == 0 || needs[high].Have - 1 < needs[high].Minimum - 1e-9,
                                        $"{side}: {needs[low].Front} under its thin line ({needs[low].Have} of {needs[low].Minimum}) while {needs[high].Front} above has {needs[high].Free} free");
            }
            // (Those on their way count where they're going.)
            if (state.Fronts.Divisions.Any(d => d.SideId == "red" && d.MarchTo != null && land.FrontOf(land.Map.Cell(d.MarchTo)) == "central_front"))
                sawComing |= land.Battle.NeedsOf("red").Any(n => n.Front == "central_front" && n.Coming > 0);
            foreach (var n in land.Battle.NeedsOf("red"))
                Assert.True(Math.Abs(n.Have - n.Standing - n.Coming) < 1e-9, $"{n.Front}: has {n.Have}, standing {n.Standing} + coming {n.Coming}");
            foreach (var t in land.Battle.LastTransfers)
            {
                sent++;
                string route = $"{t.Side} {t.From} > {t.To}";
                routes[route] = routes.TryGetValue(route, out int n) ? n + 1 : 1;
                Assert.True(t.FromHas >= t.FromMinimum - 1e-9, $"{route}: left {t.FromHas}, under its thin line {t.FromMinimum}");
                Assert.True(!t.Shared || t.ToRank < t.FromRank || t.FromHas >= t.FromDesired - 1e-9, $"{route}: to a lower front (ranks {t.FromRank} to {t.ToRank})");
                Assert.True(!t.Division.Territorial, $"{route}: a territorial sent ({t.Division})");
                // (Only over its side's land, as it was sent, and never one fighting: not attacking, its cell not under attack. ((1.0.1 package 5,
                // only new divisions go by sea) Never across the sea.)
                Assert.True(t.OriginPiece == t.TargetPiece && t.Division.SailTo == null, $"{route}: across the sea or the enemy ({t.Division})");
                sawDownward |= !t.Shared && t.ToRank > t.FromRank;
                Assert.True(t.Division.Attacking == null && !state.Fronts.Divisions.Any(e => e.SideId != t.Side && e.Attacking == t.Origin), $"{route}: one in a fight sent ({t.Division})");
                Assert.True(!lastSent.TryGetValue(t.Division, out DateTime before) || (state.Now - before).TotalHours >= LandBattle.TransferKeepHours, $"{t.Division} sent twice in two days");
                lastSent[t.Division] = state.Now;
            }
        }
        Console.WriteLine($"    three days of Hold the Gap: {sent} sent between fronts: {string.Join(", ", routes.Select(r => $"{r.Key} {r.Value}"))}");
        foreach (string side in new[] { "blue", "red" })
            Console.WriteLine($"    {side}: " + string.Join("; ", land.Battle.NeedsOf(side).Select(n => $"{n.Front}/{n.Piece} has {n.Have:0.#}, min {n.Minimum}, wants {n.Desired:0.#}, enemy {n.Enemy:0.#}, value {n.Value:0}, line {n.Line}, free {n.Free}")));
        Assert.True(routes.Keys.Any(r => r.StartsWith("red ") && r.EndsWith("> central_front")), "red's other fronts send divisions to the stripped one");
        Assert.True(sawComing, "those marching to a front counted there");
        Console.WriteLine($"    a higher-ranked front gave down to its thin line in this run: {sawDownward}");
        Assert.True(state.Fronts.Divisions.All(d => d.MarchHoursLeft <= LandBattle.MarchHours), "no march over its hours");
    }

    // (FA1) A division free to go stops being so the moment its cell is under attack; every other cell is unaffected.
    public static void ADivisionUnderAttackIsNotFreeToGo()
    {
        CampaignState state = LandFrontTests.NewState("atlantic_1972_hold_the_gap");
        LandFronts land = LandFrontTests.LandOf(state);
        LandCombatTests.Run(state, land, 24);
        int Free() => land.Battle.NeedsOf("red").Sum(n => n.Free);
        int before = Free();
        DivisionState target = state.Fronts.Divisions.Where(d => d.SideId == "red" && d.MovingTo == null && d.MarchTo == null && d.Attacking == null && d.ExploitTo == null && !d.Territorial
                                                                  && d.Strength >= LandBattle.MinAttackStrength && (state.Now - d.LastTransfer).TotalHours >= LandBattle.TransferKeepHours
                                                                  && !state.Fronts.Divisions.Any(e => e.Attacking == d.CellId))
            .OrderBy(d => d.Id, StringComparer.Ordinal).First(d => StandsOnAFront(land, d));
        int here = state.Fronts.Divisions.Count(d => d.SideId == "red" && d.CellId == target.CellId);
        state.Fronts.Divisions.First(d => d.SideId == "blue" && d.Attacking == null).Attacking = target.CellId;
        Assert.True(before > 0 && Free() <= before - 1 && Free() >= before - here, $"free {before} before, {Free()} with its cell attacked ({here} there)");
    }

    private static bool StandsOnAFront(LandFronts land, DivisionState d)
    {
        LandCell at = land.Map.Cell(d.CellId);
        return at.Neighbours.Any(n => land.OwnerOf(n) != d.SideId);
    }

    // A side's `count` divisions next to the enemy (`line`) or anywhere, each sent to the farthest cell its own ground joins.
    private static List<DivisionState> SendFar(CampaignState state, LandFronts land, string side, int count, bool line)
    {
        var sent = new List<DivisionState>();
        foreach (DivisionState d in state.Fronts.Divisions.Where(x => x.SideId == side && x.MovingTo == null && x.MarchTo == null).OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            LandCell at = land.Map.Cell(d.CellId);
            if (line != at.Neighbours.Any(n => land.OwnerOf(n) != side))
                continue;
            LandCell far = land.Map.Cells.Where(c => land.OwnerOf(c) == side && land.Comp[c.Index] == land.Comp[at.Index] && !c.Neighbours.Any(n => land.OwnerOf(n) != side))
                .OrderByDescending(c => DynamicCampaignMod.Core.Geo.GeoPoint.DistanceNm(c.Centre, at.Centre)).ThenBy(c => c.Index).FirstOrDefault();
            if (far == null)
                continue;
            d.Attacking = null;
            d.MarchTo = far.Id;
            d.MarchHoursLeft = LandBattle.MarchHours;
            sent.Add(d);
            if (sent.Count == count)
                break;
        }
        return sent;
    }

    // (FA1: a division can't fight until it arrives) Divisions on the line sent away: no attack and no walking into an empty
    // enemy cell while they march, though they set out next to the enemy.
    public static void NoDivisionAttacksOnTheMarch()
    {
        var (state, land) = Korea();
        land.Update();
        List<DivisionState> sent = SendFar(state, land, "red", 12, line: true);
        Assert.True(sent.Count >= 6, $"{sent.Count} sent");
        int looks = 0;
        for (int hour = 0; hour < 12; hour++)
        {
            state.Now = state.Now.AddHours(1);
            land.Update();
            foreach (DivisionState d in sent.Where(x => x.MarchTo != null))
            {
                looks++;
                Assert.True(d.Attacking == null && d.MovingTo == null, $"hour {hour + 1}: on the march, attacking {d.Attacking}, moving to {d.MovingTo}: {d}");
            }
        }
        Console.WriteLine($"    {sent.Count} sent off the line, {looks} looks at them on the march");
        Assert.True(looks >= sent.Count, "looked at them marching");
    }

    // (FA1) A save made in mid-march: its way is read back, and the loaded war goes on as the kept one.
    public static void ASaveMidMarchWalksTheSameWay()
    {
        const string folder = "atlantic_1972_hold_the_gap";
        CampaignDefinition definition = LandFrontTests.Definition(folder);
        CampaignState state = LandFrontTests.NewState(folder);
        LandFronts land = LandFrontTests.LandOf(state);
        land.Update();
        List<DivisionState> sent = SendFar(state, land, "blue", 8, line: false);
        for (int hour = 0; hour < 3; hour++)
        {
            state.Now = state.Now.AddHours(1);
            land.Update();
        }
        Assert.True(sent.Any(d => d.MarchTo != null && d.MarchPath?.Count > 0), "marching as it's saved");
        var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "march" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, header), definition, out _, out string refused);
        Assert.True(loaded != null, $"read back ({refused})");
        foreach (DivisionState d in sent.Where(x => x.MarchTo != null))
            Assert.True(loaded.Fronts.Divisions.First(x => x.Id == d.Id).MarchPath.SequenceEqual(d.MarchPath), $"{d}: its way read back");
        LandFronts again = LandFrontTests.LandOf(loaded);
        again.Update();
        for (int hour = 0; hour < 12; hour++)
        {
            state.Now = state.Now.AddHours(1);
            loaded.Now = loaded.Now.AddHours(1);
            land.Update();
            again.Update();
            Assert.True(LandCombatTests.Digest(state) == LandCombatTests.Digest(loaded), $"the same war {hour + 1} h after");
        }
    }

    // (Days is far too long to reinforce) A division of the rear sent far across its own ground, a long way: there within the 12 h, on
    // the way attacking nothing and no front's to plan with, and it ends on its side's ground.
    public static void AnyMarchIsOverWithinTwelveHours()
    {
        CampaignState state = LandFrontTests.NewState("atlantic_1972_hold_the_gap");
        LandFronts land = LandFrontTests.LandOf(state);
        land.Update();
        // (The two blue cells farthest apart among those of one piece of its land with no enemy near: from France's far west to West Germany.)
        DivisionState d = state.Fronts.Divisions.First(x => x.SideId == "blue" && x.MovingTo == null && x.MarchTo == null);
        LandCell at = land.Map.Cell(d.CellId);
        LandCell far = land.Map.Cells.Where(c => land.OwnerOf(c) == "blue" && !c.Neighbours.Any(n => land.OwnerOf(n) != "blue"))
            .OrderByDescending(c => DynamicCampaignMod.Core.Geo.GeoPoint.DistanceNm(c.Centre, at.Centre)).ThenBy(c => c.Index)
            .First(c => Reach(land, at, c));
        double nm = DynamicCampaignMod.Core.Geo.GeoPoint.DistanceNm(far.Centre, at.Centre);
        d.MarchTo = far.Id;
        d.MarchHoursLeft = LandBattle.MarchHours;
        int hours = 0;
        bool attacked = false;
        while (d.MarchTo != null && hours < 13)
        {
            state.Now = state.Now.AddHours(1);
            land.Update();
            hours++;
            attacked |= d.Attacking != null;
        }
        Console.WriteLine($"    {nm:0} nm in {hours} h, ends at {d.CellId}");
        Assert.True(nm > 300 && d.MarchTo == null && hours <= LandBattle.MarchHours, $"{nm:0} nm: still marching after {hours} h");
        Assert.True(!attacked && land.OwnerOf(land.Map.Cell(d.CellId)) == "blue", "attacked nothing, on its own ground");
    }

    // Whether blue's own ground joins two cells.
    private static bool Reach(LandFronts land, LandCell from, LandCell to) =>
        land.OwnerOf(from) == "blue" && land.OwnerOf(to) == "blue" && land.Comp[from.Index] == land.Comp[to.Index];

    // --- FA2: offensives with an objective -----------------------------------------------------------------------------------------------

    private static FrontSideState SideOf(CampaignState state, string side) => state.Fronts.Front("korea").SideOf(side);

    internal static void Step(CampaignState state, LandFronts land)
    {
        state.Now = state.Now.AddHours(1);
        land.Update();
    }

    private static void ToHourBeforeMark(CampaignState state, LandFronts land)
    {
        while ((state.Now.Hour + 1) % LandBattle.TransferHours != 0)
            Step(state, land);
    }

    // Korea at 11:00, the next hour a 12 h mark, nothing moving nor attacking: the next hour's plan sees the ground as it stands now.
    private static (CampaignState State, LandFronts Land) KoreaBeforeTheFirstMark(Action<CampaignState> setUp = null, Func<string, BaseDefinition, double> ports = null)
    {
        var (state, land) = Korea(s =>
        {
            s.Now = s.Now.Date.AddHours(11);
            setUp?.Invoke(s);
        }, ports);
        land.Update();
        foreach (DivisionState d in state.Fronts.Divisions)
        {
            d.MovingTo = null;
            d.Attacking = null;
            d.ExploitTo = null;
        }
        return (state, land);
    }

    // Worked out apart from the mod's search: the cheapest cost from red's line to each enemy cell of Korea within reach.
    private static Dictionary<int, double> CostsFromLine(LandFronts land, CampaignState state, string side, bool ownGroundOnly = false, double reach = LandBattle.ObjectiveReachCost)
    {
        byte me = (byte)land.SideIndex(side);
        int piece = state.Fronts.Divisions.Where(d => d.SideId == side && land.Map.Cell(d.CellId) != null).GroupBy(d => land.Comp[land.Map.Cell(d.CellId).Index])
            .OrderByDescending(g => g.Sum(d => d.Brigade ? 1 / 3.0 : 1)).ThenBy(g => g.Key).First().Key;
        var cost = new Dictionary<int, double>();
        var todo = new Queue<int>();
        bool May(int c) => land.Owner[c] != me && land.Owner[c] != LandFronts.None && land.FrontOf(land.Map.Cells[c]) == "korea" && (!ownGroundOnly || land.StartOwner[c] == me);
        void Try(int c, double v)
        {
            if (v > reach + 1e-9 || cost.TryGetValue(c, out double was) && v >= was - 1e-9)
                return;
            cost[c] = v;
            todo.Enqueue(c);
        }
        foreach (LandCell cell in land.Map.Cells)
            if (land.Owner[cell.Index] == me && land.Comp[cell.Index] == piece && land.Contact[cell.Index] && land.Battle.TheatreAt(cell.Index)?.Key.Id == "korea")
                foreach (int n in land.Next[cell.Index])
                    if (May(n))
                        Try(n, land.Battle.PathCost(n));
        while (todo.Count > 0)
        {
            int c = todo.Dequeue();
            foreach (int n in land.Next[c])
                if (May(n))
                    Try(n, cost[c] + land.Battle.PathCost(n));
        }
        return cost;
    }

    // (Without a new cell toward it) Only closer than ever starts the clock again: pushed back and regaining the same cell doesn't.
    public static void OnlyANewCellStartsTheClockAgain()
    {
        DateTime t0 = new DateTime(1985, 1, 1), t1 = t0.AddHours(12);
        Assert.True(LandBattle.ObjectiveClock(5, 5, t0, t1) == (5, t0), "the same distance: no");
        Assert.True(LandBattle.ObjectiveClock(6, 5, t0, t1) == (5, t0), "pushed back: the best stays");
        Assert.True(LandBattle.ObjectiveClock(4, 5, t0, t1) == (4, t1), "closer: yes");
    }

    // What a port is worth, to whoever looks at it: what it feeds its holder (FA2: an enemy's port is no empty quay).
    public static void AnEnemyPortIsWorthWhatItFeedsItsHolder()
    {
        var (state, land) = Korea();
        land.Update();
        var capital = state.Definition.AllKeyCities().ToDictionary(c => c.name, c => c.Tier == KeyCityDefinition.Capital);
        var rail = new HashSet<int>();
        for (int n = 0; n < land.Rail.Nodes.Count; n++)
            if (land.Rail.NodeCell[n] >= 0 && (land.Rail.Nodes[n].kind == RailNodeDefinition.Junction || land.Rail.Nodes[n].kind == RailNodeDefinition.Depot))
                rail.Add(land.Rail.NodeCell[n]);
        int fed = 0;
        // ((1.0.1 portfield) An airfield sharing a port counted in its port's cell: LandMap.BaseCells.)
        Dictionary<string, LandCell> decides = land.Map.BaseCells(state.Definition);
        foreach (LandCell cell in land.Map.Cells.Where(c => land.FrontOf(c) == "korea"))
        {
            double want = (rail.Contains(cell.Index) ? 15 : 0) + cell.Cities.Sum(c => capital[c] ? 25 : 10);
            foreach (string id in decides.Where(d => d.Value == cell).Select(d => d.Key))
            {
                BaseDefinition b = state.Definition.Base(id);
                if (b.kind == BaseKind.NavalBase || b.kind == BaseKind.Port)
                {
                    double feeds = land.PortValue(land.OwnerOf(cell), id);
                    want += 12 + 8 * feeds;
                    fed += feeds > 0 ? 1 : 0;
                }
                else if (b.kind == BaseKind.AirBase)
                    want += 12;
            }
            Assert.True(Math.Abs(land.Battle.ValueOf(cell.Index) - want) < 1e-9, $"{cell}: {land.Battle.ValueOf(cell.Index)}, wanted {want}");
        }
        Assert.True(fed > 0, "a port that feeds its holder");
    }

    // Each front's objective stays on its own front (the mass isn't drawn off it). Hold the Gap, a fortnight, five fronts.
    public static void AnObjectiveIsOnItsOwnFront()
    {
        CampaignState state = LandFrontTests.NewState("atlantic_1972_hold_the_gap");
        LandFronts land = LandFrontTests.LandOf(state);
        land.Update();
        int seen = 0;
        for (int hour = 0; hour < 14 * 24; hour++)
        {
            Step(state, land);
            foreach (LandFrontState front in state.Fronts.Fronts)
                foreach (KeyValuePair<string, FrontSideState> side in front.Sides)
                    if (side.Value.Objective != null)
                    {
                        seen++;
                        Assert.True(land.FrontOf(land.Map.Cell(side.Value.Objective)) == front.Id, $"{front.Id} {side.Key}: {side.Value.Objective} is on {land.FrontOf(land.Map.Cell(side.Value.Objective))}");
                    }
        }
        Console.WriteLine($"    {seen} objectives looked at");
        Assert.True(seen > 0, "objectives to look at");
    }

    // Beyond the reach it's dropped at the mark, neither failed nor skipped: the line has moved away from it. ((FA2) The cheapest
    // cell just past cost 7 goes, the dearest within it stays, and what's left of the way is counted cell by cell.)
    public static void AnObjectiveOutOfReachIsDroppedNotGivenUp()
    {
        var (state, land) = KoreaBeforeTheFirstMark();
        Dictionary<int, double> cost = CostsFromLine(land, state, "red", reach: 14);
        int just = cost.Keys.Where(c => cost[c] > LandBattle.ObjectiveReachCost + 1e-6).OrderBy(c => cost[c]).ThenBy(c => c).First();
        FrontSideState red = SideOf(state, "red");
        red.Objective = land.Map.Cells[just].Id;
        red.ObjectiveCells = 1;
        red.ObjectiveSince = state.Now;
        Step(state, land);
        Console.WriteLine($"    just beyond: {land.Map.Cells[just]} at cost {cost[just]:0.00}");
        Assert.True(red.Objective != land.Map.Cells[just].Id && !red.SkippedObjectives.ContainsKey(land.Map.Cells[just].Id) && land.Battle.ObjectivesGivenUp == 0, $"objective {red.Objective}");

        (state, land) = KoreaBeforeTheFirstMark();
        cost = CostsFromLine(land, state, "red");
        int within = cost.Keys.OrderByDescending(c => cost[c]).ThenBy(c => c).First();
        red = SideOf(state, "red");
        red.Objective = land.Map.Cells[within].Id;
        red.ObjectiveCells = 99;
        red.ObjectiveSince = state.Now;
        Step(state, land);
        Console.WriteLine($"    just within: {land.Map.Cells[within]} at cost {cost[within]:0.00}, {red.ObjectiveCells} cells");
        Assert.True(red.Objective == land.Map.Cells[within].Id, $"objective {red.Objective}");
        Assert.True(red.ObjectiveCells >= Math.Ceiling(cost[within] / (LandBattle.MountainsCost * LandBattle.DefendedCostFactor) - 1e-9) && red.ObjectiveCells <= Math.Floor(cost[within] / LandBattle.PlainsCost + 1e-9),
                    $"{red.ObjectiveCells} cells for a way costing {cost[within]:0.00}");
    }

    // (FA2: 3 days without a new cell) At the mark, exactly: 60 and 71 hours without one and it's kept, 72 and it's given up.
    public static void AnObjectiveIsGivenUpAtSeventyTwoHours()
    {
        void Aged(double hours, bool givenUp)
        {
            var (state, land) = KoreaBeforeTheFirstMark();
            Dictionary<int, double> cost = CostsFromLine(land, state, "red");
            string aim = land.Map.Cells[cost.Keys.Where(c => land.Battle.ValueOf(c) > 0).OrderBy(c => c).First()].Id;
            FrontSideState red = SideOf(state, "red");
            red.Objective = aim;
            red.ObjectiveCells = 1;
            red.ObjectiveSince = state.Now.AddHours(1 - hours);
            Step(state, land);
            Assert.True(land.Battle.ObjectivesGivenUp == (givenUp ? 1 : 0) && red.SkippedObjectives.ContainsKey(aim) == givenUp && (red.Objective == aim) != givenUp,
                        $"{hours} h: given up {land.Battle.ObjectivesGivenUp}, objective {red.Objective} (was {aim})");
        }
        Aged(60, false);
        Aged(71, false);
        Aged(72, true);
    }

    // (FA2: no extra divisions for a front with an objective) What every front has and wants is the same with and without one.
    public static void AnObjectiveDrawsNoExtraDivisions()
    {
        var (state, land) = Korea();
        LandCombatTests.Run(state, land, 1);
        byte me = (byte)land.SideIndex("red");
        FrontSideState red = SideOf(state, "red");
        red.Objective = null;
        var without = land.Battle.NeedsOf("red");
        red.Objective = land.Map.Cells.First(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] != me).Id;
        var with = land.Battle.NeedsOf("red");
        Assert.True(without.Count > 0 && without.All(n => n.Desired > 0) && without.SequenceEqual(with), string.Join(" / ", without.Concat(with)));
    }

    // (FA2: every pushing front) A defender that rushes pushes like an attacker: its pick is the best in reach, on ground
    // that was never its own.
    public static void ARushingDefenderAimsAtEnemyGround()
    {
        var (state, land) = KoreaBeforeTheFirstMark(s =>
        {
            LandCombatTests.FullRok(s);
            var red = s.Fronts.Divisions.Where(d => d.SideId == "red").OrderBy(d => d.Id, StringComparer.Ordinal).Skip(2).ToList();
            s.Fronts.Divisions.RemoveAll(red.Contains);
        });
        byte me = (byte)land.SideIndex("blue");
        Dictionary<int, double> cost = CostsFromLine(land, state, "blue");
        var worth = cost.Keys.Where(c => land.Battle.ValueOf(c) > 0).ToDictionary(c => c, c => LandBattle.ObjectiveScore(land.Battle.ValueOf(c), cost[c]));
        Assert.True(worth.Count > 0, "something worth having in reach");
        double best = worth.Values.Max();
        Step(state, land);
        FrontSideState blue = SideOf(state, "blue");
        Assert.True(land.Battle.AggressionOf("korea", "blue") == FrontAggression.Rush && land.Battle.PostureOf("korea", "blue") == FrontPosture.Push && blue.Objective != null,
                    $"{land.Battle.AggressionOf("korea", "blue")}, {land.Battle.PostureOf("korea", "blue")}, objective {blue.Objective}");
        int at = land.Map.Cell(blue.Objective).Index;
        Assert.True(land.StartOwner[at] != me && worth.TryGetValue(at, out double score) && Math.Abs(score - best) < 1e-6, $"{land.Map.Cells[at]}: best {best}");
    }

    // (FA2) Piece numbers are dealt anew after a load, so neither the army's piece nor the order of two fronts equal in all else
    // may hang on them: the same pieces numbered the other way round, the same answer.
    public static void PiecesAreNotToldApartByTheirNumbers()
    {
        var (state, land) = Korea();
        land.Update();
        var divisions = state.Fronts.Divisions.Where(d => d.SideId == "red" && !d.Brigade).GroupBy(d => d.CellId).Select(g => g.First())
            .OrderBy(d => land.Map.Cell(d.CellId).Index).Take(3).ToList();
        Assert.True(divisions.Count == 3, "three divisions on three cells");
        int x = land.Map.Cell(divisions[0].CellId).Index, y = land.Map.Cell(divisions[1].CellId).Index, z = land.Map.Cell(divisions[2].CellId).Index;
        var two = divisions.Take(2).ToList();
        (land.Comp[x], land.Comp[y]) = (1000, 1001);
        Assert.True(land.Battle.ArmyPiece(two) == 1000, "a tie: the piece with the lowest cell");
        (land.Comp[x], land.Comp[y]) = (1001, 1000);
        Assert.True(land.Battle.ArmyPiece(two) == 1001, "numbered the other way round: the same piece");
        (land.Comp[x], land.Comp[y], land.Comp[z]) = (1000, 1001, 1001);
        Assert.True(land.Battle.ArmyPiece(divisions) == 1001, "the piece with the most of the army");

        (state, land) = Korea();
        land.Update();
        byte me = (byte)land.SideIndex("red");
        var empty = land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == me && land.Contact[c.Index] && land.Battle.ValueOf(c.Index) == 0
                                              && !state.Fronts.Divisions.Any(d => d.SideId == "red" && d.CellId == c.Id)).Select(c => c.Index).OrderBy(c => c).Take(2).ToList();
        Assert.True(empty.Count == 2, "two line cells worth nothing and with nobody on them");
        // ((Numbers of real pieces, the supply looks them up; others' pieces, so these two are all red has under them.)
        var redNumbers = land.Map.Cells.Where(c => land.Owner[c.Index] == me).Select(c => land.Comp[c.Index]).ToHashSet();
        int[] numbers = land.Comp.Where(c => c >= 0 && !redNumbers.Contains(c)).Distinct().OrderBy(c => c).Take(2).ToArray();
        Assert.True(numbers.Length == 2, "two numbers to deal");
        int First() => land.Battle.NeedsOf("red").First(n => n.Piece == numbers[0] || n.Piece == numbers[1]).Piece;
        (land.Comp[empty[0]], land.Comp[empty[1]]) = (numbers[0], numbers[1]);
        Assert.True(First() == numbers[0], "a tie: the front with the lowest line cell");
        (land.Comp[empty[0]], land.Comp[empty[1]]) = (numbers[1], numbers[0]);
        Assert.True(First() == numbers[1], "numbered the other way round: the same front first");
    }

    // (The save fixes) Two pieces with as many cells on a front: the supply is read from, and new divisions arrive in, the one with
    // the lowest cell, however the pieces are numbered and whatever order the cells come in.
    public static void TiedPiecesAreNotToldApartByTheirNumbers()
    {
        var (state, land) = Korea();
        land.Update();
        byte me = (byte)land.SideIndex("red");
        state.Fronts.Front("korea").Entries.Clear();
        LandBattle.Theatre korea = land.Battle.TheatreAt(land.Map.Cells.First(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == me && land.Contact[c.Index]).Index);
        List<int> mine = korea.Cells.Where(i => land.Owner[i] == me).OrderBy(i => i).ToList();
        Assert.True(mine.Count >= 2, "cells to share out");
        List<int> low = mine.Take(mine.Count / 2).ToList(), high = mine.Skip(mine.Count / 2).Take(mine.Count / 2).ToList();
        int a = land.Groups.Count, b = a + 1, spare = a + 2;
        for (int g = a; g <= spare; g++)
            land.Groups.Add(new LandFronts.Group { Side = me });

        void Check(int lowPiece, int highPiece, string numbered)
        {
            land.Groups[lowPiece].Land = 0.25;
            land.Groups[highPiece].Land = 0.75;
            land.Groups[spare].Land = 1;
            foreach (int g in new[] { a, b, spare })
                land.Groups[g].Hour = -1;
            foreach (int i in low)
                land.Comp[i] = lowPiece;
            foreach (int i in high)
                land.Comp[i] = highPiece;
            foreach (int i in mine.Except(low).Except(high))
                land.Comp[i] = spare;
            var bothWays = new List<int> { high[0], low[0] };
            Assert.True(Math.Abs(land.Battle.SupplyOf(bothWays, me) - 0.25) < 1e-9, $"{numbered}: a front's supply, {land.Battle.SupplyOf(bothWays, me)}");
            bothWays.Reverse();
            Assert.True(Math.Abs(land.Battle.SupplyOf(bothWays, me) - 0.25) < 1e-9, $"{numbered}: the cells the other way round, {land.Battle.SupplyOf(bothWays, me)}");
            List<int> entries = land.Battle.ArrivalEntries(korea, "red", out double supply);
            Assert.True(entries != null && entries.OrderBy(i => i).SequenceEqual(low) && Math.Abs(supply - 0.25) < 1e-9, $"{numbered}: {entries?.Count} entries, supply {supply}");
        }

        Check(a, b, "the lowest cell on the lower number");
        Check(b, a, "numbered the other way round");
    }

    // A front with no division of its side left there has no objective.
    public static void AFrontWithNoDivisionsHasNoObjective()
    {
        var (state, land) = Korea();
        LandCombatTests.Run(state, land, 14);
        FrontSideState red = SideOf(state, "red");
        Assert.True(red.Objective != null, "an objective to lose");
        state.Fronts.Divisions.RemoveAll(d => d.SideId == "red");
        Step(state, land);
        Assert.True(red.Objective == null, $"objective {red.Objective}");
    }

    // (Holding fronts have none) Blue starved until it holds: whatever objective it had is gone the hour it holds, a mark or not, and none picked.
    public static void AHoldingFrontHasNoObjective()
    {
        var (state, land) = Korea(LandCombatTests.FullRok, (side, port) => side == "blue" ? 0 : 1);
        land.Update();
        byte me = (byte)land.SideIndex("blue");
        int holding = 0;
        for (int hour = 0; hour < 240; hour++)
        {
            FrontSideState blue = SideOf(state, "blue");
            blue.Objective = land.Map.Cells.First(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] != me && land.StartOwner[c.Index] == me || land.FrontOf(c) == "korea" && land.Owner[c.Index] != me).Id;
            Step(state, land);
            if (!land.Battle.Theatres.Any(t => t.Key.Id == "korea" && t.Divisions.Count > 0))
                break;
            if (land.Battle.PostureOf("korea", "blue") != FrontPosture.Hold)
                continue;
            holding++;
            Assert.True(blue.Objective == null, $"holding at {state.Now:o}: objective {blue.Objective}");
        }
        Console.WriteLine($"    blue holding {holding} h");
        Assert.True(holding > 24, $"holding {holding} h");
    }

    // (FA2) A defender that goes from rushing to counter-attacking loses an objective on enemy ground at once, not at the next mark.
    public static void ACounterAttackDropsEnemyGroundBetweenMarks()
    {
        var (state, land) = Korea();
        LandCombatTests.Run(state, land, 1);
        ToHourAfterMark(state, land);
        byte me = (byte)land.SideIndex("blue");
        FrontSideState blue = SideOf(state, "blue");
        Assert.True(land.Battle.PostureOf("korea", "blue") == FrontPosture.Counter && state.Now.Hour % LandBattle.TransferHours != 0, "a counter-attack between marks");
        blue.Objective = land.Map.Cells.First(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] != me && land.StartOwner[c.Index] != me).Id;
        Step(state, land);
        Assert.True(land.Battle.PostureOf("korea", "blue") == FrontPosture.Counter && blue.Objective == null, $"objective {blue.Objective}");
    }

    // A beachhead still pushing for its port overrules the front's objective.
    public static void ABeachheadComesBeforeAnObjective()
    {
        var (state, land) = KoreaBeforeTheFirstMark();
        byte me = (byte)land.SideIndex("red");
        LandCell line = land.Map.Cells.First(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == me && land.Contact[c.Index]);
        string port = land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] != me).SelectMany(c => c.BaseIds)
            .First(id => (state.Definition.Base(id).kind == BaseKind.NavalBase || state.Definition.Base(id).kind == BaseKind.Port) && land.PortCellOf(id) >= 0);
        state.Fronts.Beachheads.Add(new Beachhead { CellId = line.Id, SideId = "red", Name = "test", LandedAt = state.Now, Aim = port });
        SideOf(state, "red").Objective = land.Map.Cells[CostsFromLine(land, state, "red").Keys.Min()].Id;
        Step(state, land);
        Assert.True(SideOf(state, "red").Objective == null, $"objective {SideOf(state, "red").Objective}");
    }

    // ((1.0.1 package 5, 9d161d39 and 05c1c266: the fronts at half speed, attackers resting a day) Red's offensive no longer takes ground in
    // Korea in these two weeks by itself, which is accepted, so blue had nothing of its own to counter-attack: its lost
    // ground given to start with, its three line cells furthest west and the three furthest east red's, every blue division moved off them.)
    private static void LoseAtBothEnds(CampaignState state, LandFronts land)
    {
        byte me = (byte)land.SideIndex("blue");
        List<LandCell> line = land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == me && land.Contact[c.Index])
            .OrderBy(c => c.Centre.Lon).ThenBy(c => c.Index).ToList();
        foreach (LandCell c in line.Take(3).Concat(line.Skip(Math.Max(3, line.Count - 3))).ToList())
            land.HandOver(c, "red");
        land.Battle.Prepare();
    }

    // ((1.0.4) Blue's nearest cell of value behind its line in Korea (a city, a base or a rail hub), and the cells from the line to it: red's.)
    private static void LoseTheNearestCellOfValue(CampaignState state, LandFronts land)
    {
        byte me = (byte)land.SideIndex("blue");
        var from = new Dictionary<int, int>();
        var queue = new Queue<int>();
        foreach (LandCell c in land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == me && land.Contact[c.Index]).OrderBy(c => c.Index))
        {
            from[c.Index] = -1;
            queue.Enqueue(c.Index);
        }
        int found = -1;
        while (queue.Count > 0 && found < 0)
        {
            int i = queue.Dequeue();
            if (land.Battle.ValueOf(i) > 0)
                found = i;
            else
                foreach (LandCell n in land.Map.Cells[i].Neighbours.OrderBy(n => n.Index))
                    if (!from.ContainsKey(n.Index) && land.FrontOf(n) == "korea" && land.Owner[n.Index] == me)
                    {
                        from[n.Index] = i;
                        queue.Enqueue(n.Index);
                    }
        }
        Assert.True(found >= 0, "(a cell of value behind blue's line in Korea)");
        for (int i = found; i >= 0; i = from[i])
            land.HandOver(land.Map.Cells[i], "red");
        // (Held by two of red's divisions of the front, fresh: an empty cell blue walks back into within the hour, before it picks anything.)
        DivisionState like = state.Fronts.Divisions.First(d => d.SideId == "red" && land.FrontOf(land.Map.Cell(d.CellId)) == "korea");
        for (int k = 0; k < 2; k++)
            land.AddDivision("red", like.Nation, like.Type, $"Test Guards {k + 1}", land.Map.Cells[found], 100);
        land.Battle.Prepare();
    }

    // (a counter-attacking front aims at its own lost ground too) Blue counter-attacking, the same hour with its objective at the west and then the
    // east end of the ground it lost: its point of attack never goes the wrong way, and follows it at least once.
    public static void ACounterAttackGoesForItsObjectiveToo()
    {
        CampaignDefinition definition = LandFrontTests.Definition("pacific_1985_red_tide");
        var (state, land) = Korea();
        LandCombatTests.Run(state, land, 1);
        LoseAtBothEnds(state, land);
        // (And red worn to half its strength: the objective steers only among the targets blue has the odds on, Plan; at the slower recovery
        // blue had them at neither end.)
        foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == "red"))
            d.Strength /= 2;
        int cases = 0, followed = 0;
        for (int mark = 0; mark < 28; mark++)
        {
            ToHourBeforeMark(state, land);
            Step(state, land);
            ToHourAfterMark(state, land);
            byte me = (byte)land.SideIndex("blue");
            var lost = land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] != me && land.StartOwner[c.Index] == me && land.Contact[c.Index])
                .OrderBy(c => c.Centre.Lon).ThenBy(c => c.Index).ToList();
            if (lost.Count < 2 || land.Battle.PostureOf("korea", "blue") != FrontPosture.Counter || lost.Last().Centre.Lon - lost.First().Centre.Lon < 0.5)
                continue;
            LandCell PointWith(LandCell aim)
            {
                var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "aim" };
                CampaignState copy = CampaignSave.Read(CampaignSave.Write(state, header), definition, out _, out string refused);
                Assert.True(copy != null, refused);
                LandFronts other = LandFrontTests.LandOf(copy);
                other.Update();
                SideOf(copy, "blue").Objective = aim.Id;
                Step(copy, other);
                return other.Battle.PostureOf("korea", "blue") == FrontPosture.Counter ? land.Map.Cell(other.Battle.PointOf("korea", "blue")) : null;
            }
            LandCell west = PointWith(lost.First()), east = PointWith(lost.Last());
            if (west == null || east == null)
                continue;
            cases++;
            Assert.True(west.Centre.Lon <= east.Centre.Lon + 1e-9, $"{west} for the west, {east} for the east");
            followed += west.Centre.Lon < east.Centre.Lon ? 1 : 0;
        }
        Console.WriteLine($"    {cases} counter-attacks compared, {followed} went where the objective was");
        Assert.True(followed > 0, $"{cases} cases, {followed} followed");
    }

    // Terrain costs and HoI4's score, in numbers.
    public static void AnObjectiveIsScoredByValueOverTheWay()
    {
        // ((FA2) The numbers themselves: reach 7, 3 days to give up, 3 days skipped.)
        Assert.True(LandBattle.ObjectiveReachCost == 7 && LandBattle.ObjectiveGiveUpHours == 72 && LandBattle.ObjectiveSkipHours == 72, "the set numbers");
        Assert.True(Math.Abs(LandBattle.ObjectiveScore(10, 1.5) - 10) < 1e-9, "value x 2 / (cost + 0.5)");
        Assert.True(LandBattle.ObjectiveScore(10, 1) > LandBattle.ObjectiveScore(25, 6.4), "a city next door beats a capital at the end of the reach");
        var (state, land) = KoreaBeforeTheFirstMark();
        foreach (LandCell cell in land.Map.Cells.Where(c => land.FrontOf(c) == "korea"))
        {
            double terrain = cell.Terrain == FrontTerrain.Mountains ? 3 : cell.Terrain == FrontTerrain.Hills ? 1.2 : 0.8;
            double want = cell.Urban || land.Battle.GarrisonLeft(cell) > 0 ? terrain * 1.3 : terrain;
            Assert.True(Math.Abs(land.Battle.PathCost(cell.Index) - want) < 1e-9, $"{cell}: {land.Battle.PathCost(cell.Index)}, wanted {want}");
        }
    }

    // (reach about 220 km) The pushing side's pick at a 12 h mark is the best score within reach, of those worth anything, worked out here
    // apart from the mod's search; its way starts next to the line, runs cell to cell, costs what the search says and ends on it.
    public static void APushingFrontPicksTheBestObjectiveInReach()
    {
        var (state, land) = KoreaBeforeTheFirstMark();
        Dictionary<int, double> cost = CostsFromLine(land, state, "red");
        var worth = cost.Keys.Where(c => land.Battle.ValueOf(c) > 0).ToDictionary(c => c, c => LandBattle.ObjectiveScore(land.Battle.ValueOf(c), cost[c]));
        Assert.True(worth.Count > 1, $"{worth.Count} objectives in reach");
        double best = worth.Values.Max();
        var owner = land.Owner.ToArray();
        Step(state, land);
        FrontSideState red = SideOf(state, "red");
        Assert.True(land.Battle.PostureOf("korea", "red") == FrontPosture.Push && red.Objective != null, $"{land.Battle.PostureOf("korea", "red")}, objective {red.Objective}");
        int at = land.Map.Cell(red.Objective).Index;
        Console.WriteLine($"    {worth.Count} in reach, best {best:0.0}; picked {land.Map.Cells[at]} value {land.Battle.ValueOf(at)} cost {cost[at]:0.0}, {red.ObjectiveCells} cells");
        Assert.True(worth.TryGetValue(at, out double score) && Math.Abs(score - best) < 1e-6, $"score {score}, best {best}");
        Assert.True(owner[at] != land.SideIndex("red"), "on enemy ground");
        Assert.True(red.ObjectiveCells >= 1 && red.ObjectiveCells <= 8 && red.ObjectiveSince == state.Now, "the clock starts, the cells left within the reach");
    }

    // (The reserve) One and the same hour of Korea, red's objective put at the line's far west and then its far east: red's point of
    // attack follows it, and (the reserve itself) six hours on its divisions stand or are moving further that way.
    public static void TheReserveDrivesForTheObjective()
    {
        (LandCell Point, LandCell Aim, double Reserve) With(bool west)
        {
            var (state, land) = Korea();
            LandCombatTests.Run(state, land, 3);
            ToHourAfterMark(state, land);
            byte me = (byte)land.SideIndex("red");
            var enemy = land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] != me && land.Contact[c.Index]).OrderBy(c => c.Centre.Lon).ThenBy(c => c.Index).ToList();
            LandCell aim = west ? enemy.First() : enemy.Last();
            SideOf(state, "red").Objective = aim.Id;
            Step(state, land);
            LandCell point = land.Map.Cell(land.Battle.PointOf("korea", "red"));
            for (int hour = 0; hour < 5; hour++)
                Step(state, land);
            List<DivisionState> reserve = land.Battle.ReserveDivisionsOf("korea", "red");
            Assert.True(reserve.Count > 0, "a reserve");
            return (point, aim, reserve.Average(d => land.Map.Cell(d.MovingTo ?? d.CellId).Centre.Lon));
        }
        var (west, westAim, westReserve) = With(true);
        var (east, eastAim, eastReserve) = With(false);
        Console.WriteLine($"    objective {westAim}: point {west}, reserve at {westReserve:0.00}; objective {eastAim}: point {east}, reserve at {eastReserve:0.00}");
        Assert.True(west != null && east != null, "a point of attack both times");
        Assert.True(west.Centre.Lon < east.Centre.Lon, $"the point follows the objective: {west.Centre.Lon:0.00} and {east.Centre.Lon:0.00}");
        Assert.True(westReserve < eastReserve, $"the reserve follows it: {westReserve:0.00} and {eastReserve:0.00}");
    }

    private static void ToHourAfterMark(CampaignState state, LandFronts land)
    {
        while (state.Now.Hour % LandBattle.TransferHours != 1)
            Step(state, land);
    }

    // (pushing, and counter-attacks on its own lost ground only) Blue, counter-attacking, over two weeks: any objective it has is ground
    // that started blue, and each one it picks is within reach over that ground alone.
    public static void ACounterAttackAimsOnlyAtItsOwnLostGround()
    {
        var (state, land) = Korea();
        land.Update();
        byte me = (byte)land.SideIndex("blue");
        LoseAtBothEnds(state, land);
        // ((1.0.4, the statistics study's tuning: an attack costs the attacker more) Red's offensive now takes nothing of value in these two
        // weeks, and the six cells given at the ends hold none (no city, port, airfield or rail hub: LandBattle.ValueOf), so blue, counter-
        // attacking all 336 hours, had nothing to aim at. The nearest cell of value behind blue's line given to red too, with the cells
        // between: lost ground worth an objective, as red's advance left before.)
        LoseTheNearestCellOfValue(state, land);
        int seen = 0, picks = 0, aiming = 0;
        int[] postures = new int[3];
        var lostAt = new List<string>();
        Dictionary<int, double> reach = null;
        for (int hour = 0; hour < 14 * 24; hour++)
        {
            FrontSideState blue = SideOf(state, "blue");
            string had = blue.Objective;
            reach = (state.Now.Hour + 1) % LandBattle.TransferHours == 0 ? CostsFromLine(land, state, "blue", ownGroundOnly: true) : null;
            var owner = land.Owner.ToArray();
            Step(state, land);
            postures[(int)land.Battle.PostureOf("korea", "blue")]++;
            if (hour == 0 || hour == 11 || hour == 23 || hour == 71 || hour == 335)
                lostAt.Add($"h{hour + 1}:{land.Map.Cells.Count(c => land.FrontOf(c) == "korea" && land.StartOwner[c.Index] == me && land.Owner[c.Index] != me)}");
            if (blue.Objective != null)
                aiming++;
            if (blue.Objective == null || land.Battle.PostureOf("korea", "blue") != FrontPosture.Counter)
                continue;
            seen++;
            Assert.True(land.StartOwner[land.Map.Cell(blue.Objective).Index] == me, $"{blue.Objective}: its own start ground");
            if (reach != null && blue.Objective != had && land.Owner.SequenceEqual(owner))
            {
                picks++;
                Assert.True(reach.ContainsKey(land.Map.Cell(blue.Objective).Index), $"{blue.Objective}: in reach over its own ground alone");
            }
        }
        Console.WriteLine($"    blue counter-attacking with an objective {seen} h, {picks} picks checked (hours pushing {postures[(int)FrontPosture.Push]}, counter-attacking {postures[(int)FrontPosture.Counter]}, "
                          + $"holding {postures[(int)FrontPosture.Hold]}; with an objective {aiming}; its start ground in the enemy's hands {string.Join(" ", lostAt)})");
        Assert.True(seen > 0, "it does aim");
    }

    // (3 days without a new cell; that one objective skipped 3 days, by that front and side) Worn-out clock, no new cell: given up at the
    // mark, skipped till 3 days on, another picked; a new cell starts the clock again; past its time it's off the skip list.
    public static void AnObjectiveWithNoNewCellIsGivenUpForThreeDays()
    {
        var (state, land) = Korea();
        LandCombatTests.Run(state, land, 1);
        FrontSideState red = SideOf(state, "red"), blue = SideOf(state, "blue");
        byte me = (byte)land.SideIndex("red");
        string given = null;
        for (int tries = 0; tries < 12 && given == null; tries++)
        {
            ToHourBeforeMark(state, land);
            string aim = red.Objective;
            // ((FA2) With at least two others worth having in reach, so "the next, at once" means one is there to pick.)
            bool others = aim != null && CostsFromLine(land, state, "red").Keys.Count(c => land.Map.Cells[c].Id != aim && land.Battle.ValueOf(c) > 0) >= 2;
            if (others && land.Owner[land.Map.Cell(aim).Index] != me)
            {
                red.ObjectiveSince = state.Now.AddHours(-LandBattle.ObjectiveGiveUpHours - 1);
                red.ObjectiveCells = 1;
            }
            int before = land.Battle.ObjectivesGivenUp;
            Step(state, land);
            if (land.Battle.ObjectivesGivenUp > before)
                given = aim;
        }
        Assert.True(given != null, "given up");
        Assert.True(red.SkippedObjectives.TryGetValue(given, out DateTime until) && until == state.Now.AddHours(72), $"skipped until {until:o}, now {state.Now:o}");
        Assert.True(red.Objective != null && red.Objective != given && !blue.SkippedObjectives.ContainsKey(given), $"the next picked at once ({red.Objective}), the other side's list untouched");

        // Past its time: off the list at the next mark.
        red.SkippedObjectives[given] = state.Now.AddHours(1);
        ToHourBeforeMark(state, land);
        Step(state, land);
        Assert.True(!red.SkippedObjectives.ContainsKey(given), "skipped no longer");

        // A cell nearer: the clock starts again, the objective kept.
        for (int tries = 0; tries < 12; tries++)
        {
            ToHourBeforeMark(state, land);
            string aim = red.Objective;
            if (aim != null && land.Owner[land.Map.Cell(aim).Index] != me)
            {
                red.ObjectiveSince = state.Now.AddHours(-LandBattle.ObjectiveGiveUpHours - 1);
                red.ObjectiveCells = 99;
            }
            Step(state, land);
            if (aim != null && red.Objective == aim)
            {
                Assert.True(red.ObjectiveSince == state.Now && red.ObjectiveCells < 99, "a new cell toward it: the clock again");
                return;
            }
        }
        Assert.True(false, "never kept");
    }

    // An objective is the front's standing order: the way, the clock and the skip list saved; the same war after a load, over a 12 h mark.
    public static void AnObjectiveIsSaved()
    {
        CampaignDefinition definition = LandFrontTests.Definition("pacific_1985_red_tide");
        var (state, land) = Korea();
        LandCombatTests.Run(state, land, 14);
        FrontSideState red = SideOf(state, "red");
        Assert.True(red.Objective != null, "an objective to save");
        red.SkippedObjectives["0,0"] = state.Now.AddHours(40);
        var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "objective" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, header), definition, out _, out string refused);
        Assert.True(loaded != null, $"read back ({refused})");
        FrontSideState back = SideOf(loaded, "red");
        Assert.True(back.Objective == red.Objective && back.ObjectiveCells == red.ObjectiveCells
                    && back.ObjectiveSince == red.ObjectiveSince && back.SkippedObjectives["0,0"] == red.SkippedObjectives["0,0"], "read back whole");
        LandFronts again = LandFrontTests.LandOf(loaded);
        again.Update();
        for (int hour = 0; hour < 24; hour++)
        {
            Step(state, land);
            Step(loaded, again);
            Assert.True(LandCombatTests.Digest(state) == LandCombatTests.Digest(loaded), $"the same war {hour + 1} h after");
        }
    }

    // --- FA4: pincers -------------------------------------------------------------------------------------------------------------------

    // A finger of `holder`'s ground pushed from the middle of Korea's line into `into`'s land: `length` cells straight in, `halfWidth` cells either side of
    // that; `into`'s divisions on it gone, two of `holder`'s at its tip.
    private static HashSet<int> Finger(CampaignState state, LandFronts land, string holder, string into, int length, int halfWidth)
    {
        byte other = (byte)land.SideIndex(into), mine = (byte)land.SideIndex(holder);
        bool Theirs(int c) => land.FrontOf(land.Map.Cells[c]) == "korea" && land.Owner[c] == other;
        var line = land.Map.Cells.Where(c => Theirs(c.Index) && land.Next[c.Index].Any(x => land.Owner[x] == mine)).OrderBy(c => c.Centre.Lon).ThenBy(c => c.Index).ToList();
        double inward = into == "red" ? 1 : -1;
        // ((Inland, away from both coasts: a finger reaching the sea would split `into`'s land in two rather than bulge into it.)
        int CoastNear(int c) => (land.Map.Cells[c].Coast ? 1 : 0) + land.Next[c].Count(x => land.Map.Cells[x].Coast);
        var path = new List<int> { line.OrderBy(c => CoastNear(c.Index)).ThenBy(c => Math.Abs(line.IndexOf(c) - line.Count / 2)).First().Index };
        while (path.Count < length)
            path.Add(land.Next[path[path.Count - 1]].Where(x => Theirs(x) && !path.Contains(x)).OrderBy(CoastNear).ThenByDescending(x => inward * land.Map.Cells[x].Centre.Lat).ThenBy(x => x).First());
        var finger = new HashSet<int>(path);
        for (int hop = 0; hop < halfWidth; hop++)
            foreach (int c in finger.ToList())
                foreach (int n in land.Next[c])
                    if (Theirs(n))
                        finger.Add(n);
        foreach (int c in finger)
            land.SetOwner(land.Map.Cells[c], holder);
        var ids = new HashSet<string>(finger.Select(c => land.Map.Cells[c].Id));
        var refuge = land.Map.Cells.First(c => Theirs(c.Index) && !ids.Contains(c.Id) && !land.Next[c.Index].Any(finger.Contains));
        foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == into && ids.Contains(d.CellId)))
            d.CellId = refuge.Id;
        foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == holder).OrderBy(d => d.Id, StringComparer.Ordinal).Take(2))
            d.CellId = land.Map.Cells[path[path.Count - 1]].Id;
        return finger;
    }

    // Korea the hour before a mark, with a finger of blue's ground into the North (or of red's into the South).
    internal static (CampaignState State, LandFronts Land, HashSet<int> Finger) KoreaWithAFinger(string holder = "blue", string into = "red", int length = 8, int halfWidth = 1,
                                                                                               Action<CampaignState> setUp = null, Func<string, BaseDefinition, double> ports = null)
    {
        var (state, land) = KoreaBeforeTheFirstMark(setUp, ports);
        return (state, land, Finger(state, land, holder, into, length, halfWidth));
    }

    // That same Korea, its red side already at its pincer: what it picks at the mark (worked out on a copy), `clock` hours without a new cell.
    private static (CampaignState State, LandFronts Land, HashSet<int> Finger, FrontSideState Red) KoreaInAPincer(double clock = 0, int cells = 1)
    {
        var (first, firstLand, _) = KoreaWithAFinger();
        Step(first, firstLand);
        FrontSideState picked = SideOf(first, "red");
        Assert.True(picked.Pincer != null, "a pincer to start from");
        var (state, land, finger) = KoreaWithAFinger();
        FrontSideState red = SideOf(state, "red");
        red.Pincer = new List<string>(picked.Pincer);
        red.PincerCells = cells;
        red.PincerSince = state.Now.AddHours(1 - clock);
        red.PincerInside = picked.PincerInside;
        red.PincerOutside = picked.PincerOutside;
        return (state, land, finger, red);
    }

    // (8 or more cells, the way round twice the neck, the neck 6 cells at most) A deep narrow finger is cut at its neck: a corridor over the enemy's
    // ground, cell to cell, from next to the line to next to the line, with its anchors either side of it.
    public static void APincerCutsABulgeOffAtItsNeck()
    {
        var (state, land, finger) = KoreaWithAFinger();
        Step(state, land);
        FrontSideState red = SideOf(state, "red");
        Assert.True(red.Pincer != null, "a pincer");
        byte me = (byte)land.SideIndex("red");
        var path = red.Pincer.Select(id => land.Map.Cell(id).Index).ToList();
        Console.WriteLine($"    finger of {finger.Count} cells; corridor {string.Join(" ", red.Pincer)}");
        Assert.True(path.Count >= 1 && path.Count <= 6 && path.All(c => land.Owner[c] != me && land.Owner[c] != LandFronts.None) && path.Any(finger.Contains), $"{path.Count} cells across the finger");
        for (int k = 1; k < path.Count; k++)
            Assert.True(land.Next[path[k - 1]].Contains(path[k]), "cell to cell");
        Assert.True(land.Next[path[0]].Any(x => land.Owner[x] == me) && land.Next[path[path.Count - 1]].Any(x => land.Owner[x] == me), "from next to the line to next to the line");
        Assert.True(red.PincerCells == path.Count && red.PincerSince == state.Now, "the clock starts");
        LandCell inside = land.Map.Cell(red.PincerInside), outside = land.Map.Cell(red.PincerOutside);
        Assert.True(finger.Contains(inside.Index) && !path.Contains(inside.Index) && inside.Centre.Lat > outside.Centre.Lat, $"{inside} inside, {outside} outside");
    }

    // Too small to be worth it: a finger that makes fewer than 8 line cells.
    public static void ASmallBulgeIsLeftAlone()
    {
        var (state, land, finger) = KoreaWithAFinger(length: 2, halfWidth: 0);
        Step(state, land);
        List<string> pincer = SideOf(state, "red").Pincer;
        Assert.True(pincer == null || pincer.All(id => !finger.Contains(land.Map.Cell(id).Index)), string.Join(" ", pincer ?? new List<string>()));
    }

    // (After the measurements) A bulge with a neck wider than 6 cells isn't tried: the divisions inside just walk out.
    public static void AWideNeckIsLeftAlone()
    {
        var (state, land, finger) = KoreaWithAFinger(length: 12, halfWidth: 3);
        Step(state, land);
        byte me = (byte)land.SideIndex("red");
        Console.WriteLine($"    finger of {finger.Count} cells, red in {land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == me).Select(c => land.Comp[c.Index]).Distinct().Count()} piece(s)");
        Assert.True(LandBattle.PincerMaxCorridor == 6, "the set number");
        List<string> pincer = SideOf(state, "red").Pincer;
        Assert.True(pincer == null || pincer.Count <= 6 && pincer.All(id => !finger.Contains(land.Map.Cell(id).Index)), string.Join(" ", pincer ?? new List<string>()));
    }

    // The line curving round its own ground isn't a bulge to cut: red's finger into the South gives red no pincer, and blue, whose line goes round it, one
    // over its own lost ground.
    public static void OnlyTheEnemysBulgeIsCutOff()
    {
        var (state, land, finger) = KoreaWithAFinger("red", "blue", setUp: LandCombatTests.FullRok);
        Step(state, land);
        byte blue = (byte)land.SideIndex("blue");
        FrontSideState b = SideOf(state, "blue");
        Console.WriteLine($"    blue {land.Battle.PostureOf("korea", "blue")}: {string.Join(" ", b.Pincer ?? new List<string>())}");
        Assert.True(SideOf(state, "red").Pincer == null, "red's own bulge");
        Assert.True(b.Pincer != null && b.Pincer.All(id => land.StartOwner[land.Map.Cell(id).Index] == blue), "blue cuts it, on its own ground");
    }

    // (pushing fronts and counter-attacks on their own lost ground) A counter-attacking front has none over ground that was never its own, at the
    // mark or, for one it already has, between marks.
    public static void ACounterAttackPincersOnlyItsOwnLostGround()
    {
        byte Red(LandFronts l) => (byte)l.SideIndex("red");
        var (state, land, finger) = KoreaWithAFinger("red", "blue", setUp: LandCombatTests.FullRok);
        foreach (int c in finger)
            land.StartOwner[c] = Red(land);
        Step(state, land);
        Assert.True(land.Battle.PostureOf("korea", "blue") == FrontPosture.Counter && SideOf(state, "blue").Pincer == null, $"{land.Battle.PostureOf("korea", "blue")}: {string.Join(" ", SideOf(state, "blue").Pincer ?? new List<string>())}");

        (state, land, finger) = KoreaWithAFinger("red", "blue", setUp: LandCombatTests.FullRok);
        Step(state, land);
        FrontSideState blue = SideOf(state, "blue");
        Assert.True(blue.Pincer != null && land.Battle.PostureOf("korea", "blue") == FrontPosture.Counter, "a counter-attack's pincer");
        ToHourAfterMark(state, land);
        Assert.True(blue.Pincer != null, "still at it after the mark");
        foreach (int c in finger)
            land.StartOwner[c] = Red(land);
        Step(state, land);
        Assert.True(land.Battle.PostureOf("korea", "blue") == FrontPosture.Counter && blue.Pincer == null, $"dropped between marks: {string.Join(" ", blue.Pincer ?? new List<string>())}");
    }

    // (Holding fronts never) Starved until it holds, any pincer of its is gone the hour it holds.
    public static void AHoldingFrontHasNoPincer()
    {
        var (state, land, _) = KoreaWithAFinger("red", "blue", setUp: LandCombatTests.FullRok, ports: (side, port) => side == "blue" ? 0 : 1);
        byte me = (byte)land.SideIndex("blue");
        int holding = 0;
        for (int hour = 0; hour < 240; hour++)
        {
            FrontSideState blue = SideOf(state, "blue");
            blue.Pincer = new List<string> { land.Map.Cells.First(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] != me && land.StartOwner[c.Index] == me).Id };
            Step(state, land);
            if (!land.Battle.Theatres.Any(t => t.Key.Id == "korea" && t.Divisions.Count > 0))
                break;
            if (land.Battle.PostureOf("korea", "blue") != FrontPosture.Hold)
                continue;
            holding++;
            Assert.True(blue.Pincer == null, $"holding at {state.Now:o}");
        }
        Assert.True(holding > 24, $"holding {holding} h");
    }

    // (at least 4 free, two per arm) A reserve of fewer free divisions doesn't split, and a reserve that is all fighting isn't free.
    public static void APincerNeedsFourFreeReserveDivisions()
    {
        Assert.True(!LandBattle.EnoughForTwoArms(3.99) && LandBattle.EnoughForTwoArms(4), "four");
        var (state, land, _) = KoreaWithAFinger();
        byte me = (byte)land.SideIndex("red");
        string target = land.Map.Cells.First(c => land.Owner[c.Index] != me && land.Owner[c.Index] != LandFronts.None).Id;
        foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == "red"))
            d.Attacking = target;
        Step(state, land);
        Assert.True(SideOf(state, "red").Pincer == null, "all fighting");
    }

    // (Two arms) The hour after: a point of attack at each end of the corridor, and the reserve goes to both.
    public static void ThePincerHasTwoArms()
    {
        var (state, land, _, red) = KoreaInAPincer(cells: 99);
        Step(state, land);
        var path = red.Pincer.Select(id => land.Map.Cell(id)).ToList();
        LandCell a = path[0], b = path[path.Count - 1];
        LandCell first = land.Map.Cell(land.Battle.PointOf("korea", "red")), second = land.Map.Cell(land.Battle.SecondPointOf("korea", "red"));
        Console.WriteLine($"    arms at {a} and {b}: points {first} and {second}");
        Assert.True(first != null && second != null && first != second, "two points of attack");
        double D(LandCell x, LandCell y) => GeoPoint.DistanceNm(x.Centre, y.Centre);
        Assert.True(D(first, a) <= LandBattle.PincerArmNm && D(second, b) <= LandBattle.PincerArmNm, $"{D(first, a):0} and {D(second, b):0} nm from the arms' ends");
        AssertNearestFirst(land, "red", c => Math.Min(D(c, a), D(c, b)), "the arms' ends");
        // ((FA4) The reserve itself, over the hours to the next mark: which divisions are sent to which arm, half to each.)
        // ((1.0.1 package 5, 9d161d39: the fronts at half speed) A division gathered next to its arm's point is told the hour it is sent there;
        // at half speed the second arm's (three of the six) are still on their way, a cell at a time, when the ten hours end: a division sent
        // to an arm is one dealt to it (PincerArms) and on its way there as well as one gathered there.)
        var toFirst = new HashSet<string>();
        var toSecond = new HashSet<string>();
        var dealt = new Dictionary<string, int>(red.PincerArms);
        for (int hour = 0; hour < 10 && red.Pincer != null; hour++)
        {
            foreach (var (arm, cell, division) in land.Battle.GatheredOf("korea", "red"))
            {
                (arm == 0 ? toFirst : toSecond).Add(division);
                LandCell at = land.Map.Cell(land.Battle.PointOf("korea", "red")), other = land.Map.Cell(land.Battle.SecondPointOf("korea", "red"));
                Assert.True(land.Map.Cell(cell).Neighbours.Contains(arm == 0 ? at : other), "next to its arm's point of attack");
            }
            foreach (var kv in red.PincerArms)
                if (state.Fronts.Division(kv.Key) is DivisionState d && (d.MovingTo != null || d.Attacking != null))
                    (kv.Value == 0 ? toFirst : toSecond).Add(kv.Key);
            foreach (var kv in red.PincerArms)
                dealt[kv.Key] = kv.Value;
            Step(state, land);
        }
        Console.WriteLine($"    reserve sent: {toFirst.Count} to one arm, {toSecond.Count} to the other, {toFirst.Intersect(toSecond).Count()} to both");
        Assert.True(toFirst.Count > 0 && toSecond.Count > 0, $"{toFirst.Count} and {toSecond.Count}");
        Assert.True(!toFirst.Intersect(toSecond).Any(), "a division stays with its arm");
        Assert.True(dealt.Values.Count(v => v == 0) > 0 && dealt.Values.Count(v => v == 1) > 0 && Math.Abs(dealt.Values.Count(v => v == 0) - dealt.Values.Count(v => v == 1)) <= 1, "half the reserve each");
    }

    // (FA4) A division's arm is kept for the pincer's life: given the opposite of what it would be dealt, it stays there.
    public static void ADivisionKeepsItsArm()
    {
        var (first, firstLand, _, firstRed) = KoreaInAPincer(cells: 99);
        Step(first, firstLand);
        var dealt = new Dictionary<string, int>(firstRed.PincerArms);
        Assert.True(dealt.Count >= 4, $"{dealt.Count} dealt");
        var (state, land, _, red) = KoreaInAPincer(cells: 99);
        foreach (KeyValuePair<string, int> arm in dealt)
            red.PincerArms[arm.Key] = 1 - arm.Value;
        Step(state, land);
        Assert.True(dealt.All(arm => red.PincerArms[arm.Key] == 1 - arm.Value), "kept");
    }

    // (FA4) The way round is walked cell to cell, not summed in the stretch's order, which zigzags on a thick line.
    public static void TheWayRoundIsWalkedAlongTheLine()
    {
        var (_, land) = KoreaBeforeTheFirstMark();
        byte me = (byte)land.SideIndex("red");
        var chain = new List<int> { land.Map.Cells.First(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == me).Index };
        while (chain.Count < 12)
            chain.Add(land.Next[chain[chain.Count - 1]].Where(x => land.Owner[x] == me && !chain.Contains(x)).OrderByDescending(x => land.Map.Cells[x].Centre.Lat).ThenBy(x => x).First());
        double Between(int x, int y) => GeoPoint.DistanceNm(land.Map.Cells[x].Centre, land.Map.Cells[y].Centre);
        double walked = 0;
        for (int k = 1; k < chain.Count; k++)
            walked += Between(chain[k - 1], chain[k]);
        // (The same cells zigzagging: 0, 2, 1, 4, 3, ...)
        var order = new List<int> { chain[0] };
        for (int k = 1; k + 1 < chain.Count; k += 2)
        {
            order.Add(chain[k + 1]);
            order.Add(chain[k]);
        }
        if (order.Count < chain.Count)
            order.Add(chain[chain.Count - 1]);
        double zigzag = 0;
        for (int k = 1; k < order.Count; k++)
            zigzag += Between(order[k - 1], order[k]);
        double[] along = land.Battle.WalkAlong(order);
        Console.WriteLine($"    walked {walked:0} nm, in the zigzag's order {zigzag:0} nm, measured {along.Max():0} nm");
        Assert.True(zigzag > walked * 1.3 && along.Max() <= walked + 1e-6, $"{along.Max()} against {walked}");
    }

    // (FA4) Ground parted from the rest of the enemy's isn't counted in with what the corridor cuts off: a belt across the finger near its
    // tip leaves a pocket there; the pincer is on what's still joined.
    public static void APocketBesideTheBulgeIsNotPartOfIt()
    {
        var (state, land, _) = KoreaWithAFinger(length: 8);
        Step(state, land);
        byte me = (byte)land.SideIndex("red");
        FrontSideState red = SideOf(state, "red");
        Assert.True(red.Pincer != null, "a pincer");
        var t = land.Battle.Theatres.First(x => x.Key.Id == "korea");
        var mine = t.Divisions.Where(d => d.SideId == "red").ToList();
        int piece = land.Battle.ArmyPiece(mine);
        var stretch = FrontSectors.Stretches(t.Cells.Where(i => land.Owner[i] == me && land.Comp[i] == piece && land.Contact[i]).ToList(), i => land.Next[i]).First();
        var (a, b) = land.Battle.Bulges(stretch, me).First();
        var path = red.Pincer.Select(id => land.Map.Cell(id).Index).ToList();
        var before = land.Battle.CutBy(t, "red", me, path, stretch, a, b);
        Assert.True(before.Inside != null && before.Inside.Count > 2, "cells inside");
        // (Two of them dealt to another piece, the last of them found among them: as if a pocket lay beside the bulge.)
        int enemy = land.Comp[before.Inside[0]], other = land.Comp.Where(c => c >= 0 && c != enemy).Distinct().First();
        int parted = before.Inside[before.Inside.Count - 1];
        land.Comp[parted] = other;
        var after = land.Battle.CutBy(t, "red", me, path, stretch, a, b);
        Assert.True(after.Inside != null && !after.Inside.Contains(parted) && after.Inside.All(c => land.Comp[c] == enemy), "only what's joined to the rest of his land");
        foreach (int c in before.Inside)
            land.Comp[c] = other;
        Assert.True(land.Battle.CutBy(t, "red", me, path, stretch, a, b).Inside == null, "all of it a pocket: no bulge");
    }

    // Of the targets a side has the odds on, the nearest to whatever it's going for are taken first.
    private static void AssertNearestFirst(LandFronts land, string side, Func<LandCell, double> distance, string what)
    {
        double needed = LandBattle.Bars(land.Battle.AggressionOf("korea", side)).Odds;
        var targets = land.Battle.TargetsOf("korea", side).Where(x => x.Odds >= needed).Select(x => distance(x.Target)).ToList();
        Assert.True(targets.Count > 1, $"{targets.Count} targets with the odds");
        for (int k = 1; k < targets.Count; k++)
            Assert.True(targets[k] >= targets[k - 1] - 1e-9, $"nearest {what} first: {string.Join(" ", targets.Select(x => x.ToString("0")))}");
    }

    // (8 or more line cells, the way round at least twice the neck) In numbers, at both sides of each bound.
    public static void ABulgeIsEightCellsAndTwiceTheNeck()
    {
        double[] Along(int n) => Enumerable.Range(0, n).Select(i => i * 10.0).ToArray();
        bool Any(int a, int b) => true;
        Assert.True(LandBattle.BulgingWindows(Along(8), (a, b) => (b - a) * 5.0, Any).SequenceEqual(new[] { (0, 7) }), "8 places, the way round exactly twice the neck");
        Assert.True(LandBattle.BulgingWindows(Along(7), (a, b) => 1.0, Any).Count == 0, "7 places");
        Assert.True(LandBattle.BulgingWindows(Along(8), (a, b) => (b - a) * 5.01, Any).Count == 0, "the way round just short of twice");
        Assert.True(LandBattle.BulgingWindows(Along(8), (a, b) => (b - a) * 4.0, Any).SequenceEqual(new[] { (0, 7) }), "2.5 times");
        Assert.True(LandBattle.BulgingWindows(Along(8), (a, b) => (b - a) * 5.0, (a, b) => false).Count == 0, "not round the enemy");
        // (The shoulders: for each start the window with the narrowest neck for its way round, not the longest one; and no two sharing a place.)
        double Neck(int a, int b) => a == 2 && b == 12 ? 20 : (b - a) * 5.0;
        Assert.True(LandBattle.BulgingWindows(Along(16), Neck, Any).First() == (2, 12), "the best ratio first");
        var windows = LandBattle.BulgingWindows(Along(16), Neck, Any);
        for (int i = 0; i < windows.Count; i++)
            for (int j = i + 1; j < windows.Count; j++)
                Assert.True(windows[i].B < windows[j].A || windows[j].B < windows[i].A, "none sharing a place");
        Assert.True(!LandBattle.Parted(3, 3) && LandBattle.Parted(3, 5) && LandBattle.Parted(5, 3), "pieces compared for sameness only");
        Assert.True(LandBattle.CorridorShortEnough(6) && !LandBattle.CorridorShortEnough(7), "6 cells at most");
    }

    // The neck's width counted: a finger five cells across is cut, its corridor more than three cells long.
    public static void ANeckOfFourToSixCellsIsCut()
    {
        var (state, land, finger) = KoreaWithAFinger(length: 6, halfWidth: 2);
        Step(state, land);
        List<string> pincer = SideOf(state, "red").Pincer;
        Console.WriteLine($"    finger of {finger.Count} cells, corridor {pincer?.Count}");
        Assert.True(pincer != null && pincer.Count >= 4 && pincer.Count <= 6 && pincer.Any(id => finger.Contains(land.Map.Cell(id).Index)), string.Join(" ", pincer ?? new List<string>()));
    }

    // (Tried anyway) An enemy port or land source inside doesn't rule a bulge out.
    public static void APortOrSourceInsideStillCounts()
    {
        var (state, land, finger) = KoreaWithAFinger();
        byte me = (byte)land.SideIndex("red");
        int inside = finger.OrderByDescending(c => land.Map.Cells[c].Centre.Lat).First();
        LandCell cell = land.Map.Cells[inside];
        string port = state.Definition.Regions.Count == 0 ? null : land.Map.Cells.SelectMany(c => c.BaseIds).First(id => state.Definition.Base(id).kind == BaseKind.NavalBase || state.Definition.Base(id).kind == BaseKind.Port);
        string[] had = cell.BaseIds;
        try
        {
            cell.BaseIds = had.Append(port).ToArray();
            land.SourceValue[inside] = 1;
            Step(state, land);
            Assert.True(SideOf(state, "red").Pincer != null, "a pincer all the same");
        }
        finally
        {
            cell.BaseIds = had;
        }
    }

    // (FA4) Ground already parted from the rest of the enemy's isn't a bulge: there is no neck left to cut.
    public static void AnEnemyPocketHasNoNeck()
    {
        var (state, land, finger) = KoreaWithAFinger(length: 8);
        double middle = finger.Average(c => land.Map.Cells[c].Centre.Lat);
        foreach (int c in finger.Where(c => Math.Abs(land.Map.Cells[c].Centre.Lat - middle) < 0.25).ToList())
            land.SetOwner(land.Map.Cells[c], "red");
        Step(state, land);
        List<string> pincer = SideOf(state, "red").Pincer;
        Console.WriteLine($"    a belt across the finger; pincer {string.Join(" ", pincer ?? new List<string>())}");
        Assert.True(pincer == null, string.Join(" ", pincer ?? new List<string>()));
    }

    // (a pushing front on any enemy ground) Ground that was never its own: a pincer all the same.
    public static void APushingFrontPincersGroundNeverItsOwn()
    {
        var (state, land, finger) = KoreaWithAFinger();
        byte blue = (byte)land.SideIndex("blue");
        foreach (int c in finger)
            land.StartOwner[c] = blue;
        Step(state, land);
        Assert.True(land.Battle.PostureOf("korea", "red") == FrontPosture.Push && SideOf(state, "red").Pincer != null, "a pincer over the enemy's own ground");
    }

    // (Holding fronts never) At the mark too: a bulge, the reserve for it, and holding.
    public static void AHoldingFrontStartsNoPincer()
    {
        // ((FA4) Some supply, not none: a division with none isn't free, and the reserve would be what refused it.)
        var (state, land, _) = KoreaWithAFinger("red", "blue", setUp: LandCombatTests.FullRok, ports: (side, port) => side == "blue" ? 0.25 : 1);
        SideOf(state, "blue").Holding = true;
        Step(state, land);
        Console.WriteLine($"    blue {land.Battle.PostureOf("korea", "blue")}, supply {land.Battle.SupplyOf("korea", "blue"):0.00}");
        Assert.True(land.Battle.PostureOf("korea", "blue") == FrontPosture.Hold && land.Battle.SupplyOf("korea", "blue") > 0 && SideOf(state, "blue").Pincer == null, $"{land.Battle.PostureOf("korea", "blue")}");
    }

    // (at least 4 free) At the mark: 3 of the reserve free, none; 4 free, one. The other free divisions of the front don't count.
    public static void FourFreeOfTheReserveStartAPincer()
    {
        void With(int free, bool started)
        {
            var (copy, copyLand, _) = KoreaWithAFinger();
            Step(copy, copyLand);
            var reserve = copyLand.Battle.ReserveDivisionsOf("korea", "red").Select(d => d.Id).OrderBy(id => id, StringComparer.Ordinal).ToList();
            var (state, land, _) = KoreaWithAFinger();
            byte me = (byte)land.SideIndex("red");
            LandCell front = land.Map.Cells.First(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == me && land.Next[c.Index].Any(x => land.Owner[x] != me && land.Owner[x] != LandFronts.None));
            string target = land.Map.Cells[land.Next[front.Index].First(x => land.Owner[x] != me && land.Owner[x] != LandFronts.None)].Id;
            // ((The armour is chosen first for the reserve, fighting or not: so it stays the reserve whoever is made to fight. A real attack: from next to its target.)
            foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == "red"))
                d.Type = reserve.Contains(d.Id) ? "armour" : "infantry";
            foreach (DivisionState d in state.Fronts.Divisions.Where(d => reserve.Skip(free).Contains(d.Id)))
            {
                d.CellId = front.Id;
                d.Attacking = target;
            }
            Step(state, land);
            double found = land.Battle.LastFreeReserve[("korea", "red")];
            Assert.True(Math.Abs(found - free) < 1e-9, $"{found} free, wanted {free}");
            Assert.True((SideOf(state, "red").Pincer != null) == started, $"{free} free");
        }
        With(3, false);
        With(4, true);
    }

    // (the pincer before the objective; a beachhead before both) The targets' order, with an objective far off and, between marks, with a beachhead.
    public static void TheTargetsGoForThePincerThenTheBeachhead()
    {
        var (state, land, _, red) = KoreaInAPincer(cells: 99);
        byte me = (byte)land.SideIndex("red");
        LandCell Cell(string id) => land.Map.Cell(id);
        double Arms(LandCell c) => Math.Min(GeoPoint.DistanceNm(c.Centre, Cell(red.Pincer[0]).Centre), GeoPoint.DistanceNm(c.Centre, Cell(red.Pincer[red.Pincer.Count - 1]).Centre));
        red.Objective = land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] != me).OrderByDescending(Arms).ThenBy(c => c.Index).First().Id;
        red.ObjectiveCells = 1;
        red.ObjectiveSince = state.Now;
        Step(state, land);
        Assert.True(red.Pincer != null, "still at it");
        AssertNearestFirst(land, "red", Arms, "the arms' ends, the objective far off");

        Step(state, land);
        Assert.True(red.Pincer != null && state.Now.Hour % LandBattle.TransferHours != 0, "between marks, a pincer");
        LandCell line = land.Map.Cells.First(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == me && land.Contact[c.Index]);
        string port = land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] != me).SelectMany(c => c.BaseIds)
            .First(id => (state.Definition.Base(id).kind == BaseKind.NavalBase || state.Definition.Base(id).kind == BaseKind.Port) && land.PortCellOf(id) >= 0);
        state.Fronts.Beachheads.Add(new Beachhead { CellId = line.Id, SideId = "red", Name = "test", LandedAt = state.Now, Aim = port });
        GeoPoint goal = land.Map.Cells[land.PortCellOf(port)].Centre;
        Step(state, land);
        AssertNearestFirst(land, "red", c => GeoPoint.DistanceNm(c.Centre, goal), "the beachhead's port");
    }

    // A corridor taken whole is closed, whatever has become of the two cells either side of it.
    public static void ACorridorTakenWholeClosesEvenWithAnAnchorGone()
    {
        var (state, land, _, red) = KoreaInAPincer(cells: 99);
        land.SetOwner(land.Map.Cell(red.PincerInside), "red");
        foreach (string id in red.Pincer)
            land.SetOwner(land.Map.Cell(id), "red");
        Step(state, land);
        Assert.True(land.Battle.PincersClosed == 1, $"closed {land.Battle.PincersClosed}");
    }

    // (the pincer first, the objective waiting with its clock stopped) The objective stays and its clock moves on by the time the pincer took.
    public static void ThePincerComesBeforeTheObjective()
    {
        var (state, land, _, red) = KoreaInAPincer(cells: 99);
        byte me = (byte)land.SideIndex("red");
        LandCell far = land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] != me && land.Battle.ValueOf(c.Index) > 0)
            .OrderByDescending(c => GeoPoint.DistanceNm(c.Centre, land.Map.Cell(red.Pincer[0]).Centre)).ThenBy(c => c.Index).First();
        red.Objective = far.Id;
        red.ObjectiveCells = 1;
        DateTime since = state.Now.AddHours(-30);
        red.ObjectiveSince = since;
        Step(state, land);
        Assert.True(red.Objective == far.Id && red.ObjectiveSince == since.AddHours(12) && red.Pincer != null, $"objective {red.Objective}, since {red.ObjectiveSince:o}");
        LandCell point = land.Map.Cell(land.Battle.PointOf("korea", "red"));
        double toArm = Math.Min(GeoPoint.DistanceNm(point.Centre, land.Map.Cell(red.Pincer[0]).Centre), GeoPoint.DistanceNm(point.Centre, land.Map.Cell(red.Pincer[red.Pincer.Count - 1]).Centre));
        Assert.True(toArm <= LandBattle.PincerArmNm, $"the point of attack {toArm:0} nm from the arms' ends");
    }

    // A beachhead still pushing for its port overrules a pincer too.
    public static void ABeachheadComesBeforeAPincer()
    {
        var (state, land, _, red) = KoreaInAPincer(cells: 99);
        byte me = (byte)land.SideIndex("red");
        LandCell line = land.Map.Cells.First(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == me && land.Contact[c.Index]);
        string port = land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] != me).SelectMany(c => c.BaseIds)
            .First(id => (state.Definition.Base(id).kind == BaseKind.NavalBase || state.Definition.Base(id).kind == BaseKind.Port) && land.PortCellOf(id) >= 0);
        state.Fronts.Beachheads.Add(new Beachhead { CellId = line.Id, SideId = "red", Name = "test", LandedAt = state.Now, Aim = port });
        Step(state, land);
        Assert.True(red.Pincer == null, string.Join(" ", red.Pincer ?? new List<string>()));
    }

    // (2 days without a new cell, that bulge then skipped 3 days) At the mark, exactly; only a new cell starts the clock again.
    public static void APincerIsGivenUpAfterTwoDays()
    {
        void Aged(double hours, bool givenUp)
        {
            var (state, land, _, red) = KoreaInAPincer(hours);
            List<string> aim = red.Pincer;
            Step(state, land);
            Assert.True(land.Battle.PincersGivenUp == (givenUp ? 1 : 0), $"{hours} h: given up {land.Battle.PincersGivenUp}");
            Assert.True(ReferenceEquals(red.Pincer, aim) != givenUp, $"{hours} h: kept or gone");
            string middle = aim[aim.Count / 2];
            Assert.True(givenUp ? red.SkippedPincers.TryGetValue(middle, out DateTime until) && until == state.Now.AddHours(72) && red.Pincer == null : red.SkippedPincers.Count == 0, $"{hours} h: skipped");
        }
        Aged(36, false);
        Aged(47, false);
        Aged(48, true);

        // A new cell of the corridor: the clock again, the best so far the fewest left.
        var (s, l, _, r) = KoreaInAPincer(47, cells: 99);
        Step(s, l);
        Assert.True(r.Pincer != null && r.PincerSince == s.Now && r.PincerCells == r.Pincer.Count, $"{r.PincerSince:o}, {r.PincerCells}");
    }

    // A bulge given up is skipped till its time, the same bulge however its ends have shifted; past its time it's tried again.
    public static void ABulgeGivenUpIsSkippedForThreeDays()
    {
        var (first, firstLand, _) = KoreaWithAFinger();
        Step(first, firstLand);
        List<string> corridor = SideOf(first, "red").Pincer;
        string middle = corridor[corridor.Count / 2];

        var (state, land, _) = KoreaWithAFinger();
        SideOf(state, "red").SkippedPincers[middle] = state.Now.AddHours(13);
        Step(state, land);
        Assert.True(SideOf(state, "red").Pincer == null && SideOf(state, "red").SkippedPincers.ContainsKey(middle), "skipped");

        (state, land, _) = KoreaWithAFinger();
        SideOf(state, "red").SkippedPincers[middle] = state.Now.AddHours(1);
        Step(state, land);
        Assert.True(SideOf(state, "red").Pincer != null && !SideOf(state, "red").SkippedPincers.ContainsKey(middle), "past its time");

        // ((FA4) Skipped by where it is: a cell away, the same bulge; far off, another.)
        (state, land, _) = KoreaWithAFinger();
        LandCell at = land.Map.Cell(middle);
        SideOf(state, "red").SkippedPincers[at.Neighbours[0].Id] = state.Now.AddHours(13);
        Step(state, land);
        Assert.True(SideOf(state, "red").Pincer == null, "a cell away: the same bulge");

        (state, land, _) = KoreaWithAFinger();
        LandCell far = land.Map.Cells.Where(c => GeoPoint.DistanceNm(c.Centre, at.Centre) > 51).OrderBy(c => GeoPoint.DistanceNm(c.Centre, at.Centre)).ThenBy(c => c.Index).First();
        SideOf(state, "red").SkippedPincers[far.Id] = state.Now.AddHours(13);
        Step(state, land);
        Assert.True(SideOf(state, "red").Pincer != null, "far off: another");
    }

    // The corridor taken whole: closed, and the divisions on the far side of it are in a pocket.
    public static void ACorridorTakenClosesThePincer()
    {
        var (state, land, finger, red) = KoreaInAPincer(cells: 99);
        LandCell inner = land.Map.Cell(red.PincerInside), outer = land.Map.Cell(red.PincerOutside);
        foreach (string id in red.Pincer)
            land.SetOwner(land.Map.Cell(id), "red");
        Step(state, land);
        byte blue = (byte)land.SideIndex("blue");
        Console.WriteLine($"    closed {land.Battle.PincersClosed}, cut off {land.CutOff(inner.Index, blue)}");
        Assert.True(land.Battle.PincersClosed == 1 && red.PincerSince != default && land.Comp[inner.Index] != land.Comp[outer.Index], $"closed {land.Battle.PincersClosed}");
        Assert.True(land.CutOff(inner.Index, blue), "a pocket");
    }

    // The enemy's ground parted some other way than along the corridor: closed all the same. A cell either side of it fallen: looked at afresh, not closed.
    public static void APincerClosesWhenTheBulgeIsParted()
    {
        var (state, land, finger, red) = KoreaInAPincer(cells: 99);
        int inner = land.Map.Cell(red.PincerInside).Index, outer = land.Map.Cell(red.PincerOutside).Index, kept = land.Map.Cell(red.Pincer[0]).Index;
        foreach (int c in finger.Where(c => c != inner && c != outer && c != kept))
            land.SetOwner(land.Map.Cells[c], "red");
        Step(state, land);
        Assert.True(land.Battle.PincersClosed == 1 && land.Owner[kept] != land.SideIndex("red"), $"closed {land.Battle.PincersClosed}, the corridor not whole");

        (state, land, finger, red) = KoreaInAPincer(cells: 99);
        string inside = red.PincerInside;
        land.SetOwner(land.Map.Cell(inside), "red");
        Step(state, land);
        Assert.True(land.Battle.PincersClosed == 0 && land.Battle.PincersGivenUp == 0, $"closed {land.Battle.PincersClosed}, given up {land.Battle.PincersGivenUp}");
    }

    // A pincer is the front's standing order: saved, and the same war after a load.
    public static void APincerIsSaved()
    {
        CampaignDefinition definition = LandFrontTests.Definition("pacific_1985_red_tide");
        var (state, land, _) = KoreaWithAFinger();
        Step(state, land);
        FrontSideState red = SideOf(state, "red");
        Assert.True(red.Pincer != null && red.PincerArms.Count > 0, "a pincer to save, its arms dealt");
        red.SkippedPincers["0,0"] = state.Now.AddHours(40);
        var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "pincer" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, header), definition, out _, out string refused);
        Assert.True(loaded != null, $"read back ({refused})");
        FrontSideState back = SideOf(loaded, "red");
        Assert.True(back.Pincer.SequenceEqual(red.Pincer) && back.PincerCells == red.PincerCells && back.PincerSince == red.PincerSince && back.PincerInside == red.PincerInside
                    && back.PincerOutside == red.PincerOutside && back.SkippedPincers["0,0"] == red.SkippedPincers["0,0"]
                    && back.PincerArms.Count == red.PincerArms.Count && red.PincerArms.All(arm => back.PincerArms[arm.Key] == arm.Value), "read back whole");
        LandFronts again = LandFrontTests.LandOf(loaded);
        again.Update();
        for (int hour = 0; hour < 24; hour++)
        {
            Step(state, land);
            Step(loaded, again);
            Assert.True(LandCombatTests.Digest(state) == LandCombatTests.Digest(loaded), $"the same war {hour + 1} h after");
        }
    }

    // The level is the front's standing order: saved and read back.
    public static void TheLevelIsSaved()
    {
        CampaignDefinition definition = LandFrontTests.Definition("pacific_1985_red_tide");
        var (state, land) = Korea();
        LandCombatTests.Run(state, land, 1);
        state.Fronts.Front("korea").SideOf("blue").Aggression = FrontAggression.Rush;
        state.Fronts.Front("korea").SideOf("red").Aggression = FrontAggression.Careful;
        var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "levels" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, header), definition, out _, out string refused);
        Assert.True(loaded?.Fronts.Front("korea").SideOf("blue").Aggression == FrontAggression.Rush
                    && loaded.Fronts.Front("korea").SideOf("red").Aggression == FrontAggression.Careful, $"read back ({refused})");
    }
}
