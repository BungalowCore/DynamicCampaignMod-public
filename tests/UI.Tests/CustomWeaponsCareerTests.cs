using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Start;
using Noesis;
using Path = System.IO.Path;

// (Custom weapons, CS-rules R8) The Career builder's ships and weapons
// (UI/Start/CareerWeapons, the model the setup screen shows step 03 through) over the real East Asia 1985 campaign's US starts, one surface class given pools by
// hand (the tests' snapshot has none: a 40-cell magazine of 6 + 34 missiles, a third allowed, and two tube mounts of 6 torpedoes; standard weapons 95 points)
// and another left without: the two prices in the list and the details, both Add buttons and what each costs and stores, the task force's rows and the line
// for a ship with no weapons, the budget's hulls and weapons, the balance with an emptied ship, the WEAPONS tab (the ships' list, the title and fit line, the
// stores editor's bar, Standard / Empty / Revert ship, an edit changing her fit and the budget, + stopped by the budget with Core's sentence, the group's
// weapons), TAKE COMMAND's refusal naming her and gone once she has rounds, a ship removed with her fit, a submarine start's one boat, what the start receives
// (Pick.Ships with the fits, never Units) and the ships sailing with them. The tab's XAML (CareerSetup.xaml's WeaponsBody and GroupWeapons, in the screen's
// own resources with the editor's scope) parsed and laid out by the game's Noesis at 1080p and at 150 % UI scale.
internal static class CustomWeaponsCareerTests
{
    private const string Nation = "US";

    private sealed class Armed
    {
        public CareerStarts.StartClass Pooled, Plain;
        public ShipSpec Spec;
        public string M1, M2, M3, T1;
    }

    // A US surface class priced 150 or more (and a third of the budget at most) given pools; another surface class left as it is. Chosen on a second
    // catalogue (the start catalogue is cached per catalogue: this one's is made only once the pools are given).
    // ((Custom weapons, Career fit choice) `lateInService`: as a 1985 Perry, her Late fit (two years old) the fit of the year
    // and the game's 36 points over Default, Default an older fit (8 years); also an undated special fit, Anti Ship (Default's pools), and Upgrade, dated a
    // year after the campaign's (Late's pools); no variant loadouts.)
    private static Armed Arm(CampaignSim sim, bool lateInService = false)
    {
        CampaignDefinition d = sim.State.Definition;
        var catalog = (SnapshotCatalog)sim.Catalog;
        int budget = CareerStarts.Budget(d);
        List<CareerStarts.StartClass> probe = CareerStarts.Catalogue(d, SnapshotCatalog.Load(1985), Nation);
        CareerStarts.StartClass target = probe.First(c => !c.Submarine && c.Price >= 150 && c.Price * 3 <= budget);
        string plainUnit = probe.First(c => !c.Submarine && c.Unit != target.Unit && c.Price * 3 <= budget).Unit;
        // (An anti-ship missile, an anti-air one, a second anti-ship one and an anti-submarine torpedo of the snapshot, distinct names: the ratings see each kind.)
        List<string> Of(AmmoCategory category, Func<WeaponSpec, bool> kind) => catalog.Data.AmmoCategories
            .Where(c => c.Value == category && catalog.Data.Weapons.ContainsKey(c.Key) && catalog.Data.AmmoNames.ContainsKey(c.Key) && kind(catalog.Weapon(c.Key)))
            .Select(c => c.Key).GroupBy(k => catalog.AmmoName(k)).Select(g => g.First()).OrderBy(k => k, StringComparer.Ordinal).ToList();
        List<string> antiShip = Of(AmmoCategory.Missile, x => x.Asuw && !x.Aaw), antiAir = Of(AmmoCategory.Missile, x => x.Aaw && !x.Asuw);
        string torpedo = Of(AmmoCategory.Torpedo, x => x.Asw).First();
        var a = new Armed { Spec = catalog.Ship(target.Unit), M1 = antiShip[0], M2 = antiAir[0], M3 = antiShip[1], T1 = torpedo };
        ShipSpec spec = a.Spec;
        Dictionary<string, int> guns = spec.Ammo.Where(x => catalog.AmmoCategory(x.Key) == AmmoCategory.Gun).ToDictionary(x => x.Key, x => x.Value);
        Dictionary<string, int> Load(params (string, int)[] rounds)
        {
            var load = new Dictionary<string, int>(guns);
            foreach (var (w, n) in rounds)
                load[w] = n;
            return load;
        }
        StorePool Mag(string allowed, params (string, int)[] standard) =>
            new StorePool { Id = "Mag", Kind = PoolKind.Magazine, System = "Mk 13", Sections = { "WeaponSystem1" }, Cells = 40, Standard = standard.ToList(), Allowed = { allowed } };
        StorePool Tubes() => new StorePool { Id = "Tubes", Kind = PoolKind.Launcher, System = "Mk 32", Sections = { "WeaponSystem4", "WeaponSystem5" }, Cells = 6, Standard = { (a.T1, 6) } };
        spec.DefaultLoadout = lateInService ? "Late" : "Default";
        spec.Ammo = lateInService ? Load((a.M3, 6), (a.M2, 34), (a.T1, 6)) : Load((a.M1, 6), (a.M2, 34), (a.T1, 6));
        spec.Loadouts.Clear();
        spec.Loadouts.Add(new ShipLoadout { Name = "Default", Year = lateInService ? d.start.Year - 8 : 0, Ammo = Load((a.M1, 6), (a.M2, 34), (a.T1, 6)) });
        spec.Loadouts.Add(new ShipLoadout { Name = "Late", Year = lateInService ? d.start.Year - 2 : d.start.Year + 3, Ammo = Load((a.M3, 6), (a.M2, 34), (a.T1, 6)) });
        spec.Pools.Clear();
        spec.Pools["Default"] = new List<StorePool> { Mag(a.M3, (a.M1, 6), (a.M2, 34)), Tubes() };
        spec.Pools["Late"] = new List<StorePool> { Mag(a.M1, (a.M3, 6), (a.M2, 34)), Tubes() };
        if (lateInService)
        {
            spec.Loadouts.Add(new ShipLoadout { Name = "AntiShip", Ammo = Load((a.M1, 6), (a.M2, 34), (a.T1, 6)) });
            spec.Loadouts.Add(new ShipLoadout { Name = "Upgrade", Year = d.start.Year + 1, Ammo = Load((a.M3, 6), (a.M2, 34), (a.T1, 6)) });
            spec.Pools["AntiShip"] = new List<StorePool> { Mag(a.M3, (a.M1, 6), (a.M2, 34)), Tubes() };
            spec.Pools["Upgrade"] = new List<StorePool> { Mag(a.M1, (a.M3, 6), (a.M2, 34)), Tubes() };
            spec.LoadoutCost.Clear();
            spec.LoadoutCost["Default"] = 0;
            spec.LoadoutCost["Late"] = 36;
            spec.VariantLoadouts.Clear();
            spec.LoadoutRoundPrice.Clear();
            spec.Premium.Clear();
        }
        spec.RoundPrice.Clear();
        spec.RoundPrice[a.M1] = 4;
        spec.RoundPrice[a.M2] = 2;
        spec.RoundPrice[a.M3] = 5.5;
        spec.RoundPrice[a.T1] = 0.5;
        // (Rated by hand, as a test catalogue's class: the made-up pools sit on no launcher of her real facts, so only a hand-rated class's ratings
        // follow what her fit carries (Data/Ratings.HandRaw).)
        spec.Facts = null;
        spec.HandAaw = spec.HandAsuw = spec.HandAsw = 5;
        List<CareerStarts.StartClass> offered = CareerStarts.Catalogue(d, catalog, Nation);
        a.Pooled = offered.Single(c => c.Unit == target.Unit);
        a.Plain = offered.Single(c => c.Unit == plainUnit);
        int standard = Fits.StandardValue(spec, spec.DefaultLoadout);
        Assert.True(Fits.StandardValue(spec, "Default") == 95 && standard == (lateInService ? 104 : 95) && a.Pooled.EmptyPrice == a.Pooled.Price - standard
                    && a.Plain.EmptyPrice == a.Plain.Price && !Fits.HasAnyPools(catalog.Ship(plainUnit)),
                    $"(the classes: {a.Pooled.Unit} {a.Pooled.EmptyPrice} empty of {a.Pooled.Price}; {plainUnit} {a.Plain.Price} without pools)");
        return a;
    }

    // The builder for `nation`'s first start of `kind`, offered the start catalogue (a submarine start its boats), counted once.
    private static CareerWeapons Builder(CampaignSim sim, CareerStartKind kind = CareerStartKind.Tf)
    {
        CampaignDefinition d = sim.State.Definition;
        CareerStartDefinition start = CareerStarts.For(d, Nation).FirstOrDefault(s => s.kind == kind) ?? new CareerStartDefinition { id = "test", kind = kind };
        var weapons = new CareerWeapons(() => sim.Catalog);
        weapons.Offer(d, start, Nation, CareerStarts.Catalogue(d, sim.Catalog, Nation).Where(c => kind != CareerStartKind.Sub || c.Submarine).ToList());
        weapons.Count(null, null);
        return weapons;
    }

    private static CareerStarts.Pick PickOf(CareerWeapons weapons) => new CareerStarts.Pick { Ships = weapons.Picked() };

