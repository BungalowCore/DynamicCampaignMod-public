using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// (Custom weapons, CS-rules R3-R5) The real Shipyard window's view model
// over the real East Asia 1985 campaign, one class given pools by hand (the tests' snapshot has none): a 40-cell Mk 13 magazine of 6 + 34 missiles (a third
// allowed) and two Mk 32 tube mounts of 6 torpedoes; fits Default, Early (unlocked) and Late (three years ahead: locked for a Captain). The list's two
// prices, the detail's lines and total for standard, custom and empty weapons, the Fit row with its locked fit, CUSTOMISE → changes → ORDER (the fit
// passed to Shipyards.Order, the shown total charged), Back / another class / another fit / another tab, every editor command (step, Shift step, the wheel,
// Fill, Empty, Revert a row and a pool, Add a type, a refusal shown in the message line and put away), a class without pools, the aircraft tab
// unchanged, a Career player asking (no customise). The editor's options for the later hosts (Port holds, a spending limit) on the editor itself. The
// window with the editor open parsed and laid out by the game's Noesis at its real bounds.
internal static class CustomWeaponsShipyardTests
{
    private sealed class Pooled
    {
        public CatalogueEntry Entry;
        public ShipSpec Spec;
        public string M1, M2, M3, T1;
        public int Cost;
    }

    // The cheapest unlocked ship class of 200 points or more on the Ships tab, not at its limit, given pools; three of the snapshot's missiles and a
    // torpedo (distinct names) as its weapons. Standard value: 6 × 4 + 34 × 2 + 6 × 0.5 = 95.
    private static Pooled GivePools(CampaignSim sim)
    {
        var catalog = (SnapshotCatalog)sim.Catalog;
        Shipyards yards = sim.Shipyards;
        CatalogueEntry entry = ShipyardViewModelTests.TabOf(sim, 0)
            .Where(e => yards.Unlocked(e) && !ClassLimits.Full(sim.State, sim.Catalog, e) && yards.CostOf(e) >= 200 && yards.LoadoutsOf(e).Count == 0)
            .OrderBy(e => yards.CostOf(e)).First();
        List<string> Of(AmmoCategory category, int n) => catalog.Data.AmmoCategories.Where(c => c.Value == category && catalog.Data.Weapons.ContainsKey(c.Key) && catalog.Data.AmmoNames.ContainsKey(c.Key))
            .Select(c => c.Key).GroupBy(k => catalog.AmmoName(k)).Select(g => g.First()).OrderBy(k => k, StringComparer.Ordinal).Take(n).ToList();
        List<string> missiles = Of(AmmoCategory.Missile, 3);
        string torpedo = Of(AmmoCategory.Torpedo, 1).Single();
        Assert.True(missiles.Count == 3 && missiles.All(m => catalog.AmmoName(m) != catalog.AmmoName(torpedo)), "(three missiles and a torpedo)");
        var p = new Pooled { Entry = entry, Spec = sim.Catalog.Ship(entry.unit), M1 = missiles[0], M2 = missiles[1], M3 = missiles[2], T1 = torpedo, Cost = yards.CostOf(entry) };
        ShipSpec spec = p.Spec;
        Dictionary<string, int> guns = spec.Ammo.Where(a => catalog.AmmoCategory(a.Key) == AmmoCategory.Gun).ToDictionary(a => a.Key, a => a.Value);
        Dictionary<string, int> Load(params (string, int)[] rounds)
        {
            var load = new Dictionary<string, int>(guns);
            foreach (var (w, n) in rounds)
                load[w] = n;
            return load;
        }
        StorePool Mag(string allowed, params (string, int)[] standard) =>
            new StorePool { Id = "Mag", Kind = PoolKind.Magazine, System = "Mk 13", Sections = { "WeaponSystem1" }, Cells = 40, Standard = standard.ToList(), Allowed = { allowed } };
        StorePool Tubes() => new StorePool { Id = "Tubes", Kind = PoolKind.Launcher, System = "Mk 32", Sections = { "WeaponSystem4", "WeaponSystem5" }, Cells = 6, Standard = { (p.T1, 6) } };
        spec.DefaultLoadout = "Default";
        spec.Ammo = Load((p.M1, 6), (p.M2, 34), (p.T1, 6));
        spec.Loadouts.Clear();
        spec.Loadouts.Add(new ShipLoadout { Name = "Default", Ammo = Load((p.M1, 6), (p.M2, 34), (p.T1, 6)) });
        spec.Loadouts.Add(new ShipLoadout { Name = "Early", Ammo = Load((p.M1, 4), (p.M2, 36), (p.T1, 6)) });
        spec.Loadouts.Add(new ShipLoadout { Name = "Late", Year = sim.State.Definition.start.Year + 3, Ammo = Load((p.M3, 6), (p.M2, 34), (p.T1, 6)) });
        spec.Pools.Clear();
        spec.Pools["Default"] = new List<StorePool> { Mag(p.M3, (p.M1, 6), (p.M2, 34)), Tubes() };
        spec.Pools["Early"] = new List<StorePool> { Mag(p.M3, (p.M1, 4), (p.M2, 36)), Tubes() };
        spec.Pools["Late"] = new List<StorePool> { Mag(p.M1, (p.M3, 6), (p.M2, 34)), Tubes() };
        spec.RoundPrice.Clear();
        spec.RoundPrice[p.M1] = 4;
        spec.RoundPrice[p.M2] = 2;
        spec.RoundPrice[p.M3] = 5.5;
        spec.RoundPrice[p.T1] = 0.5;
        Assert.True(Fits.StandardValue(spec, "Default") == 95 && yards.EmptyCostOf(entry) == p.Cost - 95 && yards.OrderCostOf(entry) == p.Cost,
                    $"(the class: {Fits.StandardValue(spec, "Default")} of weapons, {yards.EmptyCostOf(entry)} empty, {yards.OrderCostOf(entry)} standard of {p.Cost})");
        return p;
    }

    private static StoresPoolGroup Group(ProcurementViewModel model, string pool) => model.Editor.Groups.Single(g => g.PoolId == pool);
    private static StoresRow Row(ProcurementViewModel model, string pool, string weapon) => Group(model, pool).Rows.Single(r => r.Weapon == weapon);
    private static int Points(string text) => int.Parse(new string(text.Where(char.IsDigit).ToArray()));
    private static string Line(ProcurementViewModel model, string label) => model.PriceLines.Single(l => l.Label.StartsWith(label)).Value;

    private static void Shift(bool held) => StoresEditor.ShiftHeld = () => held;

