using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.25, Batch 10) The campaign's log unit by unit (State/CampaignLog): written where results are applied, in one place each:
    // - a battle, played or auto-resolved, a landing's too, and an air strike on a base: through the recap's count (Recaps.Count,
    //   called by Battles.Apply and BaseStrikes.Score), which hands each event's units here (Result): our units lost, a line a ship
    //   and a line an event's aircraft of a squadron and type ("2 × F-14A", VF-21); the enemy's destroyed as the report named them
    //   (under the fog an aircraft or land unit "Unidentified ..." until identified, as the report showed it; a ship or submarine sunk by her class all the same, Recaps.SunkIsKnown), with who of ours got the kills of
    //   that kind; the honours of each of our ships, squadrons and carriers' air wings in it (the battle counted, the weapons fired,
    //   the kills credited, lost or not);
    // - our units lost outside a battle (AircraftLost, ShipLost, SquadronLost): run dry or with no carrier to land on
    //   (AirOperations.Lose), aloft when their carrier sank (CarrierAir.LoseFlights), trapped in a port that fell or left with no
    //   airfield (Invasions).
    // Every unit of ours is kept by its own id (the honours keys: CampaignLog.ShipKey and the hull's id, SquadronKey and the
    // squadron's, WingKey and the carrier's hull's), never by its name: a ship rebuilt under the name of one sunk is a unit of her own
    // (Before: a rebuilt ship of the same name took the sunk one's place in the recap's top units, keyed by name).
    internal static class CampaignLogs
    {
        // (Batch 10) Where a failure to write the log goes (Plugin: the game's log); the log is the player's stats,
        // never worth stopping the result it comes with (Recaps.Count, End).
        public static Action<string> Failed;

        // ---- Keys and records ----

        // Where a point is: "40 nm from Sasebo" (its nearest base), as the battles' messages say it (Battles.Where).
        public static string Place(CampaignState state, GeoPoint point)
        {
            BaseDefinition nearest = state.Definition.bases.OrderBy(b => GeoPoint.DistanceNm(point, state.Position(b))).FirstOrDefault();
            return nearest == null ? "at sea" : $"{GeoPoint.DistanceNm(point, state.Position(nearest)):0} nm from {nearest.name}";
        }

        public static string KeyOf(Hull hull) => hull == null ? null : CampaignLog.ShipKey + hull.Id;
        public static string KeyOf(Squadron squadron) => squadron == null ? null : CampaignLog.SquadronKey + squadron.Id;
        public static string WingKeyOf(int carrierHullId) => carrierHullId == 0 ? null : CampaignLog.WingKey + carrierHullId;

        // A ship of ours afloat by her hull's id, or null.
        private static Hull HullOf(CampaignState state, int id) =>
            id == 0 ? null : state.TaskForces.SelectMany(t => t.Ships).FirstOrDefault(h => h.Id == id);

        // The record of a key, made with its name and class if new; a squadron's or air wing's class gathers the types it flew.
        // ((Rework Q1.4) A ship's flag as the battles fly it (Flags.OfShip), for the log tables; `fallback` for a class the game lacks.)
        private static string FlagOf(CampaignState state, IUnitCatalog catalog, string sideId, Hull hull, string fallback) =>
            hull == null ? fallback : catalog.Ship(hull.UnitIni) == null ? hull.Nation ?? fallback : Flags.OfShip(state, catalog, sideId, hull, fallback);

        // ((Rework Q1.4) With its unit file and nation, for the honours table's picture and flag: kept from the first time, an older save's
        // record given them when it fights again.)
        private static UnitHonours Record(CampaignState state, string key, RecapKind kind, string name, string type, string unitIni = null, string nation = null)
        {
            CampaignLog log = state.Log;
            if (!log.Honours.TryGetValue(key, out UnitHonours honours))
            {
                log.Honours[key] = honours = new UnitHonours { Key = key, Kind = kind, Name = name, Class = type ?? "", UnitIni = unitIni, Nation = nation };
                log.Version++;
                return honours;
            }
            if (honours.UnitIni == null && unitIni != null || honours.Nation == null && nation != null)
            {
                honours.UnitIni = honours.UnitIni ?? unitIni;
                honours.Nation = honours.Nation ?? nation;
                log.Version++;
            }
            if (kind == RecapKind.Aircraft && !string.IsNullOrEmpty(type) && !honours.Class.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries).Contains(type))
            {
                honours.Class = string.IsNullOrEmpty(honours.Class) ? type : $"{honours.Class}, {type}";
                log.Version++;
            }
            return honours;
        }

        // (A merchant, a convoy's ship, has none: she fights nothing, and is in the loss log all the same.)
        public static UnitHonours ShipHonours(CampaignState state, IUnitCatalog catalog, Hull hull)
        {
            if (catalog.Ship(hull.UnitIni)?.Merchant == true)
                return null;
            string type = catalog.DisplayName(hull.UnitIni);
            return Record(state, KeyOf(hull), catalog.IsSubmarine(hull.UnitIni) ? RecapKind.Submarine : RecapKind.Ship,
                          string.IsNullOrEmpty(hull.Name) ? type : hull.Name, type, hull.UnitIni, FlagOf(state, catalog, state.PlayerSideId, hull, null));
        }

        public static UnitHonours SquadronHonours(CampaignState state, IUnitCatalog catalog, Squadron squadron, string unitIni) =>
            squadron == null ? null : Record(state, KeyOf(squadron), RecapKind.Aircraft, squadron.Name, unitIni == null ? null : catalog.DisplayName(unitIni), unitIni,
                                             Flags.OfAircraft(state, squadron, unitIni ?? squadron.Airframes.FirstOrDefault()?.UnitIni));

        // A carrier's air wing (its aircraft not of a squadron: Flight.CarrierHullId), named after her ("Enterprise air wing"); null
        // when she is gone and it has no record yet.
        public static UnitHonours WingHonours(CampaignState state, IUnitCatalog catalog, int carrierHullId, string unitIni, BattlePlan plan = null)
        {
            string key = WingKeyOf(carrierHullId);
            if (key == null)
                return null;
            Hull hull = HullOf(state, carrierHullId) ?? plan?.Units.FirstOrDefault(u => u.Hull?.Id == carrierHullId)?.Hull;
            string carrier = hull?.Name;
            if (carrier == null && !state.Log.Honours.ContainsKey(key))
                return null;
            return Record(state, key, RecapKind.Aircraft, carrier == null ? null : $"{Hull.ShortName(carrier)} air wing", unitIni == null ? null : catalog.DisplayName(unitIni),
                          unitIni, FlagOf(state, catalog, state.PlayerSideId, hull, null));
        }

        // The record of one of our units of a battle: a ship or submarine, an aircraft's squadron, else its carrier's air wing; null
        // for a defence ashore, a field, or an aircraft of neither (a strike's salvo).
        public static UnitHonours Of(CampaignState state, IUnitCatalog catalog, BattlePlan plan, BattleUnit unit)
        {
            if (unit.Kind == BattleUnitKind.Aircraft)
            {
                Squadron squadron = unit.Squadron ?? (unit.Flight != null ? state.Squadron(unit.Flight.SquadronId) : null);
                if (squadron != null && !string.IsNullOrEmpty(squadron.Name))
                    return SquadronHonours(state, catalog, squadron, unit.UnitIni);
                return WingHonours(state, catalog, unit.Flight?.CarrierHullId ?? 0, unit.UnitIni, plan);
            }
            return unit.Hull != null && (unit.Kind == BattleUnitKind.Ship || unit.Kind == BattleUnitKind.Submarine) ? ShipHonours(state, catalog, unit.Hull) : null;
        }

        // The name a record is shown by in the recap's top units and the honours table, with "(sunk 12 May)" once lost.
        public static string Label(UnitHonours honours) =>
            honours.LostAt is DateTime lost ? $"{honours.Name} ({LostWord(honours)} {TimeText.Day(lost)})" : honours.Name;

        private static string LostWord(UnitHonours honours) => honours.Kind == RecapKind.Aircraft ? "lost" : "sunk";

        private static void MarkLost(CampaignState state, string key, string how)
        {
            if (key != null && state.Log.Honours.TryGetValue(key, out UnitHonours honours) && honours.LostAt == null)
            {
                honours.LostAt = state.Now;
                honours.LostIn = how;
                state.Log.Version++;
            }
        }

        // An event as a unit's honours list it: "12 May: Battle, 40 nm from Sasebo".
        private static string Fought(CampaignState state, string happened, string place) =>
            $"{TimeText.Day(state.Now)}: {happened}" + (string.IsNullOrEmpty(place) || happened.Contains(place) ? "" : $", {place}");

        // ---- A result (Recaps.Count) ----

        // What a battle or strike did, unit by unit: `happened` and `place` say which ("Battle", "40 nm from Sasebo"); `credits`: the
        // kills of each kind credited to our units, by honours key (Recaps.CreditByKind); `fuelOut`: our aircraft that ran dry in it.
        // Each of our units in it is counted in its record (the event once), with the weapons it fired (`fired`, by tag, those
        // Recaps.Counted).
        public static void Result(CampaignState state, IUnitCatalog catalog, BattlePlan plan, ICollection<string> destroyed,
                                  IReadOnlyList<(string SideId, string CarrierTag, string UnitIni)> wingLost,
                                  IReadOnlyList<(string SideId, string UnitIni, string Field)> parkedLost,
                                  Func<BattleUnit, Scoring.Sight> sight, IReadOnlyDictionary<string, Dictionary<string, int>> fired,
                                  IReadOnlyDictionary<RecapKind, Dictionary<string, int>> credits, string creditTo,
                                  string happened, string place, ICollection<string> fuelOut,
                                  Func<BattleUnit, IReadOnlyDictionary<RecapKind, Dictionary<string, int>>> creditsOf = null,
                                  Func<IReadOnlyDictionary<RecapKind, Dictionary<string, int>>, string, bool> alliedKeys = null,
                                  IReadOnlyList<IReadOnlyDictionary<RecapKind, Dictionary<string, int>>> wingCredits = null,
                                  IReadOnlyList<IReadOnlyDictionary<RecapKind, Dictionary<string, int>>> parkedCredits = null)
        {
            // ((Allied battle AI, package 4: allies marked, the game's credit) `creditsOf`: in a battle played
            // with an allied side, the share each enemy unit lost is in (Recaps.Count: the allies', his own taskforce's, or no one's), so that
            // each kill line names those who got that kill; ((answer B, "2. Tie them now") `wingCredits`, `parkedCredits`: the same for each
            // entry of `wingLost` and `parkedLost`, in their order); `alliedKeys`: whether a key of a share is the allies', named "<name> (allied)"
            // (by its share: every key of the allies' share, none of his, and in the share of no one's the allies' keys that
            // no unit of his shares, Recaps.AlliedKeys). All null in every
            // other battle: one credit a kind, as before.)
            creditsOf ??= _ => credits;
            CampaignLog log = state.Log;
            string player = plan.Engagement.PlayerSideId;
            int eventId = plan.Engagement.Id;
            happened = string.IsNullOrEmpty(happened) ? "Battle" : happened;
            place = place ?? Place(state, plan.Engagement.Point);
            string fought = Fought(state, happened, place);
            // ((Rework Q1.4) With its unit file and nation (the table's picture and flag) and the engagement (its report's Report).)
            LogEntry Entry(RecapKind kind, string name, string type, string unit, string key, int count, string what, string unitIni, string nation) =>
                new LogEntry { When = state.Now, Kind = kind, Name = name, Class = type ?? "", Unit = unit ?? "", UnitKey = key, Count = count, Place = place, Event = what,
                               UnitIni = unitIni, Nation = nation, Engagement = eventId };

            // Our units in it: each record counts the event once, and the weapons fired.
            var records = new Dictionary<string, UnitHonours>();
            foreach (BattleUnit unit in plan.Units.Where(u => u.SideId == player && u.Kind != BattleUnitKind.Field && u.Kind != BattleUnitKind.Land))
                if (Of(state, catalog, plan, unit) is UnitHonours honours)
                {
                    records[unit.Tag] = honours;
                    if (fired != null && fired.TryGetValue(unit.Tag, out Dictionary<string, int> shots))
                        foreach (var shot in shots.Where(s => s.Value > 0 && Recaps.Counted(catalog.AmmoCategory(s.Key))))
                            CampaignRecap.Add(honours.Weapons, catalog.AmmoName(shot.Key), shot.Value);
                }
            IEnumerable<UnitHonours> present = records.Values;
            if (creditTo != null && log.Honours.TryGetValue(creditTo, out UnitHonours striker))
                present = present.Append(striker);
            foreach (UnitHonours honours in present.Distinct())
            {
                if (honours.LastEvent == eventId)
                    continue;
                honours.LastEvent = eventId;
                honours.Battles++;
                honours.Fought.Add(fought);
                if (honours.Fought.Count > UnitHonours.FoughtKept)
                    honours.Fought.RemoveRange(0, honours.Fought.Count - UnitHonours.FoughtKept);
            }
            // The kills credited.
            foreach (var share in credits.Values.SelectMany(c => c))
                if (log.Honours.TryGetValue(share.Key, out UnitHonours honours))
                    honours.Kills += share.Value;
            string Named(string key, IReadOnlyDictionary<RecapKind, Dictionary<string, int>> share) =>
                alliedKeys != null && alliedKeys(share, key) ? $"{log.Honours[key].Name} (allied)" : log.Honours[key].Name;
            string CreditOf(RecapKind kind, IReadOnlyDictionary<RecapKind, Dictionary<string, int>> share) =>
                share.TryGetValue(kind, out Dictionary<string, int> of)
                    ? string.Join(", ", of.Where(c => c.Value > 0 && log.Honours.ContainsKey(c.Key)).OrderByDescending(c => c.Value).ThenBy(c => log.Honours[c.Key].Name, StringComparer.Ordinal)
                        .Select(c => c.Value == 1 ? Named(c.Key, share) : $"{Named(c.Key, share)} × {c.Value}"))
                    : "";

            // Ours lost: a line a ship, a submarine (her record marked lost, and her air wing's with her); aircraft, land units by
            // whose they were and type.
            var losses = new List<LogEntry>();
            // (A Hawk battery one line: BattleUnit.Part.)
            List<BattleUnit> ourLost = plan.Units.Where(u => u.SideId == player && u.Kind != BattleUnitKind.Field && !u.Part && destroyed.Contains(u.Tag)).ToList();
            foreach (BattleUnit ship in ourLost.Where(u => u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine))
            {
                string type = catalog.DisplayName(ship.UnitIni);
                string key = ship.Hull != null ? KeyOf(ship.Hull) : null;
                losses.Add(Entry(ship.Kind == BattleUnitKind.Submarine ? RecapKind.Submarine : RecapKind.Ship, string.IsNullOrEmpty(ship.Hull?.Name) ? type : ship.Hull.Name,
                                 type, ship.GroupName, key, 1, happened, ship.UnitIni, ship.Nation ?? FlagOf(state, catalog, player, ship.Hull, ship.TaskForce?.Nation)));
                MarkLost(state, key, fought);
                if (ship.Hull != null)
                    MarkLost(state, WingKeyOf(ship.Hull.Id), $"{fought} (with {ship.Hull.Name})");
            }
            // (An air strike's parked aircraft of ours destroyed, BaseStrikes.AddDefenders, are plan units of no flight, named "<squadron>
            // (<base>)", their group the squadron's id negated: listed under that name, kept by the squadron's record if it has one.)
            string ParkedKey(BattleUnit u) =>
                u.Flight == null && u.Squadron == null && u.GroupId < 0 && state.Squadron(-u.GroupId) is Squadron s && log.Honours.ContainsKey(KeyOf(s)) ? KeyOf(s) : null;
            foreach (var group in ourLost.Where(u => u.Kind == BattleUnitKind.Aircraft)
                         .Select(u => (Unit: u, Record: records.TryGetValue(u.Tag, out UnitHonours r) ? r : null, Dry: fuelOut?.Contains(u.Tag) == true))
                         .GroupBy(x => (Key: x.Record?.Key ?? ParkedKey(x.Unit), Who: x.Record?.Name ?? x.Unit.GroupName, x.Unit.UnitIni, x.Dry)))
                losses.Add(Entry(RecapKind.Aircraft, catalog.DisplayName(group.Key.UnitIni), "", group.Key.Who, group.Key.Key, group.Count(),
                                 group.Key.Dry ? $"{happened}: {BattleFuel.FuelOutText}" : happened, group.Key.UnitIni, group.First().Unit.Nation));
            foreach (var group in ourLost.Where(u => u.Kind == BattleUnitKind.Land).GroupBy(u => (u.GroupName, u.UnitIni)))
                losses.Add(Entry(RecapKind.Land, catalog.DisplayName(group.Key.UnitIni), "", group.Key.GroupName, null, group.Count(), happened, group.Key.UnitIni, group.First().Nation));
            var carriers = plan.Units.Where(u => u.Hull != null).GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First().Hull);
            foreach (var group in (wingLost ?? Array.Empty<(string, string, string)>()).Where(l => l.SideId == player).GroupBy(l => (l.CarrierTag, l.UnitIni)))
            {
                Hull carrier = group.Key.CarrierTag != null && carriers.TryGetValue(group.Key.CarrierTag, out Hull h) ? h : null;
                UnitHonours wing = carrier == null ? null : WingHonours(state, catalog, carrier.Id, group.Key.UnitIni, plan);
                losses.Add(Entry(RecapKind.Aircraft, catalog.DisplayName(group.Key.UnitIni), "", wing?.Name ?? "air wing", wing?.Key, group.Count(), happened, group.Key.UnitIni,
                                 FlagOf(state, catalog, player, carrier, null)));
            }
            foreach (var group in (parkedLost ?? Array.Empty<(string, string, string)>()).Where(l => l.SideId == player).GroupBy(l => (l.Field, l.UnitIni)))
                losses.Add(Entry(RecapKind.Aircraft, catalog.DisplayName(group.Key.UnitIni), "", $"parked at {group.Key.Field}", null, group.Count(), happened, group.Key.UnitIni, null));
            foreach (LogEntry entry in losses)
                log.Add(log.Losses, entry);

            // The enemy's destroyed, as the report named them (Scoring.Report), with who of ours got the kills of that kind.
            // ((Rework Q1.4) Its unit file and nation only once named, as its name. SeenAs: what the battle's report
            // called it where that is not its name here, a ship sunk unidentified ("Unidentified ship"): the report's own kill rows keep it.)
            var kills = new List<(RecapKind Kind, string Name, string Unit, string UnitIni, string Nation, string SeenAs, IReadOnlyDictionary<RecapKind, Dictionary<string, int>> Share)>();
            foreach (BattleUnit unit in plan.Units.Where(u => u.SideId != player && u.Kind != BattleUnitKind.Field && !u.Part && destroyed.Contains(u.Tag)))
            {
                // ((Rework P7, package F: the name of a ship he sank never returns) Her name kept as sunk (Shipyards.NameHull).)
                if (unit.Hull != null)
                    HullNames.Sunk(state, unit.SideId, unit.Hull);
                RecapKind kind = Recaps.KindOf(unit);
                // ((Sunk enemies become identified in the kill stats, so that the player can see them) A
                // ship or submarine of his we sank is named in the kill log whatever the fog showed in the battle (Recaps.SunkIsKnown); the
                // battle's own report still shows only what was seen. Aircraft and land units as before.)
                bool seen = sight == null || sight(unit) == Scoring.Sight.Identified, known = seen || Recaps.SunkIsKnown(unit);
                kills.Add((kind, known ? catalog.DisplayName(unit.UnitIni) : Scoring.UnidentifiedName(unit), "", known ? unit.UnitIni : null,
                           known ? unit.Nation ?? FlagOf(state, catalog, unit.SideId, unit.Hull, unit.TaskForce?.Nation) : null,
                           known && !seen ? Scoring.UnidentifiedName(unit) : null, creditsOf(unit)));
            }
            IReadOnlyDictionary<RecapKind, Dictionary<string, int>> ShareAt(IReadOnlyList<IReadOnlyDictionary<RecapKind, Dictionary<string, int>>> of, int i) =>
                of != null && i < of.Count && of[i] != null ? of[i] : creditsOf(null);
            int at = 0;
            foreach (var (sideId, _, aircraft) in wingLost ?? Array.Empty<(string, string, string)>())
            {
                if (sideId != player)
                {
                    List<BattleUnit> theirs = plan.Units.Where(u => u.SideId == sideId && u.Kind != BattleUnitKind.Field).ToList();
                    bool known = sight == null || Scoring.WingIdentified(theirs, catalog, aircraft, sight);
                    kills.Add((RecapKind.Aircraft, known ? catalog.DisplayName(aircraft) : Scoring.UnidentifiedAircraft, "", known ? aircraft : null, null, null, ShareAt(wingCredits, at)));
                }
                at++;
            }
            at = 0;
            foreach (var (sideId, aircraft, field) in parkedLost ?? Array.Empty<(string, string, string)>())
            {
                if (sideId != player)
                    kills.Add((RecapKind.Aircraft, catalog.DisplayName(aircraft), $"parked at {field}", aircraft, null, null, ShareAt(parkedCredits, at)));
                at++;
            }
            foreach (var group in kills.GroupBy(k => k))
                log.Add(log.Kills, new LogEntry
                {
                    When = state.Now, Kind = group.Key.Kind, Name = group.Key.Name, Class = "", Unit = group.Key.Unit, Count = group.Count(), Place = place,
                    Event = happened, Credit = CreditOf(group.Key.Kind, group.Key.Share), UnitIni = group.Key.UnitIni, Nation = group.Key.Nation, Engagement = eventId,
                    SeenAs = group.Key.SeenAs,
                });
            log.Counted++;
            log.Version++;
        }

        // (Batch 10) A squadron folded into another (AirOperations.Fold: a detachment back with its squadron, a
        // squadron moved whole to its detachment): its record goes into the other's (kills, battles, weapons, the last battles, the
        // types), or becomes the other's when that has none; the log's lines keep the name they had, kept by the other's key now.
        // (A battle both were in is counted twice: their records don't say which battles they shared, but the last.)
        public static void Fold(CampaignState state, Squadron from, Squadron into) => Guard("a squadron folded", () => FoldNow(state, from, into));

        private static void FoldNow(CampaignState state, Squadron from, Squadron into)
        {
            CampaignLog log = state.Log;
            string fromKey = KeyOf(from), intoKey = KeyOf(into);
            if (log == null || from == null || into == null || fromKey == intoKey || !log.Honours.TryGetValue(fromKey, out UnitHonours folded))
                return;
            log.Honours.Remove(fromKey);
            if (!log.Honours.TryGetValue(intoKey, out UnitHonours kept))
            {
                folded.Key = intoKey;
                folded.Name = into.Name;
                log.Honours[intoKey] = folded;
            }
            else
            {
                kept.Kills += folded.Kills;
                kept.Battles += folded.Battles - (folded.LastEvent != 0 && folded.LastEvent == kept.LastEvent ? 1 : 0);
                kept.LastEvent = Math.Max(kept.LastEvent, folded.LastEvent);
                foreach (var weapon in folded.Weapons)
                    CampaignRecap.Add(kept.Weapons, weapon.Key, weapon.Value);
                foreach (string type in folded.Class.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries))
                    if (!kept.Class.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries).Contains(type))
                        kept.Class = string.IsNullOrEmpty(kept.Class) ? type : $"{kept.Class}, {type}";
                kept.Fought.InsertRange(0, folded.Fought.Where(f => !kept.Fought.Contains(f)));
                if (kept.Fought.Count > UnitHonours.FoughtKept)
                    kept.Fought.RemoveRange(0, kept.Fought.Count - UnitHonours.FoughtKept);
            }
            foreach (LogEntry entry in log.Losses.Where(e => e.UnitKey == fromKey))
                entry.UnitKey = intoKey;
            log.Version++;
        }

        // ---- Our units lost outside a battle ----

        // (Batch 10) A battle's result being applied (Battles.Apply): our losses it brings about outside the battle
        // (aircraft run dry after it, flights aloft with a carrier sunk in it) are named after it ("Battle: ran out of fuel after the
        // battle") and written after its own lines, at End (always called, a failure or not).
        // ((Rework Q1.4) `engagement`: its id, given to those losses too: the loss log's Report opens that battle's report.)
        public static void Begin(CampaignState state, string happened, int engagement = 0)
        {
            if (state.Log == null)
                return;
            End(state);
            state.Log.DuringEvent = happened;
            state.Log.DuringEngagement = engagement;
            state.Log.Held = new List<LogEntry>();
        }

        public static void End(CampaignState state)
        {
            CampaignLog log = state.Log;
            if (log?.Held == null)
                return;
            List<LogEntry> held = log.Held;
            log.Held = null;
            log.DuringEvent = null;
            log.DuringEngagement = 0;
            foreach (LogEntry entry in held)
                log.Add(log.Losses, entry);
        }

        // A loss outside a battle into the loss log, or held while a battle's result is applied (Begin), then named after it.
        private static void Lost(CampaignState state, LogEntry entry)
        {
            CampaignLog log = state.Log;
            if (log.Held != null)
            {
                entry.Event = $"{log.DuringEvent}: {char.ToLowerInvariant(entry.Event[0])}{entry.Event.Substring(1)}";
                if (entry.Engagement == 0)
                    entry.Engagement = log.DuringEngagement;
                log.Held.Add(entry);
                return;
            }
            log.Add(log.Losses, entry);
        }

        // `count` aircraft of a flight of ours lost (`happened`: "Ran out of fuel"), where it was; `carrier`: the name of the carrier
        // it flew from when she is gone already (sunk with it aloft: CarrierAir.LoseFlights).
        // ((Rework D1) Each of these three for either side is a loss in its war will too, under the new rules: Sim/WarWill.)
        public static void AircraftLost(CampaignState state, IUnitCatalog catalog, Flight flight, int count, string happened, string carrier = null)
        {
            // (Far off, as it ran dry or had no deck: the enemy never knew. But lost to fuel as a battle's result is
            // applied (Begin: Battles.ApplyLosses, AirOperations.AfterBattle): the battle's report names them, "The enemy lost N aircraft to
            // fuel after the battle", so the other side knows.)
            WarWill.AircraftLost(state, flight?.SideId, count, happened, known: state.Log?.DuringEvent != null);
            Guard("aircraft lost", () => AircraftLostNow(state, catalog, flight, count, happened, carrier));
        }

        private static void AircraftLostNow(CampaignState state, IUnitCatalog catalog, Flight flight, int count, string happened, string carrier)
        {
            if (flight == null || count <= 0 || !state.IsPlayerSide(flight.SideId))
                return;
            // (Its squadron's or air wing's record is not made for it: the honours table lists the units that fought.)
            Squadron squadron = state.Squadron(flight.SquadronId);
            // ((Rework C3) A carrier flight diverted ashore, lost on its way: still her air wing's, Flight.DetachedFromHullId.)
            int hullId = flight.CarrierHullId != 0 ? flight.CarrierHullId : flight.DetachedFromHullId;
            string key = squadron != null ? KeyOf(squadron) : WingKeyOf(hullId);
            string carrierName = carrier ?? HullOf(state, hullId)?.Name;
            string unit = squadron?.Name ?? (key != null && state.Log.Honours.TryGetValue(key, out UnitHonours wing) ? wing.Name
                : carrierName != null ? $"{Hull.ShortName(carrierName)} air wing" : flight.Name);
            Lost(state, new LogEntry
            {
                When = state.Now, Kind = RecapKind.Aircraft, Name = catalog.DisplayName(flight.UnitIni), Class = "", Unit = unit,
                UnitKey = key, Count = count, Place = Place(state, flight.Position), Event = happened, UnitIni = flight.UnitIni,
                // ((Rework Q2.2) The flag its aircraft fly: a type's squadron may hold two nations', Airframe.Nation.)
                Nation = squadron != null ? Flags.OfAirframes(state, squadron, flight.UnitIni, flight.Airframes) : flight.Nation,
            });
        }

        // A ship of ours lost outside a battle (`happened`: "No way out of Sasebo when it fell"), at `place`.
        public static void ShipLost(CampaignState state, IUnitCatalog catalog, TaskForce group, Hull hull, string happened, string place)
        {
            WarWill.ShipLost(state, catalog, group, hull, happened);
            // ((Rework P7, package F) An enemy ship lost where he took her port: her name kept as sunk, as a kill's (HullNames.Sunk: his own
            // side's are not).)
            if (group != null)
                HullNames.Sunk(state, group.SideId, hull);
            Guard("a ship lost", () => ShipLostNow(state, catalog, group, hull, happened, place));
        }

        private static void ShipLostNow(CampaignState state, IUnitCatalog catalog, TaskForce group, Hull hull, string happened, string place)
        {
            if (group == null || hull == null || !state.IsPlayerSide(group.SideId))
                return;
            string type = catalog.DisplayName(hull.UnitIni);
            Lost(state, new LogEntry
            {
                When = state.Now, Kind = catalog.IsSubmarine(hull.UnitIni) ? RecapKind.Submarine : RecapKind.Ship, Name = string.IsNullOrEmpty(hull.Name) ? type : hull.Name,
                Class = type, Unit = group.Name, UnitKey = KeyOf(hull), Place = place, Event = happened, UnitIni = hull.UnitIni,
                Nation = catalog.Ship(hull.UnitIni) == null ? hull.Nation ?? group.Nation : Flags.InBattle(state, catalog, group, hull),
            });
            string fought = Fought(state, happened, place);
            MarkLost(state, KeyOf(hull), fought);
            MarkLost(state, WingKeyOf(hull.Id), $"{fought} (with {hull.Name})");
        }

        // A squadron of ours lost whole (its field fallen, no other left), its aircraft by type; its record marked lost.
        // ((Audit L23) Not `whole`: `squadron` holds only its aircraft lost on the ground, its flights aloft flying on; its record stays.)
        public static void SquadronLost(CampaignState state, IUnitCatalog catalog, Squadron squadron, string happened, string place, bool whole = true)
        {
            // (With the base its captor took: seen.)
            WarWill.AircraftLost(state, squadron?.SideId, squadron?.Airframes.Count ?? 0, happened, known: true);
            Guard("a squadron lost", () => SquadronLostNow(state, catalog, squadron, happened, place, whole));
        }

        private static void SquadronLostNow(CampaignState state, IUnitCatalog catalog, Squadron squadron, string happened, string place, bool whole)
        {
            if (squadron == null || !state.IsPlayerSide(squadron.SideId))
                return;
            // ((Rework Q2.2) By type and the flag each flies: a type's squadron may hold two nations' aircraft, Airframe.Nation.)
            foreach (var type in squadron.Airframes.GroupBy(a => (a.UnitIni, Nation: SquadronRule.NationOf(state, squadron, a))))
                Lost(state, new LogEntry
                {
                    When = state.Now, Kind = RecapKind.Aircraft, Name = catalog.DisplayName(type.Key.UnitIni), Class = "", Unit = squadron.Name, UnitKey = KeyOf(squadron),
                    Count = type.Count(), Place = place, Event = happened, UnitIni = type.Key.UnitIni, Nation = type.Key.Nation,
                });
            if (whole)
                MarkLost(state, KeyOf(squadron), Fought(state, happened, place));
        }

        // The log written where the campaign changes (a loss, a fold): a failure of the log's logged (Failed), never in the way.
        private static void Guard(string what, Action write)
        {
            try
            {
                write();
            }
            catch (Exception e)
            {
                Failed?.Invoke($"The campaign's log could not take {what}: {e}");
            }
        }

        // ---- What the panel shows (UI/Strategy/VictoryPanelViewModel) ----

        // The kinds a log can be filtered by: all, then each.
        public static readonly (RecapKind? Kind, string Label)[] Filters =
        {
            (null, "All"), (RecapKind.Ship, "Ships"), (RecapKind.Submarine, "Submarines"), (RecapKind.Aircraft, "Aircraft"), (RecapKind.Land, "Ashore"),
        };

        // A log's lines of a kind (null: all), newest first.
        public static List<LogEntry> Newest(List<LogEntry> entries, RecapKind? kind) =>
            entries.Where(e => kind == null || e.Kind == kind).OrderByDescending(e => e.When).ThenByDescending(e => e.Seq).ToList();

        // "2 × F-14A", "Knox FF-1052".
        public static string Units(LogEntry entry) => entry.Count > 1 ? $"{entry.Count} × {entry.Name}" : entry.Name;

        // The honours table's order: most kills, then most battles, then by name (ties of names by key, so a rebuilt namesake keeps
        // her place after the first).
        public static List<UnitHonours> Ranked(CampaignLog log, RecapKind? kind = null) =>
            log.Honours.Values.Where(h => kind == null || h.Kind == kind).OrderByDescending(h => h.Kills).ThenByDescending(h => h.Battles)
                .ThenBy(h => h.Name, StringComparer.Ordinal).ThenBy(h => h.Key, StringComparer.Ordinal).ToList();

        // A record's weapons, the most fired first: "48 × RGM-84 Harpoon, 12 × Mk 46" (the first `max`, "+ N more").
        public static string WeaponsOf(UnitHonours honours, int max)
        {
            var sorted = honours.Weapons.Where(w => w.Value > 0).OrderByDescending(w => w.Value).ThenBy(w => w.Key, StringComparer.Ordinal).ToList();
            if (sorted.Count == 0)
                return "—";
            string shown = string.Join(", ", sorted.Take(max).Select(w => $"{w.Value} × {w.Key}"));
            return sorted.Count > max ? $"{shown}, + {sorted.Count - max} more" : shown;
        }

        // What the panel says of the log under its tabs: how it is kept, and that an older save's earlier battles are not in it.
        public static string Note(CampaignState state)
        {
            CampaignLog log = state.Log ?? new CampaignLog();
            string note = "Each unit is kept by its own record: a ship built under the name of one lost is a ship of her own. Enemy losses are named as the battle's "
                          + "report named them: \"Unidentified\" until identified. Aircraft are listed by event, squadron and type. Kills are those of battles and "
                          + "air strikes, shared among our units that fired weapons able to hit that kind of target, by the rounds fired, as in the recap"
                          // ((Allied battle AI, package 4: Career only) The allies' sentence in Career alone;
                          // in any other mode the note word for word as before this package.)
                          + (Career.On(state) ? "; in a battle played beside allies first by the side the game credits, their units marked \"(allied)\"." : ".");
            if (state.War.Battles + state.War.Strikes > log.Counted)
                note += " Battles and strikes before this log was added (version 0.25) are not in it.";
            if (log.LossesDropped + log.KillsDropped > 0)
                note += $" Only the last {CampaignLog.MaxEntries} lines of each log are kept.";
            return note;
        }
    }
}