    public static void TheCareerBuilderBuysHullsEmptyAndLoadsThemOnTheWeaponsTab()
    {
        CampaignSim sim = ShipyardViewModelTests.NewSim();
        CampaignDefinition d = sim.State.Definition;
        IUnitCatalog catalog = sim.Catalog;
        Armed a = Arm(sim);
        int budget = CareerStarts.Budget(d), p = a.Pooled.Price, empty = p - 95;
        CareerStartDefinition tf = CareerStarts.For(d, Nation).First(s => s.kind == CareerStartKind.Tf);
        List<CareerStarts.StartClass> offered = CareerStarts.Catalogue(d, catalog, Nation);
        CareerWeapons w = Builder(sim);
        int changes = 0;
        // (As the screen does on an editor's click: the count, then the tab filled again.)
        w.Changed += () =>
        {
            changes++;
            w.Count(null, null);
            w.Refill();
        };
        DateTime clock = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        StoresEditor.Clock = () => clock;
        StoresEditor.ShiftHeld = () => false;
        try
        {
            // --- The list and the details: two prices for a class with pools, one for a class without -----------------------------------------------
            Assert.True(w.Pooled(a.Pooled.Unit) && !w.Pooled(a.Plain.Unit), "a class with pools, one without");
            Assert.True(w.EmptyPriceText(a.Pooled) == $"{empty:N0}" && w.EmptyPriceText(a.Plain) == "", $"the list's EMPTY: '{w.EmptyPriceText(a.Pooled)}', '{w.EmptyPriceText(a.Plain)}'");
            Assert.True(w.DetailPrice(a.Pooled) == $"{empty:N0} pts empty" && w.DetailPrice(a.Plain) == $"{a.Plain.Price:N0} pts", $"the price pill: {w.DetailPrice(a.Pooled)} / {w.DetailPrice(a.Plain)}");
            // ((Custom weapons, Career fit choice) "Fit · choose one"; each fit row the ship's price in it with its standard weapons.)
            Assert.True(w.LoadoutsHeader(a.Pooled.Unit) == "Fit · choose one" && w.LoadoutsHeader(a.Plain.Unit) == (catalog.Ship(a.Plain.Unit).Loadouts.Count > 1 ? "Fit · choose one" : "Fit"),
                        "the fits' header");
            Assert.True(w.LoadoutPrice(a.Pooled, "Default") == $"{p:N0} pts" && w.LoadoutPrice(a.Pooled, "Late") == $"{CareerStarts.ShipPriceOf(catalog, a.Pooled, null, "Late"):N0} pts"
                        && Fits.StandardValue(a.Spec, "Late") == 104 && w.LoadoutPrice(a.Plain, catalog.Ship(a.Plain.Unit).DefaultLoadout) == $"{a.Plain.Price:N0} pts",
                        "each fit the ship's price in it; a class without pools its price as before");
            Assert.True(w.AddPriceText(a.Pooled) == $" · {p:N0}" && w.AddEmptyText(a.Pooled) == $"Add empty · {empty:N0}" && w.AddPriceText(a.Plain) == "",
                        $"the buttons: \"Add to task force{w.AddPriceText(a.Pooled)}\", \"{w.AddEmptyText(a.Pooled)}\"; a class without pools \"Add to task force\"");

            // --- Both Add buttons: what each costs and stores ----------------------------------------------------------------------------------------------
            CareerStarts.PickedShip standard = w.Add(a.Pooled, false);
            Assert.True(standard.Fit == null && w.PriceOf(standard) == p && w.HullOf(standard) == empty && w.WeaponsOf(standard) == 95, "Add to task force: no fit of her own, her standard price");
            CareerStarts.PickedShip emptied = w.Add(a.Pooled, true);
            Assert.True(emptied.Fit != null && Fits.NoRounds(a.Spec, "Default", emptied.Fit) && w.PriceOf(emptied) == empty && w.WeaponsOf(emptied) == 0, "Add empty: Fits.Empty, her empty price");
            CareerStarts.PickedShip plain = w.Add(a.Plain, true);
            Assert.True(plain.Fit == null && w.PriceOf(plain) == a.Plain.Price && w.HullOf(plain) == a.Plain.Price, "a class without pools: Add empty can't empty her");
            Assert.True(w.Hulls == empty * 2 + a.Plain.Price && w.Weapons == 95 && w.Cost == w.Hulls + w.Weapons
                        && w.Cost == CareerStarts.CostOf(d, catalog, tf, Nation, PickOf(w)), $"hulls {w.Hulls}, weapons {w.Weapons}: the pick's cost {CareerStarts.CostOf(d, catalog, tf, Nation, PickOf(w))}");

            // --- The task force's rows, the line for a ship with no weapons ------------------------------------------------------------------------------
            Assert.True(w.Split(standard) == ($"hull {empty:N0} · weapons ", "95 of 95", false), $"a standard ship: {w.Split(standard)}");
            Assert.True(w.Split(emptied) == ($"hull {empty:N0} · weapons ", "none", true) && w.Split(plain) == ("", "", false), $"an emptied ship: {w.Split(emptied)}; none for a ship without pools");
            string className = catalog.DisplayName(a.Pooled.Unit);
            string noRounds = $"The {className} has no rounds in her launchers and magazines: give her weapons on the WEAPONS tab.";
            Assert.True(w.EmptyWarning() == noRounds, w.EmptyWarning());

            // --- The count (the screen's live counter): TAKE COMMAND refused naming her in the same words; the Add buttons' state ---------------------
            w.Count(null, "  DESRON   7 ");
            string refused = CareerStarts.Refused(d, catalog, tf, Nation, PickOf(w));
            Assert.True(refused == noRounds && w.Refusal == noRounds && !w.CanStart && w.StartTip == noRounds, $"refused: {refused}");
            Assert.True(w.Spent == w.Cost && w.Left == budget - w.Cost && !w.SubsFull && w.BudgetHulls == w.Hulls && w.BudgetWeapons == 95, $"spent {w.Spent}, left {w.Left}");
            CareerStarts.Pick taken = w.Pick(new[] { "ignored" }, "  DESRON   7 ");
            Assert.True(taken.Units.Count == 0 && taken.Ships.Count == 3 && taken.Ships[1].Fit != emptied.Fit && taken.Name == "DESRON 7", "the pick: Ships only, each fit a copy, the name cleaned");
            Assert.True(w.CanAdd(a.Pooled) == (p <= w.Left) && w.AddTip(a.Pooled) == (p <= w.Left ? $"Add her in the {CareerWeapons.FitLabel(a.Spec.DefaultLoadout)} fit: {p} pts." : $"Over the budget: {Math.Max(0, w.Left)} pts left.")
                        && w.OffersEmpty(a.Pooled) && !w.OffersEmpty(a.Plain) && w.AddEmptyTip(a.Plain) == "" && w.CanAddEmpty(a.Pooled) == (empty <= w.Left)
                        && (empty > w.Left || w.AddEmptyTip(a.Pooled) == $"Add her empty: {empty} pts; load her weapons on the WEAPONS tab."), $"the Add buttons: {w.AddTip(a.Pooled)} / {w.AddEmptyTip(a.Pooled)}");
            List<CareerWeapons.LineupEntry> lineup = w.Lineup();
            Assert.True(lineup.Select(e => e.Ship).SequenceEqual(w.Ships) && lineup.Select(e => e.Index).SequenceEqual(new[] { 0, 1, 2 }) && lineup[0].Flagship && !lineup[1].Flagship
                        && lineup[0].PriceText == $"{p} pts" && lineup[1].PriceText == $"{empty} pts" && lineup[1].SplitTail == "none" && lineup[1].None && lineup[2].SplitHead == "",
                        "the task force's rows: one a ship, in the pick's order, the flagship first");
            Assert.True(w.HasWeaponsTab && Builder(sim, CareerStartKind.Sub).HasWeaponsTab && !Builder(sim, CareerStartKind.Air).HasWeaponsTab && !new CareerWeapons(() => catalog).HasWeaponsTab,
                        "the WEAPONS tab: a task force's and a submarine start's, not an air start's, not before a start");

            // --- The balance follows the weapons: an emptied ship rates less ------------------------------------------------------------------------------
            var full = w.RatingsOf(standard);
            var none = w.RatingsOf(emptied);
            Assert.True(none.Aaw + none.Asuw + none.Asw < full.Aaw + full.Asuw + full.Asw && none.Aaw <= full.Aaw && none.Asuw <= full.Asuw && none.Asw <= full.Asw
                        && none == CareerForce.Ratings(catalog, a.Pooled.Unit, emptied.Fit), $"ratings: standard {full}, empty {none}");
            Assert.True(w.Dots == CareerForce.Balance(new[] { full, none, w.RatingsOf(plain) }), $"the group's dots with each ship's weapons: {w.Dots}");

            // --- The WEAPONS tab: the ships, the chosen one, the bar -------------------------------------------------------------------------------------
            w.Open();
            Assert.True(w.Chosen == standard && w.Editor.Loaded && w.EditorVisibility == Visibility.Visible, "opened on the first ship with launchers");
            Assert.True(w.ShipRows.Select(r => r.Name).SequenceEqual(new[] { "Flagship", "Ship 2", "Ship 3" }), string.Join(", ", w.ShipRows.Select(r => r.Name)));
            WeaponShipRow r0 = w.ShipRows[0], r1 = w.ShipRows[1], r2 = w.ShipRows[2];
            Assert.True(r0.Selected && r0.LineHead == $"{className} · Default · " && r0.LineTail == "95 of 95" && !r0.Differs && r0.DiscVisibility == Visibility.Hidden, $"the flagship: {r0.LineHead}{r0.LineTail}");
            Assert.True(r1.LineTail == "weapons none" && r1.TailInk == SetupInk.Strained && r1.Differs && r1.DiscVisibility == Visibility.Visible && r1.Enabled, "the emptied one: none, the disc");
            Assert.True(!r2.Enabled && r2.LineHead.EndsWith("· no launchers to load") && !r2.Differs, $"the class without pools: {r2.LineHead}");
            Assert.True(w.ChosenTitle == $"Flagship · {className}" && w.ChosenFit == $"hull {empty:N0} · weapons 95 pts · standard 95", $"{w.ChosenTitle} / {w.ChosenFit}");
            // ((Career fit choice) Her Fit row: Default chosen, Late (three years after the campaign's) greyed "from ...".)
            Assert.True(w.FitVisibility == Visibility.Visible && w.FitChoices.Count == 2 && w.FitChoices[0].On && w.FitChoices[0].Unlocked && !w.FitChoices[1].Unlocked
                        && w.FitChoices[1].Lock == $"from {d.start.Year + 3}" && w.FitNote == "", $"the Fit row: {string.Join(", ", w.FitChoices.Select(f => $"{f.Name} {f.Lock}"))}");
            // (One name for the game's Default fit on the screen: "Default", never "Standard" (that was the list's versions').)
            Assert.True(CareerWeapons.FitLabel("AntiShip") == "Anti Ship" && CareerWeapons.FitLabel("Default") == "Default" && CareerWeapons.FitLabel(null) == "Default"
                        && CareerWeapons.FitLabel("Late") == "Late" && typeof(CareerWeapons).GetMethod("FitName", BindingFlags.NonPublic | BindingFlags.Static) == null,
                        "a fit's name as the screen writes it");
            Assert.True(w.BarHulls.Value == w.Hulls && w.BarOthers.Value == 0 && w.BarShip.Value == 95 && w.BarLeft.Value == budget - w.Cost && w.BarHulls.GridUnitType == GridUnitType.Star,
                        $"the bar: {w.BarHulls.Value} / {w.BarOthers.Value} / {w.BarShip.Value} / {w.BarLeft.Value}");
            Assert.True(w.AvailableText == $"{budget - w.Cost:N0} available of {budget:N0} pts" && w.LegendHulls == $"Hulls {w.Hulls:N0}" && w.LegendOthers == "Other ships' weapons 0"
                        && w.LegendShip == "Flagship 95" && w.LegendLeft == $"Remaining {budget - w.Cost:N0}", $"{w.AvailableText} · {w.LegendHulls} · {w.LegendShip}");
            Assert.True(w.Explain.Contains("\"N of M\" is what she carries against her standard weapons") && w.Explain.Contains("amber disc") && w.Explain.StartsWith("Each ship's line names her fit"),
                        "the line explaining them");
            r2.SelectCommand.Execute(null);
            Assert.True(w.Chosen == standard, "a ship without launchers isn't chosen");

            // --- Choosing the emptied ship; Standard weapons, Empty ship, Revert ship ------------------------------------------------------------------
            r1.SelectCommand.Execute(null);
            Assert.True(w.Chosen == emptied && r1.Selected && !r0.Selected && w.Editor.Value == 0 && w.LegendShip == "Ship 2 0" && w.LegendOthers == "Other ships' weapons 95", "chose Ship 2");
            // (The editor's discs against her STANDARD weapons, as the list's disc: an emptied ship's every pool and row marked.)
            Assert.True(w.Editor.Groups.All(g => g.Differs) && w.Editor.Groups.SelectMany(g => g.Rows).All(r => r.Differs), "the editor's discs: against the standard");
            Assert.True(w.Editor.RevertRow("Mag", a.M1) && emptied.Fit.Of("Mag", a.M1) == 6 && w.Editor.RevertPool("Tubes") && emptied.Fit.Of("Tubes", a.T1) == 6,
                        "a row's and a pool's Revert: to the standard");
            w.EmptyCommand.Execute(null);
            int before = changes;
            w.StandardCommand.Execute(null);
            Assert.True(emptied.Fit == null && w.PriceOf(emptied) == p && changes == before + 1 && r1.LineTail == "95 of 95" && !r1.Differs, "Standard weapons: no fit of her own");
            w.RevertCommand.Execute(null);
            Assert.True(emptied.Fit != null && Fits.NoRounds(a.Spec, "Default", emptied.Fit) && w.Editor.Groups.All(g => g.Differs),
                        "Revert ship: as she was when chosen (empty), the discs still against the standard");
            w.StandardCommand.Execute(null);
            w.EmptyCommand.Execute(null);
            Assert.True(Fits.NoRounds(a.Spec, "Default", emptied.Fit) && w.PriceOf(emptied) == empty, "Empty ship");

            // --- An edit changes her fit and the budget; the group's weapons ---------------------------------------------------------------------------
            StoresPoolGroup mag = w.Editor.Groups.Single(g => g.PoolId == "Mag");
            Assert.True(w.Editor.Step("Mag", a.M1, 1) && emptied.Fit.Of("Mag", a.M1) == 1 && w.WeaponsOf(emptied) == 4 && w.ChosenFit == $"hull {empty:N0} · weapons 4 pts · standard 95"
                        && r1.LineTail == "4 of 95" && r1.Differs, $"one round: {w.ChosenFit}");
            Assert.True(CareerStarts.Refused(d, catalog, tf, Nation, PickOf(w)) == null && w.EmptyWarning() == "" && w.Refusal == "" && w.CanStart
                        && w.StartTip.StartsWith("Take command") && w.Spent == w.Cost, "she has rounds: TAKE COMMAND free (the count after the click)");
            WeaponTotalRow m1 = w.Totals.Single(t => t.Weapon == a.M1);
            Assert.True(m1.Name == catalog.AmmoName(a.M1) && m1.Rounds == "7" && m1.Points == "28.0" && w.Totals.Single(t => t.Weapon == a.T1).Rounds == "6"
                        && w.Totals.All(t => t.Weapon != a.M3) && w.TotalsEmptyVisibility == Visibility.Collapsed, $"the group's weapons: {string.Join(", ", w.Totals.Select(t => $"{t.Name} {t.Rounds} {t.Points}"))}");

            // --- + stopped by the budget, with Core's sentence ---------------------------------------------------------------------------------------------
            // (The campaign's budget made 3 points over the pick, given back after.)
            d.careerStarts.budget = w.Cost + 3;
            w.Offer(d, tf, Nation, offered);
            Assert.True(w.Editor.Step("Mag", a.M2, 1) && w.Editor.Step("Mag", a.M2, 1) == false, "within the 3 points left a 2-point round goes in, the next is refused");
            Assert.True(w.Editor.Status == CareerStarts.OverBudgetText(w.Cost + 2, w.Cost + 1) && w.Editor.Status == $"That costs {w.Cost + 2} points: the budget is {w.Cost + 1}.",
                        $"the refusal: {w.Editor.Status}");
            Assert.True(w.Editor.Groups.Single(g => g.PoolId == "Mag").Rows.Single(r => r.Weapon == a.M2).Most == "(1)", "the bracketed most: what the points buy");
            clock = clock.AddSeconds(StoresEditor.StatusSeconds + 1);
            w.Refresh();
            Assert.True(w.Editor.Status == "", "the refusal put away by the screen's tick");
            d.careerStarts.budget = budget;
            w.Offer(d, tf, Nation, offered);

            // --- A ship removed takes her fit; the flagship's place to the next ----------------------------------------------------------------------------
            w.RemoveAt(1);
            w.Refill();  // (the screen's count after Remove)
            Assert.True(w.Ships.Count == 2 && !w.Ships.Contains(emptied) && w.Chosen == null && !w.Editor.Loaded && w.EditorVisibility == Visibility.Collapsed
                        && w.ShipRows.Count == 2 && w.ShipRows.Select(r => r.Name).SequenceEqual(new[] { "Flagship", "Ship 2" }), "the chosen ship removed: the editor put away");
            w.Open();
            Assert.True(w.Chosen == standard, "the next ship with launchers");
            w.RemoveAt(0);
            Assert.True(w.NameOf(plain) == "Flagship" && w.Chosen == null && w.NoShipVisibility == Visibility.Visible && w.NoShipNote.StartsWith("None of your ships has launchers"),
                        $"the flagship gone: {w.NameOf(plain)} leads; nothing to load ({w.NoShipNote})");
            w.Clear();
            Assert.True(w.Ships.Count == 0 && w.NoShipNote == "No ships yet: add them on the BUILDER tab.", "another kind of start: none");
            ShipyardViewModelTests.NothingLogged("the Career builder");
        }
        finally
        {
            StoresEditor.Clock = () => DateTime.UtcNow;
            d.careerStarts.budget = budget;
        }
    }

