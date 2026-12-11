using System;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P7, package C, warnings and intelligence, rules 1 and 6) The tells that go: nothing
// tells him an enemy force the game master sent was sent after his group. No Admiralty "Intercept the force sent against <his group>" nor
// "Cover <convoy>" from a chase of a side the game master runs, no "Hunt the submarine" for a boat it sent against him (Rhythm.SentAgainstHim);
// the old AI (the tutorial's hold, before the takeover) keeps both; the Admiralty still offers on what his own sensors hold. (The cable tap's
// line: CableTapTests; the ambush's report: AmbushTests.)
internal static class TellsThatGoTests
{
    private const string Red = "red", Blue = "blue";

    // How red runs: the game master, taken over; before its takeover; a side the game master never runs (campaign.json's "gameMaster": false,
    // the tutorial's hold) though marked taken over.
    internal enum Runner { GameMaster, BeforeTakeover, NoGameMaster }

    private static (CampaignSim Sim, TaskForce EastSea) World(Runner runner, Action<CampaignDefinition> edit = null)
    {
        var (sim, eastSea) = AdmiraltyTests.Threatened(edit: c =>
        {
            if (runner == Runner.NoGameMaster)
                c.ai.gameMaster = false;
            edit?.Invoke(c);
        });
        SideAiState red = sim.AI.Memory(Red);
        red.TakenOver = runner != Runner.BeforeTakeover;
        if (red.TakenOver)
            red.TakeoverAt = sim.State.Now;
        Assert.True(Rhythm.RunsFor(sim.State, Red) == (runner == Runner.GameMaster), $"(red run by the game master: {runner})");
        return (sim, eastSea);
    }

    private static TaskForce Desron(CampaignSim sim)
    {
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Route.Clear();
        return desron;
    }

    // Red's chase of one of ours, of each kind the game master sends (with a contact on it, else the chase ends at once).
    internal enum Chase { Plain, Shadow, AmbushWait, TimedArm, Cripple, Convoy }

    private static InterceptTask SendAt(CampaignSim sim, TaskForce enemy, TaskForce target, Chase kind)
    {
        sim.State.IntelOf(Red).Contacts[target.Id] = new Contact { MoverId = target.Id, Kind = ContactKind.Surface, Position = target.Position, LastSeen = sim.State.Now, Count = target.Ships.Count, Identified = true };
        var task = new InterceptTask { Id = sim.State.NextId(), MoverId = enemy.Id, TargetId = target.Id, Why = "test", Since = sim.State.Now };
        switch (kind)
        {
            case Chase.Shadow:
                task.Shadow = true;
                task.ShadowUntil = sim.State.Now.AddHours(12);
                task.HoldBearing = 90;
                task.HoldAt = GeoPoint.Offset(target.Position, 90, 60);
                break;
            case Chase.AmbushWait:
                task.WaitAt = GeoPoint.Offset(target.Position, 0, 150);
                task.WaitUntil = sim.State.Now.AddHours(10);
                break;
            case Chase.TimedArm:
                task.AttackId = 1;
                task.HoldBearing = 45;
                task.HoldAt = GeoPoint.Offset(target.Position, 45, 40);
                break;
            case Chase.Cripple:
                task.StopNearHisBaseNm = 150;
                break;
        }
        sim.AI.Memory(Red).Tasks.Add(task);
        return task;
    }

