using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.24.3 "Squadrons and yards": a diverted flight's detachment (named after its squadron, rejoining it at home), parked losses and
// maintenance spread between the squadrons of a type on a field, the squadron aircraft are requisitioned into, and the yard picked
// for the PHM and the US frigates.
internal static class SquadronYardTests
{
    private const string F15 = "usaf_f-15c";

    private static Squadron Add(CampaignSim sim, string name, string field, int aircraft, string unit = F15)
    {
        var squadron = new Squadron { Id = sim.State.NextId(), Name = name, SideId = "blue", BaseId = field };
        for (int i = 0; i < aircraft; i++)
            squadron.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = unit, Status = AirframeStatus.Ready });
        sim.State.Squadrons.Add(squadron);
        return squadron;
    }

    private static void Land(CampaignSim sim, Squadron from, int count, string field) =>
        sim.Air.LandSortie(from, F15, sim.Catalog.Aircraft(F15).Loadouts[0].Name, from.Airframes.Take(count).ToList(),
                           new Dictionary<string, int>(), field);

    // Landing at another field puts the aircraft in a detachment named "<squadron> det." linked to its parent (unique at the field:
    // "det. 2" when another squadron has taken that name); the next from the same squadron joins it; landing at the parent's field
    // from the detachment rejoins the parent.
    public static void DiversionsMakeADetachmentThatRejoins()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron parent = Add(sim, "Hawks", "atsugi", 4);
        Land(sim, parent, 1, "misawa");
        Squadron det = sim.State.Squadrons.Single(s => s.BaseId == "misawa" && s.ParentId == parent.Id);
        Assert.True(det.Name == "Hawks det." && det.Airframes.Count == 1 && parent.Airframes.Count == 3, $"a detachment named after its squadron ({det.Name})");
        Land(sim, parent, 1, "misawa");
        Assert.True(det.Airframes.Count == 2 && sim.State.Squadrons.Count(s => s.ParentId == parent.Id) == 1, "the next flight joins the same detachment");
        // From the detachment onwards: another field has its own detachment of the parent, not of the detachment.
        Land(sim, det, 1, "chitose");
        Squadron second = sim.State.Squadrons.Single(s => s.BaseId == "chitose" && s.ParentId == parent.Id);
        Assert.True(second.ParentId == parent.Id && second.Name == "Hawks det.", $"a detachment of a detachment is the parent's ({second.Name})");
        // Back at the parent's field: they rejoin it.
        Land(sim, det, 2, "atsugi");
        Land(sim, second, 1, "atsugi");
        Assert.True(parent.Airframes.Count == 4 && det.Airframes.Count == 0 && second.Airframes.Count == 0, "back home they rejoin their squadron");
        // A name already taken at the field.
        Squadron other = Add(sim, "Owls", "misawa", 0);
        other.Name = "Hawks det.";
        other.ParentId = 0;
        sim.State.Squadrons.Remove(det);
        Land(sim, parent, 1, "misawa");
        Assert.True(sim.State.Squadrons.Any(s => s.BaseId == "misawa" && s.ParentId == parent.Id && s.Name == "Hawks det. 2"), "unique at the field");
    }

    // (The player can move aircraft between bases.) A whole squadron flown to another field in two
    // flights moves there under its own name, nothing left behind; part of one leaves a detachment that stays (nothing flies back).
    public static void AWholeSquadronMovesUnderItsName()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron hawks = Add(sim, "Hawks", "atsugi", 4);
        Land(sim, hawks, 2, "misawa");
        Assert.True(hawks.BaseId == "atsugi" && sim.State.Squadrons.Any(s => s.Name == "Hawks det." && s.BaseId == "misawa"), "half moved: a detachment there");
        Land(sim, hawks, 2, "misawa");
        Assert.True(hawks.BaseId == "misawa" && hawks.Airframes.Count == 4 && sim.State.Squadrons.Contains(hawks), $"all moved: the squadron itself at Misawa ({hawks.BaseId}, {hawks.Airframes.Count})");
        Assert.True(!sim.State.Squadrons.Any(s => s.ParentId == hawks.Id || s.Name.StartsWith("Hawks det.")), "no detachment, nothing left at Atsugi");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("All of Hawks is based there now")), "told");
        // A detachment whose aircraft all move on to another field: folded, not left empty.
        Land(sim, hawks, 1, "chitose");
        Squadron det = sim.State.Squadrons.Single(s => s.ParentId == hawks.Id);
        Land(sim, det, 1, "atsugi");
        Assert.True(!sim.State.Squadrons.Contains(det) && sim.State.Squadrons.Single(s => s.ParentId == hawks.Id).BaseId == "atsugi",
            "the emptied detachment is gone, the aircraft in the one at Atsugi");
    }

    // Parked losses (and maintenance) are shared between the squadrons of the type on the field by how many each had parked: 6 and
    // 2 F-15s, 4 lost: 3 and 1 (the last squadron's two alone before); 4 flown and back: 3 and 1 in maintenance.
    public static void ParkedLossesAreSpreadBetweenSquadrons()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron big = Add(sim, "Big", "atsugi", 6), small = Add(sim, "Small", "atsugi", 2);
        var field = new BattleUnit { SideId = "blue", BaseId = "atsugi" };
        field.ParkedIds[F15] = big.Airframes.Concat(small.Airframes).Select(a => a.Id).ToList();
        var lostTypes = new List<string>();
        int gone = BattleFields.SettleParked(sim.State, sim.Catalog, field, hit: null, new Dictionary<string, int> { [F15] = 4 }, null, null, lostTypes);
        Assert.True(gone == 4 && big.Airframes.Count == 3 && small.Airframes.Count == 1, $"4 lost, 3 and 1 ({big.Airframes.Count}, {small.Airframes.Count})");

        Squadron a = Add(sim, "A", "atsugi", 6), b = Add(sim, "B", "atsugi", 2);
        var flying = new BattleUnit { SideId = "blue", BaseId = "atsugi" };
        flying.ParkedIds[F15] = a.Airframes.Concat(b.Airframes).Select(x => x.Id).ToList();
        var used = new FieldUse();
        string loadout = sim.Catalog.Aircraft(F15).Loadouts[0].Name;
        used.Flew[F15] = new List<string> { loadout, loadout, loadout, loadout };
        BattleFields.SettleParked(sim.State, sim.Catalog, flying, hit: null, null, used, null, null);
        int Maint(Squadron s) => s.Airframes.Count(x => x.Status == AirframeStatus.Maintenance);
        Assert.True(Maint(a) == 3 && Maint(b) == 1, $"maintenance spread too ({Maint(a)}, {Maint(b)})");
    }

    private static CampaignSim Yards(string usYard = "pearl_harbor", System.Action<CampaignDefinition> more = null)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.ranks["blue"] = new List<RankDefinition> { new RankDefinition { name = "Captain", renown = 0 } };
            c.ranks["red"] = new List<RankDefinition> { new RankDefinition { name = "Kapitan", renown = 0 } };
            c.catalogue.Add(new CatalogueEntry { unit = "usn_ff_knox_84", side = "blue", nation = "US", tier = 0 });
            c.catalogue.Add(new CatalogueEntry { unit = "usn_cg_ticonderoga", side = "blue", nation = "US", tier = 0 });
            c.catalogue.Add(new CatalogueEntry { unit = F15, side = "blue", nation = "US", tier = 0, aircraft = true });
            foreach (var (id, lat, lon) in new[] { ("pearl_harbor", 21.35, 202.05), ("sydney", -33.86, 151.23) })
                c.bases.Add(new BaseDefinition { id = id, name = id, side = "blue", nation = "US", kind = BaseKind.NavalBase, lat = lat, lon = lon, depot = true });
            c.Base("yokosuka").depot = true;
            c.Base("atsugi").port = "yokosuka";
            c.yards["US"] = usYard;
            c.yardChoices["usn_ff_knox_84"] = "pearl_harbor, yokosuka, sydney";
            c.yardChoices["usn_phm_pegasus"] = "pearl_harbor, yokosuka";
            more?.Invoke(c);
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red");
        sim.State.Squadrons.RemoveAll(s => s.BaseId == "atsugi" && s.Airframes.Any(a => a.UnitIni == F15));
        return sim;
    }

    private static CatalogueEntry Entry(CampaignSim sim, string unit) => sim.State.Definition.catalogue.First(e => e.unit == unit);

    private static void Days(CampaignSim sim, int days)
    {
        for (int i = 0; i < days * 4; i++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddHours(6));
        }
    }

    // (Rework A, delivery ports: every ship class now picks among every safe port its side holds, campaign.json "yardChoices"
    // no longer read; DeliveryPortTests has the rest.) A ship is offered its nation's yard first (Pearl Harbor), then the side's other
    // safe ports by distance (Yokosuka, Sydney among them), a class once listed or not alike; a pick off the list is ignored (the
    // default carried); the pick is where it joins, not Pearl Harbor; a port lost is not offered.
    public static void TheYardIsPickedForListedClasses()
    {
        CampaignSim sim = Yards();
        sim.State.Points["blue"] = 100000;
        CatalogueEntry knox = Entry(sim, "usn_ff_knox_84");
        List<string> offered = sim.Shipyards.ChoiceYards(knox).Select(y => y.id).ToList();
        Assert.True(offered[0] == "pearl_harbor" && offered.Contains("yokosuka") && offered.Contains("sydney") && offered.Contains("kure"), $"every safe port, Pearl Harbor first ({string.Join(",", offered)})");
        Assert.True(sim.Shipyards.ChoiceYards(Entry(sim, "usn_cg_ticonderoga")).Select(y => y.id).SequenceEqual(offered) && sim.Shipyards.YardFor(Entry(sim, "usn_cg_ticonderoga")).id == "pearl_harbor",
                    "another US ship: the same, Pearl Harbor the default");
        Assert.True(sim.Shipyards.Order(knox, yardId: "atsugi") == null && sim.State.BuildOrders.Last().YardId == "pearl_harbor", "a pick off the list is ignored: the default");
        Assert.True(sim.Shipyards.Order(knox, yardId: "sydney") == null, "ordered for Sydney");
        BuildOrder order = sim.State.BuildOrders.Last();
        Assert.True(order.YardId == "sydney" && sim.Shipyards.YardFor(order).id == "sydney", "the order carries the pick");
        sim.State.Points["blue"] = 100000;
        Days(sim, 60);
        Assert.True(!sim.State.BuildOrders.Contains(order), "built");
        TaskForce built = sim.State.TaskForces.Last(t => t.SideId == "blue" && t.Ships.Any(s => s.UnitIni == "usn_ff_knox_84") && t.PortId == "sydney");
        Assert.True(built != null, "joined at Sydney");
        // A yard lost: not offered.
        sim.State.BaseOwner["sydney"] = "red";
        Assert.True(sim.Shipyards.ChoiceYards(knox).All(y => y.id != "sydney"), "a yard we lost is not offered");
    }

    // Aircraft ordered at a field with two squadrons of the type (another field's squadron ignored); ((Rework Q2.2) only the first offered,
    // the type's squadron a delivery joins, and delivered into it whatever the pick).
    public static void AircraftJoinThePickedSquadron()
    {
        CampaignSim sim = Yards("yokosuka");
        sim.State.Points["blue"] = 100000;
        CatalogueEntry eagle = Entry(sim, F15);
        Squadron first = Add(sim, "First", "atsugi", 2), second = Add(sim, "Second", "atsugi", 2), elsewhere = Add(sim, "Elsewhere", "misawa", 2);
        // ((Rework Q2.2) The player's: only the squadron a delivery joins is offered, so no choice is shown.)
        Assert.True(sim.Shipyards.SquadronsFor(eagle).Select(s => s.Id).SequenceEqual(new[] { first.Id }), "the one squadron a delivery joins at Atsugi");
        Assert.True(sim.Shipyards.Order(eagle, squadronId: elsewhere.Id) == null && sim.State.BuildOrders.Last().SquadronId == 0, "another field's squadron is ignored");
        Assert.True(sim.Shipyards.Order(eagle, squadronId: second.Id) == null, "ordered for the second");
        Days(sim, 6);
        // ((Rework Q2.2, the squadron rule) The player's join their type's squadron at the field whatever the pick: the first of the two here (a
        // field the rule has made one a type never offers the choice: SquadronRuleTests).)
        Assert.True(first.Airframes.Count == 2 + 4 + 4 && second.Airframes.Count == 2 && elsewhere.Airframes.Count == 2, $"both orders joined the type's squadron ({first.Airframes.Count}, {second.Airframes.Count})");
    }

    // 0.25 (aircraft the same as ships): campaign.json "aircraftYards" by nation. The US's Pearl
    // Harbor, Yokosuka and Sydney, each with its field (Hickam by Pearl Harbor, Atsugi by Yokosuka, Williamtown drawing from
    // Sydney); Japanese aircraft at the field by Yokosuka as before (no choice). The red AI's Soviet aircraft listed too
    // (Vladivostok then Cam Ranh), for AiAircraftKeepTheirDelivery.
    private static CampaignSim AirYards() => Yards(more: c =>
    {
        foreach (var (id, port, lat, lon) in new[] { ("hickam", "pearl_harbor", 21.32, 202.07), ("williamtown", "sydney", -32.79, 151.84) })
            c.bases.Add(new BaseDefinition { id = id, name = id, side = "blue", nation = "US", kind = BaseKind.AirBase, lat = lat, lon = lon, port = port });
        c.aircraftYards["US"] = "pearl_harbor, yokosuka, sydney";
        c.yards["Japan"] = "yokosuka";
        c.catalogue.Add(new CatalogueEntry { unit = "jasdf_f-4ej", side = "blue", nation = "Japan", tier = 0, aircraft = true });
        c.Base("vladivostok").depot = c.Base("cam_ranh").depot = true;
        c.Base("knevichi").port = "vladivostok";
        c.Base("cam_ranh_ab").port = "cam_ranh";
        c.yards["Soviet"] = "vladivostok, cam_ranh";
        c.aircraftYards["Soviet"] = "vladivostok, cam_ranh";
        c.catalogue.Add(new CatalogueEntry { unit = "wp_mig-23ms", side = "red", nation = "Soviet", tier = 0, aircraft = true });
    });

    // (Rework A: aircraft at any own airfield not on the front line; campaign.json "aircraftYards" no longer read.) US
    // aircraft are offered the side's safe airfields, the field by their nation's yard first (Pearl Harbor's Hickam), then by distance
    // (Atsugi, Williamtown among them); Japanese aircraft likewise, Atsugi (by Yokosuka) first. The squadrons offered are the field's
    // picked; ordered for Atsugi they join a squadron there (the one picked, else the first of the type); a pick off the list (a port),
    // or another field's squadron, is ignored; Sydney lost before they are ready puts Williamtown on the front line: they join there all
    // the same.
    public static void UsAircraftPickTheYardTheyJoinAt()
    {
        CampaignSim sim = AirYards();
        sim.State.Points["blue"] = 100000;
        Shipyards yards = sim.Shipyards;
        CatalogueEntry eagle = Entry(sim, F15), phantom = Entry(sim, "jasdf_f-4ej");
        List<string> fields = yards.ChoiceYards(eagle).Select(y => y.id).ToList();
        Assert.True(fields[0] == "hickam" && fields.Contains("atsugi") && fields.Contains("williamtown") && !fields.Contains("pearl_harbor"), $"the safe airfields, Hickam first ({string.Join(",", fields)})");
        Assert.True(yards.JoinsAt(eagle, null).id == "hickam" && yards.YardFor(eagle).id == "hickam", "no pick: Pearl Harbor's field, as before");
        Assert.True(yards.JoinsAt(eagle, "atsugi").id == "atsugi" && yards.JoinsAt(eagle, "williamtown").id == "williamtown" && yards.JoinsAt(eagle, "yokosuka").id == "hickam",
                    "the field picked; a pick off the list: the default");
        Assert.True(yards.ChoiceYards(phantom)[0].id == "atsugi" && yards.YardFor(phantom).id == "atsugi", "Japanese aircraft: Yokosuka's field first");

        Squadron hawks = Add(sim, "Hawks", "atsugi", 2), eagles = Add(sim, "Eagles", "hickam", 2);
        Assert.True(yards.SquadronsFor(eagle).Select(s => s.Id).SequenceEqual(new[] { eagles.Id }) && yards.SquadronsFor(eagle, "atsugi").Select(s => s.Id).SequenceEqual(new[] { hawks.Id })
                    && yards.SquadronsFor(eagle, "williamtown").Count == 0, "the squadrons follow the field picked");
        Assert.True(yards.Order(eagle, yardId: "yokosuka") == null && sim.State.BuildOrders.Last().YardId == "hickam", "a port is ignored: the default field");
        Assert.True(yards.Order(eagle, yardId: "atsugi", squadronId: eagles.Id) == null, "ordered for Atsugi with Hickam's squadron");
        BuildOrder toAtsugi = sim.State.BuildOrders.Last();
        Assert.True(toAtsugi.YardId == "atsugi" && toAtsugi.SquadronId == 0 && yards.YardFor(toAtsugi).id == "atsugi", "the field kept, the other field's squadron dropped");
        Assert.True(yards.Order(eagle, yardId: "atsugi", squadronId: hawks.Id) == null && sim.State.BuildOrders.Last().SquadronId == hawks.Id, "Atsugi's squadron kept");
        Assert.True(yards.Order(eagle, yardId: "williamtown") == null, "ordered for Williamtown");
        BuildOrder toWilliamtown = sim.State.BuildOrders.Last();
        Assert.True(yards.YardFor(toWilliamtown).id == "williamtown", "Williamtown");
        // ((Rework F3b-2: no front-line rule for deliveries) Sydney lost before they are ready: Williamtown, 70 nm off, on the front
        // line, still gets them.)
        sim.State.BaseOwner["sydney"] = "red";
        Assert.True(yards.ChoiceYards(eagle).Any(y => y.id == "williamtown") && yards.YardFor(toWilliamtown).id == "williamtown", "Williamtown kept, front line or not");
        Days(sim, 6);
        Assert.True(!sim.State.BuildOrders.Any(o => o.SideId == "blue" && o.Aircraft), "all delivered");
        Assert.True(hawks.Airframes.Count == 2 + 4 + 4 && eagles.Airframes.Count == 2 + 4, $"Atsugi's two orders in Hawks, the default in Eagles ({hawks.Airframes.Count}, {eagles.Airframes.Count})");
        Assert.True(sim.State.Squadrons.Any(s => s.BaseId == "williamtown" && s.Airframes.Count(a => a.UnitIni == F15) >= 4), "a squadron at Williamtown");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("delivered to Hawks at NAF Atsugi")), "told where");
        Assert.True(!sim.State.Messages.Any(m => m.Text.Contains("could not join at")), "nothing rerouted");
    }
    // ((Rework P2: the AI no longer builds ships or aircraft) The AI's own aircraft orders and their delivery went with its orders;
    // AiAircraftKeepTheirDelivery with them.)
}