    // A submarine start: one boat, "Boat 1", no flagship; its pick as Ships; a sea start's only list.
    public static void TheCareerBuilderTakesOneBoat()
    {
        CampaignSim sim = ShipyardViewModelTests.NewSim();
        CampaignDefinition d = sim.State.Definition;
        CareerStartDefinition sub = CareerStarts.For(d, Nation).First(s => s.kind == CareerStartKind.Sub);
        List<CareerStarts.StartClass> boats = CareerStarts.Catalogue(d, sim.Catalog, Nation).Where(c => c.Submarine).ToList();
        CareerWeapons w = Builder(sim, CareerStartKind.Sub);
        Assert.True(w.CanAdd(boats.First()) && !w.SubsFull, "a boat may be added");
        CareerStarts.PickedShip boat = w.Add(boats.First(), false);
        w.Count(null, null);
        w.Open();
        Assert.True(w.NameOf(boat) == "Boat 1" && w.ShipRows.Single().Name == "Boat 1" && w.Cost == boats.First().Price && !w.Lineup()[0].Flagship, $"one boat: {w.NameOf(boat)}");
        Assert.True(CareerStarts.Refused(d, sim.Catalog, sub, Nation, PickOf(w)) == null && w.CanStart, CareerStarts.Refused(d, sim.Catalog, sub, Nation, PickOf(w)));
        Assert.True(w.SubsFull && !w.CanAdd(boats.First()) && w.AddTip(boats.First()) == "A submarine start: one submarine." && !w.CanAddEmpty(boats.First()),
                    "the start's boats all picked: Add greyed, saying so");
        w.Add(boats.First(), false);
        Assert.True(CareerStarts.Refused(d, sim.Catalog, sub, Nation, PickOf(w)) != null, "a second boat refused by Core (a blue submarine start: one)");
        ShipyardViewModelTests.NothingLogged("the boat");
    }

    // (CS-rules R8) What the start receives: Pick.Ships with each fit; her standard weapons as no fit, an edited one as edited; the ships sail with them.
    public static void TheCareerStartSailsWithTheWeaponsPicked()
    {
        CampaignSim sim = ShipyardViewModelTests.NewSim(career: true);
        CampaignState state = sim.State;
        Armed a = Arm(sim);
        CareerStartDefinition tf = CareerStarts.For(state.Definition, Nation).First(s => s.kind == CareerStartKind.Tf);
        CareerWeapons w = Builder(sim);
        w.Add(a.Pooled, false);
        CareerStarts.PickedShip edited = w.Add(a.Pooled, true);
        w.Open();
        w.Choose(edited);
        Assert.True(w.Editor.SetRounds("Mag", a.M3, 10) && w.Editor.SetRounds("Tubes", a.T1, 2), "(her weapons: 10 of the third missile, 2 torpedoes)");
        CareerStarts.Pick pick = w.Pick(null, null);
        Assert.True(pick.Units.Count == 0 && pick.Ships.Count == 2 && pick.Ships[0].Fit == null && pick.Ships[1].Fit.Of("Mag", a.M3) == 10 && pick.Ships[1].Fit.Of("Tubes", a.T1) == 2,
                    "the pick: Ships with their fits");
        int ships = state.TaskForces.Sum(t => t.Ships.Count);
        string applied = CareerStarts.Apply(sim, tf, Nation, pick);
        Assert.True(applied == null, $"the start taken: {applied}");
        TaskForce group = state.TaskForces.Single(t => t.Ships.Count == 2 && t.Ships.All(h => h.UnitIni == a.Pooled.Unit) && state.TaskForces.Sum(x => x.Ships.Count(h => h.LoanedFor == 0)) == ships + 2);
        Assert.True(group.Ships[0].Fit == null && group.Ships[1].Fit != null && group.Ships[1].Fit.Of("Mag", a.M3) == 10 && group.Ships[1].Fit.Of("Mag", a.M1) == 0
                    && group.Ships[1].Ammo.TryGetValue(a.M3, out int aboard) && aboard == 10, "they sail with what was bought, full");
        ShipyardViewModelTests.NothingLogged("the start");
    }

