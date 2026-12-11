using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1, the openings harness's "buy" mode, OpeningsLongRunTests) The player's side spending its procurement points as a sensible Theatre
// Commander would: each campaign day, for the warships and aircraft it lost in battle (Battles.Fought: its units destroyed, merchants and landing
// ships left out), replacements ordered at the shipyard through Shipyards.Order (the UI's own path, ProcurementViewModel.OrderSelected), the
// cheapest loss first, as long as the points last: the same class and flag where the catalogue offers it, else the same class under another
// flag of the side, else (ships) the orderable class of the same kind (submarine or surface) priced nearest the lost one's worth. Aircraft by
// type, as many as were lost in one order. Delivered by the game's own build times (Shipyards.Update). Its points earned (battles and the rest),
// spent, ordered and delivered, per day.
internal sealed class OpeningsBuyer
{
    private readonly CampaignSim _sim;
    private readonly string _side;
    // Losses not yet ordered: (unit, nation, aircraft).
    private readonly List<(string Unit, string Nation, bool Aircraft)> _owed = new List<(string, string, bool)>();
    private readonly Dictionary<int, BuildOrder> _orders = new Dictionary<int, BuildOrder>();
    public int SpentToday, ShipsOrderedToday, AircraftOrderedToday, ShipsDeliveredToday, AircraftDeliveredToday, Substitutes, Unorderable;
    public int Spent, ShipsOrdered, AircraftOrdered, ShipsDelivered, AircraftDelivered, ShipsLost, AircraftLost;
    public readonly List<string> Log = new List<string>();
    private readonly HashSet<string> _toldRefused = new HashSet<string>();

    public OpeningsBuyer(CampaignSim sim)
    {
        _sim = sim;
        _side = sim.State.PlayerSideId;
        sim.Battles.Fought += (plan, destroyed) =>
        {
            if (plan == null || destroyed == null)
                return;
            foreach (BattleUnit u in plan.Units.Where(u => u.SideId == _side && destroyed.Contains(u.Tag)))
            {
                if (u.Kind == BattleUnitKind.Aircraft)
                {
                    _owed.Add((u.UnitIni, u.Nation, true));
                    AircraftLost++;
                }
                else if ((u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine) && Scoring.Combatant(sim.Catalog, u) && u.TaskForce?.Convoy == null)
                {
                    _owed.Add((u.UnitIni, u.Nation, false));
                    ShipsLost++;
                }
            }
        };
    }

    private int CostOf(CatalogueEntry e, int count) => _sim.Shipyards.OrderCostOf(e, null, count);

    // The entry a loss is replaced with, and whether it is a substitute.
    private (CatalogueEntry Entry, bool Substitute) EntryFor(string unit, string nation, bool aircraft)
    {
        List<CatalogueEntry> entries = _sim.Shipyards.CatalogueOf(_side).Where(e => e.aircraft == aircraft && !e.ground).ToList();
        CatalogueEntry same = entries.FirstOrDefault(e => e.unit == unit && e.nation == nation) ?? entries.FirstOrDefault(e => e.unit == unit);
        if (same != null)
            return (same, false);
        if (aircraft)
        {
            // (A type the catalogue does not sell (another flag's): the side's aircraft priced nearest its worth.)
            double value;
            try
            {
                value = Scoring.AircraftValue(_sim.Catalog.Aircraft(unit));
            }
            catch (Exception)
            {
                value = 50;
            }
            CatalogueEntry near = entries.OrderBy(e => Math.Abs(CostOf(e, 1) - value)).FirstOrDefault();
            return (near, near != null);
        }
        bool sub = _sim.Catalog.IsSubmarine(unit);
        double worth;
        try
        {
            worth = Scoring.ShipValue(_sim.Catalog.Ship(unit));
        }
        catch (Exception)
        {
            worth = 100;
        }
        int lift = 0;
        CatalogueEntry best = entries.Where(e => _sim.Catalog.IsSubmarine(e.unit) == sub && !(_sim.State.Definition.ground?.lift?.TryGetValue(e.unit, out lift) == true && lift > 0))
            .OrderBy(e => Math.Abs(CostOf(e, 1) - worth)).FirstOrDefault();
        return (best, best != null);
    }