    // The Admiralty's offer on red's chase of `kind` at DESRON 15 (Convoy: at one of our convoys) under `runner`; null: none.
    private static AdmiraltyOrder OfferOnChase(Runner runner, Chase kind)
    {
        var (sim, eastSea) = World(runner, kind == Chase.Convoy ? c => c.Base("yokosuka").depot = true : (Action<CampaignDefinition>)null);
        TaskForce target;
        if (kind == Chase.Convoy)
        {
            target = sim.Supply.Sail(Blue, sim.State.Definition.Base("yokosuka"), sim.State.Definition.Base("guam"), new BaseStock { ShipFuelT = 5000 });
            target.Position = new GeoPoint(25, 142);
            sim.Orders.SetCourse(target, sim.State.Position(sim.State.Definition.Base("guam")), append: false);
            eastSea.Position = GeoPoint.Offset(target.Position, 0, 120);
        }
        else
        {
            target = Desron(sim);
            target.Position = GeoPoint.Offset(eastSea.Position, 90, 600);
        }
        sim.State.IntelOf(Blue).Contacts.Clear();
        SendAt(sim, eastSea, target, kind);
        sim.Advance(sim.State.Now.AddMinutes(1));
        return sim.Admiralty.Standing.FirstOrDefault(o => o.Kind == OrderKind.Intercept || o.Kind == OrderKind.CoverConvoy);
    }

    // (C2) A chase of the game master's at his group, of every kind it sends (a plain chase, a shadow, an ambush's wait, a timed
    // attack's arm, a cripple's chase), and at his convoy: no "Intercept the force sent against" and no "Cover <convoy>" offer.
    public static void TheAdmiraltyNeverOffersToInterceptAGameMastersChase()
    {
        foreach (Chase kind in Enum.GetValues(typeof(Chase)).Cast<Chase>())
        {
            AdmiraltyOrder order = OfferOnChase(Runner.GameMaster, kind);
            Assert.True(order == null, $"{kind}: no offer ({order?.Title})");
        }
    }

    // (C2: "the allied AI and the openings keep theirs") The same chases with red before its takeover, and with the game master off (the tutorial's
    // hold): the offers as before, "Intercept the force sent against DESRON 15" and "Cover Convoy 1 to Apra Harbor".
    public static void TheOldAisChasesKeepTheirOffers()
    {
        foreach (Runner runner in new[] { Runner.BeforeTakeover, Runner.NoGameMaster })
            foreach (Chase kind in Enum.GetValues(typeof(Chase)).Cast<Chase>())
            {
                AdmiraltyOrder order = OfferOnChase(runner, kind);
                bool convoy = kind == Chase.Convoy;
                Assert.True(order != null && order.Kind == (convoy ? OrderKind.CoverConvoy : OrderKind.Intercept)
                            && (convoy ? order.Title == "Cover Convoy 1 to Apra Harbor" : order.Title == "Intercept the force sent against DESRON 15"),
                            $"{runner}, {kind}: the offer as before ({order?.Title})");
            }
    }

    // (C2: 'The "seen:" move from his own contacts stays') A game master's chase at DESRON 15 that his own sensors hold within ThreatNm of
    // Sasebo: "Intercept the enemy force near ..." from our sensors, never "sent against".
    public static void TheAdmiraltyStillOffersOnWhatHisSensorsHold()
    {
        var (sim, eastSea) = World(Runner.GameMaster);
        TaskForce desron = Desron(sim);
        desron.Position = GeoPoint.Offset(eastSea.Position, 90, 600);
        SendAt(sim, eastSea, desron, Chase.Plain);
        sim.State.IntelOf(Blue).Contacts.Clear();
        sim.State.IntelOf(Blue).Contacts[eastSea.Id] = new Contact { MoverId = eastSea.Id, Kind = ContactKind.Surface, Position = eastSea.Position, LastSeen = sim.State.Now, Count = eastSea.Ships.Count, Identified = true };
        sim.Advance(sim.State.Now.AddMinutes(1));
        AdmiraltyOrder order = sim.Admiralty.Standing.SingleOrDefault(o => o.Kind == OrderKind.Intercept);
        Assert.True(order != null && order.TargetId == eastSea.Id && order.Title.StartsWith("Intercept the enemy force near ") && order.IntelSource == "our sensors",
                    $"the offer on his own contact ({order?.Title}, {order?.IntelSource})");
    }