    // ((The pick honoured and shown in the row) Unit details' arrows over a Brooke's six hulls (the screen's
    // StepHull, AddSelected and Add go through these): the hull shown is the one an Add stores (three steps on, Talbot FFG-4), the arrows then on the next
    // hull not in the task force, round the end; the task force's row named after her hull, her class leading its note; the class list's Add (no hull)
    // and a name not of the class store none, their rows as before; a class with the campaign's own list steps through that list; the pick hands the
    // hulls to the start and the ships sail as them.
    public static void TheCareerBuilderAddsTheHullShown()
    {
        CampaignSim sim = ShipyardViewModelTests.NewSim(career: true);
        CampaignState state = sim.State;
        CampaignDefinition d = state.Definition;
        const string Brooke = "usn_ffg_brooke";
        CareerWeapons w = Builder(sim);
        CareerStarts.StartClass brooke = CareerStarts.Catalogue(d, sim.Catalog, Nation).Single(c => c.Unit == Brooke);
        string cls = sim.Catalog.DisplayName(Brooke);
        List<string> hulls = w.HullsOf(Brooke);
        Assert.True(hulls.SequenceEqual(sim.Catalog.Ship(Brooke).Hulls.Select(h => h.Name.Trim())) && hulls.Count == 6 && hulls[3] == "Talbot FFG-4" && hulls[5] == "Julius A. Furer FFG-6",
                    $"the Brooke's hulls: {string.Join(", ", hulls)}");
        Assert.True(w.StepHull(Brooke, 0, -1) == 5 && w.StepHull(Brooke, 5, 1) == 0, "the arrows go round the ends");
        int shown = 0;
        for (int i = 0; i < 3; i++)
            shown = w.StepHull(Brooke, shown, 1);
        CareerStarts.PickedShip talbot = w.Add(brooke, false, null, w.ShownHull(Brooke, shown));
        Assert.True(talbot.Hull == "Talbot FFG-4", $"the hull shown stored: {talbot.Hull}");
        shown = w.NextHull(Brooke, shown);
        Assert.True(w.ShownHull(Brooke, shown) == "Richard L. Page FFG-5", $"then the next: {w.ShownHull(Brooke, shown)}");
        shown = w.StepHull(Brooke, shown, 1);
        CareerStarts.PickedShip furer = w.Add(brooke, false, null, w.ShownHull(Brooke, shown));
        shown = w.NextHull(Brooke, shown);
        Assert.True(furer.Hull == "Julius A. Furer FFG-6" && w.ShownHull(Brooke, shown) == "Brooke FFG-1" && w.NextHull(Brooke, 2) == 4,
                    "after the last, round to the first; a hull in the task force passed over");
        CareerStarts.PickedShip plain = w.Add(brooke, false), other = w.Add(brooke, false, null, "Rentz FFG-46");
        Assert.True(plain.Hull == null && other.Hull == null, "the class list's Add and another class's name: no hull");
        w.Count(null, null);
        List<CareerWeapons.LineupEntry> rows = w.Lineup();
        Assert.True(rows[0].Name == "Talbot FFG-4" && rows[0].NoteLead == $"{cls} · " && rows[1].Name == "Julius A. Furer FFG-6" && rows[2].Name == cls && rows[2].NoteLead == "",
                    $"the rows: {string.Join(" | ", rows.Select(r => $"{r.Name} / {r.NoteLead}"))}");
        // (A class of the campaign's list: that list, not the game's order.)
        List<string> belknaps = w.HullsOf("usn_cg_belknap");
        Assert.True(belknaps.Count == 9 && belknaps[0] == "Josephus Daniels CG-27" && belknaps[8] == "Belknap CG-26", $"the Belknap's list: {string.Join(", ", belknaps)}");
        CareerStarts.Pick pick = PickOf(w);
        Assert.True(pick.Ships.Select(s => s.Hull).SequenceEqual(new[] { "Talbot FFG-4", "Julius A. Furer FFG-6", null, null }), "the pick carries the hulls");
        CareerStartDefinition tf = CareerStarts.For(d, Nation).First(s => s.kind == CareerStartKind.Tf);
        List<int> before = state.TaskForces.Select(t => t.Id).ToList();
        string applied = CareerStarts.Apply(sim, tf, Nation, pick);
        Assert.True(applied == null, $"the start taken: {applied}");
        // ((1.0.1, the new starting air forces) His first order may now come with a ship lent for it (Shipyards.Lend: Garcia FF-1040 at
        // Guam), a group of its own: the start's group is the new one of the ships he picked.)
        TaskForce group = state.TaskForces.Single(t => !before.Contains(t.Id) && t.Ships.All(h => h.LoanedFor == 0));
        Assert.True(group.Ships.Select(h => h.Name).SequenceEqual(new[] { "Talbot FFG-4", "Julius A. Furer FFG-6", "Brooke FFG-1", "Ramsey FFG-2" }),
                    $"they sail as picked: {string.Join(", ", group.Ships.Select(h => h.Name))}");
        ShipyardViewModelTests.NothingLogged("the hulls");
    }

