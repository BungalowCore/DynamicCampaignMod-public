using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1 package 5, items 19 and 21: the enemy's fleet adapts to the player's size, by difficulty 1.2 / 1.5 / 1.8; the game master
// takes over at once) The game master's warships afloat
// held to the difficulty's cap times the player's side's (AI/RhythmCap): over it, it trims; an arrival over it is refused; a group he holds a
// contact on is never trimmed; the cap rises with his side. And the takeover at day 0 with an opening landing under way, the landing still
// landing, its groups never trimmed meanwhile.
internal static class GameMasterCapTests
{
    private const string Red = "red", Blue = "blue";

    // East Asia (RhythmTests' world: red taken over, blue's fleet in port, the intel cleared) with the cap ON, blue cut down to `keep` of its
    // warship groups so that red stands well over the cap.
    private static CampaignSim OverTheCap(int keep = 3)
    {
        CampaignSim sim = RhythmTests.EastAsia();
        sim.State.NoShipCap = false;
        List<TaskForce> blue = sim.State.TaskForces.Where(t => t.SideId == Blue && t.Convoy == null && Rhythm.WarshipsOf(sim.State, t) > 0).ToList();
        foreach (TaskForce t in blue.Skip(keep))
            sim.State.TaskForces.Remove(t);
        Assert.True(Rhythm.Afloat(sim.State, Red) > Rhythm.CapOf(sim.State) + 10, $"(red {Rhythm.Afloat(sim.State, Red)} over the cap {Rhythm.CapOf(sim.State)})");
        return sim;
    }

    private static void Round(CampaignSim sim) => sim.AI.Rhythm.Run(Red, sim.AI.Memory(Red));

    private static void Later(CampaignSim sim, double hours)
    {
        sim.State.Now = sim.State.Now.AddHours(hours);
        Round(sim);
    }

    // The difficulty's factor: Easy 1.2, Normal 1.5, Hard 1.8; the cap that times his side's warships afloat, rounded down.
    public static void TheCapIsTheDifficultysFactorTimesHisSide()
    {
        Assert.True(Rhythm.Of(Difficulty.Easy).Cap == 1.2 && Rhythm.Of(Difficulty.Normal).Cap == 1.5 && Rhythm.Of(Difficulty.Hard).Cap == 1.8, "1.2 / 1.5 / 1.8");
        foreach (Difficulty d in new[] { Difficulty.Easy, Difficulty.Normal, Difficulty.Hard })
        {
            CampaignSim sim = RhythmTests.EastAsia(d);
            int his = Rhythm.HisAfloat(sim.State);
            Assert.True(his > 0 && Rhythm.CapOf(sim.State) == (int)Math.Floor(Rhythm.Of(d).Cap * his + 1e-9), $"{d}: {Rhythm.CapOf(sim.State)} of {his}");
            // (A landing ship or a replenishment ship is no warship.)
            Assert.True(sim.State.TaskForces.Where(t => t.SideId == Blue).Sum(t => Rhythm.WarshipsOf(sim.State, t)) == his, "his warships, convoys left out");
        }
    }

