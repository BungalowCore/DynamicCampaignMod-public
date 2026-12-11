using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

// ((1.0.3, B6: the player sets the air wing at purchase, not delivery; the wing
// starting at 0 (you add); price per aircraft: full price; empty carriers: 50 % off) A carrier bought in the real East Asia 1985
// Shipyard: the Forrestal at 625 (1,250 listed), her wing's types each at its Shipyard price (a type the list does not sell at its value), one
// payment for carrier and wing, refused whole without the points, cancelled whole within a day, commissioned with exactly the wing ordered and
// her helicopters. The Shipyard window's Air wing table: counts from 0, − and +, the price lines, ORDER · n pts and its refusal, the order's message
// and its Requisitions row.
internal static class CarrierWingPurchaseTests
{
    private const string Forrestal = "usn_cv_forrestal_75";

    private static (CampaignSim Sim, CatalogueEntry Entry) Yard()
    {
        CampaignSim sim = ShipyardViewModelTests.NewSim();
        sim.State.Ranks[sim.State.PlayerSideId] = 9;
        CatalogueEntry entry = sim.State.Definition.catalogue.Single(e => e.side == sim.State.PlayerSideId && e.unit == Forrestal);
        return (sim, entry);
    }

    // 21 F-4J, 10 A-7E, 4 E-2C, in that order.
    private static Dictionary<string, int> Picked() => new Dictionary<string, int> { ["usn_f-4j"] = 21, ["usn_a-7e"] = 10, ["usn_e-2c"] = 4 };