    // ((Custom weapons, Career fit choice) A class in service in her Late fit (the fit of the year, the game's 36 points over
    // Default): Unit details price each fit as the ship in it (Default 36 less) and both Add buttons follow the fit picked; a fit dated after the year
    // "from <year>" and an undated special one "at <rank>" can't be bought; the ship joins in the fit picked ("Default fit"), priced and split in it; on
    // the WEAPONS tab her Fit row, her line naming the fit, an edit dropped by a switch to Late (its standard weapons, its hull), a closed fit doing
    // nothing; TAKE COMMAND's count in each fit; the ships sail in their fits (Hull.Loadout "Default", none for the fit of the year).
    public static void TheCareerBuilderBuysAShipInTheFitPicked()
    {
        CampaignSim sim = ShipyardViewModelTests.NewSim(career: true);
        CampaignState state = sim.State;
        CampaignDefinition d = state.Definition;
        IUnitCatalog catalog = sim.Catalog;
        Armed a = Arm(sim, lateInService: true);
        CareerStartDefinition tf = CareerStarts.For(d, Nation).First(s => s.kind == CareerStartKind.Tf);
        int p = a.Pooled.Price, pEmpty = a.Pooled.EmptyPrice, def = p - 36, defEmpty = def - 95;
        Assert.True(pEmpty == p - 104 && CareerStarts.ShipPriceOf(catalog, a.Pooled, null, "Default") == def && CareerStarts.EmptyPriceOf(catalog, a.Pooled, "Default") == defEmpty,
                    $"(Late {p} / {pEmpty}; Default {CareerStarts.ShipPriceOf(catalog, a.Pooled, null, "Default")} / {CareerStarts.EmptyPriceOf(catalog, a.Pooled, "Default")})");
        CareerWeapons w = Builder(sim);
        int changes = 0;
        w.Changed += () =>
        {
            changes++;
            w.Count(null, null);
            w.Refill();
        };
        string className = catalog.DisplayName(a.Pooled.Unit);
        List<RankDefinition> ranks = Shipyards.RanksOf(d, CareerStarts.SideOf(d, Nation).id);
        int special = Math.Min(a.Pooled.Tier + 1, ranks.Count - 1);

        // --- Unit details: the fits' prices, the pill and both Add buttons in the fit picked; the closed fits ------------------------------------------
        Assert.True(w.LoadoutPrice(a.Pooled, "Default") == $"{def:N0} pts" && w.LoadoutPrice(a.Pooled, "Late") == $"{p:N0} pts", "each fit the ship's price in it");
        Assert.True(w.DetailPrice(a.Pooled) == $"{pEmpty:N0} pts empty" && w.DetailPrice(a.Pooled, "Default") == $"{defEmpty:N0} pts empty"
                    && w.AddPriceText(a.Pooled, "Default") == $" · {def:N0}" && w.AddEmptyText(a.Pooled, "Default") == $"Add empty · {defEmpty:N0}"
                    && w.AddPriceText(a.Pooled) == $" · {p:N0}" && w.AddTip(a.Pooled, "Default") == $"Add her in the Default fit: {def} pts.", $"the pill and the buttons follow the fit picked, the Add naming it: {w.AddTip(a.Pooled, "Default")}");
        Assert.True(w.FitLock(a.Pooled, "Default") == null && w.FitLock(a.Pooled, "Late") == null && w.FitLock(a.Pooled, "Upgrade") == $"from {d.start.Year + 1}"
                    && !w.CanAdd(a.Pooled, "Upgrade") && !w.CanAddEmpty(a.Pooled, "Upgrade") && w.AddTip(a.Pooled, "Upgrade") == $"The Upgrade fit: from {d.start.Year + 1}.",
                    $"a fit after the year: {w.FitLock(a.Pooled, "Upgrade")}");
        Assert.True(special == a.Pooled.Tier ? w.FitLock(a.Pooled, "AntiShip") == null : w.FitLock(a.Pooled, "AntiShip") == $"at {ranks[special].name}" && !w.CanAdd(a.Pooled, "AntiShip"),
                    $"an undated special fit: {w.FitLock(a.Pooled, "AntiShip")}");

        // --- Unit details' pick (the screen's PickDetailFit): a click picks an open fit, her fit of the year kept as none; a closed one, a fit not of
        // her class, an air start's loadout leave the pick; a class opened (or a pick no longer of her class) shows her fit of the year ----------------
        Assert.True(w.PickDetailFit(a.Pooled, null, "Default") == "Default" && w.PickDetailFit(a.Pooled, "Default", "Late") == null
                    && w.PickDetailFit(a.Pooled, "Default", "Upgrade") == "Default" && w.PickDetailFit(a.Pooled, null, "Upgrade") == null
                    && w.PickDetailFit(a.Pooled, "Default", "Bogus") == "Default" && w.PickDetailFit(null, "Default", "Late") == null
                    && (special == a.Pooled.Tier || w.PickDetailFit(a.Pooled, "Default", "AntiShip") == "Default"), "a fit row's click");
        Assert.True(w.DetailFit(a.Pooled, "Default") == "Default" && w.DetailFit(a.Pooled, "Late") == null && w.DetailFit(a.Pooled, "Bogus") == null
                    && w.DetailFit(a.Plain, "AntiShip") == null, "the pick as the details show it: one not of her class, her fit of the year");
        CareerWeapons airBuilder = Builder(sim, CareerStartKind.Air);
        Assert.True(airBuilder.PickDetailFit(a.Pooled, null, "Default") == null, "an air start: no pick");

        // --- Added in Default and in her fit of the year ----------------------------------------------------------------------------------------------
        CareerStarts.PickedShip old = w.Add(a.Pooled, false, "Default");
        CareerStarts.PickedShip year = w.Add(a.Pooled, false, "Late");
        Assert.True(old.Loadout == "Default" && old.Fit == null && year.Loadout == null && w.PriceOf(old) == def && w.HullOf(old) == defEmpty && w.WeaponsOf(old) == 95
                    && w.StandardWeaponsOf(old) == 95 && w.PriceOf(year) == p && w.HullOf(year) == pEmpty && w.StandardWeaponsOf(year) == 104, "each ship in her fit");
        w.Count(null, null);
        Assert.True(w.Cost == def + p && w.Spent == w.Cost && CareerStarts.CostOf(d, catalog, tf, Nation, PickOf(w)) == def + p && w.Refusal == "" && w.CanStart,
                    $"the count: {w.Spent} ({w.Refusal})");
        Assert.True(w.Split(old) == ($"hull {defEmpty:N0} · weapons ", "95 of 95", false) && w.Split(year) == ($"hull {pEmpty:N0} · weapons ", "104 of 104", false), "the task force's rows");
        Assert.True(w.Picked()[0].Loadout == "Default" && w.Picked()[1].Loadout == null, "the pick keeps each ship's fit");
        // ((Version rows removed) The class list's one Add (no loadout: the screen's row.AddCommand, Add(c)) takes her fit of the year,
        // at its price, as the fit of the year's version row did; then taken out again.)
        Assert.True(w.StandardPriceOf(a.Pooled) == p && w.FitLock(a.Pooled, null) == null, "the list's Add: her fit of the year's price, never locked");
        CareerStarts.PickedShip listed = w.Add(a.Pooled, false);
        Assert.True(listed.Loadout == null && listed.Fit == null && w.FitLoadout(listed) == "Late" && w.PriceOf(listed) == p, $"the list's Add: {w.FitLoadout(listed)} at {w.PriceOf(listed)}");
        w.RemoveAt(w.Ships.IndexOf(listed));
        w.Count(null, null);
        var locked = new CareerStarts.Pick { Ships = { new CareerStarts.PickedShip { Unit = a.Pooled.Unit, Loadout = "Upgrade" } } };
        Assert.True(CareerStarts.Refused(d, catalog, tf, Nation, locked) == $"The {className} can't be bought in her Upgrade fit: from {d.start.Year + 1}.", "Core refuses a closed fit");
        Assert.True(CareerStarts.CostOf(d, catalog, tf, Nation, new CareerStarts.Pick { Units = { a.Pooled.Unit } }) == p, "a pick from before the choice: her fit of the year");

        // --- The WEAPONS tab: her Fit row, her line, a switch --------------------------------------------------------------------------------------------
        w.Open();
        Assert.True(w.Chosen == old && w.FitVisibility == Visibility.Visible && w.FitChoices.Select(f => f.Name).SequenceEqual(new[] { $"Default ({d.start.Year - 8})", $"Late ({d.start.Year - 2})", "Anti Ship", $"Upgrade ({d.start.Year + 1})" })
                    && w.FitChoices[0].On && !w.FitChoices[1].On && w.FitChoices[1].Unlocked && !w.FitChoices[3].Unlocked && w.FitChoices[3].Lock == $"from {d.start.Year + 1}"
                    && w.FitNote == $"Late: hull {pEmpty:N0} · standard weapons 104", $"the Fit row: {string.Join(", ", w.FitChoices.Select(f => $"{f.Name}{(f.On ? "*" : "")} {f.Lock}"))} / {w.FitNote}");
        Assert.True(w.ShipRows[0].LineHead == $"{className} · Default · " && w.ShipRows[0].LineTail == "95 of 95" && w.ShipRows[1].LineHead == $"{className} · Late · "
                    && w.ChosenFit == $"hull {defEmpty:N0} · weapons 95 pts · standard 95", $"her line names her fit: {w.ShipRows[0].LineHead}{w.ShipRows[0].LineTail} / {w.ChosenFit}");
        Assert.True(w.Editor.Step("Mag", a.M1, -1) && old.Fit != null && w.WeaponsOf(old) < 95, "(an edit to her Default weapons)");
        int before = changes;
        w.FitChoices[3].Command.Execute(null);
        Assert.True(old.Loadout == "Default" && old.Fit != null && changes == before, "a closed fit: nothing");
        w.FitChoices[1].Command.Execute(null);
        Assert.True(old.Loadout == null && old.Fit == null && changes == before + 1 && w.PriceOf(old) == p && w.HullOf(old) == pEmpty && w.WeaponsOf(old) == 104
                    && w.FitChoices[1].On && w.FitNote == "" && w.ShipRows[0].LineHead == $"{className} · Late · " && w.ShipRows[0].LineTail == "104 of 104" && !w.ShipRows[0].Differs
                    && w.Editor.Groups.Single(g => g.PoolId == "Mag").Rows.Any(r => r.Weapon == a.M3) && w.Cost == 2 * p,
                    $"switched to Late: its standard weapons, its hull, the edit dropped ({w.PriceOf(old)}, {w.ShipRows[0].LineHead}{w.ShipRows[0].LineTail})");
        w.FitChoices[0].Command.Execute(null);
        Assert.True(old.Loadout == "Default" && old.Fit == null && w.PriceOf(old) == def && w.Cost == def + p && w.Refusal == "", "and back to Default");

        // --- The start: each ship sails in her fit ------------------------------------------------------------------------------------------------------
        int ships = state.TaskForces.Sum(t => t.Ships.Count);
        string applied = CareerStarts.Apply(sim, tf, Nation, w.Pick(null, null));
        Assert.True(applied == null, $"the start taken: {applied}");
        TaskForce group = state.TaskForces.Single(t => t.Ships.Count == 2 && t.Ships.All(h => h.UnitIni == a.Pooled.Unit) && state.TaskForces.Sum(x => x.Ships.Count(h => h.LoanedFor == 0)) == ships + 2);
        Assert.True(group.Ships[0].Loadout == "Default" && group.Ships[0].Fit == null && group.Ships[0].Ammo.TryGetValue(a.M1, out int m1) && m1 == 6
                    && group.Ships[1].Loadout == null && group.Ships[1].Ammo.TryGetValue(a.M3, out int m3) && m3 == 6,
                    $"they sail in their fits: {group.Ships[0].Loadout} / {group.Ships[1].Loadout ?? "her fit of the year"}");
        ShipyardViewModelTests.NothingLogged("the fit choice");
    }

    // An air start: no ships, no WEAPONS tab; its squadrons are the pick (Ships empty), counted by Core as before.
    public static void TheCareerBuilderLeavesAnAirStartAsItWas()
    {
        CampaignSim sim = ShipyardViewModelTests.NewSim();
        CampaignDefinition d = sim.State.Definition;
        CareerStartDefinition air = CareerStarts.For(d, Nation).FirstOrDefault(s => s.kind == CareerStartKind.Air);
        if (air == null)
            air = CareerStarts.For(d).First(s => s.kind == CareerStartKind.Air);
        string nation = air.nations.First();
        var w = new CareerWeapons(() => sim.Catalog);
        w.Offer(d, air, nation, CareerStarts.Catalogue(d, sim.Catalog, nation));
        CareerStarts.StartClass squadron = CareerStarts.AirTypes(d, sim.Catalog, air, nation).First();
        w.Count(new[] { squadron.Unit }, "My name");
        CareerStarts.Pick pick = w.Pick(new[] { squadron.Unit }, "My name");
        Assert.True(!w.HasWeaponsTab && w.Ships.Count == 0 && pick.Ships.Count == 0 && pick.Units.Count == 0 && pick.Squadrons.SequenceEqual(new[] { squadron.Unit }) && pick.Name == null,
                    "an air start: no WEAPONS tab, its squadrons the pick, the field's name");
        Assert.True(w.Spent == squadron.Price && w.BudgetHulls == squadron.Price && w.BudgetWeapons == 0 && !w.OffersEmpty(squadron) && w.Refusal == "" && w.CanStart,
                    $"counted as before: {w.Spent} of the budget, nothing against it ({w.Refusal})");
        ShipyardViewModelTests.NothingLogged("the air start");
    }

    // ---- A submarine start is free ----