    public static void TheShipyardSellsAShipEmptyAndItsWeaponsRoundByRound()
    {
        CampaignSim sim = ShipyardViewModelTests.NewSim();
        CampaignState state = sim.State;
        Shipyards yards = sim.Shipyards;
        IUnitCatalog catalog = sim.Catalog;
        string us = state.PlayerSideId;
        Pooled p = GivePools(sim);
        StorePool mag = Fits.Pool(p.Spec, "Default", "Mag");
        var pictures = new ShipyardViewModelTests.Pictures(catalog);
        var model = new ProcurementViewModel(sim, pictures);
        DateTime clock = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        StoresEditor.Clock = () => clock;
        Shift(false);
        try
        {
            ShipyardViewModelTests.Ticks(model, 2);
            int empty = p.Cost - 95;

            // --- The list: EMPTY in sand beside STANDARD, a class without pools Standard only ---------------------------------------------------
            Assert.True(model.CostHead == "STANDARD" && model.EmptyHeadVisibility == Visibility.Visible && model.EmptyWidth.Value == 64, $"the heads: {model.CostHead}");
            ShipyardRow row = ShipyardViewModelTests.Rows(model).Single(r => r.Entry == p.Entry);
            Assert.True(row.Empty == $"{empty:N0}" && row.Cost == $"{p.Cost:N0}" && row.TwoPrices && row.EmptyWidth.Value == 64, $"the pooled class: {row.Empty} / {row.Cost}");
            ShipyardRow plain = ShipyardViewModelTests.Rows(model).First(r => r.Entry != p.Entry && !Fits.HasAnyPools(catalog.Ship(r.Entry.unit)) && yards.Unlocked(r.Entry));
            Assert.True(plain.Empty == "" && plain.Cost == $"{yards.OrderCostOf(plain.Entry):N0}" && plain.TwoPrices, $"a class without pools: '{plain.Empty}' / {plain.Cost}");
            model.EmptySortCommand.Execute(null);
            Assert.True(model.EmptyTag == "up" && model.CostTag == "", "sorted by the empty price");
            model.ClassSortCommand.Execute(null);

            // --- The detail, standard weapons ----------------------------------------------------------------------------------------------------
            ShipyardViewModelTests.Select(model, row);
            Assert.True(model.DetailCost == $"{empty:N0} pts empty", $"the price by the name: {model.DetailCost}");
            Assert.True(model.FitVisibility == Visibility.Visible && model.FitChoices.Select(c => c.Name).SequenceEqual(new[] { "Default", "Early", $"Late ({state.Definition.start.Year + 3})" })
                        && model.FitChoices[0].On && model.FitChoices.Count(c => c.On) == 1, $"the Fit row: {string.Join(", ", model.FitChoices.Select(c => c.Name))}");
            FitChoice late = model.FitChoices[2];
            Assert.True(!late.Unlocked && late.Opacity < 1 && late.Lock.StartsWith("at ") && late.Tip == $"Unlocks {late.Lock}" && late.LockVisibility == Visibility.Visible,
                        $"Late locked: {late.Lock} ({late.Tip})");
            Assert.True(model.CardVisibility == Visibility.Visible && model.CardTitle == "Standard weapons" && !model.CardCustom && model.CardPoints == "95 pts", $"the card: {model.CardTitle} {model.CardPoints}");
            Assert.True(model.Runs.Select(r => r.Text).SequenceEqual(new[] { $"{catalog.AmmoName(p.M1)} × 6", $"{catalog.AmmoName(p.M2)} × 34", $"{catalog.AmmoName(p.T1)} × 6" })
                        && model.Runs.All(r => r.Delta == "") && model.Runs.Last().Last, $"its line: {string.Join(" · ", model.Runs.Select(r => r.Text))}");
            Assert.True(model.PriceLines.Select(l => l.Label).SequenceEqual(new[] { "Hull, empty", "Weapons", "Total" }) && Line(model, "Hull") == $"{empty:N0}" && Line(model, "Weapons") == "95"
                        && Line(model, "Total") == $"{p.Cost:N0}" && model.PriceLines.Last().Total, "Hull, empty / Weapons / Total");
            Assert.True(model.OrderText == $"ORDER · {p.Cost:N0} pts" && model.CustomiseVisibility == Visibility.Visible && model.StandardVisibility == Visibility.Collapsed
                        && model.EditingVisibility == Visibility.Collapsed && !model.DetailLines.Any(l => l.Label == "WEAPONS"), $"ORDER: {model.OrderText}");
            late.Command.Execute(null);
            Assert.True(model.FitChoices[0].On && !model.FitChoices[2].On, "a locked fit can't be picked");

            // --- ORDER without customising: the standard weapons, exactly as before --------------------------------------------------------------
            int before = state.PointsOf(us);
            model.OrderCommand.Execute(null);
            BuildOrder standardOrder = state.BuildOrders.Last();
            Assert.True(standardOrder.UnitIni == p.Entry.unit && standardOrder.Fit == null && standardOrder.Cost == p.Cost && state.PointsOf(us) == before - p.Cost,
                        $"ordered standard: {model.Message}");
            // (The requisition says what she carries; a ship without pools as before.)
            Assert.True(model.Building.Single(b => b.OrderId == standardOrder.Id).Status.StartsWith("standard weapons · arrives ")
                        && model.Building.Where(b => b.OrderId != standardOrder.Id).All(b => !b.Status.Contains("weapons")), $"its row: {model.Building.Single(b => b.OrderId == standardOrder.Id).Status}");
            model.Building.Single(b => b.OrderId == standardOrder.Id).CancelCommand.Execute(null);
            Assert.True(state.PointsOf(us) == before, "(cancelled)");

            // --- CUSTOMISE WEAPONS: the class list turns into the editor ---------------------------------------------------------------------
            model.CustomiseCommand.Execute(null);
            Assert.True(model.Customising && model.CatalogueVisibility == Visibility.Collapsed && model.EditorVisibility == Visibility.Visible
                        && model.EditorTitle == $"Weapons · {yards.NameOf(p.Entry)} · Default fit" && model.EditingVisibility == Visibility.Visible && model.CustomiseVisibility == Visibility.Collapsed,
                        $"editing: {model.EditorTitle}");
            Assert.True(model.Editor.Groups.Select(g => g.Title).SequenceEqual(new[] { "Mk 13", "Mk 32" }) && Group(model, "Mag").Summary == "one magazine · 40 of 40 cells"
                        && Group(model, "Tubes").Summary == "2 mounts · 6 of 6 rounds", $"the groups: {string.Join(", ", model.Editor.Groups.Select(g => $"{g.Title} {g.Summary}"))}");
            Assert.True(Group(model, "Mag").Rows.Select(r => r.Weapon).SequenceEqual(new[] { p.M1, p.M2 }) && Group(model, "Mag").AddChoices.Single().Weapon == p.M3
                        && Group(model, "Mag").AddChoices[0].Price == "5.5" && Group(model, "Mag").AddVisibility == Visibility.Visible && Group(model, "Tubes").AddVisibility == Visibility.Collapsed,
                        "the rows, the other weapon allowed in Add ammunition type");
            StoresRow m1 = Row(model, "Mag", p.M1), m2 = Row(model, "Mag", p.M2), t1 = Row(model, "Tubes", p.T1);
            Assert.True(m1.Rounds == "6" && m1.Most == "(6)" && m1.Room == "6 cells" && m1.Price == "4.0" && m1.StepColumn == 3 && !m1.Differs && m1.DotVisibility == Visibility.Hidden
                        && t1.StepColumn == 2 && t1.Room == "6 of 6" && t1.Price == "0.5" && m2.Most == "(34)",
                        $"a row: {m1.Rounds} {m1.Most} {m1.Room} {m1.Price}; the tubes' under ON MOUNT");
            Assert.True(m1.InfoVisibility == (pictures.HasReference(p.M1) ? Visibility.Visible : Visibility.Collapsed), "the (i) only where the game has a reference");
            if (m1.InfoCommand != null)
            {
                m1.InfoCommand.Execute(null);
                Assert.True(pictures.Opened.Last() == p.M1, "the game's reference on the weapon");
            }
            ShipyardViewModelTests.Idle(model, pictures, "the editor open");

            // --- A refusal: not made, its sentence in the editor's status place (under its title, outside the scroll) a few seconds ------------
            Assert.True(model.Editor.StatusVisibility == Visibility.Hidden, "the status place kept, empty");
            m1.PlusCommand.Execute(null);
            string noRoom = Fits.NoRoomText(catalog, mag, p.M1, 6);
            Assert.True(m1.Rounds == "6" && model.Editor.Status == noRoom && model.Editor.StatusVisibility == Visibility.Visible && model.Message != noRoom && model.CustomFit == null,
                        $"refused: {model.Editor.Status}");
            clock = clock.AddSeconds(2);
            ShipyardViewModelTests.Ticks(model, 1);
            Assert.True(model.Editor.Status == noRoom, "still shown");
            clock = clock.AddSeconds(StoresEditor.StatusSeconds);
            ShipyardViewModelTests.Ticks(model, 1);
            Assert.True(model.Editor.Status == "" && model.Editor.StatusVisibility == Visibility.Hidden, "put away");

            // --- − and +: the pane follows -----------------------------------------------------------------------------------------------------
            m2.MinusCommand.Execute(null);
            m1.PlusCommand.Execute(null);
            Assert.True(m1.Rounds == "7" && m2.Rounds == "33" && m1.Differs && m1.DotVisibility == Visibility.Visible && m1.RevertVisibility == Visibility.Visible
                        && Group(model, "Mag").Differs && Group(model, "Mag").RevertVisibility == Visibility.Visible && m1.Room == "7 cells", "stepped");
            ShipFit custom = model.CustomFit;
            int total = yards.OrderCostOf(p.Entry, "Default", 1, custom);
            Assert.True(custom != null && model.CardCustom && model.CardTitle == "Custom weapons" && model.CardPoints == "97 pts" && total == empty + 97, $"the card: {model.CardTitle} {model.CardPoints}");
            Assert.True(model.Runs[0].Text == $"{catalog.AmmoName(p.M1)} × 7" && model.Runs[0].Delta == "+1" && model.Runs[0].Plus && model.Runs[1].Delta == "−1" && !model.Runs[1].Plus
                        && model.Runs[2].Delta == "", $"the line: {string.Join(" · ", model.Runs.Select(r => r.Text + r.Delta))}");
            Assert.True(Line(model, "Weapons") == "97" && model.PriceLines[1].Label == "Weapons · standard 95" && Line(model, "Hull") == $"{empty:N0}" && Line(model, "Total") == $"{total:N0}"
                        && model.DetailCost == $"{empty:N0} pts empty" && model.OrderText == $"ORDER · {total:N0} pts"
                        && model.Header[0].Value == ShipyardList.Points(state.PointsOf(us) - total), $"the total: {model.OrderText}, {model.Header[0].Value}");

            // --- Shift: by ten, clamped to what fits; refused only when nothing would change ---------------------------------------------------
            Shift(true);
            m2.MinusCommand.Execute(null);
            m1.PlusCommand.Execute(null);
            Assert.True(m2.Rounds == "23" && m1.Rounds == "17", $"Shift: {m1.Rounds} / {m2.Rounds}");
            m1.PlusCommand.Execute(null);
            Assert.True(m1.Rounds == "17" && model.Editor.Status == Fits.NoRoomText(catalog, mag, p.M1, 17), $"Shift with no room left: {model.Editor.Status}");
            model.Editor.SetRounds("Mag", p.M1, 12);
            m1.PlusCommand.Execute(null);
            Assert.True(m1.Rounds == "17", $"Shift past the room: clamped to the most that fits ({m1.Rounds})");
            t1.MinusCommand.Execute(null);
            Assert.True(t1.Rounds == "0", $"Shift below zero: clamped to 0 ({t1.Rounds})");
            t1.MinusCommand.Execute(null);
            Assert.True(t1.Rounds == "0" && model.Editor.Status == Fits.BelowZeroText, "at 0: refused");
            Shift(false);
            Group(model, "Tubes").FillCommand.Execute(null);
            // The wheel over the number: the same steps.
            Assert.True(model.Editor.Wheel(m2, up: false) && m2.Rounds == "22" && m2.Most == "(23)" && m1.Most == "(18)", $"the wheel: {m2.Rounds} {m2.Most}");
            Shift(true);
            Assert.True(model.Editor.Wheel(m2, up: false) && m2.Rounds == "12", "the wheel with Shift");
            Shift(false);
            model.Editor.Wheel(m2, up: true);

            // --- R, a pool's Revert, Empty and Fill -----------------------------------------------------------------------------------------------
            m1.RevertCommand.Execute(null);
            Assert.True(m1.Rounds == "6" && !m1.Differs && m1.RevertVisibility == Visibility.Hidden && Group(model, "Mag").Differs, "R: the row back");
            Group(model, "Mag").RevertCommand.Execute(null);
            Assert.True(m1.Rounds == "6" && m2.Rounds == "34" && !Group(model, "Mag").Differs && Group(model, "Mag").RevertVisibility == Visibility.Collapsed && model.CustomFit == null
                        && model.CardTitle == "Standard weapons", "Revert: the pool back, the standard weapons again");
            Group(model, "Tubes").EmptyCommand.Execute(null);
            Assert.True(t1.Rounds == "0" && t1.Room == "—" && Group(model, "Tubes").Summary == "2 mounts · 0 of 6 rounds" && model.CardPoints == "92 pts", $"Empty: {Group(model, "Tubes").Summary}");
            Group(model, "Tubes").FillCommand.Execute(null);
            Assert.True(t1.Rounds == "6" && Group(model, "Tubes").Summary == "2 mounts · 6 of 6 rounds" && model.CustomFit == null, "Fill");

            // --- Add ammunition type: the other weapon at 0, then loaded --------------------------------------------------------------------
            StoresPoolGroup magGroup = Group(model, "Mag");
            magGroup.SelectedAdd = magGroup.AddChoices[0];
            Assert.True(magGroup.PlaceholderVisibility == Visibility.Collapsed, "picked");
            magGroup.AddCommand.Execute(null);
            StoresRow m3 = Row(model, "Mag", p.M3);
            Assert.True(m3.Rounds == "0" && magGroup.AddChoices.Count == 0 && magGroup.AddVisibility == Visibility.Collapsed && magGroup.SelectedAdd == null && model.CustomFit == null,
                        "added at 0");
            m3.PlusCommand.Execute(null);
            Assert.True(m3.Rounds == "0" && model.Editor.Status == Fits.NoRoomText(catalog, mag, p.M3, 0), $"no room for it: {model.Editor.Status}");
            Shift(true);
            m2.MinusCommand.Execute(null);
            m3.PlusCommand.Execute(null);
            Shift(false);
            Assert.True(m2.Rounds == "24" && m3.Rounds == "10" && m3.Differs && model.CardPoints == "130 pts", $"loaded: {model.CardPoints}");
            Assert.True(!model.Editor.AddType("Mag", p.T1) && model.Editor.Status == Fits.NotAllowedText(catalog, mag, p.T1), $"not allowed: {model.Editor.Status}");

            // --- ORDER: the fit passed to Shipyards.Order, the shown total charged ------------------------------------------------------------
            custom = model.CustomFit;
            total = yards.OrderCostOf(p.Entry, "Default", 1, custom);
            Assert.True(model.OrderText == $"ORDER · {total:N0} pts" && total == empty + 130, $"its price: {model.OrderText}");
            before = state.PointsOf(us);
            model.OrderCommand.Execute(null);
            BuildOrder placed = state.BuildOrders.Last();
            Assert.True(placed.UnitIni == p.Entry.unit && placed.Fit != null && Fits.Same(p.Spec, "Default", placed.Fit, custom) && placed.Fit.Of("Mag", p.M3) == 10
                        && placed.Cost == total && state.PointsOf(us) == before - total && model.Message.StartsWith("Ordered: ") && model.Message.Contains("(custom weapons)"),
                        $"ordered: {model.Message}");
            Assert.True(model.Customising && model.CustomFit != null, "the editor stays, the weapons kept");
            Assert.True(model.Building.Single(b => b.OrderId == placed.Id).Status.StartsWith("custom weapons · "), $"its row: {model.Building.Single(b => b.OrderId == placed.Id).Status}");

            // --- The whole ship: Empty, then Standard weapons -------------------------------------------------------------------------------
            model.EmptyWeaponsCommand.Execute(null);
            Assert.True(model.CardPoints == "0 pts" && Line(model, "Total") == $"{empty:N0}" && model.Runs.Any(r => r.Delta == "−6") && model.Editor.Groups.All(g => g.Rows.All(r => r.Rounds == "0")),
                        $"empty: {Line(model, "Total")}");
            model.StandardWeaponsCommand.Execute(null);
            Assert.True(model.CustomFit == null && model.CardTitle == "Standard weapons" && Line(model, "Total") == $"{p.Cost:N0}" && m1.Rounds == "6", "standard weapons");

            // --- Another fit while customising: from its standard weapons ------------------------------------------------------------------------
            m1.MinusCommand.Execute(null);
            Assert.True(model.CustomFit != null, "(changed)");
            model.FitChoices.Single(c => c.Name == "Early").Command.Execute(null);
            Assert.True(model.Customising && model.EditorTitle.EndsWith("· Early fit") && model.CustomFit == null && Row(model, "Mag", p.M1).Rounds == "4"
                        && Row(model, "Mag", p.M2).Rounds == "36" && model.CardPoints == $"{Fits.StandardValue(p.Spec, "Early")} pts" && model.FitChoices.Single(c => c.On).Name == "Early",
                        $"Early: {model.EditorTitle}");
            model.FitChoices.Single(c => c.Name == "Default").Command.Execute(null);

            // --- Back keeps the custom weapons; CUSTOMISE again finds them; Standard weapons drops them --------------------------------------
            Row(model, "Mag", p.M1).MinusCommand.Execute(null);
            model.BackCommand.Execute(null);
            Assert.True(!model.Customising && model.CatalogueVisibility == Visibility.Visible && model.EditorVisibility == Visibility.Collapsed && model.CustomFit != null
                        && model.CardTitle == "Custom weapons" && model.StandardVisibility == Visibility.Visible && model.CustomiseVisibility == Visibility.Visible
                        && model.Editor.Groups.Count == 0, "back: kept");
            int kept = yards.OrderCostOf(p.Entry, "Default", 1, model.CustomFit);
            Assert.True(model.OrderText == $"ORDER · {kept:N0} pts" && kept == p.Cost - 4, $"ORDER with them: {model.OrderText}");
            ShipyardViewModelTests.Idle(model, pictures, "back, custom weapons kept");
            model.CustomiseCommand.Execute(null);
            Assert.True(model.Customising && Row(model, "Mag", p.M1).Rounds == "5" && Row(model, "Mag", p.M1).Differs, "customise again: the kept weapons");
            model.BackCommand.Execute(null);
            model.StandardWeaponsCommand.Execute(null);
            Assert.True(model.CustomFit == null && model.CardTitle == "Standard weapons" && model.StandardVisibility == Visibility.Collapsed, "Standard weapons with the editor closed");
            // The window closed while customising: out of the editor, as Back, the custom weapons kept.
            model.CustomiseCommand.Execute(null);
            Row(model, "Mag", p.M1).MinusCommand.Execute(null);
            model.Closed();
            ShipyardViewModelTests.Ticks(model, 1);
            Assert.True(!model.Customising && model.CatalogueVisibility == Visibility.Visible && model.CustomFit != null && model.CardTitle == "Custom weapons", "closed: back, kept");
            model.StandardWeaponsCommand.Execute(null);

            // --- Another class drops them; a class without pools: no Empty price, no customise ----------------------------------------------------
            model.CustomiseCommand.Execute(null);
            Row(model, "Mag", p.M1).MinusCommand.Execute(null);
            model.BackCommand.Execute(null);
            Assert.True(model.CustomFit != null, "(custom weapons kept)");
            ShipyardViewModelTests.Select(model, ShipyardViewModelTests.Rows(model).Single(r => r.Entry == plain.Entry));
            Assert.True(model.CustomFit == null && model.CardVisibility == Visibility.Collapsed && model.PriceLines.Count == 0 && model.DetailCost == $"{yards.OrderCostOf(plain.Entry, yards.BestLoadout(plain.Entry), 1):N0} pts"
                        && model.DetailLines.Any(l => l.Label == "WEAPONS"), $"a class without pools: {model.DetailCost}");
            model.CustomiseCommand.Execute(null);
            Assert.True(!model.Customising && model.CatalogueVisibility == Visibility.Visible, "nothing to customise");
            ShipyardViewModelTests.Select(model, ShipyardViewModelTests.Rows(model).Single(r => r.Entry == p.Entry));
            Assert.True(model.CardTitle == "Standard weapons" && model.OrderText == $"ORDER · {p.Cost:N0} pts", "back on the class: standard weapons");

            // --- Another tab while customising drops them; the Aircraft and Amphibious tabs as before ---------------------------------------------
            model.CustomiseCommand.Execute(null);
            Row(model, "Mag", p.M1).MinusCommand.Execute(null);
            model.Tabs.Items[1].Command.Execute(null);
            ShipyardViewModelTests.Ticks(model, 1);
            Assert.True(!model.Customising && model.CustomFit == null && model.CatalogueVisibility == Visibility.Visible, "another tab: dropped");
            Assert.True(model.CostHead == "COST" && model.EmptyHeadVisibility == Visibility.Collapsed && model.EmptyWidth.Value == 0
                        && ShipyardViewModelTests.Rows(model).All(r => r.Empty == "" && !r.TwoPrices && r.Cost.EndsWith(" each")) && model.CardVisibility == Visibility.Collapsed
                        && model.FitVisibility == Visibility.Collapsed, "the aircraft as before");
            model.Tabs.Items[2].Command.Execute(null);
            Assert.True(model.CostHead == "COST" && ShipyardViewModelTests.Rows(model).All(r => r.Empty == "" && !r.TwoPrices) && model.CardVisibility == Visibility.Collapsed
                        && model.FitVisibility == Visibility.Collapsed, "the assault ships as before");
            model.Tabs.Items[0].Command.Execute(null);
            Assert.True(model.CostHead == "STANDARD" && ShipyardViewModelTests.Rows(model).Single(r => r.Entry == p.Entry).Empty == $"{empty:N0}", "ships again");
            ShipyardViewModelTests.Idle(model, pictures, "ships again");
            ShipyardViewModelTests.NothingLogged("the custom weapons' run");
        }
        finally
        {
            StoresEditor.Clock = () => DateTime.UtcNow;
            Shift(false);
        }
    }

