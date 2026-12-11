using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // A catalog whose ships' and aircraft's date-based weapons (the game's DateBased_<x>=<year>,<weapon>|...) are named for a year
    // that can move on (Game/Units/UnitCatalog).
    internal interface IDatedWeapons
    {
        // The year its full loads and loadouts name the date-based weapons for.
        int WeaponsYear { get; }

        // Named for `year` from now on (full loads, loadouts).
        void SetWeaponsYear(int year);

        // A ship type's stores in a loadout (null: its class's default), slot by slot: the weapon each holds named for `fromYear`,
        // the one it holds named for `toYear` (null: none then), and how many rounds it holds.
        List<(string From, string To, int Count)> Changes(string unitIni, string loadout, int fromYear, int toYear);
    }

    // (0.25, audit F31) The game names a ship's date-based weapons for the battle's date (Utils.ResolveDateBasedAmmo: the mission's
    // year), and the campaign named them for its start year: from 1 January 1986 a Los Angeles fired Mk48 ADCAPs in battle while her
    // stock was of Mk48 mod 4, so none was charged (fired "beyond the stock") and her torpedoes never ran out. The catalog now
    // follows the campaign's year (IDatedWeapons.SetWeaponsYear) as it turns, and every ship's stock moves to the new names with it,
    // slot by slot (Migrate): what a battle carries, fires and is charged is named alike. The loadout a class sails with and the
    // hulls in service stay those of the campaign's start (the catalog's year).
    internal static class DatedWeapons
    {
        // Each step (and as a campaign is loaded): the catalog and the ships' stocks named for the campaign's year. An older save's
        // stocks are named for the start year (WeaponsYear 0). A catalog that doesn't name weapons by year (the tests'): nothing.
        public static void Follow(CampaignState state, object catalog)
        {
            // ((1.0.1 1972 anachronisms) Once a state, as it loads: what the campaign's year doesn't have yet taken off, whatever the catalog.)
            if (!Withheld.TryGetValue(state, out _))
            {
                Withheld.Add(state, new object());
                Withhold(state, catalog as IUnitCatalog);
            }
            if (!(catalog is IDatedWeapons dated))
                return;
            int now = state.Now.Year;
            if (state.WeaponsYear == now && dated.WeaponsYear == now)
                return;
            int from = state.WeaponsYear > 0 ? state.WeaponsYear : state.Definition?.start.Year ?? now;
            if (from != now)
            {
                foreach (Hull ship in Ships(state))
                {
                    var slots = dated.Changes(ship.UnitIni, ship.Loadout, from, now);
                    Migrate(ship.Ammo, slots);
                    // ((Custom weapons, CS-rules R9) Her fit's weapons renamed as those aboard; a refit's fit going in and its held rounds by the loadout
                    // going in. A fit is never changed in place: a renamed copy.)
                    if (ship.Fit != null)
                        ship.Fit = Fits.Renamed(ship.Fit, slots);
                    if (ship.RefitTo != null)
                    {
                        var refit = dated.Changes(ship.UnitIni, ship.RefitTo, from, now);
                        if (ship.RefitFit != null)
                            ship.RefitFit = Fits.Renamed(ship.RefitFit, refit);
                        MigrateHeld(state, catalog as IUnitCatalog, ship, refit);
                    }
                }
                // (A ship on order with a fit: hers renamed by her loadout.)
                foreach (BuildOrder order in state.BuildOrders)
                    if (order.Fit != null && !order.Aircraft && !order.Ground)
                        order.Fit = Fits.Renamed(order.Fit, dated.Changes(order.UnitIni, order.Loadout, from, now));
            }
            dated.SetWeaponsYear(now);
            state.WeaponsYear = now;
        }

        // ((1.0.1 1972 anachronisms) The states already cleaned (Withhold), not saved: each load cleans once.)
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CampaignState, object> Withheld =
            new System.Runtime.CompilerServices.ConditionalWeakTable<CampaignState, object>();

        // ((1.0.1 1972 anachronisms) An older save's weapons the campaign's year doesn't have yet (Data/WeaponDates: a 1972 Lütjens' six
        // Harpoons, saved before they were withheld) taken off every ship: her rounds aboard, her fit, a refit's fit going in, a ship on order's fit;
        // a refit's rounds held for her go back to the stock of her refit's port (as MigrateHeld). Nothing else changes, nothing is told. A state
        // with none: nothing. (Fits.Contents and the catalog's full loads never bring one back.)
        public static void Withhold(CampaignState state, IUnitCatalog units)
        {
            int year = state.Now.Year;
            bool Late(string weapon) => !WeaponDates.InService(weapon, year);
            void Strip(ShipFit fit)
            {
                if (fit == null)
                    return;
                foreach (Dictionary<string, int> pool in fit.Pools.Values)
                    foreach (string weapon in pool.Keys.Where(Late).ToList())
                        pool.Remove(weapon);
            }
            foreach (Hull ship in Ships(state))
            {
                foreach (string weapon in ship.Ammo.Keys.Where(Late).ToList())
                    ship.Ammo.Remove(weapon);
                Strip(ship.Fit);
                Strip(ship.RefitFit);
                if (ship.RefitHeld != null && ship.RefitHeld.Keys.Any(Late))
                {
                    var back = ship.RefitHeld.Where(e => Late(e.Key)).ToDictionary(e => e.Key, e => e.Value);
                    foreach (string weapon in back.Keys)
                        ship.RefitHeld.Remove(weapon);
                    if (units != null && ship.RefitPort != null)
                        Logistics.Return(state.StockOf(ship.RefitPort), units, back);
                }
            }
            foreach (BuildOrder order in state.BuildOrders)
                Strip(order.Fit);
            // ((1.0.1 clean-up, package 4) And its aircraft arming or aloft with a loadout not in service by the campaign's year (a 1972
            // A-6E's AntiShip, a P-3C's AntiShip or Recon: AirOperations.Prepare refuses only new arming), or one naming a weapon not in service:
            // each flight takes a period loadout (PeriodLoadout), as a battle writes its loadout by name (MissionWriter: LoadoutVariant), and the
            // late weapons leave what it holds (taken from a field's stock or a carrier's magazine when armed: they are lost, not given back). What
            // else it holds stays its count; aloft, its reach is the new loadout's.)
            if (units == null)
                return;
            foreach (PendingFlight pending in state.PendingFlights)
                if (pending.Airlift == null && PeriodLoadout(units, pending.UnitIni, pending.LoadoutName, pending.Weapons, year, Late) is LoadoutSpec period)
                {
                    pending.LoadoutName = period.Name;
                    foreach (string weapon in pending.Weapons.Keys.Where(Late).ToList())
                        pending.Weapons.Remove(weapon);
                }
            foreach (Flight flight in state.Flights)
                if (flight.Airlift == null && PeriodLoadout(units, flight.UnitIni, flight.LoadoutName, flight.Weapons, year, Late) is LoadoutSpec period)
                {
                    flight.LoadoutName = period.Name;
                    foreach (string weapon in flight.Weapons.Keys.Where(Late).ToList())
                        flight.Weapons.Remove(weapon);
                    flight.MaxFuelNm = units.Aircraft(flight.UnitIni).RangeNm(period);
                    flight.FuelNm = Math.Min(flight.FuelNm, flight.MaxFuelNm);
                }
            // ((1.0.3, S2) And every loadout an order of its stores by name to arm again and again: its alert lines, its standing patrols'
            // reliefs, its front supports, the AI's air missions. Each takes the period loadout a flight armed with it would (by the weapons of its
            // own the year allows); none: kept, and refused when it is armed (AirOperations.Prepare: AircraftSpec.Loadout finds it among the later
            // ones, not another in its place).)
            string Period(string unitIni, string name)
            {
                if (unitIni == null || name == null || !(units.Aircraft(unitIni) is AircraftSpec spec))
                    return name;
                LoadoutSpec own = spec.Loadouts.FirstOrDefault(l => l.Name == name) ?? spec.LaterLoadouts.FirstOrDefault(l => l.Name == name);
                return own != null && PeriodLoadout(units, unitIni, name, own.Weapons, year, Late) is LoadoutSpec period ? period.Name : name;
            }
            foreach (AlertLine line in state.AlertLines)
                line.LoadoutName = Period(line.UnitIni, line.LoadoutName);
            foreach (ReliefStation relief in state.ReliefStations)
                relief.LoadoutName = Period(relief.UnitIni, relief.LoadoutName);
            foreach (FrontSupport support in state.FrontSupports)
                support.LoadoutName = Period(support.UnitIni, support.LoadoutName);
            foreach (AI.AirMissionTask task in state.AiSides.Values.SelectMany(a => a.Tasks).OfType<AI.AirMissionTask>())
                task.LoadoutName = Period(task.UnitIni, task.LoadoutName);
        }

        // ((1.0.1 clean-up) A flight's loadout for `year` when its own (`loadout`) is not in service then or names a `late` weapon; null when it is
        // (or the type has no loadouts). Of the type's loadouts in service holding no late weapon, not a support one (a tanker, AEW or EW: what the
        // aircraft does would change): the one naming most of the weapons the flight still holds (`holds`, the late ones aside), then the one adding
        // the fewest rounds it doesn't hold, then the file's order. A 1972 A-6E's AntiShip (Harpoons, Rockeyes) flies SEAD (Rockeyes, two Shrikes),
        // a P-3C's Recon (torpedoes, sonobuoys) ASW, its AntiShip (Harpoons alone) Empty. ((1.0.3, S2) One of its own role first, when
        // there is one: an alert line's air-to-air loadout stays an air-to-air one.)
        internal static LoadoutSpec PeriodLoadout(IUnitCatalog units, string unitIni, string loadout, IReadOnlyDictionary<string, int> holds, int year, Func<string, bool> late)
        {
            if (unitIni == null || !(units.Aircraft(unitIni) is AircraftSpec spec) || spec.Loadouts.Count == 0)
                return null;
            // ((1.0.3) Or one the catalogue keeps out as not in service yet: AircraftSpec.LaterLoadouts.)
            LoadoutSpec own = spec.Loadouts.FirstOrDefault(l => l.Name == loadout) ?? spec.LaterLoadouts.FirstOrDefault(l => l.Name == loadout);
            if (own == null || own.InService(year) && !own.Weapons.Keys.Any(late))
                return null;
            var kept = new HashSet<string>(holds.Where(w => w.Value > 0 && !late(w.Key)).Select(w => w.Key));
            AI.AirRole role = AI.AirRoles.Of(own.Name);
            return spec.Loadouts.Select((l, i) => (Loadout: l, Index: i))
                .Where(c => c.Loadout.InService(year) && !c.Loadout.Weapons.Keys.Any(late) && AI.AirRoles.Of(c.Loadout.Name) != AI.AirRole.Support)
                .OrderByDescending(c => AI.AirRoles.Of(c.Loadout.Name) == role)
                .ThenByDescending(c => c.Loadout.Weapons.Keys.Count(kept.Contains))
                .ThenBy(c => c.Loadout.Weapons.Where(w => !kept.Contains(w.Key)).Sum(w => w.Value))
                .ThenBy(c => c.Index)
                .Select(c => c.Loadout).FirstOrDefault();
        }

        // ((Custom weapons, CS-rules R6: held rounds never vanish) A refit's held rounds renamed as those aboard; a weapon with none in the new year
        // (its slot's `To` empty) goes back to the stock of her refit's port as it was named (its supply class), not dropped.)
        private const string Gone = "\u0001gone:";

        private static void MigrateHeld(CampaignState state, IUnitCatalog units, Hull ship, List<(string From, string To, int Count)> slots)
        {
            if (ship.RefitHeld == null || slots == null)
                return;
            Migrate(ship.RefitHeld, slots.Select(s => (s.From, string.IsNullOrEmpty(s.To) ? Gone + s.From : s.To, s.Count)).ToList());
            var back = new Dictionary<string, int>();
            foreach (string key in ship.RefitHeld.Keys.Where(k => k.StartsWith(Gone, StringComparison.Ordinal)).ToList())
            {
                back[key.Substring(Gone.Length)] = ship.RefitHeld[key];
                ship.RefitHeld.Remove(key);
            }
            if (back.Count > 0 && units != null && ship.RefitPort != null)
                Logistics.Return(state.StockOf(ship.RefitPort), units, back);
        }

        // Every ship the campaign keeps a stock for: in its groups (at sea, in port, convoys) and the escorts waiting at depots.
        private static IEnumerable<Hull> Ships(CampaignState state) =>
            state.TaskForces.SelectMany(t => t.Ships).Concat(state.DepotEscorts.Values.SelectMany(e => e)).Where(s => s?.UnitIni != null).Distinct();

        // A ship's rounds aboard (`aboard`, by weapon) moved to the names of the new year, slot by slot (`slots`: each slot's weapon
        // before, after and its rounds): of a weapon whose slots are all renamed, every round goes to the new name; of one whose
        // slots are partly renamed (a weapon held under its own name elsewhere too), the renamed slots' share of what is aboard.
        // Added to any rounds already held of the new name. A slot with no weapon in the new year (its DateBased_
        // entry "None" for it: no slot after, `To` null or empty): its share is taken off, as the game no longer loads it. A weapon
        // renamed to one of another supply class (an Oberon's torpedoes to Harpoons) moves to it as the game's battle loads it.
        public static void Migrate(Dictionary<string, int> aboard, IEnumerable<(string From, string To, int Count)> slots)
        {
            if (aboard == null || slots == null)
                return;
            List<(string From, string To, int Count)> all = slots.Where(s => !string.IsNullOrEmpty(s.From) && s.Count > 0).ToList();
            var moves = new List<(string From, string To, int Rounds)>();
            foreach (var weapon in all.GroupBy(s => s.From))
            {
                if (!aboard.TryGetValue(weapon.Key, out int have) || have <= 0)
                    continue;
                int full = weapon.Sum(s => s.Count);
                // ("" for none: taken off.)
                var renamed = weapon.Where(s => s.To != s.From).GroupBy(s => s.To ?? "").Select(g => (To: g.Key, Count: g.Sum(s => s.Count))).ToList();
                if (renamed.Count == 0)
                    continue;
                int moving = renamed.Sum(r => r.Count) >= full ? have : (int)Math.Round((double)have * renamed.Sum(r => r.Count) / full);
                int left = moving;
                for (int i = 0; i < renamed.Count; i++)
                {
                    int n = i == renamed.Count - 1 ? left : Math.Min(left, (int)Math.Round((double)moving * renamed[i].Count / renamed.Sum(r => r.Count)));
                    left -= n;
                    if (n > 0)
                        moves.Add((weapon.Key, renamed[i].To, n));
                }
            }
            // (All taken out first, then put in: a weapon renamed to one that is itself renamed, mod 4 to ADCAP while Mk48 goes to
            // mod 4, moves once, not twice.)
            foreach (var (from, _, rounds) in moves)
            {
                aboard[from] -= rounds;
                if (aboard[from] <= 0)
                    aboard.Remove(from);
            }
            foreach (var (_, to, rounds) in moves.Where(m => m.To.Length > 0))
                aboard[to] = (aboard.TryGetValue(to, out int had) ? had : 0) + rounds;
        }
    }
}
