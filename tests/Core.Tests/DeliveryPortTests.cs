using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// Rework A, item A3 "delivery ports": the player's ships join at ANY port its side holds (any allied nation's), its aircraft
// at any airfield, picked when ordering, the nation's yard (or its field) the default; never one on the front line (300 nm of an
// enemy-held base or of a known enemy group); one that becomes front-line or is lost before delivery sends the ship to the nearest
// safe port, told; with none safe, today's rule. The AI's ships at its port nearest the front short of warships, 150 nm clear of the
// player's groups it knows of; its landing ships and aircraft as before. The test campaign: blue's Yokosuka (US yard, depot), red's
// Vladivostok (Soviet yard, depot); its red task forces taken off (none known to blue).
internal static class DeliveryPortTests
{
    private const string Knox = "usn_ff_knox_84", F15 = "usaf_f-15c", Krivak = "wp_skr_krivak2", Ropucha = "wp_bdk_ropucha";

    private static CampaignSim World(Action<CampaignDefinition> more = null)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.ranks["blue"] = new List<RankDefinition> { new RankDefinition { name = "Captain", renown = 0 } };
            c.ranks["red"] = new List<RankDefinition> { new RankDefinition { name = "Kapitan", renown = 0 } };
            c.catalogue.Add(new CatalogueEntry { unit = Knox, side = "blue", nation = "US", tier = 0 });
            c.catalogue.Add(new CatalogueEntry { unit = F15, side = "blue", nation = "US", tier = 0, aircraft = true });
            c.catalogue.Add(new CatalogueEntry { unit = Krivak, side = "red", nation = "Soviet", tier = 0 });
            c.ground.lift[Ropucha] = 2;
            c.Base("yokosuka").depot = true;
            c.Base("atsugi").port = "yokosuka";
            c.yards["US"] = "yokosuka";
            c.Base("vladivostok").depot = true;
            c.Base("knevichi").port = "vladivostok";
            c.yards["Soviet"] = "vladivostok";
            more?.Invoke(c);
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red");
        sim.State.Points["blue"] = 100000;
        return sim;
    }

    private static CatalogueEntry Entry(CampaignSim sim, string unit) => sim.State.Definition.catalogue.First(e => e.unit == unit);

    private static List<string> Ids(IEnumerable<BaseDefinition> bases) => bases.Select(b => b.id).ToList();

    private static GeoPoint At(CampaignSim sim, string id) => sim.State.Position(sim.State.Definition.Base(id));

    private static void Days(CampaignSim sim, int days)
    {
        for (int i = 0; i < days * 4; i++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddHours(6));
        }
    }

    private static TaskForce BuiltAt(CampaignSim sim, string unit, string port) =>
        sim.State.TaskForces.LastOrDefault(t => t.PortId == port && t.Ships.Count == 1 && t.Ships[0].UnitIni == unit && t.InPortSince > sim.State.Definition.start);

    // ((Rework F3b-2: no front-line rule for deliveries any more) Outside the depot chain (the test campaign has no
    // sectors) the player still picks a port: every one blue holds, front line or not.)
    // A US frigate is offered every port blue holds, its nation's yard first, then by distance from it: the Japanese yards too (Kure,
    // Maizuru, an ally's), the Hokkaido ports by Sakhalin and Taiwan's by Fuzhou as well, not an airfield nor red's. Ordered
    // for Kure, it joins there and Kure's stores target grows by it; an airfield picked is ignored (the default, Yokosuka), a front-line
    // port (Wakkanai) is taken.
    public static void ShipsJoinAtAnyPortOfTheSide()
    {
        CampaignSim sim = World();
        sim.Shipyards.Threatened = (side, at) => false;
        CatalogueEntry knox = Entry(sim, Knox);
        List<string> offered = Ids(sim.Shipyards.ChoiceYards(knox));
        List<string> held = sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == "blue").Select(b => b.id).ToList();
        Assert.True(offered[0] == "yokosuka" && offered.OrderBy(x => x).SequenceEqual(held.OrderBy(x => x))
                    && offered.Skip(1).Select(id => GeoPoint.DistanceNm(At(sim, "yokosuka"), At(sim, id))).Zip(offered.Skip(2).Select(id => GeoPoint.DistanceNm(At(sim, "yokosuka"), At(sim, id))), (a, b) => a <= b + 1e-6).All(x => x),
                    $"every port held, the default first, then by distance ({string.Join(",", offered)})");
        Assert.True(offered.Contains("wakkanai") && offered.Contains("tsoying") && !offered.Contains("atsugi") && !offered.Contains("vladivostok"), "front-line ports offered; airfields and red's not");
        Assert.True(sim.Shipyards.Order(knox, yardId: "atsugi") == null && sim.State.BuildOrders.Last().YardId == "yokosuka", "an airfield is ignored: the default");
        Assert.True(sim.Shipyards.Order(knox, yardId: "wakkanai") == null && sim.State.BuildOrders.Last().YardId == "wakkanai", "a front-line port is taken");
        double before = Logistics.TargetFor(sim.State, "kure").ShipFuelT;
        Assert.True(sim.Shipyards.Order(knox, yardId: "kure") == null, "ordered for Kure");
        BuildOrder order = sim.State.BuildOrders.Last();
        Assert.True(order.YardId == "kure" && sim.Shipyards.YardFor(order).id == "kure", "the order carries the pick");
        Days(sim, 5); // (Knox alone in the catalogue: ScaleSpreadDays, 4.5 days)
        TaskForce built = BuiltAt(sim, Knox, "kure");
        Assert.True(!sim.State.BuildOrders.Contains(order) && built != null && built.Nation == "US", "a US frigate commissioned at the Japanese yard, under the US flag");
        Assert.True(Logistics.TargetFor(sim.State, "kure").ShipFuelT > before, "Kure's stores target grew by it");
        Assert.True(BuiltAt(sim, Knox, "wakkanai") != null, "and one at Wakkanai, on the front line");
    }

    // A port that comes onto the front line (a known enemy group off Maizuru) before the ship is ready: it joins there all the
    // same; one lost (White Beach taken): at the side's nearest port still held to it, the player told where and why.
    public static void APortLostSendsTheShipToTheNearestHeldOne()
    {
        CampaignSim sim = World();
        CatalogueEntry knox = Entry(sim, Knox);
        Assert.True(sim.Shipyards.Order(knox, yardId: "maizuru") == null && sim.Shipyards.Order(knox, yardId: "white_beach") == null, "ordered");
        BuildOrder toMaizuru = sim.State.BuildOrders[sim.State.BuildOrders.Count - 2], toWhiteBeach = sim.State.BuildOrders.Last();
        GeoPoint maizuru = At(sim, "maizuru");
        sim.Shipyards.Threatened = (side, at) => side == "blue" && GeoPoint.DistanceNm(at, maizuru) < 10;
        sim.State.BaseOwner["white_beach"] = "red";
        string forWhiteBeach = sim.Shipyards.SafePorts("blue", false).OrderBy(b => GeoPoint.DistanceNm(At(sim, "white_beach"), sim.State.Position(b))).ThenBy(b => b.id, StringComparer.Ordinal).First().id;
        Assert.True(sim.Shipyards.YardFor(toMaizuru).id == "maizuru" && sim.Shipyards.YardFor(toWhiteBeach).id == forWhiteBeach,
                    $"Maizuru kept, White Beach's to the nearest held ({sim.Shipyards.YardFor(toMaizuru).id}, {sim.Shipyards.YardFor(toWhiteBeach).id})");
        Days(sim, 5);
        Assert.True(BuiltAt(sim, Knox, "maizuru") != null && BuiltAt(sim, Knox, forWhiteBeach) != null, $"joined at Maizuru and {forWhiteBeach}");
        Assert.True(!sim.State.Messages.Any(m => m.Text.Contains("could not join at Maizuru")), "Maizuru: nothing to tell");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("could not join at White Beach: it is lost to the enemy") && m.Text.Contains(sim.State.Definition.Base(forWhiteBeach).name)),
                    "told: lost");
    }

    // Aircraft: any airfield blue holds (Chitose by Sakhalin and Ching Chuan Kang by Fuzhou too), Atsugi (by the yard) the
    // default; the squadron of the type at the field picked gets them (Misawa's Hawks), a field with none a new one (Kadena); a port
    // picked is ignored (the default); an older save's order for a yard (0.25) joins at the field by it.
    public static void AircraftJoinAtAnyField()
    {
        CampaignSim sim = World();
        sim.Shipyards.Threatened = (side, at) => false;
        CatalogueEntry eagle = Entry(sim, F15);
        sim.State.Squadrons.RemoveAll(s => s.Airframes.Any(a => a.UnitIni == F15));
        var hawks = new Squadron { Id = sim.State.NextId(), Name = "Hawks", SideId = "blue", BaseId = "misawa" };
        hawks.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = F15, Status = AirframeStatus.Ready });
        sim.State.Squadrons.Add(hawks);
        List<string> fields = Ids(sim.Shipyards.ChoiceYards(eagle));
        Assert.True(fields[0] == "atsugi" && fields.Contains("misawa") && fields.Contains("kadena") && fields.Contains("chitose")
                    && fields.OrderBy(x => x).SequenceEqual(sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) == "blue").Select(b => b.id).OrderBy(x => x)),
                    $"every airfield held, Atsugi first ({string.Join(",", fields)})");
        Assert.True(sim.Shipyards.SquadronsFor(eagle, "misawa").Single().Id == hawks.Id, "Misawa's squadron offered there");
        Assert.True(sim.Shipyards.Order(eagle, yardId: "misawa") == null && sim.Shipyards.Order(eagle, yardId: "kadena") == null, "ordered for Misawa and Kadena");
        Assert.True(sim.Shipyards.Order(eagle, yardId: "yokosuka") == null && sim.State.BuildOrders.Last().YardId == "atsugi", "a port picked: the default field");
        var old = new BuildOrder { Id = sim.State.NextId(), SideId = "blue", UnitIni = F15, Aircraft = true, Nation = "US", YardId = "yokosuka", Count = 2, Days = 1, Ordered = sim.State.Now, Started = sim.State.Now };
        sim.State.BuildOrders.Add(old);
        Assert.True(sim.Shipyards.YardFor(old).id == "atsugi", "an older save's yard: the field by it");
        Days(sim, 4);
        Assert.True(!sim.State.BuildOrders.Any(o => o.SideId == "blue"), "all delivered");
        Assert.True(hawks.Airframes.Count == 1 + 4, $"Misawa's in Hawks ({hawks.Airframes.Count})");
        Assert.True(sim.State.Squadrons.Single(s => s.BaseId == "kadena" && s.Airframes.Any(a => a.UnitIni == F15)).Airframes.Count == 4, "a new squadron at Kadena");
        Assert.True(sim.State.Squadrons.Where(s => s.BaseId == "atsugi").Sum(s => s.Airframes.Count(a => a.UnitIni == F15)) == 4 + 2, "the default's and the older save's at Atsugi");
    }
    // ((Rework P2: the AI no longer builds ships or aircraft) The AI's delivery rules (AiShipPort, its floor's escorts, its landing
    // ships' yard) went with its orders, and their tests with them.)
}