    public static void ACarrierIsBoughtEmptyWithTheWingPicked()
    {
        var (sim, entry) = Yard();
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        Shipyards yards = sim.Shipyards;
        // (The campaign's listed 1,250: the game prices from campaign.json "values"; the tests' unit snapshot has its own, so the rule is checked
        // on the campaign's figure and the snapshot's alike.)
        Assert.True(state.Definition.values["usn_cv_forrestal_75"] == 1250 && yards.CostOf(new CatalogueEntry { side = us, unit = Forrestal, cost = 1250 }) == 625,
                    "the Forrestal empty: 1,250 → 625");
        Assert.True(yards.SellsWing(entry) && yards.CostOf(entry) == (int)System.Math.Round(Shipyards.CostOf(sim.Catalog, entry) * 0.5), $"empty, 50 % off: {yards.CostOf(entry)}");
        List<Shipyards.WingType> wing = yards.WingFor(entry);
        Assert.True(wing.Any(t => t.Type == "usn_f-4j" && t.Full == 21) && wing.Any(t => t.Type == "usn_sh-3h" && t.Helicopter),
                    $"her wing: {string.Join(", ", wing.Select(t => $"{t.Full} {t.Type}"))}");
        int f4j = yards.WingPriceOf(us, "usn_f-4j", out CatalogueEntry listed), a7 = yards.WingPriceOf(us, "usn_a-7e", out _), e2 = yards.WingPriceOf(us, "usn_e-2c", out _);
        Assert.True(listed != null && f4j == yards.CostOf(listed), "an F-4J at its Shipyard price, whole");
        // ((1.0.3, d23 data: RA-5C tier 0) Her RA-5Cs (kept as the game has it) from the list.)
        Assert.True(yards.WingPriceOf(us, "usn_ra-5c", out CatalogueEntry ra5) > 0 && ra5 != null && ra5.tier == 0, "the RA-5C in the list (tier 0)");
        // A type the side's list does not sell: at its value.
        string foreign = state.Definition.catalogue.First(e => e.aircraft && e.side != us && !state.Definition.catalogue.Any(o => o.side == us && o.unit == e.unit)).unit;
        Assert.True(yards.WingPriceOf(us, foreign, out CatalogueEntry none) == System.Math.Max(1, (int)System.Math.Round(Scoring.AircraftValue(sim.Catalog.Aircraft(foreign)))) && none == null,
                    $"{foreign}, not in the list: at its value");
        Assert.True(yards.WingCostOf(entry, Picked()) == 21 * f4j + 10 * a7 + 4 * e2, $"the wing's cost: {yards.WingCostOf(entry, Picked())}");
        int carrier = yards.OrderCostOf(entry), total = carrier + yards.WingCostOf(entry, Picked());
        // Not enough points for both: nothing bought, nothing paid.
        state.Points[us] = total - 1;
        int orders = state.BuildOrders.Count;
        string refused = yards.Order(entry, wing: Picked());
        Assert.True(refused == $"Not enough points: {total} needed, {total - 1} in hand." && state.BuildOrders.Count == orders && state.PointsOf(us) == total - 1, $"refused: {refused}");
        Assert.True(yards.Order(entry, wing: new Dictionary<string, int> { ["usn_f-4j"] = 22 }) == $"Her air wing holds 21 {sim.Catalog.DisplayName("usn_f-4j")}.", "no more than her wing holds");
        // Ordered: one payment; cancelled within a day: both back.
        state.Points[us] = 20000;
        Assert.True(yards.Order(entry, wing: Picked()) == null, "ordered");
        BuildOrder order = state.BuildOrders.Last();
        Assert.True(order.Cost == total && state.PointsOf(us) == 20000 - total && order.Wing.Count == 3 && order.Wing["usn_f-4j"] == 21, $"paid {order.Cost}, {state.PointsOf(us)} left");
        Assert.True(yards.Cancel(order) == null && state.PointsOf(us) == 20000 && !state.BuildOrders.Contains(order), "cancelled: carrier and wing back");
        // Delivered: exactly the wing ordered, her helicopters whole, the rest open.
        Assert.True(yards.Order(entry, wing: Picked()) == null, "ordered again");
        order = state.BuildOrders.Last();
        order.Started = state.Now.AddDays(-order.Days - 1);
        var before = new HashSet<Hull>(state.TaskForces.SelectMany(t => t.Ships));
        yards.Update();
        Hull she = state.TaskForces.SelectMany(t => t.Ships).Single(s => s.UnitIni == Forrestal && !before.Contains(s));
        ShipSpec spec = sim.Catalog.Ship(Forrestal);
        foreach (var (type, count) in CarrierWings.Aboard(spec, she))
        {
            int full = CarrierWings.Full(spec, she).Single(g => g.Aircraft == type).Count;
            int expected = sim.Catalog.Aircraft(type).Helicopter ? full : Picked().TryGetValue(type, out int n) ? n : 0;
            Assert.True(count == expected, $"{she.Name}: {count} {type} aboard, {expected} expected");
        }
        string told = state.Messages.Last(m => m.Text.Contains("commissioned")).Text;
        Assert.True(told.StartsWith($"{she.Name} commissioned at ") && told.Contains($"with the wing ordered: 21 {sim.Catalog.DisplayName("usn_f-4j")}, 10 ")
                    && told.Contains(" and her ") && told.EndsWith("Fly the rest aboard from a field."), $"the message: {told}");
        // An order of an older save (no wing): 30 %, as it was paid for.
        var old = new BuildOrder { Id = state.NextId(), SideId = us, UnitIni = Forrestal, Nation = "US", Ordered = state.Now, Started = state.Now.AddDays(-30), Days = 1 };
        state.BuildOrders.Add(old);
        before = new HashSet<Hull>(state.TaskForces.SelectMany(t => t.Ships));
        yards.Update();
        Hull older = state.TaskForces.SelectMany(t => t.Ships).Single(s => s.UnitIni == Forrestal && !before.Contains(s));
        int phantoms = CarrierWings.Full(spec, older).Single(g => g.Aircraft == "usn_f-4j").Count;
        Assert.True(CarrierWings.Aboard(spec, older).Single(g => g.Aircraft == "usn_f-4j").Count == (int)System.Math.Ceiling(phantoms * CarrierWings.NewShare - 1e-9), "an older save's order: 30 %");
        // (An order holding more than the hull delivered has room for (her wing not the one previewed): its points back.)
        Assert.True(yards.Order(entry, wing: Picked()) == null, "(a third ordered)");
        BuildOrder third = state.BuildOrders.Last();
        third.Wing["usn_f-14a"] = 2;
        third.Started = state.Now.AddDays(-third.Days - 1);
        int points = state.PointsOf(us), tomcats = 2 * yards.WingPriceOf(us, "usn_f-14a", out _);
        yards.Update();
        string back = state.Messages.Last(m => m.Text.Contains("commissioned")).Text;
        Assert.True(state.PointsOf(us) == points + tomcats && back.Contains($"Her wing has no room for 2 {sim.Catalog.DisplayName("usn_f-14a")}: {tomcats:N0} points back."), $"the refund: {back}");
        // (Ordered with no aircraft: "empty: her n SH-3H Sea King".)
        Assert.True(yards.Order(entry) == null, "(a fourth, empty)");
        BuildOrder empty = state.BuildOrders.Last();
        empty.Started = state.Now.AddDays(-empty.Days - 1);
        yards.Update();
        string bare = state.Messages.Last(m => m.Text.Contains("commissioned")).Text;
        Assert.True(bare.Contains(" empty: her ") && !bare.Contains("none") && bare.EndsWith("Fly the rest aboard from a field."), $"empty: {bare}");
        // (A helicopter of hers asked for: refused, they come free; a type the unit data lacks: priced 1, no throw.)
        Assert.True(yards.WingRefusal(entry, new Dictionary<string, int> { ["usn_sh-3h"] = 2 }) is string helo && helo.Contains("free"), "her helicopters are not bought");
        Assert.True(yards.WingPriceOf(us, "no_such_aircraft", out CatalogueEntry nothing) == 1 && nothing == null, "an unknown type: 1, no throw");
        // ((A granted carrier as before) What his superior grants costs as before, 10 % off her listed price.)
        Assert.True(yards.GrantCostOf(entry) == yards.OrderCostOf(entry) - yards.CostOf(entry) + (int)System.Math.Round(Shipyards.CostOf(sim.Catalog, entry) * 0.9),
                    $"a grant: {yards.GrantCostOf(entry)}");
        ShipyardViewModelTests.NothingLogged("a carrier bought");
    }

