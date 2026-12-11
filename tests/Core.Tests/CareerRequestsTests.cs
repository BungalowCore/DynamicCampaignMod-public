using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework G6) Asking for ships in Career (Sim/AdmiraltyRequests): what each post can ask for, the tiers his
// points have earned, the superior's four answers, the delivery at the nearest friendly port under his post, air cover, a lent ship, an air base
// commander's first promotion.
internal static class CareerRequestsTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Pacific =>
        Definitions.TryGetValue("p", out CampaignDefinition d) ? d : Definitions["p"] = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // A Career game: DESRON 15 at sea, his post (or the air base, or its sector), plenty of points, a small US catalogue.
    private static (CampaignSim Sim, TaskForce Desron) World(CommandLevel level = CommandLevel.TaskForce)
    {
        var (sim, _) = AdmiraltyTests.Threatened(edit: c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.ranks = Pacific.ranks;
            c.catalogue.Clear();
            c.catalogue.Add(new CatalogueEntry { unit = "usn_ff_knox_84", side = "blue", nation = "US", tier = 0, cost = 100 });
            c.catalogue.Add(new CatalogueEntry { unit = "usn_ddg_kidd", side = "blue", nation = "US", tier = 1, cost = 300 });
            c.catalogue.Add(new CatalogueEntry { unit = "usn_cv_kitty_hawk", side = "blue", nation = "US", tier = 0, cost = 900 });
            c.catalogue.Add(new CatalogueEntry { unit = "usaf_f-15c", side = "blue", nation = "US", tier = 0, aircraft = true, cost = 50 });
        });
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Mode = CampaignMode.Career;
        sim.State.Command.Sync(sim.State);
        sim.State.CareerNation = "US";
        sim.State.Points["blue"] = 5000;
        sim.Admiralty.NoCounterRoll = true;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Route.Clear();
        sim.State.Command.Sync(sim.State);
        CommandTree tree = sim.State.Command;
        CommandNode node = tree.NodeOf(desron.Id);
        CommandNode post = level == CommandLevel.Sector ? tree.SectorOf(node) : level == CommandLevel.Base ? tree.Nodes.First(n => n.Level == CommandLevel.Base && !n.Lost) : node;
        sim.State.CareerProgress.Rank = level == CommandLevel.Sector ? 2 : 0;
        Assert.True(Career.SetPlayerNode(sim.State, post, tell: false) == null, "(his post)");
        Promotions.Tick(sim.State, sim.Catalog);
        sim.Shipyards.Threatened = (s, p) => false;
        return (sim, desron);
    }

    private static RequestClass Knox(CampaignSim sim) => sim.Admiralty.RequestList(false).First(c => c.Unit == "usn_ff_knox_84");

    // What each post can ask for: a task force ships, an air base aircraft, a sector both; never a carrier ((1.0.1 package 5, item 17:
    // every unit shows even if the player can't buy it yet) listed, closed, with the post that gets it, and refused if asked).
    public static void WhatEachPostCanAskFor()
    {
        var (tf, _) = World();
        Assert.True(tf.Admiralty.RequestList(false).Count > 0 && tf.Admiralty.RequestList(true).Count == 0, "a task force: ships, no planes");
        RequestClass carrier = tf.Admiralty.RequestList(false).FirstOrDefault(c => c.Unit == "usn_cv_kitty_hawk");
        Assert.True(carrier == null || !carrier.Open && carrier.Barred?.StartsWith("Asked for from ") == true && tf.Admiralty.Ask(carrier).Refused != null,
                    $"no carrier to ask for: {carrier?.Barred}");
        var (field, _) = World(CommandLevel.Base);
        Assert.True(field.Admiralty.RequestList(false).Count == 0 && field.Admiralty.RequestList(true).Count > 0, "an air base: planes, no ships");
        var (sector, _) = World(CommandLevel.Sector);
        Assert.True(sector.Admiralty.RequestList(false).Count > 0 && sector.Admiralty.RequestList(true).Count > 0, "a sector: both");
        Assert.True(sector.Admiralty.RequestRefused() == null, "(he may ask)");
        sector.State.CareerProgress.Rank = 4;
        Assert.True(Career.SetPlayerNode(sector.State, sector.State.Command.Root, tell: false) == null && sector.Admiralty.RequestRefused()?.Contains("buys") == true, "the theatre buys");
    }

    // The tiers his points have earned, even a rank he declined.
    public static void TiersGoByTheRankEarned()
    {
        var (sim, _) = World();
        RequestClass Kidd() => sim.Admiralty.RequestList(false).First(c => c.Unit == "usn_ddg_kidd");
        Assert.True(!Kidd().Open && Kidd().NeedsPoints == Awards.PromotionPoints[1], "tier 1 not earned at first");
        Promotions.TestGivePoints(sim.State, Awards.PromotionPoints[1]);
        Promotions.Tick(sim.State, sim.Catalog);
        Assert.True(Promotions.Decline(sim.State, sim.State.CareerProgress.PendingOffer) == null && sim.State.CareerProgress.Rank == 0, "(declined)");
        Assert.True(Kidd().Open, "earned, even declined");
    }

    // Approved: paid in today's points, 8 hours, at the nearest friendly port, under his post, his to order; one at a time; not cancellable.
    public static void ApprovedAShipArrivesUnderHisPost()
    {
        var (sim, desron) = World();
        int points = sim.State.PointsOf("blue");
        RequestResult answer = sim.Admiralty.Ask(Knox(sim));
        Assert.True(answer.Answer == RequestAnswer.Approved && answer.Order.Due == sim.State.Now.AddHours(8) && answer.Reply.Contains("eight hours") && !answer.Reply.Contains("tomorrow") && answer.Order.Requested && sim.State.PointsOf("blue") == points - answer.Order.Cost && !string.IsNullOrEmpty(answer.Reply), answer.Reply);
        Assert.True(!sim.Shipyards.Cancellable(answer.Order), "not cancellable");
        Assert.True(sim.Admiralty.RequestRefused()?.Contains("One request") == true, "one at a time");
        BaseDefinition nearest = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "blue" && b.kind != BaseKind.AirBase).OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), desron.Position)).First();
        Assert.True(answer.Port.id == nearest.id, $"the nearest port: {answer.Port.name}");
        answer.Order.Started = sim.State.Now.AddDays(-2);
        sim.Shipyards.Update();
        TaskForce arrived = sim.State.TaskForces.LastOrDefault(t => t.PortId == nearest.id && t.Ships.Count == 1 && t.Ships[0].UnitIni == "usn_ff_knox_84" && t != desron);
        // ((For a Captain the ship is added to his task force, so that he doesn't get two) His task force at sea: she sails to join
        // it, her sector's, not a second task force of his.)
        Assert.True(arrived != null && !Career.Commands(sim.State, arrived) && sim.State.Command.Reinforcing.Contains(arrived.Id) && sim.Admiralty.RequestRefused() == null,
                    $"arrived, joining him: {arrived?.Name} at {arrived?.PortId}, commands {arrived != null && Career.Commands(sim.State, arrived)}, refused {sim.Admiralty.RequestRefused()}; parent {(arrived == null ? -1 : sim.State.Command.NodeOf(arrived.Id)?.ParentId)}, post {sim.State.Command.PlayerNodeId}, orders {sim.State.BuildOrders.Count}");
        CommandNode node = sim.State.Command.NodeOf(arrived.Id);
        Assert.True(node.Job == $"{Admiralty.ReinforceJob}{desron.Id}" && node.Work?.Kind == MissionKind.Follow && node.Work.TargetId == desron.Id
                    && sim.State.Messages.Any(m => m.Text.Contains($"to join {desron.Name}")), $"sent by her sector to join him: {node.Job} {node.Work?.Kind}");
    }

    // A Captain's requested ship merged into his task force: at once when it lies in the port she arrives at; else as
    // they meet at sea. His post changed meanwhile (a sector): she is his under it, as before.
    public static void ACaptainsShipJoinsHisTaskForce()
    {
        var (sim, desron) = World();
        RequestResult answer = sim.Admiralty.Ask(Knox(sim));
        desron.Position = sim.State.Position(answer.Port);
        desron.PortId = answer.Port.id;
        desron.InPortSince = sim.State.Now;
        Assert.True(!desron.AtSea && desron.PortId == answer.Port.id, "(DESRON 15 in the port she arrives at)");
        int ships = desron.Ships.Count;
        answer.Order.Started = sim.State.Now.AddDays(-2);
        sim.Shipyards.Update();
        Assert.True(desron.Ships.Count == ships + 1 && desron.Ships.Any(h => h.UnitIni == "usn_ff_knox_84")
                    && !sim.State.TaskForces.Any(t => t != desron && t.Ships.Count == 1 && t.Ships[0].UnitIni == "usn_ff_knox_84") && sim.State.Command.Reinforcing.Count == 0,
                    $"in his port: merged at once ({desron.Ships.Count - ships})");

        var (sea, his) = World();
        RequestResult granted = sea.Admiralty.Ask(Knox(sea));
        granted.Order.Started = sea.State.Now.AddDays(-2);
        sea.Shipyards.Update();
        TaskForce knox = sea.State.TaskForces.Single(t => t != his && t.Ships.Count == 1 && t.Ships[0].UnitIni == "usn_ff_knox_84");
        sea.Orders.Sortie(knox);
        knox.Route.Clear();
        knox.Position = GeoPoint.Offset(his.Position, 90, Orders.MergeSlackNm * 2);
        sea.Admiralty.Reinforcements();
        Assert.True(sea.State.TaskForces.Contains(knox) && sea.State.Command.Reinforcing.Contains(knox.Id), "still apart: on her way");
        knox.Position = GeoPoint.Offset(his.Position, 90, Missions.FollowNm);
        int before = his.Ships.Count;
        sea.Admiralty.Reinforcements();
        Assert.True(!sea.State.TaskForces.Contains(knox) && his.Ships.Count == before + 1 && sea.State.Command.Reinforcing.Count == 0, "met at sea: merged");

        var (up, mine) = World();
        RequestResult asked = up.Admiralty.Ask(Knox(up));
        asked.Order.Started = up.State.Now.AddDays(-2);
        up.Shipyards.Update();
        TaskForce joining = up.State.TaskForces.Single(t => t != mine && t.Ships.Count == 1 && t.Ships[0].UnitIni == "usn_ff_knox_84");
        CommandTree tree = up.State.Command;
        CommandNode sector = tree.SectorOf(tree.NodeOf(mine.Id));
        up.State.CareerProgress.Rank = 2;
        Assert.True(Career.SetPlayerNode(up.State, sector, tell: false) == null, "(promoted while she sailed to join him)");
        up.Admiralty.Reinforcements();
        Assert.True(tree.Reinforcing.Count == 0 && tree.NodeOf(joining.Id)?.ParentId == sector.Id && Career.Commands(up.State, joining), "a sector's now: his under it");

        // (His task force in one port, she delivered at another: she sails for his, not held "in port as ordered" where she lies.)
        var (far, tf) = World();
        RequestResult given = far.Admiralty.Ask(Knox(far));
        given.Order.Started = far.State.Now.AddDays(-2);
        far.Shipyards.Update();
        TaskForce she = far.State.TaskForces.Single(t => t != tf && t.Ships.Count == 1 && t.Ships[0].UnitIni == "usn_ff_knox_84");
        BaseDefinition other = far.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && b.id != she.PortId && far.State.OwnerOf(b.id) == "blue")
            .OrderBy(b => GeoPoint.DistanceNm(far.State.Position(b), she.Position)).First();
        tf.Position = far.State.Position(other);
        tf.PortId = other.id;
        tf.InPortSince = far.State.Now;
        Assert.True(!she.AtSea && !tf.AtSea && she.PortId != tf.PortId && far.State.Command.Reinforcing.Contains(she.Id), "(she lies in another port than his)");
        for (int round = 0; round < 6 && !she.AtSea; round++)
        {
            far.Admiralty.Reinforcements();
            far.AI.UpdateCommand();
            far.AI.Update();
        }
        CommandNode hers = far.State.Command.NodeOf(she.Id);
        Assert.True(she.AtSea && hers?.Work?.Kind == MissionKind.ReturnToPort && hers.Work.BaseId == other.id,
                    $"she sails for his port: at sea {she.AtSea}, work {hers?.Work?.Kind} {hers?.Work?.BaseId}, in {she.PortId}");
        // In his port: merged, nothing left joining.
        int had = tf.Ships.Count;
        she.Route.Clear();
        she.Position = far.State.Position(other);
        she.PortId = other.id;
        she.InPortSince = far.State.Now;
        far.Admiralty.Reinforcements();
        Assert.True(!far.State.TaskForces.Contains(she) && tf.Ships.Count == had + 1 && tf.Ships.Any(h => h.UnitIni == "usn_ff_knox_84") && far.State.Command.Reinforcing.Count == 0,
                    $"in his port: merged ({tf.Ships.Count - had}, joining {far.State.Command.Reinforcing.Count})");
    }

    // Delayed: an enemy near the port, 16 hours. Short of points: a cheaper class offered, taken; nothing cheaper: refused.
    public static void TheSuperiorsOtherAnswers()
    {
        var (late, _) = World();
        late.Shipyards.Threatened = (s, p) => true;
        RequestResult delayed = late.Admiralty.Ask(Knox(late));
        Assert.True(delayed.Answer == RequestAnswer.Delayed && delayed.Order.Due == late.State.Now.AddHours(16) && delayed.Reply.ToLowerInvariant().Contains("sixteen hours") && !delayed.Reply.Contains("days"), delayed.Reply);

        var (poor, _) = World();
        Promotions.TestGivePoints(poor.State, Awards.PromotionPoints[1]);
        RequestClass kidd = poor.Admiralty.RequestList(false).First(c => c.Unit == "usn_ddg_kidd"), knox = Knox(poor);
        Assert.True(kidd.Role != knox.Role || kidd.Cost > knox.Cost, "(the Kidd dearer)");
        poor.State.Points["blue"] = knox.Cost;
        RequestResult countered = poor.Admiralty.Ask(new RequestClass { Unit = kidd.Unit, Nation = kidd.Nation, Entry = kidd.Entry, Role = knox.Role, Name = kidd.Name, Tier = kidd.Tier, Cost = kidd.Cost, Open = true });
        Assert.True(countered.Answer == RequestAnswer.CounterOffer && countered.Offer?.Unit == knox.Unit && poor.State.PointsOf("blue") == knox.Cost, countered.Reply);
        RequestResult taken = poor.Admiralty.AcceptOffer(countered);
        Assert.True(taken.Granted && taken.Order.UnitIni == knox.Unit && poor.State.PointsOf("blue") == 0, taken.Reply);

        var (broke, _) = World();
        broke.State.Points["blue"] = 0;
        RequestResult no = broke.Admiralty.Ask(Knox(broke));
        Assert.True(no.Answer == RequestAnswer.Refused && !string.IsNullOrEmpty(no.Reply), no.Reply);
    }

    // Air cover: 12 hours over a group of his, free, even with no threat known: what is promised flies, by the bases' own test (a pair of
    // fighters from a field in their radius); refused when none can, in or out of range.
    public static void AirCoverIsAskedFor()
    {
        var (sim, desron) = World();
        int points = sim.State.PointsOf("blue");
        Squadron eagles = sim.State.Squadrons.First(q => q.SideId == "blue" && q.Airframes.Any(a => a.UnitIni == "usaf_f-15c"));
        GeoPoint field = sim.State.Position(sim.State.Base(eagles.BaseId));
        desron.Position = GeoPoint.Offset(field, 45, 100);
        desron.LeavingPortUntil = default;
        RequestResult ok = sim.Admiralty.AskAirCover(desron);
        Assert.True(ok.Answer == RequestAnswer.Approved && desron.AirCoverUntil == sim.State.Now.AddHours(Admiralty.AirCoverHours) && sim.State.PointsOf("blue") == points, ok.Reply ?? ok.Refused);
        Assert.True(sim.Admiralty.AskAirCover(desron).Refused?.Contains("already") == true, "once running");
        sim.AI.CommandNow();
        Assert.True(sim.State.Command.Memory?.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Cover && t.TargetId == desron.Id && sim.State.Squadron(t.SquadronId)?.Id == eagles.Id) == true,
                    "what was promised takes off");

        // (Beyond any fighter's radius.)
        var (far, beyond) = World();
        beyond.Position = GeoPoint.Offset(far.State.Position(far.State.Base(far.State.Squadrons.First(q => q.SideId == "blue" && q.Airframes.Any(a => a.UnitIni == "usaf_f-15c")).BaseId)), 45, 4000);
        RequestResult tooFar = far.Admiralty.AskAirCover(beyond);
        Assert.True(tooFar.Answer == RequestAnswer.Refused && !string.IsNullOrEmpty(tooFar.Reply) && beyond.AirCoverUntil == default, tooFar.Reply ?? tooFar.Refused);

        // (No aircraft ready: refused at any range.)
        var (grounded, group) = World();
        Squadron theirs = grounded.State.Squadrons.First(q => q.SideId == "blue" && q.Airframes.Any(a => a.UnitIni == "usaf_f-15c"));
        group.Position = GeoPoint.Offset(grounded.State.Position(grounded.State.Base(theirs.BaseId)), 45, 100);
        foreach (Squadron q in grounded.State.Squadrons.Where(q => q.SideId == "blue").ToList())
            q.Airframes.Clear();
        RequestResult no = grounded.Admiralty.AskAirCover(group);
        Assert.True(no.Answer == RequestAnswer.Refused && !string.IsNullOrEmpty(no.Reply) && group.AirCoverUntil == default, no.Reply ?? no.Refused);
    }

    // A fleet commander is never lent a ship (below fleet level only); a promotion between the grant and the arrival: under the post he holds now.
    public static void NoLoanToAFleetAndTheNewPostGetsTheShip()
    {
        var (sim, desron) = World();
        RequestResult answer = sim.Admiralty.Ask(Knox(sim));
        Assert.True(answer.Granted, answer.Reply);
        CommandTree tree = sim.State.Command;
        CommandNode sector = tree.SectorOf(tree.NodeOf(desron.Id));
        sim.State.CareerProgress.Rank = 2;
        Assert.True(Career.SetPlayerNode(sim.State, sector, tell: false) == null, "(promoted while she was on her way)");
        answer.Order.Started = sim.State.Now.AddDays(-2);
        sim.Shipyards.Update();
        TaskForce arrived = sim.State.TaskForces.LastOrDefault(t => t.Ships.Count == 1 && t.Ships[0].UnitIni == "usn_ff_knox_84" && t != desron);
        Assert.True(arrived != null && tree.NodeOf(arrived.Id)?.ParentId == sector.Id && Career.Commands(sim.State, arrived), $"under his new post: parent {(arrived == null ? -1 : tree.NodeOf(arrived.Id)?.ParentId)}, sector {sector.Id}");

        var (fleet, eastSea) = AdmiraltyTests.Threatened(edit: c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.ranks = Pacific.ranks;
            c.catalogue.Clear();
            c.catalogue.Add(new CatalogueEntry { unit = "usn_ddg_kidd", side = "blue", nation = "US", tier = 0 });
        });
        fleet.State.Sectors = SectorMap.For(Pacific);
        fleet.State.Mode = CampaignMode.Career;
        fleet.State.Command.Sync(fleet.State);
        fleet.State.CareerNation = "US";
        TaskForce group = fleet.State.TaskForces.First(t => t.Name == "DESRON 15");
        fleet.Orders.Sortie(group);
        group.Route.Clear();
        fleet.State.Command.Sync(fleet.State);
        fleet.State.CareerProgress.Rank = 3;
        CommandNode hisFleet = fleet.State.Command.Nodes.First(n => n.Level == CommandLevel.Fleet && !n.Lost);
        Assert.True(Career.SetPlayerNode(fleet.State, hisFleet, tell: false) == null, "(his fleet)");
        Promotions.Tick(fleet.State, fleet.Catalog);
        fleet.Admiralty.LendOdds = 1;
        AdmiraltyOrder Begins()
        {
            var order = new AdmiraltyOrder { Id = fleet.State.NextId(), SideId = "blue", Status = OrderStatus.Offered, Kind = OrderKind.Intercept, Title = "Test", DurationHours = 24 };
            fleet.State.AdmiraltyOrders.Add(order);
            Assert.True(fleet.Admiralty.Accept(order) == null && order.Status == OrderStatus.Active, "(an order began)");
            return order;
        }
        Begins();
        Assert.True(!fleet.State.TaskForces.Any(t => t.Ships.Any(h => h.LoanedFor != 0)), "no ship lent to a fleet commander");
        fleet.State.CareerProgress.Rank = 2;
        Assert.True(Career.SetPlayerNode(fleet.State, fleet.State.Command.SectorOf(fleet.State.Command.NodeOf(group.Id)), tell: false) == null, "(a sector)");
        AdmiraltyOrder below = Begins();
        Assert.True(fleet.State.TaskForces.Any(t => t.Ships.Any(h => h.LoanedFor == below.Id)), "below a fleet: lent");
    }

    // A ship lent for an order: one, of a class that fits, at a port, his to order; she goes back when the order ends.
    public static void AShipIsLentForAnOrderAndGoesBack()
    {
        var (sim, eastSea) = AdmiraltyTests.Threatened(edit: c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.ranks = Pacific.ranks;
            c.catalogue.Clear();
            c.catalogue.Add(new CatalogueEntry { unit = "usn_ddg_kidd", side = "blue", nation = "US", tier = 0 });
            c.catalogue.Add(new CatalogueEntry { unit = "usn_cv_kitty_hawk", side = "blue", nation = "US", tier = 0 });
        });
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Mode = CampaignMode.Career;
        sim.State.Command.Sync(sim.State);
        sim.State.CareerNation = "US";
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Route.Clear();
        sim.State.Command.Sync(sim.State);
        Assert.True(Career.SetPlayerNode(sim.State, sim.State.Command.NodeOf(desron.Id), tell: false) == null, "(his post)");
        Promotions.Tick(sim.State, sim.Catalog);
        sim.Admiralty.LendOdds = 1;
        sim.State.IntelOf("red").Contacts[desron.Id] = new Contact { MoverId = desron.Id, Kind = ContactKind.Surface, Position = desron.Position, LastSeen = sim.State.Now, Count = desron.Ships.Count, Identified = true };
        sim.AI.Memory("red").Tasks.Add(new InterceptTask { Id = sim.State.NextId(), MoverId = eastSea.Id, TargetId = desron.Id, Why = "test", Since = sim.State.Now });
        sim.Admiralty.Update(0.1);
        AdmiraltyOrder order = sim.State.AdmiraltyOrders.Last(o => o.SideId == "blue");
        TaskForce lent = sim.State.TaskForces.FirstOrDefault(t => t.Ships.Any(h => h.LoanedFor == order.Id));
        Assert.True(order.Status == OrderStatus.Active && lent != null && lent.Ships.Count == 1 && lent.Ships[0].UnitIni == "usn_ddg_kidd" && Career.Commands(sim.State, lent), $"lent: {lent?.Name}");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains(lent.Ships[0].Name) && m.Text.StartsWith("RADM") | m.Text.Contains(":")), "told");
        order.Deadline = sim.State.Now;
        sim.Admiralty.Update(0.1);
        sim.State.NextIntelWatch = sim.State.Now;
        sim.Admiralty.Update(0.1);
        Assert.True(order.Status != OrderStatus.Active && !sim.State.TaskForces.Any(t => t.Ships.Any(h => h.LoanedFor != 0)), "gone back when the order ended");
    }

    // A ship lent for one order is no group's flagship, unless she is all it has.
    public static void ALentShipIsNoFlagship()
    {
        var (sim, desron) = World();
        Assert.True(desron.Ships.Count > 1, "(several ships)");
        Hull biggest = Commanders.Flagship(sim.Catalog, desron);
        biggest.LoanedFor = 1;
        Assert.True(Commanders.Flagship(sim.Catalog, desron) is Hull other && other != biggest && other.LoanedFor == 0, "another ship flies the flag");
        foreach (Hull hull in desron.Ships)
            hull.LoanedFor = 1;
        Assert.True(Commanders.Flagship(sim.Catalog, desron) == biggest, "all lent: the largest");
    }

    // An air base's commander keeps his field at his first promotion; the next brings a sector.
    public static void AnAirBaseCommanderKeepsHisFieldAtFirst()
    {
        var (sim, _) = World(CommandLevel.Base);
        CommandNode field = sim.State.Command.PlayerNode;
        Promotions.TestGivePoints(sim.State, Awards.PromotionPoints[1]);
        Promotions.Tick(sim.State, sim.Catalog);
        CareerPaper paper = sim.State.CareerProgress.PendingOffer;
        Assert.True(paper != null && paper.Offers.Count == 1 && paper.Offers[0].NodeId == field.Id && paper.Offers[0].Line.Contains("keep your field"), paper?.Offers[0].Line);
        Assert.True(Promotions.Choose(sim.State, sim.Catalog, paper, -1) == null && sim.State.Command.PlayerNode == field && sim.State.CareerProgress.Rank == 1, "promoted, same field");
        Promotions.TestGivePoints(sim.State, Awards.PromotionPoints[2]);
        sim.State.CareerProgress.NextOfferAt = 0;
        Promotions.Tick(sim.State, sim.Catalog);
        Assert.True(sim.State.CareerProgress.PendingOffer?.Offers.All(o => o.Level == CommandLevel.Sector) == true, "the next: a sector");
    }
}