    // ((The player has only one boat, as in Cold Waters, so the budget is not raised: he picks without points
    // and starts the campaign with 0 points) The dearest US submarine of the snapshot given a torpedo
    // room by hand (a 26-cell magazine of 22 standard torpedoes, a second torpedo allowed at twice the price beyond none, the game's surcharge, and a third), chosen on a
    // second catalogue as Arm does (the start catalogue is cached per catalogue).
    private static (CareerStarts.StartClass Boat, string T1, string T2, string T3) ArmBoat(CampaignSim sim)
    {
        CampaignDefinition d = sim.State.Definition;
        var catalog = (SnapshotCatalog)sim.Catalog;
        string unit = CareerStarts.Catalogue(d, SnapshotCatalog.Load(1985), Nation).Where(c => c.Submarine).OrderByDescending(c => c.Price).First().Unit;
        List<string> torpedoes = catalog.Data.AmmoCategories
            .Where(c => c.Value == AmmoCategory.Torpedo && catalog.Data.Weapons.ContainsKey(c.Key) && catalog.Data.AmmoNames.ContainsKey(c.Key))
            .Select(c => c.Key).GroupBy(k => catalog.AmmoName(k)).Select(g => g.First()).OrderBy(k => k, StringComparer.Ordinal).ToList();
        string t1 = torpedoes[0], t2 = torpedoes[1], t3 = torpedoes[2];
        ShipSpec spec = catalog.Ship(unit);
        Dictionary<string, int> load = spec.Ammo.Where(x => catalog.AmmoCategory(x.Key) != AmmoCategory.Torpedo && catalog.AmmoCategory(x.Key) != AmmoCategory.Missile)
            .ToDictionary(x => x.Key, x => x.Value);
        load[t1] = 22;
        spec.DefaultLoadout = "Default";
        spec.Ammo = new Dictionary<string, int>(load);
        spec.Loadouts.Clear();
        spec.Loadouts.Add(new ShipLoadout { Name = "Default", Ammo = new Dictionary<string, int>(load) });
        spec.Pools.Clear();
        spec.Pools["Default"] = new List<StorePool>
        {
            new StorePool { Id = "Room", Kind = PoolKind.Magazine, System = "Torpedo room", Sections = { "WeaponSystem1" }, Cells = 26, Standard = { (t1, 22) }, Allowed = { t2, t3 } },
        };
        spec.LoadoutCost.Clear();
        spec.VariantLoadouts.Clear();
        spec.LoadoutRoundPrice.Clear();
        spec.RoundPrice.Clear();
        spec.RoundPrice[t1] = 3;
        spec.RoundPrice[t2] = 4;
        spec.RoundPrice[t3] = 5;
        spec.Premium.Clear();
        spec.Premium[t2] = 2;
        CareerStarts.StartClass boat = CareerStarts.Catalogue(d, catalog, Nation).Single(c => c.Unit == unit);
        Assert.True(boat.Submarine && Fits.HasPools(spec, "Default") && StoresEditor.PremiumText(spec, "Default", t2) == "x2 above 0", $"(the boat: {unit} at {boat.Price})");
        return (boat, t1, t2, t3);
    }

    // (A submarine start: nothing priced (the list, the pill, the fit, the Add button, the task force's line), no Add empty, the boat
    // taken with her price over the budget (Add not greyed, Core not refusing), her weapons in words; the WEAPONS tab without the bar, its legend and points
    // (the editor's NoPrices: no PER ROUND, no surcharge, no price in the drop-down), + stopped by the room only; TAKE COMMAND still refused for a boat
    // with no rounds; the career begins with 0 points. A task force start at the same budget as before: the boat over it, greyed, priced.
    public static void TheCareerBuilderLetsASubmarineStartChooseFree()
    {
        CampaignSim sim = ShipyardViewModelTests.NewSim(career: true);
        CampaignDefinition d = sim.State.Definition;
        IUnitCatalog catalog = sim.Catalog;
        var (boat, t1, t2, _) = ArmBoat(sim);
        int budget = CareerStarts.Budget(d);
        CareerStartDefinition sub = CareerStarts.For(d, Nation).First(s => s.kind == CareerStartKind.Sub);
        DateTime clock = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        StoresEditor.Clock = () => clock;
        StoresEditor.ShiftHeld = () => false;
        try
        {
            // (Her price over the budget.)
            d.careerStarts.budget = boat.Price - 1;
            CareerWeapons w = Builder(sim, CareerStartKind.Sub), tf = Builder(sim);
            w.Changed += () =>
            {
                w.Count(null, null);
                w.Refill();
            };
            Assert.True(w.Free && CareerStarts.Free(sub) && !tf.Free && !Builder(sim, CareerStartKind.Air).Free, "a submarine start is free, a task force and an air start not");

            // --- The list, the details, the one button: no price; her price no bar ---------------------------------------------------------------------
            Assert.True(w.EmptyPriceText(boat) == "" && w.DetailPrice(boat) == "" && w.LoadoutPrice(boat, "Default") == "" && w.AddPriceText(boat) == ""
                        && !w.OffersEmpty(boat) && !w.CanAddEmpty(boat) && w.AddEmptyTip(boat) == "", "nothing priced, no Add empty");
            Assert.True(w.CanAdd(boat) && w.AddTip(boat) == "Take her, with her standard weapons." && !w.AddTip(boat).Contains("pts"), $"her price over the budget no bar: {w.AddTip(boat)}");
            Assert.True(!tf.CanAdd(boat) && tf.AddTip(boat) == $"Over the budget: {Math.Max(0, tf.Left)} pts left." && tf.DetailPrice(boat).EndsWith("pts empty")
                        && tf.AddPriceText(boat) == $" · {boat.Price:N0}" && tf.OffersEmpty(boat) && tf.EmptyPriceText(boat).Length > 0,
                        $"a task force start at the same budget as before: {tf.AddTip(boat)} / {tf.DetailPrice(boat)}");
            Assert.True(CareerWeapons.NoBudgetText == "No budget" && CareerWeapons.ZeroPointsText == "You start the campaign with 0 points" && CareerWeapons.TakeBoatText == "Take this boat"
                        && CareerWeapons.FreeBudgetText == "A submarine start is free: choose your boat and her weapons. Your career begins with 0 points.", "the submarine start's words");

            // --- Taken: Core takes her over the budget; her line names her weapons, no points ----------------------------------------------------------
            CareerStarts.PickedShip taken = w.Add(boat, false);
            w.Count(null, null);
            Assert.True(w.Spent == boat.Price && w.Spent > CareerStarts.Budget(d) && w.Refusal == "" && w.CanStart && CareerStarts.Refused(d, catalog, sub, Nation, PickOf(w)) == null,
                        $"taken over the budget ({w.Spent} > {CareerStarts.Budget(d)}): {w.Refusal}");
            CareerWeapons.LineupEntry line = w.Lineup().Single();
            Assert.True(line.PriceText == "" && line.SplitHead == "" && line.SplitTail == "" && w.WeaponsWords(taken) == "standard weapons", $"her line: '{line.PriceText}' '{line.SplitHead}{line.SplitTail}'");
            Assert.True(w.SubsFull && !w.CanAdd(boat) && w.AddTip(boat) == w.SubsFullText, "the start's one boat picked");

            // --- The WEAPONS tab: no bar, no legend, no points; the editor without prices -----------------------------------------------------------
            w.Open();
            StoresEditor e = w.Editor;
            Assert.True(w.Chosen == taken && e.NoPrices && e.PriceColumn.Value == 0 && e.PriceHeadVisibility == Visibility.Collapsed && e.SpendMost == null && e.SpendRefusal == null,
                        "the editor's NoPrices on, no spending limit");
            Assert.True(w.BudgetBarVisibility == Visibility.Collapsed && w.AvailableText == "" && w.LegendHulls == "" && w.LegendOthers == "" && w.LegendShip == "" && w.LegendLeft == ""
                        && w.ChosenFit == "Default fit" && w.ShipRows.Single().LineTail == "standard weapons" && w.Explain == CareerWeapons.FreeExplainText
                        && !w.StandardTip.Contains("budget") && !w.EmptyShipTip.Contains("points"), $"the tab: {w.ChosenTitle} / {w.ChosenFit} / {w.ShipRows.Single().LineHead}{w.ShipRows.Single().LineTail}");
            StoresPoolGroup room = e.Groups.Single();
            Assert.True(room.Rows.All(r => r.Price == "" && r.Premium == "" && r.PremiumVisibility == Visibility.Collapsed) && room.AddChoices.Any(c => c.Weapon == t2) && room.AddChoices.All(c => c.Price == ""),
                        "no price nor surcharge in the rows and the drop-down");
            Assert.True(e.AddType("Room", t2) && room.Rows.Single(r => r.Weapon == t2).Price == "" && room.Rows.Single(r => r.Weapon == t2).Premium == "", "an added type: no price, no surcharge");

            // --- + stopped by the room alone ----------------------------------------------------------------------------------------------------------
            Assert.True(e.Step("Room", t2, 1) && e.Step("Room", t2, StoresEditor.ShiftStep) && taken.Fit != null && taken.Fit.Of("Room", t2) == 4 && e.Status == ""
                        && room.Rows.Single(r => r.Weapon == t2).Most == "(4)", $"up to the room: {taken.Fit?.Of("Room", t2)} ({e.Status})");
            Assert.True(!e.Step("Room", t2, 1) && !e.Status.Contains("point") && !e.Status.Contains("budget") && e.Status.Length > 0, $"the room full: {e.Status}");
            Assert.True(w.ShipRows.Single().LineTail == "her own weapons" && w.WeaponsWords(taken) == "her own weapons" && w.Totals.All(t => t.Points == "") && w.Totals.Count == 2
                        && w.Refusal == "" && w.CanStart, $"her own weapons, rounds only in the group's weapons ({string.Join(", ", w.Totals.Select(t => $"{t.Name} {t.Rounds} '{t.Points}'"))})");

            // --- TAKE COMMAND's other rules stand: no rounds, refused in today's words -------------------------------------------------------------
            w.EmptyCommand.Execute(null);
            string noRounds = CareerStarts.NoRoundsText(catalog, new[] { boat.Unit });
            Assert.True(w.Refusal == noRounds && !w.CanStart && w.WeaponsWords(taken) == "weapons none" && w.ShipRows.Single().LineTail == "weapons none", $"no rounds: {w.Refusal}");
            w.StandardCommand.Execute(null);
            Assert.True(taken.Fit == null && w.Refusal == "" && w.CanStart, "her standard weapons again");

            // (The balance's note: what the group lacks, nothing of points.)
            Assert.True(CareerForce.BalanceNote((3, 3, 3), 1, -5, null, free: true) == "A balanced group." && CareerForce.BalanceNote((0, 3, 1), 1, -5, null, free: true) == "Thinnest in air defence."
                        && CareerForce.BalanceNote((0, 3, 1), 1, 10, "a Knox (95)") == "Thinnest in air defence; the points left still buy a Knox (95).", "the balance's note");
            // (Nothing picked: a boat in a submarine start, a ship else.)
            Assert.True(CareerForce.BalanceNote((0, 0, 0), 0, 0, null, free: true) == "Nothing picked yet: add a boat from the catalogue."
                        && CareerForce.BalanceNote((0, 0, 0), 0, 0, null) == "Nothing picked yet: add a ship from the catalogue.", "the empty pick's note");

            // --- The career begins with no points ----------------------------------------------------------------------------------------------------
            Assert.True(sim.State.Points[sim.State.PlayerSideId] > 0, "(the side has points before)");
            string applied = CareerStarts.Apply(sim, sub, Nation, w.Pick(null, null));
            Assert.True(applied == null && sim.State.Points[sim.State.PlayerSideId] == 0, $"the start taken ({applied}): {sim.State.Points[sim.State.PlayerSideId]} points");
            ShipyardViewModelTests.NothingLogged("the free submarine start");
        }
        finally
        {
            StoresEditor.Clock = () => DateTime.UtcNow;
            d.careerStarts.budget = budget;
        }
    }