    // ((1.0.3, B6: LHAs sold whole) An assault ship that lifts battalions, the Tarawa:
    // full price (522), no Air wing table, delivered with her whole wing and her battalions, named in the message.
    public static void AnAssaultShipIsSoldWhole()
    {
        CampaignSim sim = ShipyardViewModelTests.NewSim();
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        state.Ranks[us] = 9;
        state.Points[us] = 20000;
        Shipyards yards = sim.Shipyards;
        CatalogueEntry tarawa = state.Definition.catalogue.Single(e => e.side == us && e.unit == "usn_lha_tarawa");
        Assert.True(state.Definition.values["usn_lha_tarawa"] == 522 && yards.CostOf(new CatalogueEntry { side = us, unit = "usn_lha_tarawa", cost = 522 }) == 522
                    && !yards.SellsWing(tarawa) && yards.WingFor(tarawa).Count == 0 && yards.CostOf(tarawa) == Shipyards.CostOf(sim.Catalog, tarawa), "the Tarawa at full price: 522");
        Assert.True(yards.Order(tarawa) == null, "(ordered)");
        BuildOrder order = state.BuildOrders.Last();
        Assert.True(order.Wing == null, "no wing on the order");
        order.Started = state.Now.AddDays(-order.Days - 1);
        var before = new HashSet<Hull>(state.TaskForces.SelectMany(t => t.Ships));
        yards.Update();
        Hull she = state.TaskForces.SelectMany(t => t.Ships).Single(s => s.UnitIni == "usn_lha_tarawa" && !before.Contains(s));
        ShipSpec spec = sim.Catalog.Ship("usn_lha_tarawa");
        int troops = state.GroundUnits.Count(g => g.ShipId == she.Id);
        string told = state.Messages.Last(m => m.Text.Contains("commissioned")).Text;
        // (Her 522 counts the battalions she lifts, the landing rule; troops come aboard where the campaign has a template for them.)
        int expected = yards.TroopsOf(tarawa).Count;
        Assert.True(CarrierWings.Missing(spec, she) == 0 && troops == expected && (expected == 0 || told.Contains($"with {troops} ") && told.Contains(" aboard")) && !told.Contains("30 %"),
                    $"whole, her battalions aboard ({troops} of {expected}): {told}");
        ShipyardViewModelTests.NothingLogged("an assault ship bought");
    }