    // Over the cap, the game master trims: at most MostTrimsPerPlan groups a plan, the cast's own first (the newest of them first), each through
    // the quiet removal; plan after plan until it is under or nothing more may leave. The cap off: nothing trimmed.
    public static void OverTheCapTheGameMasterTrims()
    {
        CampaignSim off = OverTheCap();
        off.State.NoShipCap = true;
        int before = Rhythm.Afloat(off.State, Red);
        Round(off);
        Assert.True(off.AI.Rhythm.Trimmed == 0 && Rhythm.Afloat(off.State, Red) == before, "the cap off: nothing trimmed");

        CampaignSim sim = OverTheCap();
        SideAiState ai = sim.AI.Memory(Red);
        // (Two idle groups made the cast's own, the later one newer.)
        List<TaskForce> idle = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && !t.AtSea && ai.TaskOf(t.Id) == null && Rhythm.WarshipsOf(sim.State, t) > 0
                                                              && sim.AI.Cast.RemoveRefusal(t) == null && !Rhythm.OnlyHomeStock(sim.State, sim.Invasions, t))
            .OrderBy(t => t.Id).Take(2).ToList();
        Assert.True(idle.Count == 2, "(two idle groups that may leave)");
        foreach (TaskForce t in idle)
            foreach (Hull h in t.Ships)
                h.CastAdded = true;
        var left = new List<TaskForce>();
        sim.AI.Cast.Leaving = g => left.Add(g);
        before = Rhythm.Afloat(sim.State, Red);
        Round(sim);
        Assert.True(left.Count >= 1 && left.Count <= Rhythm.MostTrimsPerPlan && sim.AI.Rhythm.Trimmed == left.Count, $"{left.Count} trimmed in one plan");
        Assert.True(left.Count >= 2 && left[0] == idle[1] && left[1] == idle[0], $"the cast's own first, the newest first: {string.Join(", ", left.Select(g => g.Name))}");
        Assert.True(Rhythm.Afloat(sim.State, Red) == before - left.Sum(g => Rhythm.WarshipsOf(sim.State, g)), "its warships afloat fall by theirs");
        int afterOne = left.Count;
        for (int i = 0; i < 20 && Rhythm.Afloat(sim.State, Red) > Rhythm.CapOf(sim.State); i++)
            Later(sim, 0.5);
        Assert.True(left.Count > afterOne, $"plan after plan: {left.Count} trimmed, red {Rhythm.Afloat(sim.State, Red)} against the cap {Rhythm.CapOf(sim.State)}");
        // (Over the cap the home port floor keeps only one small group at a main naval base.)
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red && !Rhythm.MainBase(sim.State, b)))
            Assert.True(!sim.State.TaskForces.Any(t => t.SideId == Red && !t.AtSea && t.PortId == b.id && Rhythm.OnlyHomeStock(sim.State, sim.Invasions, t)) || Rhythm.Afloat(sim.State, Red) <= Rhythm.CapOf(sim.State),
                        $"{b.id}: no floor over the cap");
    }

    // An arrival that would pass the cap is refused (Cast.Decide: everyday, home, peak, distraction, crossing, reinforcement); the cap off, it is
    // decided as before.
    public static void AnArrivalOverTheCapIsRefused()
    {
        CampaignSim sim = OverTheCap();
        int refused = sim.AI.Cast.CapRefused;
        foreach (ArrivalPurpose purpose in new[] { ArrivalPurpose.Everyday, ArrivalPurpose.Home, ArrivalPurpose.Peak, ArrivalPurpose.Distraction, ArrivalPurpose.Reinforce })
            Assert.True(sim.AI.Cast.Decide(Red, null, purpose, inPort: true) == null, $"{purpose}: refused over the cap");
        Assert.True(sim.AI.Cast.CapRefused > refused && Rhythm.Room(sim.State, Red) < 0, $"counted ({sim.AI.Cast.CapRefused - refused}), room {Rhythm.Room(sim.State, Red)}");
        sim.State.NoShipCap = true;
        Assert.True(Rhythm.Room(sim.State, Red) == null && sim.AI.Cast.Decide(Red, null, ArrivalPurpose.Everyday, inPort: true) != null, "the cap off: decided");
    }

    // A group he holds a contact on is never trimmed, however far over the cap (Cast.RemoveRefusal kept whole).
    public static void AGroupInContactIsNeverTrimmed()
    {
        CampaignSim sim = OverTheCap();
        SideIntel intel = sim.State.IntelOf(Blue);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == Red))
            intel.Contacts[t.Id] = new Contact { MoverId = t.Id, Kind = ContactKind.Surface, Position = t.Position, LastSeen = sim.State.Now, SideId = Red };
        var left = new List<TaskForce>();
        sim.AI.Cast.Leaving = g => left.Add(g);
        int before = sim.State.TaskForces.Count(t => t.SideId == Red);
        for (int i = 0; i < 4; i++)
            Later(sim, 0.5);
        Assert.True(left.Count == 0 && sim.State.TaskForces.Count(t => t.SideId == Red) == before, $"nothing in contact trimmed: {string.Join(", ", left.Select(g => g.Name))}");
        Assert.True(Rhythm.Afloat(sim.State, Red) > Rhythm.CapOf(sim.State), "(still over the cap)");
    }

    // ((1.0.1 package 6: subs held to their own share, at most a quarter of its warships) Red under its cap (blue
    // grown) but with its submarines over a quarter of its warships: pairs of Victors the cast brought, in port at Vladivostok (East Asia's
    // own red boats are all on the campaign's standing patrols, which the trim never takes).)
    private static CampaignSim OverTheSubmarineShare()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        CampaignState state = sim.State;
        state.NoShipCap = false;
        IUnitCatalog catalog = sim.Catalog;
        GeoPoint port = state.Position(state.Base("vladivostok"));
        for (int n = 0; Rhythm.SubmarinesOver(state, catalog, Red) < 4; n++)
        {
            var boats = new TaskForce { Id = state.NextId(), Name = $"Cast boats {n}", SideId = Red, PortId = "vladivostok", Position = port };
            for (int i = 0; i < 2; i++)
                boats.Ships.Add(new Hull { Id = state.NextShipId(), UnitIni = "wp_ssn_victor3", Name = $"Victor {n}.{i}", Fuel = 1, CastAdded = true });
            state.TaskForces.Add(boats);
        }
        TaskForce template = state.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && Rhythm.WarshipsOf(state, t) > 0);
        for (int n = 0; Rhythm.Room(state, Red) < 30; n++)
        {
            var group = new TaskForce { Id = state.NextId(), Name = $"Built {n}", SideId = Blue, PortId = template.PortId, Position = template.Position };
            foreach (Hull h in template.Ships.Where(h => Rhythm.WarshipClass(state, h.UnitIni)))
                group.Ships.Add(new Hull { Id = state.NextShipId(), UnitIni = h.UnitIni, Name = $"{h.Name} {n}", Fuel = 1 });
            state.TaskForces.Add(group);
        }
        Assert.True(Rhythm.SubmarinesOver(state, catalog, Red) >= 4 && !Rhythm.OverCap(state, sim.Invasions, Red),
                    $"(red's submarines {Rhythm.SubmarinesOver(state, catalog, Red)} over their share, under its cap: room {Rhythm.Room(state, Red)})");
        return sim;
    }

    // Every submarine hull counts, wherever it sails: a Victor in a surface group is one; the share is a quarter of its warships afloat.
    public static void TheSubmarineShareCountsEverySubmarineHull()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        CampaignState state = sim.State;
        state.NoShipCap = false;
        var (w, s) = Rhythm.Fleet(state, sim.Catalog, Red, pending: false);
        Assert.True(w == Rhythm.Afloat(state, Red) && s == state.TaskForces.Where(t => t.SideId == Red && t.Convoy == null).Sum(t => t.Ships.Count(h => sim.Catalog.IsSubmarine(h.UnitIni))),
                    $"its warships ({w}) the cap's count, its submarines ({s}) every hull");
        TaskForce surface = state.TaskForces.First(t => t.SideId == Red && t.Convoy == null && Rhythm.WarshipsOf(state, t) > 0 && Rhythm.SubmarinesOf(state, sim.Catalog, t) == 0);
        surface.Ships.Add(new Hull { Id = state.NextShipId(), UnitIni = "wp_ssn_victor3", Name = "Victor in a surface group", Fuel = 1 });
        var (w2, s2) = Rhythm.Fleet(state, sim.Catalog, Red, pending: false);
        Assert.True(w2 == w + 1 && s2 == s + 1, "a Victor in a surface group: one submarine more");
        Assert.True(Rhythm.SubmarinesFit(8, 2) && !Rhythm.SubmarinesFit(8, 3) && !Rhythm.SubmarinesFit(3, 1), "a quarter, rounded down");
    }

    // Over the share: a submarine template's arrival is not decided; a surface template drawn with a submarine slot (KUG's Victor) comes with
    // that slot empty. The cap off: decided as before.
    public static void ASubmarineArrivalOverTheShareIsRefused()
    {
        CampaignSim sim = OverTheSubmarineShare();
        Cast cast = sim.AI.Cast;
        int refused = cast.SubmarineShareRefused;
        Assert.True(cast.Decide(Red, null, ArrivalPurpose.Everyday, kind: "submarine", inPort: true) == null && cast.SubmarineShareRefused > refused, "a submarine template: refused");
        for (int i = 0; i < 40 && cast.SubmarineSlotsEmptied == 0; i++)
        {
            sim.State.Now = sim.State.Now.AddMinutes(30);
            Arrival kug = cast.Decide(Red, null, ArrivalPurpose.Everyday, allow: t => t.id == "sov_kiev" || t.id == "sov_kirov", inPort: true);
            Assert.True(kug != null && kug.Classes.All(u => !sim.Catalog.IsSubmarine(u)), $"a KUG over the share: no submarine in it ({string.Join(", ", kug?.Classes ?? new List<string>())})");
        }
        Assert.True(cast.SubmarineSlotsEmptied > 0, "(a KUG drawn with its Victor slot, emptied)");
        sim.State.NoShipCap = true;
        Assert.True(cast.Decide(Red, null, ArrivalPurpose.Everyday, kind: "submarine", inPort: true) != null, "the cap off: decided");
    }

    // Over the share the trim takes submarine groups first, never a group with no submarine for it, never one he holds a contact on.
    public static void OverTheSubmarineShareTheTrimTakesSubmarinesFirst()
    {
        CampaignSim sim = OverTheSubmarineShare();
        CampaignState state = sim.State;
        SideIntel intel = state.IntelOf(Blue);
        List<TaskForce> boats = state.TaskForces.Where(t => t.SideId == Red && Rhythm.SubmarinesOf(state, sim.Catalog, t) > 0).ToList();
        TaskForce held = boats.FirstOrDefault(t => sim.AI.Cast.RemoveRefusal(t) == null && state.Definition.patrols.All(p => p.force != t.Name));
        Assert.True(held != null, "(a submarine group that may leave): " + string.Join("; ", boats.Select(t => $"{t.Name} {sim.AI.Cast.RemoveRefusal(t)}")));
        intel.Contacts[held.Id] = new Contact { MoverId = held.Id, Kind = ContactKind.Submarine, Position = held.Position, LastSeen = state.Now, SideId = Red };
        var left = new List<TaskForce>();
        sim.AI.Cast.Leaving = g => left.Add(g);
        int over = Rhythm.SubmarinesOver(state, sim.Catalog, Red);
        for (int i = 0; i < 10 && Rhythm.SubmarinesOver(state, sim.Catalog, Red) > 0; i++)
            Later(sim, 0.5);
        Assert.True(left.Count > 0 && left.All(g => g.Ships.Any(h => sim.Catalog.IsSubmarine(h.UnitIni))) && sim.AI.Rhythm.SubmarinesTrimmed > 0,
                    $"submarine groups trimmed: {string.Join(", ", left.Select(g => g.Name))}");
        Assert.True(!left.Contains(held), "never the one he holds a contact on");
        Assert.True(Rhythm.SubmarinesOver(state, sim.Catalog, Red) < over, $"under or nearer the share: {Rhythm.SubmarinesOver(state, sim.Catalog, Red)} of {over} over");
    }

    // Over the share alone (the cap itself held): its all-submarine groups refused (he holds contacts on them), an
    // idle mixed group (a KUG with its Victor, the cast's own) is still never trimmed for the share, nor any surface group.
    public static void TheShareAloneNeverTrimsASurfaceShip()
    {
        CampaignSim sim = OverTheSubmarineShare();
        CampaignState state = sim.State;
        SideIntel intel = state.IntelOf(Blue);
        foreach (TaskForce boats in state.TaskForces.Where(t => t.SideId == Red && Rhythm.SubmarinesOf(state, sim.Catalog, t) > 0 && Rhythm.SubmarinesOf(state, sim.Catalog, t) == Rhythm.WarshipsOf(state, t)))
            intel.Contacts[boats.Id] = new Contact { MoverId = boats.Id, Kind = ContactKind.Submarine, Position = boats.Position, LastSeen = state.Now, SideId = Red };
        var kug = new TaskForce { Id = state.NextId(), Name = "Idle KUG", SideId = Red, PortId = "vladivostok", Position = state.Position(state.Base("vladivostok")) };
        foreach (string unit in new[] { "wp_takr_kiev", "wp_bpk_kara", "wp_bpk_udaloy", "wp_bpk_udaloy", "wp_skr_krivak2", "wp_skr_krivak2", "wp_ssn_victor3" })
            kug.Ships.Add(new Hull { Id = state.NextShipId(), UnitIni = unit, Name = $"{unit} kug", Fuel = 1, CastAdded = true });
        state.TaskForces.Add(kug);
        Assert.True(sim.AI.Cast.RemoveRefusal(kug) == null && Rhythm.SubmarinesOver(state, sim.Catalog, Red) > 0 && !Rhythm.OverCap(state, sim.Invasions, Red),
                    $"(an idle mixed group that may leave, the share over, the cap held: {sim.AI.Cast.RemoveRefusal(kug)})");
        var left = new List<TaskForce>();
        sim.AI.Cast.Leaving = g => left.Add(g);
        for (int i = 0; i < 6; i++)
            Later(sim, 0.5);
        Assert.True(left.All(g => g.Ships.All(h => sim.Catalog.IsSubmarine(h.UnitIni))) && !left.Contains(kug) && state.TaskForces.Contains(kug),
                    $"no surface ship trimmed for the share: {string.Join(", ", left.Select(g => g.Name))}");
    }

    // The cap rises when his side grows: new warships of his give the game master room (1.5 each on Normal), an arrival refused before is
    // decided after.
    public static void TheCapRisesWhenHisSideGrows()
    {
        CampaignSim sim = OverTheCap();
        int cap = Rhythm.CapOf(sim.State), room = Rhythm.Room(sim.State, Red).Value;
        Assert.True(sim.AI.Cast.Decide(Red, null, ArrivalPurpose.Everyday, inPort: true) == null, "(refused before)");
        TaskForce template = sim.State.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && Rhythm.WarshipsOf(sim.State, t) > 0);
        int added = 0;
        while (Rhythm.Room(sim.State, Red) < 12)
        {
            var group = new TaskForce { Id = sim.State.NextId(), Name = $"Built {added}", SideId = Blue, PortId = template.PortId, Position = template.Position };
            foreach (Hull h in template.Ships.Where(h => Rhythm.WarshipClass(sim.State, h.UnitIni)))
                group.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = h.UnitIni, Name = $"{h.Name} {added}", Fuel = 1 });
            sim.State.TaskForces.Add(group);
            added += group.Ships.Count;
        }
        Assert.True(Rhythm.CapOf(sim.State) == (int)Math.Floor(1.5 * Rhythm.HisAfloat(sim.State) + 1e-9) && Rhythm.CapOf(sim.State) > cap && Rhythm.Room(sim.State, Red) > room,
                    $"cap {cap} -> {Rhythm.CapOf(sim.State)} with {added} more of his");
        Assert.True(sim.AI.Cast.Decide(Red, null, ArrivalPurpose.Everyday, inPort: true) != null, "decided now");
    }

    // ((Item 21) Take over at once) A new East Asia game: the game master takes over at its first plan round with its opening landing (on
    // Sasebo) under way; the landing still sails to the beach and lands as a task (here his defence beats it off in the battle there, the same
    // end as with round 4's wait), and neither it nor its cover is trimmed meanwhile, the side far over the cap and trimmed all along.
    public static void TheTakeoverIsAtDayZeroAndTheOpeningStillLands()
    {
        var now = Opening(newRules: true);
        Assert.True(now.Taken, "taken over at its first plan round with the opening under way");
        Assert.True(now.Trimmed > 0, $"(the side trimmed meanwhile: {now.Trimmed})");
        Assert.True(now.AtTheBeach, $"the landing sailed to its beach: {now.How}");
        Assert.True(now.Over, $"the landing over by itself (landed, or beaten off): {now.How}");
        var before = Opening(newRules: false);
        Assert.True(!before.Taken && before.How == now.How, $"the same end as with round 4's wait: {before.How} / {now.How}");
        Console.WriteLine($"    {now.How}; trimmed {now.Trimmed}");
    }

    private static (bool Taken, int Trimmed, bool AtTheBeach, bool Over, string How) Opening(bool newRules)
    {
        CampaignSim sim = GameMasterWorlds.Start("east_asia_1985", Blue);
        CampaignState state = sim.State;
        state.NoShipCap = !newRules;
        SideAiState ai = sim.AI.Memory(Red);
        List<InvasionTask> openings = ai.Tasks.OfType<InvasionTask>().Where(t => t.Opening).ToList();
        Assert.True(openings.Count > 0 && !ai.TakenOver, "(an opening landing, not yet taken over)");
        var guarded = new HashSet<int>(openings.Select(t => t.MoverId).Concat(ai.Tasks.OfType<CoverLandingTask>().Where(c => openings.Any(o => o.MoverId == c.LandingId)).Select(c => c.MoverId)));
        // (Far over the cap: his side cut to two warship groups.)
        foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == Blue && t.Convoy == null && Rhythm.WarshipsOf(state, t) > 0).Skip(2).ToList())
            state.TaskForces.Remove(t);
        var left = new List<int>();
        sim.AI.Cast.Leaving = g => left.Add(g.Id);
        DateTime start = state.Now, end = start.AddDays(4);
        bool taken = false, beach = false;
        Cast.TakeOverAtOnce = newRules;
        try
        {
            while (state.Now < end && openings.Any(o => !o.Landed && !o.Homeward && state.TaskForces.Any(t => t.Id == o.MoverId)))
            {
                sim.Advance(state.Now.AddMinutes(10));
                if (ai.TakenOver && ai.TakeoverAt <= start.AddHours(1) && openings.Any(o => !o.Landed && !o.Homeward))
                    taken = true;
                foreach (int id in guarded)
                    Assert.True(!left.Contains(id), $"group {id} of an opening landing never removed while it is under way");
                // (Each contact settled as the openings harness settles it: his default deployment fought out, else left to his garrison.)
                if (state.PendingEngagement is Engagement contact)
                {
                    if (contact.Landing != null && openings.Any(o => o.BaseId == contact.Landing.BaseId))
                        beach = true;
                    Deployment deployment = ContactDefaults.Preset(sim, contact);
                    if (!ContactDefaults.Empty(deployment))
                    {
                        BattlePlan plan = ContactDefaults.Plan(sim, contact, deployment);
                        ContactDefaults.Apply(sim, plan, ContactDefaults.Fight(sim, plan, ContactDefaults.Seed(contact)));
                    }
                    else if (contact.Landing != null && !state.IsPlayerSide(contact.Landing.AttackerSideId))
                        sim.Invasions.LeaveToGarrison(contact);
                }
                state.PendingEngagement = null;
                state.PendingMerge = null;
                sim.Held = false;
            }
        }
        finally
        {
            Cast.TakeOverAtOnce = true;
        }
        bool over = openings.All(o => o.Landed || o.Homeward || !state.TaskForces.Any(t => t.Id == o.MoverId));
        string how = string.Join(", ", openings.Select(o => $"{o.BaseId}: {(o.Landed ? "landed" : o.Homeward ? "homeward" : state.TaskForces.Any(t => t.Id == o.MoverId) ? "under way" : "gone")}"))
                     + $", {(state.OwnerOf(openings[0].BaseId) == Red ? "taken" : "held")}";
        return (taken, sim.AI.Rhythm.Trimmed, beach, over, how);
    }
}