    // (The editor's option off by default: a task force start's editor (and the Shipyard's, the Refits tab's: their own
    // editors, never NoPrices) keeps PER ROUND, its prices and the surcharge.)
    public static void TheWeaponsEditorKeepsItsPricesOutsideASubmarineStart()
    {
        CampaignSim sim = ShipyardViewModelTests.NewSim();
        Armed a = Arm(sim);
        CareerWeapons w = Builder(sim);
        w.Add(a.Pooled, false);
        w.Count(null, null);
        w.Open();
        Assert.True(!new StoresEditor(sim.Catalog).NoPrices && !w.Editor.NoPrices && w.Editor.PriceColumn.Value == StoresEditor.PriceWidth && w.Editor.PriceHeadVisibility == Visibility.Visible
                    && w.Editor.SpendMost != null && w.Editor.Groups.SelectMany(g => g.Rows).All(r => r.Price.Length > 0) && w.BudgetBarVisibility == Visibility.Visible
                    && w.Lineup()[0].PriceText.EndsWith(" pts") && w.ShipRows[0].LineTail == "95 of 95", "a task force start: prices as before");
        ShipyardViewModelTests.NothingLogged("the task force start's editor");
    }

    // ---- The screen's own wiring ----

    // What can't be built outside the game, read in its source: the setup screen's model (CareerSetupViewModel needs the game's pictures, its unit
    // reference windows, his own portraits' textures and the menu's chart) hands its counting to CareerWeapons (tested above) and its start to
    // Weapons.Pick; the menu page (StartScreen, the game's menu system) hosts the editor with the wheel and the tick.
    public static void TheSetupScreenWiresTheWeaponsTab()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(m => m.Key == "RepoDir").Value;
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { repo, "src", "UI" }.Concat(path).ToArray()));
        string force = Source("Start", "CareerSetupViewModel.Force.cs"), setup = Source("Start", "CareerSetupViewModel.cs"), screen = Source("Start", "StartScreen.cs"),
            view = Source("Start", "CareerSetup.xaml");
        Assert.True(force.Contains("Weapons.Offer(_campaign, _startDef, _nation, _offered, CareerStarts.StartRank);")
                    && force.Contains("string picked = Weapons.PickDetailFit(SelectedClass, _detailLoadout, loadout);") && Regex.IsMatch(force, @"_hullIndex = 0;\s+(//[^\n]*\n\s+)*_detailLoadout = null;") && force.Contains("public Visibility WeaponsTabVisibility => Weapons.HasWeaponsTab")
                    && force.Contains("private CareerStarts.Pick Pick() => Weapons.Pick(_squadrons, _forceName);") && !Regex.IsMatch(force, @"\bUnits\s*=")
                    && force.Contains("Weapons.Count(_squadrons, _forceName);") && force.Contains("foreach (CareerWeapons.LineupEntry entry in Weapons.Lineup())")
                    && force.Contains("var dots = Weapons.Dots;") && force.Contains("public bool CanAddEmpty => Weapons.CanAddEmpty(SelectedClass, _detailLoadout);")
                    && force.Contains("Add(c, empty, AirStart ? null : _detailLoadout, AirStart ? null : Weapons.ShownHull(c.Unit, _hullIndex));")
                    && setup.Contains("public bool CanStart => !Career || Weapons.CanStart;") && setup.Contains("public string StartTip => Career ? Weapons.StartTip"),
                    "the screen's counting, Add buttons, task force, balance and TAKE COMMAND: CareerWeapons'");
        Assert.True(force.Contains("_weapons.Changed += () => Tally(full: false);") && Regex.IsMatch(force, @"if \(full\)\s+\{\s+Lineup\.Clear\(\);")
                    && Regex.IsMatch(force, @"else if \(was\)\s+Count\(\);"),
                    "a click in the editor counts only the WEAPONS tab's figures; the BUILDER tab's lists as it shows again");
        Assert.True(screen.Contains("StoresWheel.Attach(view);") && screen.Contains("Tick(setupPage, setup.Tick);") && view.Contains("x:Name=\"StoresEditorPlace\"")
                    && view.Contains("<!-- include: StripStyles.xaml") && view.Contains("<!-- include: StoresEditor.xaml"), "the editor hosted: the wheel, the tick, its scope");
        // ((1.0.1 rq-encyc) Each weapon row's (i) in the builder too: the editor's hooks set as it is made, through the screen's own
        // window host (ReferenceFrom: UnitReference.OpenFrom), none while it is missing; a weapon looked up in the game's weapon list (WeaponMuseumEntries)
        // and opened with its weapon page (ObjectWeaponInformationViewModel), after the units' (the Shipyard's and the Refits tab's (i) through
        // FleetPictures, UnitReference.Available and Open).)
        string reference = Source("Kit", "UnitReference.cs");
        Assert.True(force.Contains("_weapons.Editor.HasReference = WeaponHasReference;") && force.Contains("_weapons.Editor.OpenReference = weapon =>")
                    && Regex.IsMatch(force, @"if \(_reference == null \|\| ReferenceUnavailable != null \|\| weapon == null\)\s+return false;")
                    && screen.Contains("setup.ReferenceFrom((unit, loadout) => UnitReference.OpenFrom(from, unit, loadout)"),
                    "the builder's (i) through the screen's window host");
        Assert.True(reference.Contains("Entries(\"WeaponMuseumEntries\")") && reference.Contains("new ObjectWeaponInformationViewModel(CampaignView.Instance, weapon)")
                    && reference.Contains("new ObjectWeaponInformationViewModel(from, weapon)") && reference.Contains("return Entry(iniRef) != null || WeaponEntry(iniRef) != null;"),
                    "a weapon found in the game's weapon list and opened on its weapon page");
    }

    // ((The list's version rows and the Fit box removed) Read in the setup screen's source (its model needs the game):
    // a class is one row with its own Add, her fit of the year (Add(c), no loadout) in every kind of start; no version rows, no chevron, no "Standard" name
    // for the Default fit (FitLabel); Unit details' Fit box still lists every fit of the class, each picked by its click (PickDetailFit), priced by
    // CareerWeapons (none in a submarine start) and locked by FitLock as before.
    public static void TheClassListIsOneRowAClassAndTheFitBoxChooses()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(m => m.Key == "RepoDir").Value;
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { repo, "src", "UI" }.Concat(path).ToArray()));
        string force = Source("Start", "CareerSetupViewModel.Force.cs"), rows = Source("Start", "CareerSetupRows.cs"), view = Source("Start", "CareerSetup.xaml");
        Assert.True(!rows.Contains("VersionRow") && !rows.Contains("Versions") && !rows.Contains("ChevronVisibility") && !rows.Contains("AddVisibility")
                    && !force.Contains("VersionRow") && !force.Contains("row.Expanded") && !view.Contains("{Binding Versions}") && !view.Contains("ChevronVisibility"),
                    "no version rows, no chevron, Add always shown");
        Assert.True(Regex.Matches(force, @"row\.AddCommand = new DelegateCommand\(_ => Add\(c\)\);").Count == 2, "the ship's and the squadron's row: one Add, her fit of the year");
        Assert.True(force.Contains("IEnumerable<ShipLoadout> fits = spec.Loadouts.Count > 0 ? spec.Loadouts.OrderBy(l => l.Year)") && force.Contains("ChooseCommand = new DelegateCommand(_ => PickDetailFit(name)),")
                    && force.Contains("string locked = offered == null ? null : this.Weapons.FitLock(offered, name);") && force.Contains("this.Weapons.LoadoutPrice(offered, name)"),
                    "the Fit box: every fit, picked by a click, locked and priced as before");
        Assert.True(force.Contains("private static string LoadoutName(string loadout) => CareerWeapons.FitLabel(loadout);") && !Source("Start", "CareerWeapons.cs").Contains("\"Standard\""),
                    "one name for the Default fit");
    }

    // (The setup screen's submarine start, read in its source as above (its model needs the game): one switch, FreeStart, from Core's
    // CareerStarts.Free; the header's two lines, the class list's heads and rows, the pill, the fits' caption, "Take this boat", the boat's line, the Budget
    // box's one sentence, the balance's note, the rail's line and the step-02 budget line from it; the page's bindings for each; a task force start's
    // words untouched ("Add to task force", EMPTY / STANDARD, "N pts left", "Force value").
    public static void TheSetupScreenDrivesASubmarineStartFromOneSwitch()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(m => m.Key == "RepoDir").Value;
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { repo, "src", "UI" }.Concat(path).ToArray()));
        string force = Source("Start", "CareerSetupViewModel.Force.cs"), orders = Source("Start", "CareerSetupViewModel.Orders.cs"), view = Source("Start", "CareerSetup.xaml");
        Assert.True(force.Contains("private bool FreeStart => CareerStarts.Free(_startDef);") && Regex.Matches(force, @"CareerStarts\.Free\(").Count == 1
                    && force.Contains("PointsLeft = CareerWeapons.NoBudgetText;") && force.Contains("ForceValue = CareerWeapons.ZeroPointsText;")
                    && force.Contains("public string EmptyHead => AirStart || FreeStart ? \"\" : \"EMPTY\";") && force.Contains("public string PriceHead => AirStart ? \"PRICE\" : FreeStart ? \"\" : \"STANDARD\";")
                    && force.Contains("PriceText = FreeStart ? \"\" : $\"{c.Price}\"")
                    && force.Contains("public string LoadoutsNote => AirStart ? \"\" : FreeStart ? \"standard weapons\" : \"standard weapons · price\";")
                    && force.Contains("(FreeStart ? $\" · {Weapons.WeaponsWords(entry.Ship)}\" : \"\")") && force.Contains("Weapons.Ships.Count, left, cheapest == null")
                    && force.Contains(", FreeStart);") && force.Contains("(FreeStart ? \"\" : $\" · {cost} / {budget}\")")
                    && force.Contains("PointsLeft = $\"{left} pts left\";") && force.Contains("ForceValue = $\"Force value {cost} / {budget}\";")
                    && orders.Contains("FreeStart ? \"none\""), "one switch drives the submarine start; a task force's words as before");
        foreach (string binding in new[] { "{Binding DetailPriceVisibility}", "{Binding AddToForceVisibility}", "{Binding TakeBoatVisibility}", "{Binding TakeBoatText}", "{Binding FreeBudgetText}",
                                           "{Binding FreeBudgetVisibility}", "{Binding BudgetBoxVisibility}", "{Binding BudgetBarVisibility}", "{Binding StandardTip}", "{Binding EmptyShipTip}" })
            Assert.True(view.Contains(binding), $"the page binds {binding}");
        Assert.True(view.Contains("<Run Text=\"Add to task force\"/><Run Text=\"{Binding AddPriceText}\"/>") && Source("Kit", "StoresEditor.xaml").Contains("Visibility=\"{Binding PriceHeadVisibility}\""),
                    "Add to task force kept; PER ROUND hidden by the editor's option");
    }

    // ---- The tab's XAML laid out ----

    // CareerSetup.xaml's WEAPONS body and its group's weapons, in the screen's own root resources (the editor's scope inside, as the file has it), bound to the
    // builder: the body at its widest, 1080p (the builder's left area with the WEAPONS tab's right column at .6: 1385 x 830), and its narrowest, 150 % UI scale
    // (892 x 470, narrow: the ships' column 240); the group's weapons at 150 % (268 wide). Nothing cut; the editor's three weapons and its head shown; the
    // Shipyard's guarantee for a weapon's name (the same probe: "RIM-66B Standard" whole beside a year) at both.
    public static void TheWeaponsTabLaysOut()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(m => m.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        System.Xml.Linq.XElement root = System.Xml.Linq.XDocument.Parse(Read("CareerSetup.xaml")).Root;
        string resources = string.Concat(root.Elements().First(e => e.Name.LocalName == "Grid.Resources").Nodes().Select(n => n.ToString()));
        string Part(string name)
        {
            System.Xml.Linq.XElement part = root.Descendants().Single(e => e.Attributes().Any(x => x.Name.LocalName == "Name" && x.Value == name));
            // (Written from its place in the document, so its x: prefix stays x:; its DataContext, the screen's Weapons, given by the test instead.)
            string text = part.ToString();
            Assert.True(text.Contains(" DataContext=\"{Binding Weapons}\""), $"({name} is bound to the screen's Weapons)");
            return text.Replace(" DataContext=\"{Binding Weapons}\"", "");
        }
        CampaignSim sim = ShipyardViewModelTests.NewSim();
        Armed a = Arm(sim);
        CareerWeapons w = Builder(sim);
        w.Add(a.Pooled, false);
        w.Add(a.Pooled, true);
        w.Add(a.Plain, false);
        w.Open();
        const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";
        var probe = new TextBlock { Text = "RIM-66B Standard", FontSize = 12 };
        var year = new TextBlock { Text = "1967", FontSize = 11 };
        probe.Measure(new Size(1000, 100));
        year.Measure(new Size(1000, 100));
        foreach (var (name, width, height, narrow, part) in new[]
                 {
                     ("1080p", 1385.0, 830.0, false, "WeaponsBody"), ("150 %", 892.0, 470.0, true, "WeaponsBody"),
                     ("the group's weapons at 150 %", 268.0, 300.0, true, "GroupWeapons"),
                 })
        {
            w.Narrow(narrow);
            string xaml = $"<Grid {Ns} Width=\"{width}\" Height=\"{height}\" TextElement.FontSize=\"12\"><Grid.Resources>{resources}</Grid.Resources>{Part(part)}</Grid>";
            var view = (FrameworkElement)GUI.ParseXaml(XamlInclude.Expand(xaml, Read));
            Assert.True(view != null, $"{name}: parsed");
            view.DataContext = w;
            View host = GUI.CreateView(view);
            host.SetSize((int)width, (int)height);
            double time = 0;
            Layout.Settle(host, view, ref time);
            ShipyardViewModelTests.NothingLogged(name);
            Layout.Check(view, name);
            if (part == "WeaponsBody")
            {
                List<FrameworkElement> numbers = Layout.Descendants(view).OfType<FrameworkElement>().Where(e => e.Name == "StoresRounds" && Layout.Shown(e)).ToList();
                Assert.True(numbers.Count == 3 && Layout.Descendants(view).OfType<TextBlock>().Any(t => Layout.Shown(t) && t.Text == "IN MAGAZINE")
                            && Layout.Descendants(view).OfType<TextBlock>().Any(t => Layout.Shown(t) && t.Text == w.AvailableText)
                            && Layout.Descendants(view).OfType<Ellipse>().Count(e => Layout.Shown(e) && e.Width == 7) >= 1, $"{name}: the editor's rows ({numbers.Count}), its head, the bar, the disc");
                // (The Shipyard's guarantee: "RIM-66B Standard" whole beside a year in every row's name place.)
                List<FrameworkElement> cells = Layout.Descendants(view).OfType<FrameworkElement>().Where(e => e.Name == "StoresNameCell" && Layout.Shown(e)).ToList();
                Assert.True(cells.Count == 3, $"{name}: the name places ({cells.Count})");
                foreach (FrameworkElement cell in cells)
                {
                    double place = ((Grid)VisualTreeHelper.GetParent(cell)).ColumnDefinitions[2].ActualWidth - cell.Margin.Left;
                    Assert.True(place - year.DesiredSize.Width - 6 >= probe.DesiredSize.Width, $"{name}: the name's place {place:0} for {probe.DesiredSize.Width:0} and a year");
                }
            }
        }
        ShipyardViewModelTests.NothingLogged("the WEAPONS tab's layout");
    }

    // (The same WEAPONS body and group's weapons laid out for a submarine start, its boat's torpedo room edited (three
    // torpedoes, one with the game's surcharge), at 1080p and at 150 % UI scale: nothing cut by the layout checks, the editor's rows and head shown, and no
    // shown text with "pts", a price or a surcharge: no PER ROUND, no "x2 above", no bar.
    public static void TheSubmarineWeaponsTabLaysOutWithoutPoints()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(m => m.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        System.Xml.Linq.XElement root = System.Xml.Linq.XDocument.Parse(Read("CareerSetup.xaml")).Root;
        string resources = string.Concat(root.Elements().First(e => e.Name.LocalName == "Grid.Resources").Nodes().Select(n => n.ToString()));
        string Part(string name) => root.Descendants().Single(e => e.Attributes().Any(x => x.Name.LocalName == "Name" && x.Value == name)).ToString().Replace(" DataContext=\"{Binding Weapons}\"", "");
        CampaignSim sim = ShipyardViewModelTests.NewSim();
        var (boat, t1, t2, t3) = ArmBoat(sim);
        CareerWeapons w = Builder(sim, CareerStartKind.Sub);
        w.Changed += () =>
        {
            w.Count(null, null);
            w.Refill();
        };
        w.Add(boat, false);
        w.Count(null, null);
        w.Open();
        Assert.True(w.Editor.AddType("Room", t2) && w.Editor.Step("Room", t2, 2) && w.Editor.AddType("Room", t3) && w.Editor.Step("Room", t3, 1),
                    "(her room edited: two of the second torpedo, one of the third)");
        const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";
        foreach (var (name, width, height, narrow, part) in new[]
                 {
                     ("1080p", 1385.0, 830.0, false, "WeaponsBody"), ("150 %", 892.0, 470.0, true, "WeaponsBody"),
                     ("the group's weapons at 150 %", 268.0, 300.0, true, "GroupWeapons"),
                 })
        {
            w.Narrow(narrow);
            string xaml = $"<Grid {Ns} Width=\"{width}\" Height=\"{height}\" TextElement.FontSize=\"12\"><Grid.Resources>{resources}</Grid.Resources>{Part(part)}</Grid>";
            var view = (FrameworkElement)GUI.ParseXaml(XamlInclude.Expand(xaml, Read));
            Assert.True(view != null, $"{name}: parsed");
            view.DataContext = w;
            View host = GUI.CreateView(view);
            host.SetSize((int)width, (int)height);
            double time = 0;
            Layout.Settle(host, view, ref time);
            ShipyardViewModelTests.NothingLogged(name);
            Layout.Check(view, name);
            List<string> shown = Layout.Descendants(view).OfType<TextBlock>().Where(Layout.Shown).Select(t => t.Text ?? "").ToList();
            Assert.True(shown.All(t => !t.Contains("pts") && !t.Contains("PER ROUND") && !t.Contains(" above ") && !t.Contains("available of")),
                        $"{name}: no points shown ({string.Join(" | ", shown.Where(t => t.Contains("pts") || t.Contains("PER ROUND") || t.Contains(" above ")))})");
            if (part == "WeaponsBody")
                Assert.True(Layout.Descendants(view).OfType<FrameworkElement>().Count(e => e.Name == "StoresRounds" && Layout.Shown(e)) == 3 && shown.Contains("IN MAGAZINE")
                            && shown.Contains("Default fit") && shown.Contains(CareerWeapons.FreeExplainText), $"{name}: the editor's three rows, its head, her fit, the line under the boats");
            else
                Assert.True(shown.Contains(catalogName(t2)), $"{name}: the group's weapons");
        }
        ShipyardViewModelTests.NothingLogged("the submarine WEAPONS tab's layout");
        string catalogName(string weapon) => sim.Catalog.AmmoName(weapon);
    }
}