    // Once a campaign day: the owed losses, cheapest first, ordered while the points last.
    public void Buy()
    {
        CampaignState state = _sim.State;
        Shipyards yards = _sim.Shipyards;
        // (Aircraft by type and flag, one order for all lost; ships one by one.)
        var wants = new List<(string Unit, string Nation, bool Aircraft, int Count)>();
        foreach (var g in _owed.Where(o => o.Aircraft).GroupBy(o => (o.Unit, o.Nation)))
            wants.Add((g.Key.Unit, g.Key.Nation, true, g.Count()));
        foreach (var o in _owed.Where(o => !o.Aircraft))
            wants.Add((o.Unit, o.Nation, false, 1));
        var priced = wants.Select(w => (Want: w, Pick: EntryFor(w.Unit, w.Nation, w.Aircraft))).ToList();
        foreach (var x in priced.Where(x => x.Pick.Entry == null))
        {
            Unorderable += x.Want.Count;
            Log.Add($"{state.Now:MM-dd} cannot order {x.Want.Count} x {x.Want.Unit} ({x.Want.Nation}): not in the catalogue");
            Remove(x.Want);
        }
        foreach (var x in priced.Where(x => x.Pick.Entry != null).OrderBy(x => CostOf(x.Pick.Entry, x.Want.Count)))
        {
            int count = x.Want.Count;
            // (Aircraft: as many as the points pay for, at least one.)
            while (count > 0 && state.PointsOf(_side) < CostOf(x.Pick.Entry, count))
                count--;
            if (count == 0)
                continue;
            int before = state.PointsOf(_side);
            var known = new HashSet<int>(state.BuildOrders.Select(o => o.Id));
            string refused = yards.Order(x.Pick.Entry, null, x.Want.Aircraft ? count : 0);
            if (refused != null)
            {
                // (Locked, at its class limit, no yard: tried again tomorrow; a class never orderable is dropped after logging.)
                if (_toldRefused.Add($"{x.Pick.Entry.unit}: {refused}"))
                    Log.Add($"{state.Now:MM-dd} refused {count} x {x.Pick.Entry.unit}: {refused}");
                if (refused.StartsWith("Not enough points", StringComparison.Ordinal))
                    continue;
                if (!x.Pick.Substitute && !x.Want.Aircraft)
                {
                    var sub = EntryForOther(x.Want.Unit, x.Pick.Entry);
                    if (sub != null && state.PointsOf(_side) >= CostOf(sub, 1) && yards.Order(sub, null, 0) == null)
                    {
                        Substitutes++;
                        Done(x.Want, 1, before, known, sub.unit + " for " + x.Want.Unit);
                    }
                }
                continue;
            }
            if (x.Pick.Substitute)
                Substitutes++;
            Done(x.Want, count, before, known, x.Pick.Substitute ? $"{x.Pick.Entry.unit} for {x.Want.Unit}" : x.Pick.Entry.unit);
        }
    }

    // A substitute when the like-for-like order is refused (locked, a class limit): the nearest-priced other orderable class of the kind.
    private CatalogueEntry EntryForOther(string unit, CatalogueEntry refused)
    {
        bool sub = _sim.Catalog.IsSubmarine(unit);
        double worth = CostOf(refused, 1);
        int lift = 0;
        return _sim.Shipyards.CatalogueOf(_side).Where(e => !e.aircraft && !e.ground && e.unit != unit && _sim.Catalog.IsSubmarine(e.unit) == sub
                                                            && !(_sim.State.Definition.ground?.lift?.TryGetValue(e.unit, out lift) == true && lift > 0))
            .OrderBy(e => Math.Abs(CostOf(e, 1) - worth)).FirstOrDefault();
    }

    private void Done((string Unit, string Nation, bool Aircraft, int Count) want, int count, int before, HashSet<int> known, string what)
    {
        CampaignState state = _sim.State;
        int cost = before - state.PointsOf(_side);
        SpentToday += cost;
        Spent += cost;
        foreach (BuildOrder o in state.BuildOrders.Where(o => !known.Contains(o.Id)))
            _orders[o.Id] = o;
        if (want.Aircraft)
        {
            AircraftOrderedToday += count;
            AircraftOrdered += count;
        }
        else
        {
            ShipsOrderedToday++;
            ShipsOrdered++;
        }
        Log.Add($"{state.Now:MM-dd} ordered {count} x {what} for {cost}");
        for (int i = 0; i < count; i++)
            Remove(want);
    }

    private void Remove((string Unit, string Nation, bool Aircraft, int Count) want)
    {
        for (int n = 0; n < (want.Aircraft ? 1 : 1); n++)
        {
            int i = _owed.FindIndex(o => o.Unit == want.Unit && o.Nation == want.Nation && o.Aircraft == want.Aircraft);
            if (i >= 0)
                _owed.RemoveAt(i);
        }
    }

    // Every step: our orders gone from the list are delivered (no order of ours is cancelled).
    public void Step()
    {
        CampaignState state = _sim.State;
        var live = new HashSet<int>(state.BuildOrders.Select(o => o.Id));
        foreach (var kv in _orders.Where(kv => !live.Contains(kv.Key)).ToList())
        {
            if (kv.Value.Aircraft)
            {
                AircraftDeliveredToday += kv.Value.Count;
                AircraftDelivered += kv.Value.Count;
            }
            else
            {
                ShipsDeliveredToday++;
                ShipsDelivered++;
            }
            _orders.Remove(kv.Key);
        }
    }

    public int Owed => _owed.Count;

    public void NewDay() => SpentToday = ShipsOrderedToday = AircraftOrderedToday = ShipsDeliveredToday = AircraftDeliveredToday = 0;
}