    // ---- Career below the theatre post: he asks, the screen as today (standard weapons, no customise) ----

    public static void ACareerPlayerAskingHasNoCustomWeapons()
    {
        CampaignSim sim = ShipyardViewModelTests.NewSim(career: true, rank: 0);
        CampaignState state = sim.State;
        state.Command.Sync(state);
        CommandNode post = state.Command.Nodes.First(n => n.Level == CommandLevel.TaskForce && state.TaskForces.Any(t => t.Id == n.MoverId && t.Ships.Count > 1 && t.Convoy == null && state.IsPlayerSide(t.SideId)));
        Assert.True(Career.SetPlayerNode(state, post, tell: false) == null && Career.Asks(state), "(a Captain's post: he asks)");
        foreach (CatalogueEntry e in ShipyardViewModelTests.TabOf(sim, 0))
            if (!Fits.HasAnyPools(sim.Catalog.Ship(e.unit)))
            {
                ShipSpec spec = sim.Catalog.Ship(e.unit);
                // (Every ship class given a pool of its first missile, so whatever he may ask for has one.)
                string missile = spec.Ammo.Keys.FirstOrDefault(k => sim.Catalog.AmmoCategory(k) == AmmoCategory.Missile);
                if (missile == null)
                    continue;
                spec.Pools[spec.DefaultLoadout] = new List<StorePool> { new StorePool { Id = "Mag", Kind = PoolKind.Magazine, System = "Mag", Cells = spec.Ammo[missile], Standard = { (missile, spec.Ammo[missile]) } } };
                spec.RoundPrice[missile] = 1;
            }
        var model = new ProcurementViewModel(sim, new ShipyardViewModelTests.Pictures(sim.Catalog));
        ShipyardViewModelTests.Ticks(model, 2);
        Assert.True(model.CostHead == "COST" && model.EmptyHeadVisibility == Visibility.Collapsed && ShipyardViewModelTests.Rows(model).All(r => r.Empty == "" && !r.TwoPrices), "COST alone");
        foreach (ShipyardRow row in ShipyardViewModelTests.Rows(model).Where(r => r.Asked != null && !r.Asked.Aircraft).Take(6))
        {
            row.SelectCommand.Execute(null);
            Assert.True(model.CardVisibility == Visibility.Collapsed && model.FitVisibility == Visibility.Collapsed && model.PriceLines.Count == 0 && !model.DetailCost.Contains("empty"),
                        $"{row.Name}: as today");
            model.CustomiseCommand.Execute(null);
            Assert.True(!model.Customising && model.CatalogueVisibility == Visibility.Visible, $"{row.Name}: no customise");
        }
        ShipyardViewModelTests.NothingLogged("asking");
    }

