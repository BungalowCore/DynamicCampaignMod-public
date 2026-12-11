using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // What units are worth and what a battle earns.
    // - A unit's value in campaign points, its price and what sinking it is worth (0.23.1: the price from the game's values,
    //   one number), is the campaign's (campaign.json "values", the game's own point values frozen: a Knox 115, an Adams 127, a
    //   Kirov 1,362; the spec's Value). A unit it doesn't list: the game's own rating of it ([AI] UnitCostValue, which its battle
    //   AI uses to pick targets) ÷ ValueDivisor. Merchants are worth MerchantValue (the game rates them as a destroyer).
    //   Aircraft files seldom have a rating: by role instead (AircraftCostValue).
    // - A battle earns each side PointShare of the value it destroyed, and VictoryPoints more if it destroyed more
    //   than it lost (of fighting units first, merchants and landing ships only to break a tie: Wins) (the human player PlayerBattleShare of both, 0.23.1); renown (which brings promotion) is RenownShare of the value destroyed less LossRenownShare of
    //   the value lost, never below 0, and VictoryRenown more for a victory. A Kirov sunk (1,362 since 0.23.1): about 340 renown. (0.22:
    //   LossRenownShare 1.0, losses hurt as much as kills help; then no renown loss, losses
    //   never reduce renown: 0, a battle's renown comes from what it inflicted only.) (0.23.3: RenownShare 0.25 → 0.20, a Kirov sunk
    //   then about 272 renown; the Admiralty's rewards doubled to make up, Admiralty.RewardMultiplier.)
    // - (0.22: diminished rewards for sinking hostile merchants) a merchant counts MerchantShare of its value, and
    //   each further convoy hit by the same side within ConvoyRewardHours halves it again (Battles.Apply: `valueShare`);
    //   (renown halved for repeated kills at the same CAP station within 24 h) the AI's standing fighter patrols'
    //   aircraft shot down at a station where it lost some within CapRewardHours earn half the renown (`renownShare`);
    //   (carrier air-wing losses count) a carrier's aircraft lost count their value too (`airWingLost`: auto-resolve's,
    //   AutoResolve.Outcome.AirWingLost, and a played battle's), since the carriers keep their wings' losses (CountAirWingLosses).
    internal static class Scoring
    {
        public const double ValueDivisor = 20;
        public const double PointShare = 0.25, RenownShare = 0.20, LossRenownShare = 0;
        public const double MerchantShare = 0.5, ConvoyRewardHours = 24, CapRewardShare = 0.5, CapRewardHours = 24;
        // Carriers' aircraft lost scored (`airWingLost`): on since the carriers keep their wings' losses (0.22, Sim/CarrierWings;
        // off before: scored while the wings came back whole, they were renown for free). Battles.Apply passes those taken off
        // a kept wing only (not a destroyer's helicopter).
        public const bool CountAirWingLosses = true;
        public const int VictoryPoints = 10, VictoryRenown = 5;
        // (0.23.1: the points rewarded in battle divided by 5, for the human player only, kill rewards included) the human
        // player's points from fighting (kills, the victory bonus, strikes on bases, spy ships) are PlayerBattleShare of the above;
        // the AI's are not, and renown is unchanged.
        public const double PlayerBattleShare = 0.2;
        public const double MerchantValue = 50;

        // A side's points for what it destroyed and its victory (`player`: the human's side).
        public static int BattlePoints(double valueDestroyed, bool victory, bool player)
        {
            double share = player ? PlayerBattleShare : 1;
            return (int)Math.Round(PointShare * share * valueDestroyed) + (victory ? (int)Math.Round(VictoryPoints * share) : 0);
        }

        public static double ShipValue(ShipSpec spec) => spec.Merchant ? MerchantValue : spec.Value > 0 ? spec.Value : spec.CostValue / ValueDivisor;

        public static double AircraftValue(AircraftSpec spec) =>
            spec.Value > 0 ? spec.Value : (spec.CostValue > 0 ? spec.CostValue : AircraftCostValue(spec.Roles)) / ValueDivisor;

        // An aircraft's worth in the game's scale, by its role: heavy bombers 3000, patrol, ASW and AEW aircraft
        // 2000, bombers 1500, attack aircraft 1200, fighters 1000, others 800.
        public static double AircraftCostValue(IReadOnlyCollection<string> roles)
        {
            bool Has(params string[] names) => roles.Any(r => names.Contains(r, StringComparer.OrdinalIgnoreCase));
            if (Has("HeavyBomber"))
                return 3000;
            if (Has("MPA", "ASW", "AEW"))
                return 2000;
            if (Has("Bomber"))
                return 1500;
            if (Has("Attack", "ASuW"))
                return 1200;
            if (Has("Fighter"))
                return 1000;
            return 800;
        }

        // A base's land unit (coastal missiles, SAMs, guns, armour).
        public const double LandValue = 20;

        public static double ValueOf(IUnitCatalog catalog, BattleUnit unit) =>
            unit.Kind == BattleUnitKind.Land ? LandValue
            : unit.Kind == BattleUnitKind.Aircraft ? AircraftValue(catalog.Aircraft(unit.UnitIni)) : ShipValue(catalog.Ship(unit.UnitIni));

        // The result of a battle for both sides: who was there, who was lost, points and renown earned. `valueShare`: the
        // share of a unit's value its loss counts (merchants); `renownShare`: the share of that its destroyer earns renown for
        // (an AI standing patrol's aircraft shot down again at the same station); `airWingLost`: carriers' aircraft lost, each
        // its side and type (they aren't units of the plan); (0.23, the audit's B1b) `fuelOut`: campaign aircraft that ran dry in
        // it, their loss named so ("F/A-18A (Hornet 1): out of fuel, ditched"). (0.23: the report listed enemy groups
        // never seen; now "Unidentified submarine / ship / aircraft" unless identified, plus a fixed line under fog)
        // `sight`: under the fog of war (SightOf), the enemy's side as we saw it (AsSeen, and its losses named by kind unless
        // identified); its value lost, the points and renown, and how many it lost, are the true ones all the same. (0.23)
        // `heldAs`: the kind of contact the player holds on an enemy group, by its id (a submarine group seen surfaced is a surface
        // contact): an unidentified group is listed as that contact reads, not by what its units are. (0.23: allied aircraft
        // can rearm during the battle as in the normal game) `parkedLost`: the fields' parked aircraft lost (side,
        // type, field: Battles.ApplyFields), each its value as an aircraft lost, "F-4E (parked at Misawa AB)" (a field is known to
        // the other side from the start). ((Rework Q3.2) `airWingNations`: the flag of each of `airWingLost` (its carrier's), in its order;
        // `fieldNation`: a field's flag by its side and name; null: those losses kept with no flag.)
        public static BattleReport Report(BattlePlan plan, ICollection<string> destroyed, double hours, IUnitCatalog catalog, string where, bool autoResolved,
                                          Func<BattleUnit, double> valueShare = null, Func<BattleUnit, double> renownShare = null,
                                          IReadOnlyList<(string SideId, string UnitIni)> airWingLost = null, ICollection<string> fuelOut = null,
                                          Func<BattleUnit, Sight> sight = null, Func<int, ContactKind?> heldAs = null,
                                          IReadOnlyList<(string SideId, string UnitIni, string Field)> parkedLost = null,
                                          IReadOnlyList<string> airWingNations = null, Func<string, string, string> fieldNation = null)
        {
            Engagement engagement = plan.Engagement;
            var report = new BattleReport
            {
                EngagementId = engagement.Id,
                Where = where,
                At = engagement.At,
                Hours = hours,
                AutoResolved = autoResolved,
                PlayerSideId = engagement.PlayerSideId,
                Fog = sight != null,
            };
            // The value each side's losses are worth to the other's renown (its value, less for a repeated standing patrol).
            var renownWorth = new Dictionary<string, double>();
            foreach (string sideId in new[] { engagement.PlayerSideId, engagement.EnemySideId })
            {
                // (0.23, airbases in battles) Not a field: no campaign unit, nothing to score (what it came to is on the report's
                // AFTER THE BATTLE lines: Battles.ApplyFields).
                // (A Hawk battery one row: BattleUnit.Part.)
                List<BattleUnit> units = plan.Units.Where(u => u.SideId == sideId && u.Kind != BattleUnitKind.Field && !u.Part).ToList();
                var side = new SideResult { SideId = sideId };
                Func<BattleUnit, Sight> seen = sideId == engagement.EnemySideId ? sight : null;
                side.Present.AddRange(seen == null ? units.GroupBy(u => u.GroupName).Select(g => Describe(g.Key, g)) : AsSeen(units, seen, heldAs));
                double worth = 0;
                // ((0.26, battle viewer redesign) Each loss's kind, for the report's loss cards: SideResult.LostKinds.)
                var kinds = new System.Text.StringBuilder();
                // ((Rework Q3.2) And each loss's unit file, flag and value, for the report's profile rows (SideResult.LostUnits): the enemy's
                // file and flag only once identified, as its name.)
                side.LostUnits = new List<string>();
                side.LostNations = new List<string>();
                side.LostValues = new List<double?>();
                void Kept(string unitIni, string nation, double value, bool known)
                {
                    side.LostUnits.Add(known ? unitIni : null);
                    side.LostNations.Add(known ? nation : null);
                    side.LostValues.Add(known ? value : (double?)null);
                }
                foreach (BattleUnit unit in units.Where(u => destroyed.Contains(u.Tag)))
                {
                    bool identified = seen == null || seen(unit) == Sight.Identified;
                    string name = identified ? NameOf(unit, catalog, sideId == engagement.PlayerSideId) : Unidentified(unit);
                    // ((Rework N3: lane traffic costs the pool only, not the result) A lane's traffic merchant: listed, worth nothing to the
                    // outcome, points or renown (its tonnage and its lane's quality pay: Sim/Lanes/LaneTraffic). Its escorts count as any warship.)
                    if (LaneTrafficMerchant(catalog, unit))
                    {
                        side.Lost.Add($"{name} (lane traffic)");
                        kinds.Append('S');
                        Kept(unit.UnitIni, unit.Nation, 0, identified);
                        continue;
                    }
                    side.Lost.Add(name + (fuelOut?.Contains(unit.Tag) == true ? $": {BattleFuel.FuelOutText}" : ""));
                    // (Unidentified, the kind its words say ("Unidentified ship" for a submarine the plan holds as a ship).)
                    kinds.Append(seen == null || seen(unit) == Sight.Identified ? KindLetter(unit, catalog)
                        : unit.Kind == BattleUnitKind.Aircraft ? 'A' : unit.Kind == BattleUnitKind.Submarine ? 'U' : unit.Kind == BattleUnitKind.Land ? 'L' : 'S');
                    double value = ValueOf(catalog, unit) * (valueShare?.Invoke(unit) ?? 1);
                    Kept(unit.UnitIni, unit.Nation, value, identified);
                    side.ValueLost += value;
                    if (Combatant(catalog, unit))
                        side.CombatLost += value;
                    if (unit.Kind == BattleUnitKind.Ship || unit.Kind == BattleUnitKind.Submarine)
                        side.ShipsLost++;
                    else if (unit.Kind == BattleUnitKind.Aircraft)
                        side.AircraftLost++;
                    else
                        side.OthersLost++;
                    worth += value * (renownShare?.Invoke(unit) ?? 1);
                }
                for (int w = 0; w < (airWingLost?.Count ?? 0); w++)
                {
                    if (airWingLost[w].SideId != sideId)
                        continue;
                    string aircraft = airWingLost[w].UnitIni;
                    bool identified = seen == null || WingIdentified(units, catalog, aircraft, seen);
                    side.Lost.Add(identified ? $"{catalog.DisplayName(aircraft)} (air wing)" : UnidentifiedAircraft);
                    kinds.Append('A');
                    double value = AircraftValue(catalog.Aircraft(aircraft));
                    Kept(aircraft, airWingNations != null && w < airWingNations.Count ? airWingNations[w] : null, value, identified);
                    side.ValueLost += value;
                    side.CombatLost += value;
                    side.AircraftLost++;
                    worth += value;
                }
                foreach (var (_, aircraft, field) in parkedLost?.Where(a => a.SideId == sideId) ?? Enumerable.Empty<(string, string, string)>())
                {
                    side.Lost.Add($"{catalog.DisplayName(aircraft)} (parked at {field})");
                    kinds.Append('A');
                    double value = AircraftValue(catalog.Aircraft(aircraft));
                    Kept(aircraft, fieldNation?.Invoke(sideId, field), value, true);
                    side.ValueLost += value;
                    side.CombatLost += value;
                    side.AircraftLost++;
                    worth += value;
                }
                side.LostKinds = kinds.ToString();
                renownWorth[sideId] = worth;
                report.Sides[sideId] = side;
            }
            SideResult ours = report.Sides[engagement.PlayerSideId], theirs = report.Sides[engagement.EnemySideId];
            ours.ValueDestroyed = theirs.ValueLost;
            theirs.ValueDestroyed = ours.ValueLost;
            ours.CombatDestroyed = theirs.CombatLost;
            theirs.CombatDestroyed = ours.CombatLost;
            ours.Victory = Wins(ours, theirs);
            theirs.Victory = Wins(theirs, ours);
            foreach (SideResult side in report.Sides.Values)
            {
                double earned = renownWorth[side.SideId == ours.SideId ? theirs.SideId : ours.SideId];
                side.Points = BattlePoints(side.ValueDestroyed, side.Victory, side.SideId == engagement.PlayerSideId);
                side.Renown = (int)Math.Round(RenownShare * Math.Max(0, earned - LossRenownShare * side.ValueLost)) + (side.Victory ? VictoryRenown : 0);
            }
            return report;
        }

        // ((Victory by warships) Who won: by the fighting units' value destroyed and lost (Combatant); merchants' and
        // landing ships' value decides only when that is even. Guard: a side that lost only aircraft, sank at least one ship of any kind, and
        // lost no more than two aircraft for each ship it sank is never defeated (at worst a draw). Only the victory bonus follows the verdict;
        // points and renown are on all the value as before.
        public static bool Wins(SideResult side, SideResult other)
        {
            if (Guarded(other, side))
                return false;
            if (Math.Abs(side.CombatDestroyed - side.CombatLost) > 1e-9)
                return side.CombatDestroyed > side.CombatLost;
            return side.ValueDestroyed > 0 && side.ValueDestroyed > side.ValueLost;
        }

        // (Wins' guard) `x` lost only aircraft, sank a ship of `y`'s, and at most GuardAircraftPerShip aircraft for each ship sunk.
        public const int GuardAircraftPerShip = 2;

        private static bool Guarded(SideResult x, SideResult y) =>
            x.ShipsLost == 0 && x.OthersLost == 0 && y.ShipsLost > 0 && x.AircraftLost <= GuardAircraftPerShip * y.ShipsLost;

        // (Rework N3) A merchant of a lane's traffic drawn into the battle (Convoy.LaneKey; not its escorts, which are combatants): it costs
        // its side tonnage and lane quality only, nothing in the battle's result, nor the AI's convoy memory (Battles.Rewards).
        public static bool LaneTrafficMerchant(IUnitCatalog catalog, BattleUnit unit) =>
            unit.TaskForce?.Convoy?.LaneKey != null && !Combatant(catalog, unit);

        // ("Victory by warships") Whether a unit lost counts as a fighting one: anything but a merchant or a landing ship (aircraft,
        // warships, submarines, units ashore).
        public static bool Combatant(IUnitCatalog catalog, BattleUnit unit)
        {
            if (unit.Kind != BattleUnitKind.Ship)
                return true;
            try
            {
                ShipSpec spec = catalog.Ship(unit.UnitIni);
                return !spec.Merchant && !spec.HasRole("Landing");
            }
            catch (Exception)
            {
                return true;
            }
        }

        // ((0.26, battle viewer redesign) A unit's kind as SideResult.LostKinds writes it: a submarine the plan holds as a ship is one by the
        // catalogue.)
        private static char KindLetter(BattleUnit unit, IUnitCatalog catalog)
        {
            if (unit.Kind == BattleUnitKind.Aircraft)
                return 'A';
            if (unit.Kind == BattleUnitKind.Land)
                return 'L';
            if (unit.Kind == BattleUnitKind.Submarine)
                return 'U';
            try
            {
                return catalog.IsSubmarine(unit.UnitIni) ? 'U' : 'S';
            }
            catch (Exception)
            {
                return 'S';
            }
        }

        // "CVBG Enterprise: 4 ships", "Eagle 1: 4 aircraft".
        private static string Describe(string name, IEnumerable<BattleUnit> group)
        {
            int ships = group.Count(u => u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine);
            int aircraft = group.Count(u => u.Kind == BattleUnitKind.Aircraft), land = group.Count(u => u.Kind == BattleUnitKind.Land);
            var parts = new List<string>();
            if (ships > 0)
                parts.Add($"{ships} ship{(ships == 1 ? "" : "s")}");
            if (aircraft > 0)
                parts.Add($"{aircraft} aircraft");
            if (land > 0)
                parts.Add($"{land} land unit{(land == 1 ? "" : "s")}");
            return $"{name}: {string.Join(", ", parts)}";
        }

        // (0.23) What the player saw of an enemy unit in a battle, for its report (SightOf).
        public enum Sight { Unseen, Seen, Identified }

        // Under the fog of war, the line under the enemy's column on the report (BattleReport.Fog), and that column when nothing of the
        // enemy was seen (a surprise attack).
        public const string FogLine = "Only what we saw is listed; other enemy forces may have been about.";
        public const string NoneSeen = "None seen";
        public const string UnidentifiedAircraft = "Unidentified aircraft";

        // (0.23: the report listed enemy groups never seen) Under the fog of war, what the player saw of each
        // enemy unit of a battle, from its side's intel and its kills: a defence ashore, or one of a group identified, Identified
        // (AutoResolve.Known); one of a group held as a contact, or a sortie of a field whose aircraft we saw (AutoResolve.Seen), or
        // one we destroyed, Seen; any other Unseen. Null without the fog: all of it known, the report as before. (0.23)
        // In a battle played, also each unit our side held a live track on in it (`sighted`, BattleExit.Readback.Sighted), unit
        // by unit: Identified if identified there, else Seen; none read, from the intel alone.
        public static Func<BattleUnit, Sight> SightOf(CampaignState state, BattlePlan plan, ICollection<string> destroyed, IReadOnlyDictionary<string, bool> sighted = null)
        {
            if (!state.Definition.fogOfWar)
                return null;
            // (A far field's defence, unseen but destroyed: named by what we hit.)
            return unit => AutoResolve.Known(state, plan, unit) || unit.FromField && destroyed.Contains(unit.Tag) || sighted != null && sighted.TryGetValue(unit.Tag, out bool identified) && identified ? Sight.Identified
                : AutoResolve.Seen(state, plan, unit) || destroyed.Contains(unit.Tag) || sighted?.ContainsKey(unit.Tag) == true ? Sight.Seen : Sight.Unseen;
        }

        // The enemy's groups as we saw them, by battle group, each with only its units seen: identified, by name ("Frunze Group: 4
        // ships"); else as its contact reads ("Unidentified surface group, 4 ships": ContactBriefing.Unidentified; its kind the
        // contact's, `heldAs`, else by its units, one seen through a kill alone); NoneSeen for none.
        private static List<string> AsSeen(List<BattleUnit> units, Func<BattleUnit, Sight> sight, Func<int, ContactKind?> heldAs = null)
        {
            List<string> groups = units.Select(u => (Unit: u, Sight: sight(u))).Where(s => s.Sight != Sight.Unseen)
                .GroupBy(s => (s.Unit.GroupId, s.Unit.GroupName))
                .Select(g => g.Any(s => s.Sight == Sight.Identified) ? Describe(g.Key.GroupName, g.Select(s => s.Unit))
                    : ContactBriefing.Unidentified(heldAs?.Invoke(g.Key.GroupId) ?? (g.All(s => s.Unit.Kind == BattleUnitKind.Aircraft) ? ContactKind.Air
                        : g.All(s => s.Unit.Kind == BattleUnitKind.Submarine) ? ContactKind.Submarine : ContactKind.Surface), g.Count()))
                .ToList();
            return groups.Count > 0 ? groups : new List<string> { NoneSeen };
        }

        // An enemy unit lost that we never identified, by its kind: no type, no flight's callsign.
        private static string Unidentified(BattleUnit unit) =>
            unit.Kind == BattleUnitKind.Aircraft ? UnidentifiedAircraft : unit.Kind == BattleUnitKind.Submarine ? "Unidentified submarine" : "Unidentified ship";

        // (0.24.1, F4) The same for the campaign recap's kills (Recaps), which name the enemy as the report does, but for a ship or
        // submarine sunk, named there whatever the report showed (Recaps.SunkIsKnown).
        internal static string UnidentifiedName(BattleUnit unit) => Unidentified(unit);

        // An enemy carrier's aircraft lost (not a unit of the plan) is named by its type when a ship of that side in the battle that
        // flies that type is identified.
        internal static bool WingIdentified(List<BattleUnit> units, IUnitCatalog catalog, string aircraft, Func<BattleUnit, Sight> sight) =>
            units.Any(u => u.Kind == BattleUnitKind.Ship && u.Hull != null && sight(u) == Sight.Identified
                           && CarrierWings.Full(catalog.Ship(u.UnitIni), u.Hull).Any(g => g.Aircraft == aircraft));

        // Our ships by name ("Knox FF-1052, Knox class"); the enemy's and aircraft by type.
        private static string NameOf(BattleUnit unit, IUnitCatalog catalog, bool ours)
        {
            string type = catalog.DisplayName(unit.UnitIni);
            if (unit.Kind == BattleUnitKind.Aircraft)
                return $"{type} ({unit.GroupName})";
            return ours && unit.Hull != null && !string.IsNullOrEmpty(unit.Hull.Name) && unit.Hull.Name != type ? $"{unit.Hull.Name}, {type}" : type;
        }
    }
}