    public static void TheShipyardSellsHerWingFromZero()
    {
        var (sim, entry) = Yard();
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        Shipyards yards = sim.Shipyards;
        state.Points[us] = 20000;
        var pictures = new ShipyardViewModelTests.Pictures(sim.Catalog);
        var model = new ProcurementViewModel(sim, pictures);
        ShipyardViewModelTests.Ticks(model, 2);
        ShipyardViewModelTests.Select(model, ShipyardViewModelTests.Rows(model).Single(r => r.Entry == entry));
        ShipyardViewModelTests.Ticks(model, 1);
        List<WingRow> rows = model.WingRows.ToList();
        Assert.True(model.WingVisibility == Visibility.Visible && rows.Where(r => !r.Helicopter).All(r => r.Count == 0 && r.Cost == "—" && r.CanPlus && !r.CanMinus)
                    && rows.Any(r => r.Helicopter && r.FreeVisibility == Visibility.Visible), "the table from 0, her helicopters free");
        WingRow f4j = rows.Single(r => r.Type == "usn_f-4j"), a7 = rows.Single(r => r.Type == "usn_a-7e"), e2 = rows.Single(r => r.Type == "usn_e-2c"), ra5 = rows.Single(r => r.Type == "usn_ra-5c");
        int pf4 = yards.WingPriceOf(us, "usn_f-4j", out _), pa7 = yards.WingPriceOf(us, "usn_a-7e", out _), pe2 = yards.WingPriceOf(us, "usn_e-2c", out _);
        Assert.True(f4j.Full == "of 21" && f4j.Each == $"{pf4:N0}" && f4j.Sub.Contains("squadrons: ") && ra5.Each == $"{yards.WingPriceOf(us, "usn_ra-5c", out _):N0}"
                    && (ra5.Sub == "not in the Shipyard list: its value") == (yards.WingPriceOf(us, "usn_ra-5c", out CatalogueEntry listed) > 0 && listed == null),
                    $"the rows: {f4j.Full} {f4j.Each} {f4j.Sub}; {ra5.Sub}");
        int carrier = yards.OrderCostOf(entry);
        bool plain = model.CardVisibility == Visibility.Collapsed;
        Assert.True(model.DetailCost == $"{carrier:N0} pts" && model.PriceLines.Last().Label == "Total" && model.PriceLines.Last().Value == $"{carrier:N0}"
                    && (!plain || model.PriceLines[0].Label == $"Carrier, empty · 50 % off {Shipyards.CostOf(sim.Catalog, entry):N0}" && model.PriceLines[0].Value == $"{carrier:N0}")
                    && model.PriceLines[model.PriceLines.Count - 2].Label.StartsWith("Air wing · 0 aircraft (+ her "), $"the price lines: {string.Join(" | ", model.PriceLines.Select(l => $"{l.Label} {l.Value}"))}");
        Assert.True(model.OrderText == $"ORDER · {carrier:N0} pts", model.OrderText);
        for (int i = 0; i < 25; i++)
            f4j.PlusCommand.Execute(null);
        for (int i = 0; i < 10; i++)
            a7.PlusCommand.Execute(null);
        for (int i = 0; i < 4; i++)
            e2.PlusCommand.Execute(null);
        ShipyardViewModelTests.Ticks(model, 1);
        int wing = 21 * pf4 + 10 * pa7 + 4 * pe2, total = carrier + wing;
        Assert.True(f4j.Count == 21 && !f4j.CanPlus && f4j.CanMinus && f4j.Cost == $"{21 * pf4:N0}" && model.WingRows.Single(r => r.Type == "usn_f-4j") == f4j,
                    $"+ stops at her 21, the row kept: {f4j.Count}");
        Assert.True(model.OrderText == $"ORDER · {total:N0} pts" && model.PriceLines.Last().Value == $"{total:N0}" && model.Header[0].Value == $"{20000 - total:N0} pts"
                    && model.PriceLines[model.PriceLines.Count - 2].Label.StartsWith("Air wing · 35 aircraft"), $"ORDER: {model.OrderText}, after {model.Header[0].Value}");
        state.Points[us] = total - 1;
        ShipyardViewModelTests.Ticks(model, 1);
        Assert.True(!model.CanOrder && model.OrderText == $"NOT ENOUGH POINTS ({total:N0} needed)" && model.Header[0].Warn, $"short: {model.OrderText}");
        state.Points[us] = 20000;
        ShipyardViewModelTests.Ticks(model, 1);
        model.OrderCommand.Execute(null);
        ShipyardViewModelTests.Ticks(model, 1);
        string names = $"21 {sim.Catalog.DisplayName("usn_f-4j")}, 10 {sim.Catalog.DisplayName("usn_a-7e")}, 4 {sim.Catalog.DisplayName("usn_e-2c")}";
        Assert.True(model.Message == $"Ordered: {yards.NameOf(entry)} with 35 aircraft of her wing ({names}), for {total:N0} points (Cancel in Requisitions gives them back within a day).",
                    $"the message: {model.Message}");
        BuildOrder order = state.BuildOrders.Last();
        Assert.True(order.UnitIni == Forrestal && order.Cost == total && order.Wing.Values.Sum() == 35 && state.PointsOf(us) == 20000 - total, $"the order: {order.Cost}");
        BuildRow building = model.Building.Single(b => b.OrderId == order.Id);
        Assert.True(building.Status.StartsWith("with 35 aircraft of her wing · arrives "), $"its row: {building.Status}");
        Assert.True(model.WingRows.Where(r => !r.Helicopter).All(r => r.Count == 0), "the table from 0 again");
        ShipyardViewModelTests.Idle(model, pictures, "the Air wing");
        ShipyardViewModelTests.NothingLogged("the Air wing");
    }
}