    // ---- The editor's options for the later hosts: Port holds (Refits) and a spending limit (Career) ----

    public static void TheEditorsPortHoldsColumnAndSpendingLimit()
    {
        CampaignSim sim = ShipyardViewModelTests.NewSim();
        Pooled p = GivePools(sim);
        IUnitCatalog catalog = sim.Catalog;
        DateTime clock = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        StoresEditor.Clock = () => clock;
        Shift(false);
        try
        {
            // --- Port holds: a column, its text and its state per row ----------------------------------------------------------------------------
            var refits = new StoresEditor(catalog);
            refits.Load(p.Spec, "Default", null, null);
            Assert.True(refits.PortVisibility == Visibility.Collapsed && refits.PortColumn.Value == 0 && refits.RoomColumn.Value == 72 && refits.Groups[0].Rows.All(r => r.Port == "" && r.PortColumn.Value == 0 && r.RoomColumn.Value == 72), "no column by default");
            refits.PortHolds = w => w == p.M1 ? ("42 anti-ship", StoresHold.Good) : w == p.M2 ? ("2 anti-air", StoresHold.Short) : ("64 torpedoes", StoresHold.Plain);
            var baseline = Fits.Standard(p.Spec, "Default");
            baseline.Pools["Mag"][p.M1] = 4;
            baseline.Pools["Mag"][p.M2] = 30;
            refits.Load(p.Spec, "Default", baseline, baseline);
            StoresRow m1 = refits.Groups[0].Rows.Single(r => r.Weapon == p.M1), m2 = refits.Groups[0].Rows.Single(r => r.Weapon == p.M2), t1 = refits.Groups[1].Rows.Single();
            // ((Custom weapons, the Refits tab) PORT HOLDS 108 wide, ROOM 56 beside it (72 without): the name's place in the narrowest base window.)
            Assert.True(refits.PortVisibility == Visibility.Visible && refits.PortColumn.Value == 108 && m1.PortColumn.Value == 108 && refits.RoomColumn.Value == 56 && m1.RoomColumn.Value == 56, "the column");
            Assert.True(m1.Port == "42 anti-ship" && m1.Hold == StoresHold.Good && m2.Port == "2 anti-air" && m2.Hold == StoresHold.Short && t1.Hold == StoresHold.Plain, "its rows");
            Assert.True(m1.Rounds == "4" && !m1.Differs, "started from her own fit, the dots against it");
            refits.Step("Mag", p.M1, 1);
            Assert.True(m1.Differs && refits.RevertShip() && m1.Rounds == "4" && refits.Groups[0].Rows.All(r => !r.Differs), "Revert the ship: back to her own fit");
            Assert.True(refits.StatusVisibility == Visibility.Hidden, "(its status place, nothing in it: its height kept)");
            Assert.True(refits.Step("Mag", p.M1, -10) && m1.Rounds == "0", "Shift −: clamped to 0");
            refits.Step("Mag", p.M1, -1);
            Assert.True(refits.Status == Fits.BelowZeroText && refits.StatusVisibility == Visibility.Visible, $"below zero: {refits.Status}");
            clock = clock.AddSeconds(StoresEditor.StatusSeconds + 1);
            refits.Refresh();
            Assert.True(refits.Status == "" && refits.StatusVisibility == Visibility.Hidden, "put away");

            // --- A spending limit: + stops when the points are spent -------------------------------------------------------------------------
            // (A budget of 102; the rest worth 74.5 (6 × 4 + 24 × 2 + 5 × 0.5), shown as 75: five 5.5-point rounds make 102.0, in, though a screen's own
            // (102 − 75) / 5.5 says four; a sixth 107.5, out. Fits.Affordable decides, by Value's rounding.)
            var career = new StoresEditor(catalog) { SpendMost = () => 102, SpendRefusal = (value, most) => $"That costs {value} points: the budget is {most}." };
            string refused = null;
            career.Refused += r => refused = r;
            career.Load(p.Spec, "Default", null, null);
            Assert.True(career.Value == 95, "(standard: 95)");
            Assert.True(career.SetRounds("Mag", p.M2, 24) && career.SetRounds("Tubes", p.T1, 5) && career.Value == 75, "fewer rounds: always");
            career.AddType("Mag", p.M3);
            StoresRow m3 = career.Groups[0].Rows.Single(r => r.Weapon == p.M3);
            Assert.True(m3.Most == "(5)" && Fits.Affordable(p.Spec, "Default", career.Fit, "Mag", p.M3, 102) == 5, $"the most the points buy, at the edge: {m3.Most}");
            Assert.True(career.Step("Mag", p.M3, StoresEditor.ShiftStep) && m3.Rounds == "5" && career.Value == 102, $"Shift +10: clamped to what the points buy ({m3.Rounds}, {career.Value})");
            Assert.True(!career.Step("Mag", p.M3, 1) && refused == "That costs 108 points: the budget is 102." && career.Status == refused && m3.Rounds == "5", $"the budget spent: + stops ({refused})");
            Assert.True(!career.Step("Mag", p.M3, StoresEditor.ShiftStep) && m3.Rounds == "5", "Shift + with nothing left: refused");
            Assert.True(!career.FillPool("Mag") && career.Value == 102, $"Fill over the budget: refused ({career.Value})");
            Assert.True(career.Step("Mag", p.M3, -1) && career.Value == 97 && m3.Most == "(5)", "fewer: always");
            Assert.True(career.EmptyShip() && career.Value == 0 && career.Standard() && career.Value == 95, "the whole ship");

            // --- The wheel: steps a number only in a gesture begun on one (StoresWheel) ---------------------------------------------------------
            StoresWheel.Reset();
            Assert.True(!StoresWheel.Steps(onNumber: false, 1000) && !StoresWheel.Steps(onNumber: true, 1100) && !StoresWheel.Steps(onNumber: true, 1200),
                        "a list scroll passing over a number: not stepped");
            Assert.True(StoresWheel.Steps(onNumber: true, 1200 + StoresWheel.GesturePauseMs) && StoresWheel.Steps(onNumber: true, 1700) && !StoresWheel.Steps(onNumber: false, 1800),
                        "a gesture begun on a number: stepped while on it");
            StoresWheel.Reset();
            ShipyardViewModelTests.NothingLogged("the options");
        }
        finally
        {
            StoresEditor.Clock = () => DateTime.UtcNow;
        }
    }