    // A record of the game master's that sends one of its submarines against him.
    // (The surprise submarine by its record: its boat exists only while its contact lasts, HiddenSubs.Net taking it and RhythmState.HiddenSubGroup
    // at the next step, so the record's group is the one read here.)
    internal enum Sent { None, Ambush, TimedArm, HiddenSub, LaneOffensive, Chase }

    // The Admiralty's "Hunt the submarine" offer on red's lone boat 200 nm off Sasebo, sent against him by `sent`, under `runner`; null: none.
    private static AdmiraltyOrder HuntOffer(Runner runner, Sent sent)
    {
        var (sim, boat) = World(runner);
        boat.Ships.Clear();
        boat.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = "wp_ss_kilo", Name = "B-800", Fuel = 1 });
        Assert.True(sim.Catalog.IsSubmarine(boat.Ships[0].UnitIni), "(a submarine)");
        sim.State.IntelOf(Blue).Contacts.Clear();
        SideAiState red = sim.AI.Memory(Red);
        switch (sent)
        {
            case Sent.Ambush:
                red.Rhythm.Ambushes.Add(new Ambush { Id = 1, GroupId = boat.Id, Sub = true, SetAt = sim.State.Now, Until = sim.State.Now.AddHours(10), Waiting = sim.State.Now });
                break;
            case Sent.TimedArm:
                red.Rhythm.Attacks.Add(new TimedAttack { Id = 1, SubArm = boat.Id, FormedAt = sim.State.Now });
                break;
            case Sent.HiddenSub:
                red.Rhythm.HiddenSubs.Add(new HiddenSub { GroupId = boat.Id, Day = sim.State.Now.Date });
                break;
            case Sent.LaneOffensive:
                var offensive = new EnemyLanding { Key = "d1", Kind = EnemyLanding.Offensive, EndAt = sim.State.Now.AddDays(2) };
                offensive.GroupIds.Add(boat.Id);
                red.Distractions.Add(offensive);
                break;
            case Sent.Chase:
                TaskForce desron = Desron(sim);
                desron.Position = GeoPoint.Offset(boat.Position, 90, 600);
                SendAt(sim, boat, desron, Chase.Plain);
                break;
        }
        sim.Advance(sim.State.Now.AddMinutes(1));
        return sim.Admiralty.Standing.FirstOrDefault(o => o.Kind == OrderKind.HuntSubmarine);
    }

    // (C2, the plan's call 10 by his "Neither") A submarine of the game master's sent against him (an ambush's boat, a timed attack's arm, the
    // surprise submarine (by its record), a lane offensive's boat, a chase): no "Hunt the submarine". Its boat on an errand of
    // its own (nothing sent): the hunt as before.
    public static void NoHuntOfferForASubmarineSentAgainstHim()
    {
        AdmiraltyOrder plain = HuntOffer(Runner.GameMaster, Sent.None);
        Assert.True(plain != null && plain.Title.StartsWith("Hunt the submarine"), $"a boat sent against nobody: hunted as before ({plain?.Title})");
        foreach (Sent sent in Enum.GetValues(typeof(Sent)).Cast<Sent>().Where(s => s != Sent.None))
        {
            AdmiraltyOrder order = HuntOffer(Runner.GameMaster, sent);
            Assert.True(order == null, $"{sent}: no hunt offer ({order?.Title})");
        }
    }

    // (C2) The old AI's boat with the same records (before the takeover; the game master off): the hunt as before.
    public static void TheOldAisSubmarinesAreStillHunted()
    {
        foreach (Runner runner in new[] { Runner.BeforeTakeover, Runner.NoGameMaster })
            foreach (Sent sent in new[] { Sent.Ambush, Sent.TimedArm, Sent.HiddenSub, Sent.LaneOffensive })
            {
                AdmiraltyOrder order = HuntOffer(runner, sent);
                Assert.True(order != null && order.Title.StartsWith("Hunt the submarine"), $"{runner}, {sent}: hunted as before ({order?.Title})");
            }
    }
}
