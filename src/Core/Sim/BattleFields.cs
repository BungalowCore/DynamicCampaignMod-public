using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Airfields in played battles (0.23: the airbases are in the battle, the game has assets for them; every field within 300 nm,
    // the enemy fields' deck AI
    // off (0.24.3: the game's airbase AI on, enemy only: now on for the AI side's, DeckAiOn), battle damage as runway-out hours counting as that window's raid, a destroyed field out for 48 h):
    // - every air base held by either side whose field is within the contact's air join range (300 nm) is in a played battle as a
    //   field unit (BattleUnitKind.Field, Battles.PlaceFields): the game's airbase of its nation (ModelOf: campaign.json's "field",
    //   else the nation's default), flagged as its holder's, on its runway's heading; a port's own airfield beside it is the port's
    //   field (FieldOf). Auto-resolve has none;
    // - no campaign aircraft are parked on it as themselves at the start (a mission can't start a tagged aircraft on a deck): the
    //   sorties off it start in the air over it with it as their home, and the flights bound for it have it as theirs
    //   (BattleUnit.HomeTag); one whose field is beyond the battle flies home and lands at one in it only once short
    //   (BattleFuel.FieldHome, DivertTo); (0.23: allied aircraft rearm during the battle as in the normal
    //   game, the maintenance done on exiting the battle) its holder's other Ready aircraft are parked on it by count, as a carrier's
    //   wing (Parked: untagged in the battle, the game's to launch, rearm and land; the enemy's stay parked), their losses, their
    //   sorties' maintenance and a destroyed field's losses settled after it (DeckTally, SettleParked);
    // - its magazine is written from its base's stocks as a carrier's is (Magazine, Keys: ammunition points and accountable rounds,
    //   CarrierWings.DeckKeys' keys), so that rearming there isn't free; what it gave the aircraft it launched is drawn from them
    //   after the battle (FieldUse, Draw);
    // - it never fights nor keeps a battle going (BattleExit leaves fields out: ours are no survivors, the enemy's no enemies);
    // - after the battle (Battles.Apply): the aircraft aboard it are landed at that base (no fuel charged; based there if it isn't
    //   theirs, told); its damage puts its runway out by BaseStrikes' rule, as that window's raid (RunwayOut); destroyed, it is out
    //   for DestroyedHours and the aircraft aboard are lost with it.
    internal static class BattleFields
    {
        // A destroyed field's runway is out this long; a field's damage below DamageCounts of it puts nothing out.
        public const double DestroyedHours = BaseStrikes.RunwayMaxHours, DamageCounts = 0.005;

        // The game's airbases a field stands as by default (the default mapping, for a base campaign.json gives none of its own):
        // the small field in its US, Japanese (Variant5), PLAAF (Variant3) and PLAN (Variant4) versions, re-flagged for other
        // nations; for a Soviet base the large field, or the small fighter field when every aircraft based there is small (the
        // fighter field takes no large aircraft).
        public const string SmallField = "airfield_small_1", SovietField = "wp_airbase_4", SovietFighterField = "wp_airbase_3";

        // The air base a base's aircraft fly from as a field: an air base itself, a port's own airfield beside it (its marker's,
        // CampaignDefinition.ColocatedAirfield); null for any other.
        public static BaseDefinition FieldOf(CampaignDefinition definition, string baseId)
        {
            BaseDefinition b = baseId == null ? null : definition.Base(baseId);
            return b == null ? null : b.kind == BaseKind.AirBase ? b : definition.ColocatedAirfield(b);
        }

        // Where a base's field stands: campaign.json's place for it, else the base's.
        public static GeoPoint PlaceOf(BaseDefinition b) =>
            b.field?.lat is double lat && b.field?.lon is double lon ? new GeoPoint(lat, lon) : new GeoPoint(b.lat, b.lon);

        // The fields of a battle: every air base held by either of its sides whose field is within the contact's air join range
        // of it, nearest first. ((Source bases) And `sources`, the fields its flights fly from, whatever the distance:
        // Battles.SourceFields.)
        public static List<BaseDefinition> InReach(CampaignState state, Engagement engagement, ICollection<string> sources = null) =>
            state.Definition.bases
                .Where(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) is string owner && (owner == engagement.PlayerSideId || owner == engagement.EnemySideId)
                            // ((1.0.4 contact rings, S4: "fields within 250 nm (was 300) are placed") A ringed contact's can-join area: Battles.CanJoinAt.)
                            && (Battles.CanJoinAt(engagement, PlaceOf(b), air: true) || sources != null && sources.Contains(b.id)))
                .OrderBy(b => GeoPoint.DistanceNm(PlaceOf(b), engagement.Point)).ToList();

        // The game's unit and variant a base's field stands as: campaign.json's ("field": its unit, else the default one, with its
        // variant, else Default), else by the base's nation (SmallField's comment): PLAN when its holder's aircraft there are naval
        // aviation's ("plan_"), the Soviet fighter field when every one of them is small (AircraftSpec.Large). (0.23) A unit that
        // takes no large aircraft (FieldDefinition.TakesLarge: the fighter field) where large ones are based now (a bomber
        // rebased there) stands as the large Soviet field: one homed on it in the battle would find no deck. (0.23) Its
        // holder's aircraft based there are those of its squadrons and of a port's beside it (FieldOf), and `homed` adds the types
        // homed on it in the battle (Battles.PlaceFields: a Tu-16 flight bound for it, a sortie that will land there).
        public static (string Unit, string Variant) ModelOf(CampaignState state, IUnitCatalog catalog, BaseDefinition b, IEnumerable<string> homed = null)
        {
            string unit = b.field?.unit?.Trim(), variant = b.field?.variant?.Trim();
            List<string> types = state.Squadrons.Where(s => FieldOf(state.Definition, s.BaseId) == b && s.SideId == state.OwnerOf(b.id))
                .SelectMany(s => s.Airframes.Select(a => a.UnitIni)).Concat(homed ?? Enumerable.Empty<string>()).Where(t => t != null).Distinct().ToList();
            if (!string.IsNullOrEmpty(unit))
                return !FieldDefinition.TakesLarge(unit) && types.Any(t => catalog.Aircraft(t)?.Large == true)
                    ? (SovietField, "Default")
                    : (unit, string.IsNullOrEmpty(variant) ? "Default" : variant);
            var (model, its) = b.nation switch
            {
                "Japan" => (SmallField, "Variant5"),
                "China" => (SmallField, types.Any(t => t.StartsWith("plan_", StringComparison.OrdinalIgnoreCase)) ? "Variant4" : "Variant3"),
                "Soviet" => types.Count > 0 && types.All(t => catalog.Aircraft(t) is AircraftSpec a && !a.Large) ? (SovietFighterField, "Default") : (SovietField, "Default"),
                _ => (SmallField, "Default"),
            };
            return (model, string.IsNullOrEmpty(variant) ? its : variant);
        }

        // (0.23) The game's Heading for a base's field standing as `unit`: its runway's true bearing (campaign.json's "heading",
        // else 0, north-south) less how far the unit's runway is turned at Heading=0 (FieldDefinition.Airbases: 90 for the two
        // that run east-west), 0-360.
        public static double HeadingOf(BaseDefinition b, string unit)
        {
            double turn = unit != null && FieldDefinition.Airbases.TryGetValue(unit, out var model) ? model.RunwayTurnDeg : 0;
            double heading = ((b.field?.heading ?? 0) - turn) % 360;
            return heading < 0 ? heading + 360 : heading;
        }

        // (0.23: allied aircraft rearm during the battle as in the normal game, the maintenance done on exiting
        // the battle) The campaign aircraft parked on a field in a played battle (BattleUnit.ParkedIds), counted by type as a
        // carrier's wing is: its holder's (`sideId`) Ready airframes there (its squadrons' and a port's beside it, FieldOf), none
        // flying in the battle (`plan`: its sorties, flights), the biggest squadron first, as many as its deck takes (`capacity`: the
        // airbase's AircraftCapacity, the game adding no more; the player's no more than its limit, FieldLimits.InBattle) less the campaign aircraft homed on it (`homed`: they land there). Written
        // into its air group (Game/Battle/MissionWriter): the enemy's stay parked (their deck AI off), ours the player launches.
        // (0.25, audit F10: parked on the field, ready, with their loadout) First the armed aircraft of its side's armed, held
        // flights based there (`held`: each flight and its armed airframes, Battles.IsHeldArmed/ArmedAirframes; none flying in the
        // battle as a sortie), a flight after the other in its order, as many as the deck takes: each flight's into `ready`
        // (BattleUnit.ParkedReady), its airframes among the parked of its type. The Ready ones after them in the room left.
        public static Dictionary<string, List<int>> Parked(CampaignState state, BattlePlan plan, BaseDefinition field, string sideId, int capacity, int homed,
                                                           IEnumerable<(PendingFlight Pending, List<Airframe> Armed)> held = null, List<ParkedReady> ready = null)
        {
            var parked = new Dictionary<string, List<int>>();
            int room = Math.Max(0, capacity - Math.Max(0, homed));
            if (field == null || room == 0)
                return parked;
            var flying = new HashSet<Airframe>(plan?.Units.Where(u => u.Airframe != null).Select(u => u.Airframe) ?? Enumerable.Empty<Airframe>());
            foreach (var (pending, armed) in held ?? Enumerable.Empty<(PendingFlight, List<Airframe>)>())
            {
                var those = new ParkedReady { Pending = pending, UnitIni = pending.UnitIni, LoadoutName = pending.LoadoutName };
                foreach (Airframe a in armed.Where(a => a.UnitIni != null && !flying.Contains(a)))
                {
                    if (room == 0)
                        break;
                    if (!parked.TryGetValue(a.UnitIni, out List<int> ids))
                        parked[a.UnitIni] = ids = new List<int>();
                    ids.Add(a.Id);
                    those.Airframes.Add(a);
                    room--;
                }
                if (those.Airframes.Count > 0)
                    ready?.Add(those);
            }
            bool Free(Airframe a) => a.Status == AirframeStatus.Ready && a.UnitIni != null && !flying.Contains(a);
            foreach (Squadron squadron in state.Squadrons.Where(s => s.SideId == sideId && FieldOf(state.Definition, s.BaseId) == field)
                         .OrderByDescending(s => s.Airframes.Count(Free)).ThenBy(s => s.Id).ToList())
                foreach (Airframe a in squadron.Airframes.Where(Free))
                {
                    if (room == 0)
                        return parked;
                    if (!parked.TryGetValue(a.UnitIni, out List<int> ids))
                        parked[a.UnitIni] = ids = new List<int>();
                    ids.Add(a.Id);
                    room--;
                }
            return parked;
        }

        // (0.23: the maintenance done on exiting the battle) A field's parked aircraft after its battle (Battles.ApplyFields),
        // counts, not identity: those read lost (`lost`, by type: DeckTally.Losses) come off its parked ones still there and their
        // squadrons, their stores with them as for any aircraft lost; of the rest, as many of a type as flew in it (`used`:
        // FieldUse.Flew, less those launched again once landed back, Again, and those lost) go to maintenance for the longest cool-down of the loadouts flown (AirOperations' rule as
        // they land). ((1.0.1 d2-parked: a field hit in a played battle, damaged or destroyed, loses the same
        // share of its parked aircraft as a campaign-map strike of that weight; never all of them) Hit (`hit`: Battles.ApplyFields' share,
        // BaseStrikes' step 4 on the window; null not hit), it loses that share of each type's parked ones left past those read lost, and of
        // its airframes in maintenance there, not those of the battle (`inBattle`: its sorties' and flights', settled with them); (the share rounded over the whole field, the armed ones parked (SettleReady) with them, spread over its types and states:
        // ParkedHitTally; a share below ParkedMost's 40 % never takes them all). Destroyed, it took every one left before. Each one lost into
        // `lostTypes` (its type); returns how many.
        public static int SettleParked(CampaignState state, IUnitCatalog catalog, BattleUnit field, ParkedHitTally hit, IReadOnlyDictionary<string, int> lost, FieldUse used,
                                       ICollection<Airframe> inBattle, List<string> lostTypes)
        {
            BaseDefinition b = field == null ? null : state.Base(field.BaseId);
            if (b == null)
                return 0;
            var at = new Dictionary<int, (Squadron Squadron, Airframe Airframe)>();
            foreach (Squadron squadron in state.Squadrons.Where(s => s.SideId == field.SideId && FieldOf(state.Definition, s.BaseId) == b))
                foreach (Airframe a in squadron.Airframes)
                    at[a.Id] = (squadron, a);
            // (Those in maintenance as the battle ended, not of it: before the ones that flew in it go to maintenance below.)
            List<(Squadron Squadron, Airframe Airframe)> servicing = hit == null ? null
                : at.Values.Where(x => x.Airframe.Status == AirframeStatus.Maintenance && inBattle?.Contains(x.Airframe) != true).ToList();
            int count = 0;
            void Lose((Squadron Squadron, Airframe Airframe) x)
            {
                x.Squadron.Airframes.Remove(x.Airframe);
                if (catalog.Aircraft(x.Airframe.UnitIni) is AircraftSpec spec)
                    Logistics.DropAircraftStores(state, catalog, spec, 1, x.Squadron.BaseId);
                lostTypes?.Add(x.Airframe.UnitIni);
                count++;
            }
            foreach (var type in field.ParkedIds)
            {
                List<(Squadron Squadron, Airframe Airframe)> left = type.Value.Where(at.ContainsKey).Select(id => at[id])
                    .Where(x => x.Airframe.Status == AirframeStatus.Ready && x.Squadron.Airframes.Contains(x.Airframe)).ToList();
                int read = lost != null && lost.TryGetValue(type.Key, out int n) ? Math.Max(0, n) : 0;
                // (0.24.3: spread fairly, shared between the squadrons of that type on the field by how many each had there, not
                // the last squadron's alone.)
                int readLost = Math.Min(read, left.Count);
                foreach (var x in Spread(left, readLost + (hit?.Take(left.Count - readLost) ?? 0)))
                {
                    Lose(x);
                    left.Remove(x);
                }
                List<string> flown = used != null && used.Flew.TryGetValue(type.Key, out List<string> loadouts) ? loadouts : new List<string>();
                int again = used != null && used.Again.TryGetValue(type.Key, out int relaunched) ? relaunched : 0;
                int rest = Math.Min(left.Count, Math.Max(0, flown.Count - again - read));
                if (rest == 0)
                    continue;
                AircraftSpec aircraft = catalog.Aircraft(type.Key);
                double minutes = flown.Select(l => aircraft != null && aircraft.Loadouts.Count > 0 ? aircraft.Loadout(l).CoolDownMinutes : 0).DefaultIfEmpty(0).Max();
                foreach (var (squadron, airframe) in Spread(left, rest))
                {
                    airframe.Status = AirframeStatus.Maintenance;
                    airframe.Until = state.Now.AddMinutes(minutes * BaseStrikes.TurnaroundFactor(state, squadron.BaseId));
                }
            }
            if (servicing != null)
                foreach (IGrouping<string, (Squadron Squadron, Airframe Airframe)> type in servicing.Where(x => x.Squadron.Airframes.Contains(x.Airframe)).GroupBy(x => x.Airframe.UnitIni))
                    foreach (var x in Spread(type.ToList(), hit.Take(type.Count())))
                        Lose(x);
            return count;
        }

        // ((1.0.1 d2-parked) Of `n` aircraft, those a hit of `share` destroys: rounded, half up; none of none.)
        internal static int HitLost(double share, int n) => share <= 0 || n <= 0 ? 0 : Math.Min(n, (int)Math.Floor(share * n + 0.5));

        // ((1.0.1 d2-parked) A field's hit share taken group by group (an armed flight parked, a type parked, a type in
        // maintenance), rounded over the whole field: each group loses what brings the field's running total to its share of all seen so far,
        // rounded half up (a field of many small groups loses about the share, not none in each; the share under one half never takes them all).)
        internal sealed class ParkedHitTally
        {
            public readonly double Share;
            private double _exact;
            private int _lost;

            public ParkedHitTally(double share) => Share = share;

            public int Lost => _lost;

            // Of the next `n`, those lost.
            public int Take(int n)
            {
                if (n <= 0 || Share <= 0)
                    return 0;
                _exact += Share * n;
                int k = Math.Max(0, Math.Min(n, (int)Math.Floor(_exact + 0.5) - _lost));
                _lost += k;
                return k;
            }
        }

        // ((1.0.1 d2-parked) The share of a field's parked aircraft a hit in a played battle destroys (destroyed, else `damage`: the share of
        // its damage points taken): a campaign-map strike's of that weight (BaseStrikes.ParkedShare of WeightOf), about 12 % destroyed; none
        // below DamageCounts.)
        public static double ParkedHit(bool destroyed, double damage) => !destroyed && damage < DamageCounts ? 0 : BaseStrikes.ParkedShare(WeightOf(destroyed, damage));

        // ((1.0.1 d2-parked) What a hit in a played battle destroys of the field's parked aircraft, as a strike does on its
        // place's window (BaseStrikes' step 4): the window's share at its weight with this hit added (as RunwayOut adds it after: destroyed, the
        // window's whole weight), less what the window's strikes destroyed already, 1 - (1 - target) / (1 - Killed); the window then counts it.
        // Alone in its window, ParkedHit. 0 not hit.
        public static double ParkedWindowShare(CampaignState state, BaseDefinition field, bool destroyed, double damage)
        {
            if (field == null || !destroyed && damage < DamageCounts)
                return 0;
            BaseStrikeWindow window = BaseStrikes.Window(state, field);
            double weight = destroyed ? Math.Max(window.Weight, BaseStrikes.FullPower) : window.Weight + WeightOf(false, damage);
            double target = BaseStrikes.ParkedShare(weight);
            double share = window.Killed >= target ? 0 : 1 - (1 - target) / (1 - window.Killed);
            window.Killed = Math.Max(window.Killed, target);
            return share;
        }

        // (0.25, audit F10) A field's armed aircraft parked ready (BattleUnit.ParkedReady) after its battle (Battles.ApplyFields, before
        // SettleParked), counts, not identity, as the parked ones are: of a type's launches off the field (`used`: FieldUse.Flew, less
        // its relaunches, Again, taken off the loadouts in their order), as many in an armed flight's loadout as it had parked are its
        // aircraft (the ready ones go first: the idle ones need arming), their loadout's weapons and fuel paid for already, taken off
        // the draw (FieldUse.Unlaunched: what they brought back on landing still comes back to the stocks) and off what SettleParked
        // sees flown. The type's losses read (`lost`: DeckTally.Losses) fall on its launched aircraft first, shared between the
        // armed and the idle ones by how many of each launched, any beyond that on those still parked, shared the same way; `lost`
        // keeps the idle ones' share for SettleParked. An armed one launched leaves its flight with its share of the flight's
        // weapons and fuel (Battles.LeaveFlight): lost, it is gone (its squadron, its stores, into `lostTypes`); back, it goes to
        // maintenance for its loadout's cool-down. One never launched stays in its flight, armed and held. ((1.0.1 d2-parked) Hit
        // (`hit`, SettleParked's tally, these first), the field loses that share of the armed ones still parked past those read lost, as it
        // does the others; destroyed, it lost every one before.) `lost` and `used` are changed (the caller's copies). Returns how
        // many were lost.
        public static int SettleReady(CampaignState state, IUnitCatalog catalog, BattleUnit field, ParkedHitTally hit, Dictionary<string, int> lost, FieldUse used,
                                      List<string> lostTypes)
        {
            int count = 0;
            if (field == null)
                return 0;
            foreach (IGrouping<string, ParkedReady> type in field.ParkedReady.Where(r => r.Pending != null && r.UnitIni != null).GroupBy(r => r.UnitIni))
            {
                AircraftSpec spec = catalog.Aircraft(type.Key);
                if (spec == null || spec.Loadouts.Count == 0)
                    continue;
                // Each flight's aircraft still in it, armed (none stood down meanwhile).
                List<(ParkedReady Ready, Airframe Airframe)> still = type.SelectMany(r => r.Airframes
                        .Where(a => state.PendingFlights.Contains(r.Pending) && r.Pending.Airframes.Contains(a) && a.Status == AirframeStatus.Armed)
                        .Select(a => (r, a))).ToList();
                List<string> flown = used != null && used.Flew.TryGetValue(type.Key, out List<string> loadouts) ? loadouts : new List<string>();
                int again = used != null && used.Again.TryGetValue(type.Key, out int relaunched) ? relaunched : 0;
                int first = Math.Max(0, flown.Count - again), againLeft = again;
                var launched = new List<(ParkedReady Ready, Airframe Airframe)>();
                foreach (IGrouping<string, (ParkedReady Ready, Airframe Airframe)> loadout in still.GroupBy(x => x.Ready.LoadoutName))
                {
                    int inIt = flown.Count(l => l == loadout.Key), relaunches = Math.Min(againLeft, inIt);
                    againLeft -= relaunches;
                    int k = Math.Min(loadout.Count(), inIt - relaunches);
                    if (k <= 0)
                        continue;
                    used.Unlaunched(catalog, type.Key, loadout.Key, k);
                    launched.AddRange(loadout.Take(k));
                }
                // The losses read: on those launched first (armed and idle by how many of each launched), the rest on those parked.
                int read = lost != null && lost.TryGetValue(type.Key, out int n) ? Math.Max(0, n) : 0;
                int ofLaunched = Math.Min(read, first);
                int armedLaunchedLost = Share(ofLaunched, launched.Count, first - launched.Count);
                int idleParked = field.ParkedIds.TryGetValue(type.Key, out List<int> ids) ? Math.Max(0, ids.Count - type.Sum(r => r.Airframes.Count)) : 0;
                int armedParkedLost = Share(read - ofLaunched, still.Count - launched.Count, Math.Max(0, idleParked - (first - launched.Count)));
                if (lost != null && read > 0)
                    lost[type.Key] = read - armedLaunchedLost - armedParkedLost;
                var flew = new HashSet<Airframe>(launched.Select(x => x.Airframe));
                List<(ParkedReady Ready, Airframe Airframe)> parkedStill = still.Where(x => !flew.Contains(x.Airframe)).ToList();
                int parkedLost = Math.Min(parkedStill.Count, armedParkedLost);
                parkedLost += hit?.Take(parkedStill.Count - parkedLost) ?? 0;
                var gone = new HashSet<Airframe>(launched.Take(armedLaunchedLost).Concat(parkedStill.Take(parkedLost)).Select(x => x.Airframe));
                foreach (var (ready, airframe) in still)
                {
                    LoadoutSpec loadout = spec.Loadout(ready.LoadoutName);
                    Squadron squadron = state.Squadron(ready.Pending.SquadronId);
                    if (gone.Contains(airframe))
                    {
                        Battles.LeaveFlight(state, ready.Pending, airframe, loadout);
                        if (squadron != null && squadron.Airframes.Remove(airframe))
                            Logistics.DropAircraftStores(state, catalog, spec, 1, squadron.BaseId);
                        lostTypes?.Add(type.Key);
                        count++;
                    }
                    else if (flew.Contains(airframe) && Battles.LeaveFlight(state, ready.Pending, airframe, loadout))
                    {
                        airframe.Status = AirframeStatus.Maintenance;
                        airframe.Until = state.Now.AddMinutes(loadout.CoolDownMinutes * BaseStrikes.TurnaroundFactor(state, squadron?.BaseId ?? field.BaseId));
                    }
                }
            }
            return count;
        }

        // (0.25, audit F10) Of `n`, the share of `a` against `b` (rounded, half up), no more than `a` nor less than `n` beyond `b`.
        internal static int Share(int n, int a, int b)
        {
            if (n <= 0 || a <= 0)
                return 0;
            int share = b <= 0 ? n : (int)Math.Floor((double)n * a / (a + b) + 0.5);
            return Math.Min(Math.Min(n, a), Math.Max(Math.Max(0, n - Math.Max(0, b)), share));
        }

        // (0.24.3) `n` of a type's parked aircraft (`left`, each with its squadron), shared out between the squadrons by how many of
        // them each has in `left` (largest remainder; the biggest first on a tie), the last of each squadron's first.
        private static List<(Squadron Squadron, Airframe Airframe)> Spread(List<(Squadron Squadron, Airframe Airframe)> left, int n)
        {
            var picked = new List<(Squadron Squadron, Airframe Airframe)>();
            n = Math.Min(n, left.Count);
            if (n <= 0)
                return picked;
            List<List<(Squadron Squadron, Airframe Airframe)>> groups = left.GroupBy(x => x.Squadron).Select(g => g.ToList()).ToList();
            int[] quota = groups.Select(g => (int)((long)n * g.Count / left.Count)).ToArray();
            int rest = n - quota.Sum();
            foreach (int i in Enumerable.Range(0, groups.Count)
                         .OrderByDescending(i => (long)n * groups[i].Count % left.Count).ThenByDescending(i => groups[i].Count).ThenBy(i => i))
            {
                if (rest == 0)
                    break;
                if (quota[i] < groups[i].Count)
                {
                    quota[i]++;
                    rest--;
                }
            }
            for (int i = 0; i < groups.Count; i++)
                for (int k = 0; k < quota[i]; k++)
                    picked.Add(groups[i][groups[i].Count - 1 - k]);
            return picked;
        }

        // (0.24.3: enemy airfields in battle, the game's airbase AI on, enemy only) Whether a field's flight-deck AI runs in
        // the battle: the AI side's does (`player`: the field is the player's side's), the player's stays off, since the player
        // launches from it. MissionWriter writes FlightDeckAIDisabled for the others. What the AI's fields launch is counted after the
        // battle as the player's are (BattleSession's ParkedLaunching/LookParked/Wings, SettleParked, Battles.ApplyFields). ((3 Su-24M had flown
        // off a base out for 48 h) Not with its runway out: BattleUnit.RunwayOut.)
        public static bool DeckAiOn(BattleUnit field, bool player) => field != null && field.Kind == BattleUnitKind.Field && !player && !field.RunwayOut;

        // ((Replaces the earlier "launches nothing" for these types only) What still launches in a
        // battle from a field whose runway is out: a helicopter (the game's own object type) or a vertical take-off type (its UnitType VTOL:
        // the Yak-38, a Harrier), which need no runway. Every other type stays on the ground (Game/Patches/RunwayOutPatch, the commander's plans).
        public static bool LaunchesWithRunwayOut(AircraftSpec spec) => spec != null && (spec.Helicopter || spec.Vtol);

        // Its magazine from its base's stock (`stock`: what is left once the battle's sorties off it are armed), for the aircraft that
        // may arm there (`types`: its squadrons' and those homed on it in the battle), against the field unit's own when full (`full`,
        // its [FlightDeck]; none: as much as the stock gives): each accountable category (the unit's, and those of the types' weapons:
        // WeaponSpec.SupplyCategory) the stock's rounds of its weapons' supply class; the points, the rounds of each supply class of
        // the types' other weapons at their points a round as the types' loadouts carry them (CarrierWings' rule for a carrier's).
        // (0.23: a class's stock offered whole to a category and again as points, a Harpoon's and a Maverick's, gave
        // twice what the field holds) A class shared by categories or points goes to each by the rounds the types' loadouts carry.
        // ((1.0.1 loadouts) `year`: the campaign's date, the loadouts in service by then only (Cover).)
        public static FieldMagazine Magazine(IUnitCatalog catalog, BaseStock stock, DeckMagazine full, IEnumerable<string> types, int year = int.MaxValue)
        {
            var points = new Dictionary<string, double>();
            var rounds = new Dictionary<string, int>();
            var categories = new Dictionary<string, string>();
            var categoryRounds = new Dictionary<string, int>();
            foreach (string type in (types ?? Enumerable.Empty<string>()).Where(t => t != null).Distinct())
                foreach (LoadoutSpec loadout in catalog.Aircraft(type)?.Loadouts ?? new List<LoadoutSpec>())
                    foreach (var weapon in loadout.Weapons.Where(w => w.Value > 0))
                    {
                        WeaponSpec w = catalog.Weapon(weapon.Key);
                        SupplyClass c = SupplyClasses.Of(w, aircraft: true);
                        if (w == null || c == SupplyClass.None)
                            continue;
                        string key = SupplyClasses.Key(c);
                        if (!string.IsNullOrEmpty(w.SupplyCategory))
                        {
                            if (!categories.ContainsKey(w.SupplyCategory))
                                categories[w.SupplyCategory] = key;
                            if (categories[w.SupplyCategory] == key)
                                categoryRounds[w.SupplyCategory] = (categoryRounds.TryGetValue(w.SupplyCategory, out int had) ? had : 0) + weapon.Value;
                            continue;
                        }
                        if (w.AmmoPoints <= 0)
                            continue;
                        points[key] = (points.TryGetValue(key, out double p) ? p : 0) + w.AmmoPoints * weapon.Value;
                        rounds[key] = (rounds.TryGetValue(key, out int r) ? r : 0) + weapon.Value;
                    }
            stock = stock ?? new BaseStock();
            // Each class's rounds in all, the categories' and the points' (the share of its stock each gets).
            var classRounds = new Dictionary<string, int>(rounds);
            foreach (var category in categoryRounds)
                classRounds[categories[category.Key]] = (classRounds.TryGetValue(categories[category.Key], out int n) ? n : 0) + category.Value;
            double ShareOf(string key, int of) => classRounds.TryGetValue(key, out int all) && all > 0 ? (double)of / all : 1;
            double now = points.Sum(p => stock.AmmoOf(p.Key) * ShareOf(p.Key, rounds[p.Key]) * p.Value / rounds[p.Key]);
            // ((1.0.1, stug41: an A-7's SEADLongRange armable in AIR OPS, not in the battle) At least what the campaign lets the field arm
            // (Cover): the shares above go by each class's average round, so a loadout of its dearer rounds could come up short.
            WingDraw cover = Cover(catalog, stock, types, year);
            now = Math.Max(now, cover.Points);
            var magazine = new FieldMagazine { FullPoints = full != null && full.Points > 0 ? full.Points : Math.Floor(now) };
            magazine.Points = Math.Min(now, magazine.FullPoints);
            foreach (string category in categories.Keys.Concat(full?.Stores.Keys ?? Enumerable.Empty<string>()).Distinct())
            {
                int have = categories.TryGetValue(category, out string key)
                    ? (int)Math.Floor(stock.AmmoOf(key) * ShareOf(key, categoryRounds.TryGetValue(category, out int carried) ? carried : 0)) : 0;
                have = Math.Max(have, cover.Stores.TryGetValue(category, out int covered) ? covered : 0);
                int most = full != null && full.Stores.TryGetValue(category, out int n) && n > 0 ? n : have;
                magazine.Stores[category] = Math.Min(have, most);
                magazine.FullStores[category] = most;
            }
            return magazine;
        }

        // ((1.0.1) What the campaign lets the field arm, as the battle's magazine must hold it: for each loadout of each type there
        // (`types`, one entry an aircraft), as many of that type's aircraft as the stock arms with it by the campaign's rule (AIR OPS'
        // "stocks here arm", Logistics.CanArm), its cost to the game's deck (CarrierWings.Cost: points, accountable categories); the
        // most of each over the loadouts, one loadout at a time. (Only those in service by `year`, as AIR OPS arms them.)
        internal static WingDraw Cover(IUnitCatalog catalog, BaseStock stock, IEnumerable<string> types, int year = int.MaxValue)
        {
            var cover = new WingDraw();
            if (stock == null)
                return cover;
            foreach (IGrouping<string, string> type in (types ?? Enumerable.Empty<string>()).Where(t => t != null).GroupBy(t => t))
                foreach (LoadoutSpec loadout in catalog.Aircraft(type.Key)?.LoadoutsIn(year) ?? new List<LoadoutSpec>())
                {
                    int n = Logistics.CanArm(stock, catalog, loadout, type.Count());
                    if (n <= 0)
                        continue;
                    WingDraw cost = CarrierWings.Cost(catalog, loadout.Weapons.Where(w => w.Value > 0).Select(w => new KeyValuePair<string, int>(w.Key, w.Value * n)));
                    cover.Points = Math.Max(cover.Points, cost.Points);
                    foreach (var store in cost.Stores)
                        cover.Stores[store.Key] = Math.Max(cover.Stores.TryGetValue(store.Key, out int had) ? had : 0, store.Value);
                }
            return cover;
        }

        // (0.25, audit F10) An armed flight's aircraft parked ready (BattleUnit.ParkedReady) carry what was drawn for them when they were
        // armed, out of the stock already, so Magazine has none of it; the game's ready-up task takes their loadout from the deck's
        // magazine as the mission loads (FlightDeck.createLaunchTask: none taken without enough there). So it is put in on top, and
        // taken out again by that task: what the stock holds is what the field has to rearm with. Its points whole (the keys write
        // them rounded down), the full levels raised to hold it.
        public static void AddReady(FieldMagazine magazine, IUnitCatalog catalog, ParkedReady ready)
        {
            if (magazine == null || ready == null || ready.Airframes.Count == 0 || !(catalog.Aircraft(ready.UnitIni) is AircraftSpec spec) || spec.Loadouts.Count == 0)
                return;
            WingDraw cost = CarrierWings.Cost(catalog, spec.Loadout(ready.LoadoutName).Weapons.Select(w => new KeyValuePair<string, int>(w.Key, w.Value * ready.Airframes.Count)));
            magazine.Points += Math.Ceiling(cost.Points - 1e-9);
            magazine.FullPoints = Math.Max(magazine.FullPoints, Math.Floor(magazine.Points));
            foreach (var store in cost.Stores.Where(s => s.Value > 0))
            {
                magazine.Stores[store.Key] = (magazine.Stores.TryGetValue(store.Key, out int n) ? n : 0) + store.Value;
                magazine.FullStores[store.Key] = Math.Max(magazine.FullStores.TryGetValue(store.Key, out int full) ? full : 0, magazine.Stores[store.Key]);
            }
        }

        // Its magazine as a mission sets it (the game's own keys, as a carrier's: FlightDeck_AmmoCapacity=<now>/<full> and each
        // accountable category's <name>,<now>/<full>, CarrierWings.DeckKeys), always: a field with none would arm from its unit's own
        // full magazine for nothing.
        public static List<(string Key, string Value)> Keys(FieldMagazine magazine)
        {
            var keys = new List<(string, string)>();
            if (magazine == null)
                return keys;
            string F(double v) => Math.Floor(Math.Max(0, v)).ToString("0", CultureInfo.InvariantCulture);
            keys.Add(("FlightDeck_AmmoCapacity", $"{F(magazine.Points)}/{F(magazine.FullPoints)}"));
            List<string> categories = magazine.FullStores.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            if (categories.Count > 0)
            {
                keys.Add(("FlightDeck_NumberOfAccountableAmmunitionCategories", categories.Count.ToString(CultureInfo.InvariantCulture)));
                for (int i = 0; i < categories.Count; i++)
                    keys.Add(($"FlightDeck_AccountableAmmunitionCategory_{i + 1}",
                              $"{categories[i]},{F(magazine.Stores.TryGetValue(categories[i], out int n) ? n : 0)}/{F(magazine.FullStores[categories[i]])}"));
            }
            return keys;
        }

        // What a field gave the aircraft it launched in the battle (`used`), taken from its base's stock: their weapons by class and
        // their fuel (Logistics.Take).
        public static void Draw(BaseStock stock, IUnitCatalog catalog, FieldUse used)
        {
            if (stock == null || used == null)
                return;
            Logistics.Take(stock, catalog, used.Weapons.Where(w => w.Value > 0), Math.Max(0, used.FuelT));
            // (0.23) A weapon it got back on balance (FieldUse.Returned: a landing brought more of it than the launches after took).
            Logistics.Return(stock, catalog, used.Weapons.Where(w => w.Value < 0).Select(w => new KeyValuePair<string, int>(w.Key, -w.Value)), aircraft: true);
        }

        // (0.23) A campaign aircraft's home in a played battle against the field it is to have there (`wanted`, BattleFuel.FieldHome:
        // its own there, else the nearest it reaches once short of fuel for its campaign home; null: none, its field being beyond the
        // battle: fly home, land in battle only if short). `fieldTag`: the field of the battle it has, standing (null: none);
        // `onShip`: a ship's deck, which stays its home, the game's own as before ((0.25, battle fixes item 3) her own carrier's deck: any
        // other was taken off it first, DeckHome). The game's pick (`gamePick`: it gives an aircraft
        // with no home the nearest deck or field of its side in its range, as the battle loads and whenever its home is lost,
        // ObjectBase.SearchForHomeBase) is put right: the field it wants, else none. At any other time (every look) one with no field
        // is given the one it wants, and one with a field (the player's, given with the game's Rebase, or one it diverted to) keeps it
        // while it can reach it (`reachesField`, BattleFuel.Reaches); out of its reach, it is moved to the one it wants if it reaches
        // that (`reachesWanted`), else kept. (A field the player chose had been dropped as soon as its flight was short for its
        // campaign home, the player's field in reach.) Out of its reach with none it wants, its fuel still getting it
        // to its campaign home (`goesHome`: not BattleFuel.ShortOfHome), it has none, and flies home the mod's way.
        public enum HomeChange { Keep, Rebase, Unbase }

        public static HomeChange Rehome(string fieldTag, bool onShip, string wanted, bool gamePick, bool reachesField, bool reachesWanted, bool goesHome) =>
            onShip ? HomeChange.Keep
            : gamePick ? (wanted != null ? (fieldTag == wanted ? HomeChange.Keep : HomeChange.Rebase) : fieldTag != null ? HomeChange.Unbase : HomeChange.Keep)
            : fieldTag == null ? (wanted != null ? HomeChange.Rebase : HomeChange.Keep)
            : reachesField ? HomeChange.Keep
            : wanted != null && wanted != fieldTag && reachesWanted ? HomeChange.Rebase
            : wanted == null && goesHome ? HomeChange.Unbase : HomeChange.Keep;

        // (0.25, battle fixes item 3: a land-based F/A-18 never makes for a carrier, no emergency divert) A ship's deck is a
        // campaign aircraft's home in a played battle only for that ship's own flights: a carrier's flight (Flight.CarrierHullId) on her
        // deck (`host`: the plan's unit of the ship whose deck it is; null, no campaign unit), as Battles.Apply lands only those aboard
        // her. The game gives any aircraft with no home the nearest deck of its task force that takes its type (SearchForHomeBase:
        // Nimitz takes F/A-18s), so land-based aircraft made for carriers, and a carrier's for another carrier (cross-decking).
        public static bool CarrierFlight(BattleUnit aircraft) => aircraft?.Flight != null && aircraft.Flight.CarrierHullId != 0;

        public static bool OwnDeck(BattleUnit aircraft, BattleUnit host) =>
            CarrierFlight(aircraft) && host != null && host.Kind != BattleUnitKind.Field && host.Hull != null && host.Hull.Id == aircraft.Flight.CarrierHullId;

        // A carrier's flight's carrier in the plan (her ship's unit; null: not a carrier's flight, or she isn't in the battle). Her
        // flights aloft always bring her into theirs (Battles.Link), the player's only (the AI flies no carrier flights on the map).
        public static BattleUnit CarrierOf(BattlePlan plan, BattleUnit aircraft) =>
            !CarrierFlight(aircraft) || plan == null ? null : plan.Units.FirstOrDefault(u => OwnDeck(aircraft, u));

        // A campaign aircraft's home as the rule above has it, each time it is looked at (with or without fields in the battle): `onShip`,
        // a live home on a ship's deck (not a field's) of the plan's unit `host`; `ownCarrierHere`, its own carrier in the battle, afloat
        // with her deck working. On its own carrier's deck it keeps it; a carrier's flight with her here is given her (ToOwn: from
        // another deck, a field, or none; a field never is hers to have, BattleFuel.FieldHome); any other on a ship's deck has none
        // (Unbase: the mod's Return to base and bingo then fly it home, and it leaves the battle at its way home, BattleFuel.Leaves);
        // else as it is (Keep: a field's is the far-RTB rule's, Rehome). Its own carrier afloat with her flight deck
        // out (`deckWorks` false) is no home either, as a field's out isn't (ManageHome): Unbase, so that it flies its way home and leaves
        // the battle there rather than circle her till it ran dry; given her again once her deck works (`ownCarrierHere`).
        public enum DeckChange { Keep, ToOwn, Unbase }

        // ((Decks and fields: a land aircraft of one of her types may land aboard a friendly carrier with room) `boards`: a
        // land-based flight's (not a carrier's) on a carrier of its side whose class carries its type, with room in her wing for it (MayBoard,
        // BattleSession.OwnDecks): kept, her deck working; Battles.Apply lands it into her wing after the battle. Before, never.)
        public static DeckChange DeckHome(BattleUnit aircraft, BattleUnit host, bool onShip, bool ownCarrierHere, bool deckWorks = true, bool boards = false) =>
            onShip && OwnDeck(aircraft, host) ? (deckWorks ? DeckChange.Keep : DeckChange.Unbase)
            : CarrierFlight(aircraft) && ownCarrierHere ? DeckChange.ToOwn
            : onShip && boards && deckWorks && !CarrierFlight(aircraft) ? DeckChange.Keep
            : onShip ? DeckChange.Unbase : DeckChange.Keep;

        // (Decks and fields) Whether a land-based flight's aircraft may come aboard `host` in a played battle: a ship of its side
        // with a campaign hull (`room`: her room for its type, CarrierAir.Room: 0 for a ship that doesn't carry it), room for one at least. The
        // player's side only (`playerSideId`): the AI's land aircraft never keep a carrier as home.
        // ((Allied battle AI, package 1) The player's own on a carrier of his own only: an ally's aircraft are the AI's in the battle, and the
        // game takes no home of another of its sides, an ally's carrier's deck neither.)
        public static bool MayBoard(BattleUnit aircraft, BattleUnit host, int room, string playerSideId) =>
            aircraft?.Flight != null && aircraft.Flight.CarrierHullId == 0 && host != null && host.Kind != BattleUnitKind.Field && host.Hull != null
            && host.SideId == aircraft.SideId && aircraft.SideId == playerSideId && !aircraft.Allied && !host.Allied && room > 0;

        // (0.23: defences move off the runway) Whether `p` stands on a field: within the reach of the game's airbase it
        // stands as (FieldDefinition.Airbases: its pads, runway and taxiways about its point, along its Heading and across it) and
        // ClearNm round it. An unknown unit as the small field.
        public const double ClearNm = 0.15, MetresPerNm = 1852;

        public static bool OnField(BattleUnit field, GeoPoint p)
        {
            var model = FieldDefinition.Airbases.TryGetValue(field.UnitIni ?? "", out var m) ? m : FieldDefinition.Airbases[SmallField];
            double nm = GeoPoint.DistanceNm(field.Position, p);
            double off = nm < 1e-9 ? 0 : (GeoPoint.BearingDeg(field.Position, p) - field.HeadingDeg) * Math.PI / 180;
            return Math.Abs(nm * Math.Cos(off)) <= model.AlongM / MetresPerNm + ClearNm && Math.Abs(nm * Math.Sin(off)) <= model.AcrossM / MetresPerNm + ClearNm;
        }

        // Where a land unit standing on a field at `at` goes (`fields`: the battle's; `others`: the other land units' spots): the
        // nearest spot off every field within OffSearchNm, on solid land first (NavGrid.IsSolidLand, as Battles.LandSpots), then on a
        // land cell, Battles.LandSpotApartNm from the others; with no land cell near (an atoll smaller than the heightmap's pixels,
        // Wake, Midway, Kwajalein), the nearest spot off them at all, Battles.IslandApartNm from the others (the game's terrain has
        // the island: BattleSession.CheckAshore moves it ashore there, off the runway too). Null when none.
        public const double OffSearchNm = 3, OffStepNm = 0.05;

        // (`parts`: the rest of a team that moves with it (a Hawk battery, Invasions.Companions), each by its bearing and distance from `at`: a spot
        // only if all of them are off every field too.)
        public static GeoPoint? OffFields(NavGrid nav, GeoPoint at, IReadOnlyCollection<BattleUnit> fields, IReadOnlyCollection<GeoPoint> others, IReadOnlyList<(double BearingDeg, double Nm)> parts = null)
        {
            bool Off(GeoPoint p, double apartNm) => !fields.Any(f => OnField(f, p)) && others.All(o => GeoPoint.DistanceNm(o, p) >= apartNm)
                                                    && (parts == null || parts.All(q => !fields.Any(f => OnField(f, GeoPoint.Offset(p, q.BearingDeg, q.Nm)))));
            foreach (int pass in new[] { 0, 1, 2 })
                for (double r = OffStepNm; r <= OffSearchNm + 1e-9; r += OffStepNm)
                    for (int k = 0; k < 36; k++)
                    {
                        GeoPoint p = GeoPoint.Offset(at, k * 10, r);
                        if (pass == 2 ? Off(p, Battles.IslandApartNm)
                            : nav != null && nav.IsSolidLand(p, Battles.LandSpotMinM, around: pass == 0) && Off(p, Battles.LandSpotApartNm))
                            return p;
                    }
            return null;
        }

        // The runway of a field hit in a battle (`destroyed`, else `damage`: the share of its damage points it took, 0-1) is out by
        // BaseStrikes' rule, as a strike of that share of BaseStrikes.FullPower's weight and one of its place's window (BaseStrikes.Window:
        // a strike after it the same day adds to its weight, its renown halved); destroyed, for DestroyedHours (the window's whole weight).
        // Extended, never beyond BaseStrikes.RunwayMaxHours from now. The hours it is out now; 0 when it wasn't hit.
        public static double RunwayOut(CampaignState state, BaseDefinition field, bool destroyed, double damage)
        {
            if (field == null || !destroyed && damage < DamageCounts)
                return 0;
            BaseStrikeWindow window = BaseStrikes.Window(state, field);
            window.Strikes++;
            window.Weight = destroyed ? Math.Max(window.Weight, BaseStrikes.FullPower) : window.Weight + WeightOf(false, damage);
            return BaseStrikes.RunwayOutFor(state, field, destroyed ? DestroyedHours : BaseStrikes.RunwayHours(window.Weight));
        }

        // ((Rework G7) The warhead weight a field's hit in a battle stands for: its share of BaseStrikes.FullPower, destroyed all of it.)
        public static double WeightOf(bool destroyed, double damage) => destroyed ? BaseStrikes.FullPower : Math.Min(1, damage) * BaseStrikes.FullPower;

        // The battle report's line for a field hit (both sides told the same, without `whose`): "Kadena AB (the enemy's) was hit in the
        // battle: its runway out for 30 h."; "Misawa AB (ours) was destroyed in the battle: its runway out for 48 h, 2 aircraft aboard lost
        // with it."
        public static string RunwayText(string field, string whose, bool destroyed, double hours, int lostAboard) =>
            $"{field}{(whose != null ? $" ({whose})" : "")} was {(destroyed ? "destroyed" : "hit")} in the battle: its runway out for {hours:0} h"
            + (lostAboard > 0 ? $", {lostAboard} aircraft aboard lost with it" : "") + ".";

        // A flight of ours landed at another field than its own in the battle: "Ripper 1 landed at Kadena AB in the battle: based
        // there now."
        public static string LandedText(string flight, string field) => $"{flight} landed at {field} in the battle: based there now.";

        // One landed aboard a ship of ours: "Ripper 1 landed aboard Midway CV-41 in the battle: refuelled there, it flies home from her."
        public static string AboardText(string flight, string ship) => $"{flight} landed aboard {ship} in the battle: refuelled there, it flies home from her.";

        // Why a flight landed aboard a ship goes home after the battle (AirOperations.ReturnToBase's reason).
        public static string AboardReason(string ship) => $"refuelled aboard {ship}";
    }

    // (0.23) A field's magazine in a played battle (BattleFields.Magazine), as the game's flight deck holds it: ammunition points, and
    // the accountable rounds by category, now and full.
    internal sealed class FieldMagazine
    {
        public double Points, FullPoints;
        public readonly Dictionary<string, int> Stores = new Dictionary<string, int>(), FullStores = new Dictionary<string, int>();
    }

    // (0.23) What a field gave the aircraft it launched in a played battle (BattleExit.Readback.FieldUsed, by its tag): their loadouts'
    // weapons and fuel, drawn from its base's stocks after it (BattleFields.Draw). Not what they bring back on landing: the campaign's
    // flights bring that into the stocks as they land (Battles.Apply). (0.23, the game side) A campaign aircraft launches from it only
    // once it has landed on it, so each launch is net of what its landing brought back (Returned): a weapon got back on
    // balance is a negative count, returned to the stocks. One launched again brings what it carries after the battle as its own
    // (FlightExit.Carries), not its loadout less what it fired. (0.23: allied aircraft rearm during the
    // battle as in the normal game) Its parked aircraft's launches too (Sortie: Game/Battle/BattleSession, the untagged aircraft off
    // it), each net of what it brought back as it landed on it; by type, the loadouts they launched in (Flew) and how many of those
    // launches were of one landed back on it (Again: counts, not identity, the same airframe once more): as many as flew less those go
    // to maintenance after it, BattleFields.SettleParked.
    internal sealed class FieldUse
    {
        public readonly Dictionary<string, int> Weapons = new Dictionary<string, int>();
        public double FuelT;
        public readonly Dictionary<string, List<string>> Flew = new Dictionary<string, List<string>>();
        public readonly Dictionary<string, int> Again = new Dictionary<string, int>();

        // One of its parked aircraft launched in `loadout`; `again`: one of its type that had landed back on it.
        public void Sortie(IUnitCatalog catalog, string unitIni, string loadout, bool again = false)
        {
            if (unitIni == null)
                return;
            Launched(catalog, unitIni, loadout);
            if (!Flew.TryGetValue(unitIni, out List<string> loadouts))
                Flew[unitIni] = loadouts = new List<string>();
            loadouts.Add(loadout);
            if (again)
                Again[unitIni] = (Again.TryGetValue(unitIni, out int n) ? n : 0) + 1;
        }

        // `count` aircraft of a type launched from it in `loadout`.
        public void Launched(IUnitCatalog catalog, string unitIni, string loadout, int count = 1)
        {
            AircraftSpec aircraft = catalog.Aircraft(unitIni);
            if (aircraft == null || aircraft.Loadouts.Count == 0 || count <= 0)
                return;
            LoadoutSpec spec = aircraft.Loadout(loadout);
            foreach (var weapon in spec.Weapons.Where(w => w.Value > 0))
                Weapons[weapon.Key] = (Weapons.TryGetValue(weapon.Key, out int n) ? n : 0) + weapon.Value * count;
            FuelT += count * spec.FuelKg / 1000;
        }

        // (0.25, audit F10) `count` of its launches of a type in `loadout` that were armed aircraft parked ready (BattleFields.
        // SettleReady): their loadout was drawn when they were armed, so it comes off the draw, fuel too (never below none), and
        // off the loadouts flown (the parked ones' maintenance is SettleParked's).
        public void Unlaunched(IUnitCatalog catalog, string unitIni, string loadout, int count)
        {
            AircraftSpec aircraft = catalog.Aircraft(unitIni);
            if (aircraft == null || aircraft.Loadouts.Count == 0 || count <= 0)
                return;
            LoadoutSpec spec = aircraft.Loadout(loadout);
            foreach (var weapon in spec.Weapons.Where(w => w.Value > 0))
                Weapons[weapon.Key] = (Weapons.TryGetValue(weapon.Key, out int n) ? n : 0) - weapon.Value * count;
            FuelT = Math.Max(0, FuelT - count * spec.FuelKg / 1000);
            int removed = 0;
            while (removed < count && Flew.TryGetValue(unitIni, out List<string> loadouts) && loadouts.Remove(loadout))
                removed++;
        }

        // A copy (Battles.ApplyFields settles the armed aircraft parked ready on one without changing what was read).
        public FieldUse Copy()
        {
            var copy = new FieldUse { FuelT = FuelT };
            foreach (var weapon in Weapons)
                copy.Weapons[weapon.Key] = weapon.Value;
            foreach (var flew in Flew)
                copy.Flew[flew.Key] = new List<string>(flew.Value);
            foreach (var again in Again)
                copy.Again[again.Key] = again.Value;
            return copy;
        }

        // What an aircraft launched again from it had brought back as it landed there (`broughtBack`, as the game counted it aboard
        // last; of `keys` only, the weapons of the loadouts it flew, not its gun's rounds): the game's flight deck took that into its
        // magazine as it landed, so it comes off what the launch gave.
        public void Returned(IReadOnlyDictionary<string, int> broughtBack, ICollection<string> keys)
        {
            foreach (var weapon in (broughtBack ?? new Dictionary<string, int>()).Where(w => w.Value > 0 && keys != null && keys.Contains(w.Key)))
                Weapons[weapon.Key] = (Weapons.TryGetValue(weapon.Key, out int n) ? n : 0) - weapon.Value;
        }
    }

    // (0.22, moved here in 0.23 for the fields' parked aircraft) A deck's count of one type of its own aircraft in a played battle (a
    // carrier's wing, a field's parked ones: not campaign units), as Game/Battle/BattleSession reads it at the end: what it came in
    // with (Came), what it has now (Have: aboard, waiting to launch, cooling down, out in flight; campaign aircraft aboard not
    // counted) and how many were seen destroyed (Seen).
    internal sealed class DeckTally
    {
        public string HostTag, SideId, Type;
        public int Came, Have, Seen;

        // The aircraft lost, one entry each (side, deck, type): what a deck came in with less what it has, a surplus of the type on
        // another deck of the same side (diverted there) credited, never fewer than seen destroyed. (0.22: an
        // aircraft just landed is out of its deck's numbers until its cool-down is over, counted in Have by its task.)
        // ((Audit L31) The surplus was credited whole to every deck short of the type: one diverted aircraft hid a loss on each of the others.
        // Now it is spent as it goes, in the tallies' order, on what a deck is short of beyond those seen destroyed.)
        public static List<(string SideId, string HostTag, string UnitIni)> Losses(IReadOnlyList<DeckTally> tallies)
        {
            var lost = new List<(string, string, string)>();
            if (tallies == null)
                return lost;
            var surplus = new Dictionary<(string SideId, string Type), int>();
            foreach (DeckTally entry in tallies)
                surplus[(entry.SideId, entry.Type)] = (surplus.TryGetValue((entry.SideId, entry.Type), out int n) ? n : 0) + Math.Max(0, entry.Have - entry.Came);
            foreach (DeckTally entry in tallies)
            {
                int shortOf = Math.Max(0, entry.Came - entry.Have), unseen = Math.Max(0, shortOf - entry.Seen);
                int credited = Math.Min(unseen, surplus[(entry.SideId, entry.Type)]);
                surplus[(entry.SideId, entry.Type)] -= credited;
                for (int i = Math.Max(entry.Seen, shortOf - credited); i > 0; i--)
                    lost.Add((entry.SideId, entry.HostTag, entry.Type));
            }
            return lost;
        }
    }
}