    // ---- The later hosts: the editor's templates load and lay out in the base screen's and the Career setup's resource scopes ----

    // The base screen's own root resources (StripStyles), the editor's dictionary on an inner element, the
    // editor with Port holds (Refits); the Career setup's own root resources (its own GameButton, RowButton...), StripStyles on an inner element and the
    // editor's dictionary inside that, the editor with a spending limit (the builder). Each parsed, laid out at a width such a tab may have, checked.
    public static void TheEditorLoadsInTheBaseScreenAndTheCareerSetup()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string RootResources(string file)
        {
            System.Xml.Linq.XElement root = System.Xml.Linq.XDocument.Parse(Read(file)).Root;
            System.Xml.Linq.XElement resources = root.Elements().First(e => e.Name.LocalName == "Grid.Resources");
            return string.Concat(resources.Nodes().Select(n => n.ToString()));
        }
        CampaignSim sim = ShipyardViewModelTests.NewSim();
        Pooled p = GivePools(sim);
        const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";
        const string Editor = "<Grid><Grid.Resources><!-- include: StoresEditor.xaml --></Grid.Resources><Grid.RowDefinitions><RowDefinition Height=\"Auto\"/><RowDefinition Height=\"*\"/></Grid.RowDefinitions>"
                              + "<ContentControl x:Name=\"StoresStatusPlace\" Content=\"{Binding}\" ContentTemplate=\"{StaticResource StoresStatus}\" Focusable=\"False\"/>"
                              + "<ScrollViewer Grid.Row=\"1\" Style=\"{StaticResource ColumnScroll}\"><ContentControl x:Name=\"StoresEditorPlace\" Content=\"{Binding}\" ContentTemplate=\"{StaticResource StoresEditor}\" Focusable=\"False\"/></ScrollViewer></Grid>";
        var refits = new StoresEditor(sim.Catalog) { PortHolds = w => ("42 anti-ship", StoresHold.Good) };
        var career = new StoresEditor(sim.Catalog) { SpendMost = () => 120, SpendRefusal = (v, m) => $"That costs {v} points: the budget is {m}." };
        foreach (var (name, xaml, editor, width) in new[]
                 {
                     ("the base screen", $"<Grid {Ns} Width=\"760\" Height=\"538\"><Grid.Resources>{RootResources("BaseScreen.xaml")}</Grid.Resources>{Editor}</Grid>", refits, 760.0),
                     ("the Career setup", $"<Grid {Ns} Width=\"900\" Height=\"538\"><Grid.Resources>{RootResources("CareerSetup.xaml")}</Grid.Resources>"
                                          + $"<Grid><Grid.Resources><!-- include: StripStyles.xaml --></Grid.Resources>{Editor}</Grid></Grid>", career, 900.0),
                 })
        {
            editor.Load(p.Spec, "Default", null, null);
            editor.SetRounds("Mag", p.M2, 30);
            editor.Step("Mag", p.M1, 1);
            editor.SetRounds("Mag", p.M1, 99);
            var root = (FrameworkElement)GUI.ParseXaml(XamlInclude.Expand(xaml, Read));
            Assert.True(root != null, $"{name}: parsed");
            root.DataContext = editor;
            View view = GUI.CreateView(root);
            view.SetSize((int)width, 538);
            double time = 0;
            Layout.Settle(view, root, ref time);
            Layout.Check(root, name);
            List<FrameworkElement> numbers = Layout.Descendants(root).OfType<FrameworkElement>().Where(e => e.Name == "StoresRounds" && Layout.Shown(e)).ToList();
            Assert.True(numbers.Count == 3 && Layout.Descendants(root).OfType<TextBlock>().Any(t => Layout.Shown(t) && t.Text == editor.Status && t.Text.Length > 0), $"{name}: the rows and the refusal ({numbers.Count}; {editor.Status})");
            Assert.True((editor == refits) == Layout.Descendants(root).OfType<TextBlock>().Any(t => Layout.Shown(t) && t.Text == "PORT HOLDS"), $"{name}: Port holds where given");
        }
        ShipyardViewModelTests.NothingLogged("the later hosts");
    }


    // ---- The window with the editor open, parsed and laid out ----

    public static void TheEditorLaysOutInTheShipyardWindow()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string xaml = XamlInclude.Expand(Read("ShipyardWindow.xaml"), Read);
        CampaignSim sim = ShipyardViewModelTests.NewSim();
        Pooled p = GivePools(sim);
        var model = new ProcurementViewModel(sim, new ShipyardViewModelTests.Pictures(sim.Catalog));
        ShipyardViewModelTests.Ticks(model, 2);
        ShipyardViewModelTests.Select(model, ShipyardViewModelTests.Rows(model).Single(r => r.Entry == p.Entry));
        foreach (var (width, height) in Layout.WindowSizes)
        {
            var root = (FrameworkElement)GUI.ParseXaml(xaml);
            root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = model, Header = model.Header };
            View view = GUI.CreateView(root);
            view.SetSize((int)width, (int)height);
            double time = 0;
            foreach (bool editing in new[] { false, true })
            {
                if (editing)
                {
                    model.CustomiseCommand.Execute(null);
                    // (Custom: the dots, the R buttons and Revert shown; Add ammunition type with its one weapon left.)
                    model.Editor.SetRounds("Mag", p.M2, 30);
                    model.Editor.SetRounds("Mag", p.M1, 8);
                }
                Layout.Settle(view, root, ref time);
                string at = $"{(editing ? "editing" : "the card")} at {width} x {height}";
                Layout.Check(root, at);
                List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().Where(Layout.Shown).ToList();
                Assert.True(scrolls.Select(s => s.Name).OrderBy(n => n).SequenceEqual(new[] { "ShipyardScroll", "ShipyardSideScroll" }), $"{at}: one scroll a column ({string.Join(", ", scrolls.Select(s => s.Name))})");
                ScrollViewer list = scrolls.Single(s => s.Name == "ShipyardScroll");
                double right = list.TranslatePoint(new Point(list.ActualWidth, 0), root).X;
                // The card's buttons and the price lines whole.
                Button customise = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.CustomiseCommand);
                Assert.True(Layout.Shown(customise) != editing, $"{at}: CUSTOMISE WEAPONS {(editing ? "hidden" : "shown")}");
                Assert.True(Layout.Descendants(root).OfType<TextBlock>().Any(t => Layout.Shown(t) && t.Text == model.PriceLines.Last().Value), $"{at}: the total shown");
                if (!editing)
                    continue;
                // The editor in the list's place: its head, its steppers (20 + 38 + 20 by 22), every row inside the list.
                List<FrameworkElement> numbers = Layout.Descendants(list).OfType<FrameworkElement>().Where(e => e.Name == "StoresRounds" && Layout.Shown(e)).ToList();
                Assert.True(numbers.Count == 3 && numbers.All(n => Math.Abs(n.ActualWidth - 38) < 0.5 && Math.Abs(n.ActualHeight - 22) < 0.5), $"{at}: the numbers ({numbers.Count})");
                foreach (FrameworkElement number in numbers)
                {
                    double end = number.TranslatePoint(new Point(number.ActualWidth, 0), root).X;
                    Assert.True(end < right, $"{at}: a stepper inside the list ({end:0} / {right:0})");
                }
                List<TextBlock> heads = Layout.Descendants(list).OfType<TextBlock>().Where(t => Layout.Shown(t) && new[] { "AMMUNITION", "PER ROUND", "ON MOUNT", "IN MAGAZINE", "ROOM" }.Contains(t.Text)).ToList();
                Assert.True(heads.Count == 5 && !Layout.Descendants(list).OfType<TextBlock>().Any(t => Layout.Shown(t) && t.Text == "PORT HOLDS"), $"{at}: the heads ({heads.Count})");
                Assert.True(Layout.Descendants(list).OfType<TextBlock>().Any(t => Layout.Shown(t) && t.Text == StoresEditor.FreeText), $"{at}: the closing line");
                Assert.True(Layout.Descendants(list).OfType<ComboBox>().Count(Layout.Shown) == 1, $"{at}: Add ammunition type");
                // The name's place: "RIM-66B Standard" whole beside a year, at the narrowest too; the status place over the scroll.
                var probe = new TextBlock { Text = "RIM-66B Standard", FontSize = 12 };
                var year = new TextBlock { Text = "1967", FontSize = 11 };
                probe.Measure(new Size(1000, 100));
                year.Measure(new Size(1000, 100));
                foreach (FrameworkElement cell in Layout.Descendants(list).OfType<FrameworkElement>().Where(e => e.Name == "StoresNameCell" && Layout.Shown(e)))
                {
                    double place = ((Grid)VisualTreeHelper.GetParent(cell)).ColumnDefinitions[2].ActualWidth - cell.Margin.Left;
                    Assert.True(place - year.DesiredSize.Width - 6 >= probe.DesiredSize.Width, $"{at}: the name's place {place:0} for {probe.DesiredSize.Width:0} and a year");
                }
                FrameworkElement status = Layout.Descendants(root).OfType<FrameworkElement>().Single(e => e.Name == "StoresStatusPlace");
                Assert.True(Layout.Shown(status) && !Layout.Descendants(list).Contains(status) && status.ActualHeight >= 16, $"{at}: the status place above the scroll ({status.ActualHeight:0})");
                model.BackCommand.Execute(null);
                model.StandardWeaponsCommand.Execute(null);
            }
        }
        ShipyardViewModelTests.NothingLogged("the editor laid out");
    }

    // ---- (Custom weapons, prices as the game's, P6) The game's premium shown before the amounts ----

    // A standard weapon with a premium of 4 and an allowed one with 2 ((shown: from which amount the ammunition
    // starts to cost more, the 2x before the amount on the same line)): "x4 above 34" (34: her standard rounds of it) and, for the one she
    // has none of as standard, "x2 above 0", in amber on the amount's line, in the amount cell the row leaves empty (a magazine's row: ON MOUNT,
    // right before the amount), the game's sentence as its tooltip; none on the others; PER ROUND at 72 with or without. The value charges it beyond her
    // standard load only. A type added from the drop-down has the cross in R's place, which takes it out again ("no way to remove an added
    // ammunition type"). Then the Shipyard window laid out with it at each size: the words whole on the amount's line, before it, the name's place
    // as before.
    public static void TheEditorShowsTheGamesPremium()
    {
        CampaignSim sim = ShipyardViewModelTests.NewSim();
        Pooled p = GivePools(sim);
        var editor = new StoresEditor(sim.Catalog);
        editor.Load(p.Spec, "Default", null, null);
        Assert.True(editor.PriceColumn.Value == StoresEditor.PriceWidth && editor.Groups.SelectMany(g => g.Rows).All(r => r.Premium == "" && r.PremiumVisibility == Visibility.Collapsed),
                    "no premium: no words, PER ROUND at 72");
        p.Spec.Premium[p.M2] = 4;
        p.Spec.Premium[p.M3] = 2;
        editor.Load(p.Spec, "Default", null, null);
        StoresRow m1 = editor.Groups[0].Rows.Single(r => r.Weapon == p.M1), m2 = editor.Groups[0].Rows.Single(r => r.Weapon == p.M2);
        Assert.True(m2.Premium == "x4 above 34" && m2.PremiumVisibility == Visibility.Visible && m2.Price == "2.0"
                    && m2.PremiumTip == "Not yet in full production: each round beyond her standard 34 costs 4 times as much.", $"the standard weapon: {m2.Premium} / {m2.PremiumTip}");
        Assert.True(m1.Premium == "" && m1.PremiumVisibility == Visibility.Collapsed && m1.PremiumTip == "", "none on the others");
        // (A magazine's row: the words in ON MOUNT, right-aligned against the amount in IN MAGAZINE. A mount's without a magazine: after it.)
        StoresRow tube = editor.Groups.SelectMany(g => g.Rows).First(r => r.StepColumn == 2);
        Assert.True(editor.PriceColumn.Value == StoresEditor.PriceWidth && editor.PriceColumn.GridUnitType == GridUnitType.Pixel && editor.NameColumn.GridUnitType == GridUnitType.Star
                    && m2.StepColumn == 3 && m2.SurchargeColumn == 2 && m2.SurchargeAlignment == HorizontalAlignment.Right
                    && tube.SurchargeColumn == 3 && tube.SurchargeAlignment == HorizontalAlignment.Left, "PER ROUND still 72; the words in the amount cell the row leaves empty");
        Assert.True(!m1.Removable && !m2.Removable && m2.RemoveVisibility == Visibility.Collapsed, "standard weapons: no cross");
        editor.AddType("Mag", p.M3);
        StoresRow m3 = editor.Groups[0].Rows.Single(r => r.Weapon == p.M3);
        Assert.True(m3.Premium == "x2 above 0" && m3.PremiumTip.Contains("every round costs 2 times as much"), $"the added weapon: {m3.Premium} / {m3.PremiumTip}");
        Assert.True(m3.Removable && m3.RemoveVisibility == Visibility.Visible && m3.RevertVisibility == Visibility.Collapsed && m3.RemoveCommand != null, "the added type: the cross in R's place");
        // (4 M1 and 36 M2: 16 + 34 × 2 + 2 × 2 × 4 + 3 = 103, where the plain price says 91.)
        Assert.True(editor.SetRounds("Mag", p.M1, 4) && editor.SetRounds("Mag", p.M2, 36) && editor.Value == 103, $"beyond her standard 34 only: {editor.Value}");
        // The added type taken out again with rounds of it aboard (room made for one first: the magazine was full): they come off, its row goes,
        // it is back in the drop-down, and the value is what it was without it.
        Assert.True(editor.SetRounds("Mag", p.M2, 35), "a cell freed");
        int without = editor.Value;
        Assert.True(editor.SetRounds("Mag", p.M3, 1) && editor.Value > without && editor.Groups[0].Rows.Single(r => r.Weapon == p.M3).Rounds == "1", $"one aboard: {editor.Value} over {without}");
        m3.RemoveCommand.Execute(null);
        Fits.Contents(Fits.Pool(p.Spec, "Default", "Mag"), editor.Fit).TryGetValue(p.M3, out int left);
        Assert.True(editor.Groups[0].Rows.All(r => r.Weapon != p.M3) && editor.Groups[0].AddChoices.Any(c => c.Weapon == p.M3) && editor.Value == without && left == 0,
                    $"removed: {string.Join(", ", editor.Groups[0].Rows.Select(r => r.Weapon))}; value {editor.Value} of {without}; {left} aboard");
        Assert.True(editor.SetRounds("Mag", p.M2, 36) && editor.Value == 103, "as before");
        // A standard weapon can't be removed, only emptied: its row stays.
        Assert.True(editor.RemoveType("Mag", p.M1) && editor.Groups[0].Rows.Any(r => r.Weapon == p.M1 && r.Rounds == "0") && editor.SetRounds("Mag", p.M1, 4), "a standard weapon stays listed at 0");

        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string xaml = XamlInclude.Expand(Read("ShipyardWindow.xaml"), Read);
        var model = new ProcurementViewModel(sim, new ShipyardViewModelTests.Pictures(sim.Catalog));
        ShipyardViewModelTests.Ticks(model, 2);
        ShipyardViewModelTests.Select(model, ShipyardViewModelTests.Rows(model).Single(r => r.Entry == p.Entry));
        var probe = new TextBlock { Text = "RIM-66B Standard", FontSize = 12 };
        var year = new TextBlock { Text = "1967", FontSize = 11 };
        var whole = new TextBlock { Text = "x4 above 34", FontSize = 11 };
        var longest = new TextBlock { Text = "x4 above 9999", FontSize = 11 };
        const double amountCell = 118;
        probe.Measure(new Size(1000, 100));
        year.Measure(new Size(1000, 100));
        whole.Measure(new Size(1000, 100));
        longest.Measure(new Size(1000, 100));
        Assert.True(longest.DesiredSize.Width + 8 <= amountCell, $"the longest words fit an amount cell: {longest.DesiredSize.Width:0} + 8 of {amountCell}");
        foreach (var (width, height) in Layout.WindowSizes)
        {
            var root = (FrameworkElement)GUI.ParseXaml(xaml);
            root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = model, Header = model.Header };
            View view = GUI.CreateView(root);
            view.SetSize((int)width, (int)height);
            double time = 0;
            model.CustomiseCommand.Execute(null);
            Layout.Settle(view, root, ref time);
            string at = $"the premium at {width} x {height}";
            Layout.Check(root, at);
            ScrollViewer list = Layout.Descendants(root).OfType<ScrollViewer>().Single(s => s.Name == "ShipyardScroll" && Layout.Shown(s));
            TextBlock x4 = Layout.Descendants(list).OfType<TextBlock>().Single(t => t.Name == "StoresPremium" && Layout.Shown(t) && t.Text == "x4 above 34");
            var row = (Grid)VisualTreeHelper.GetParent(x4);
            FrameworkElement number = Layout.Descendants(row).OfType<FrameworkElement>().Single(e => e.Name == "StoresRounds" && Layout.Shown(e));
            double end = x4.TranslatePoint(new Point(x4.ActualWidth, 0), root).X, amount = number.TranslatePoint(new Point(0, 0), root).X;
            double wordsAt = x4.TranslatePoint(new Point(0, x4.ActualHeight / 2), root).Y, amountAt = number.TranslatePoint(new Point(0, number.ActualHeight / 2), root).Y;
            // (Whole at every size, before the amount and on its line, right against its stepper: its 8 px margin and the minus button apart.)
            Assert.True(x4.ActualWidth >= whole.DesiredSize.Width - 0.5 && end <= amount && amount - end <= 30 && Math.Abs(wordsAt - amountAt) < 4,
                        $"{at}: the words whole ({x4.ActualWidth:0} of {whole.DesiredSize.Width:0}), before the amount ({end:0} / {amount:0}), on its line ({wordsAt:0} / {amountAt:0})");
            foreach (FrameworkElement cell in Layout.Descendants(list).OfType<FrameworkElement>().Where(e => e.Name == "StoresNameCell" && Layout.Shown(e)))
            {
                double place = ((Grid)VisualTreeHelper.GetParent(cell)).ColumnDefinitions[2].ActualWidth - cell.Margin.Left;
                Assert.True(place - year.DesiredSize.Width - 6 >= probe.DesiredSize.Width, $"{at}: the name's place {place:0} for {probe.DesiredSize.Width:0} and a year");
            }
            model.BackCommand.Execute(null);
        }
        ShipyardViewModelTests.NothingLogged("the premium");
    }
}
