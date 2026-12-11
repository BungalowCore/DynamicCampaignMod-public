using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework G7) A strike that came down on a base, as BaseStrikes.Landed tells it after its Wreck and Battles.FieldHit for a field
    // hit in a battle played: the place (Invasions.Place: Kadena AB and White Beach are one, however it was aimed), who struck, the warhead weight
    // that got through (0: shot down to the last), who delivered it (a squadron, a carrier or a group; a battle's plan when it was a battle), when it was
    // let go (a salvo's launch, else now: what is fired after an order's deadline doesn't count for it), the tonnes of stock it destroyed, and what it
    // did in the strike report's own words (BaseStrikes.Done).)
    internal sealed class StrikeLanded
    {
        public BaseDefinition Base;
        public List<BaseDefinition> Place;
        public string AttackerSideId;
        public double Weight, StockT;
        public int SquadronId, CarrierHullId, GroupId;
        public bool ByHisCommand;
        public BattlePlan Battle;
        public DateTime LaunchedAt;
        public string Done;
        // ((Rework G7) A strike on a land site, told before its report is written (BaseStrikes.LandedOnSite; Base and Place null): its order; set by the order as it
        // takes it (Admiralty.OnStrikeLanded), whether it counted for it and whether it finished it. Notice: what the report says it did.)
        public AdmiraltyOrder Site;
        public bool SiteCounted, SiteFinished;
        public string Notice;
        // ((Rework G10) A strike on the rail (BaseStrikes.RailHit; Base, Place and Site null): the node. It told no order before.)
        public string RailNodeId;
    }

    // ((Rework G7) One share of what can reach a target (the briefing's "who can reach it" rows): where it is, who it is,
    // how far, and how many.)
    internal sealed class StrikeForce
    {
        public string From, Source;
        public readonly List<(int Count, string Name)> Units = new List<(int, string)>();
        public double Nm;
        // ((Rework G7, the planner chart) Where it strikes from: its field, its group.)
        public GeoPoint At;
        public int Aircraft, Missiles;
        public bool LongRange;

        // "Midway's air wing: 5 A-6E, 10 A-7E" (", long-range loadout" when only that one reaches).
        public string What => $"{Source}: {string.Join(", ", Units.Select(u => $"{u.Count} {u.Name}"))}{(LongRange ? ", long-range loadout" : "")}";
    }

    // ((Rework G7) What can reach a target now: BaseStrikes.ReachOf, nearest first.)
    internal sealed class StrikeReach
    {
        public readonly List<StrikeForce> Forces = new List<StrikeForce>();
        public int Aircraft => Forces.Sum(f => f.Aircraft);
        public int Missiles => Forces.Sum(f => f.Missiles);
        public bool Any => Forces.Count > 0;

        // The paper's, one entry a group or field: "CVBG Midway, 5 A-6E and 10 A-7E; SUBRON 7, 8 Tomahawks".
        public string Within => string.Join("; ", Forces.GroupBy(f => f.From).Select(g =>
            $"{g.Key}, {Story.Join(g.SelectMany(f => f.Units).GroupBy(u => u.Name).Select(u => $"{u.Sum(x => x.Count)} {u.Key}"))}"));

        // The planner's: "15 aircraft · 8 missiles".
        public string Counted => Missiles > 0 ? $"{Aircraft} aircraft · {Missiles} missiles" : $"{Aircraft} aircraft";
    }

    internal sealed partial class BaseStrikes
    {
        // ((Rework G7: one CanStrike for offers, Fits and planner) What of `sideId`'s can really deliver a strike on
        // `target` now, as the order's offers, Fits and the planner all ask (Admiralty.CanStrike; `group` and `squadron` say whose count: his
        // command's in Career):
        // - a field's ready aircraft of a type with a strike loadout (StrikeLoadout, weapons for targets ashore) its stock can arm one of
        //   (Logistics.CanArm), its range there and home with its reserve kept (a stand-off weapon's from where it lets go), the field not closed
        //   (Grounded);
        // - a carrier's launchable aircraft the same way, armed from her magazine, off her deck where she is now;
        // - a ship's or submarine's land-attack missiles in range from where the group is (LoadInReach; a gun destroyer has none).
        // Asked only as an offer is weighed, a briefing is opened or a plan is drawn: never each step.
        public StrikeReach ReachOf(BaseDefinition target, string sideId, Func<TaskForce, bool> group, Func<Squadron, bool> squadron) =>
            target == null ? new StrikeReach() : ReachOf(_state.Position(target), sideId, group, squadron);

        // ((Rework G7) The same at a point: a land site's.)
        public StrikeReach ReachOf(GeoPoint at, string sideId, Func<TaskForce, bool> group, Func<Squadron, bool> squadron)
        {
            var reach = new StrikeReach();
            foreach (Squadron q in _state.Squadrons.Where(q => q.SideId == sideId && q.AirliftOf == null && squadron(q)))
                if (_state.Base(q.BaseId) is BaseDefinition home && !Grounded(_state, home.id))
                {
                    double nm = GeoPoint.DistanceNm(_state.Position(home), at);
                    BaseStock stock = _state.StockOf(home.id);
                    var force = new StrikeForce { From = home.name, Source = q.Name, Nm = nm, At = _state.Position(home) };
                    // ((Rework G10) Not aircraft on a land front: they can't be used for anything else. ((1.0.1 frontSupport) Only those
                    // it flies: FrontSupports.Reserved.)
                    foreach (IGrouping<string, Airframe> type in q.Airframes.Where(a => a.Status == AirframeStatus.Ready).GroupBy(a => a.UnitIni)
                                 .Where(g => g.Count() > FrontSupports.Reserved(_state, q, g.Key)).OrderBy(g => g.Key, StringComparer.Ordinal))
                        if (_catalog.Aircraft(type.Key) is AircraftSpec spec
                            && Reaching(spec.LoadoutsIn(_state.Now.Year), nm, l => Logistics.CanArm(stock, _catalog, l, 1) > 0, spec.RangeNm, out bool longer) is LoadoutSpec loadout)
                        {
                            int free = type.Count() - FrontSupports.Reserved(_state, q, type.Key);
                            int n = Math.Min(free, Logistics.CanArm(stock, _catalog, loadout, free));
                            force.Units.Add((n, spec.DisplayName));
                            force.Aircraft += n;
                            force.LongRange |= longer;
                        }
                    if (force.Aircraft > 0)
                        reach.Forces.Add(force);
                }
            foreach (TaskForce t in _state.TaskForces.Where(t => t.SideId == sideId && t.Convoy == null && t.Ships.Count > 0 && group(t)))
            {
                double nm = GeoPoint.DistanceNm(FiringPoint(t), at);
                // (Not a carrier in port: every launch there is refused (CarrierAir.LaunchRefused). The "within
                // the side's reach at all" below keeps her: she can sail.)
                if (_air?.Deck != null && t.AtSea)
                    foreach (Hull hull in _air.Deck.Carriers(t))
                    {
                        ShipSpec deck = _catalog.Ship(hull.UnitIni);
                        var force = new StrikeForce { From = t.Name, Source = $"{Hull.ShortName(hull.Name)}'s air wing", Nm = nm, At = FiringPoint(t) };
                        foreach (CarrierAir.DeckType type in _air.Deck.Wing(hull).Where(w => w.Flies && w.Launchable > FrontSupports.Reserved(_state, hull, w.Type)).OrderBy(w => w.Type, StringComparer.Ordinal))
                            if (_catalog.Aircraft(type.Type) is AircraftSpec spec
                                && Reaching(CarrierAir.Loadouts(_catalog, type.Type, deck, _state.Now.Year), nm, l => CarrierWings.CanArmAircraft(_catalog, deck, hull, l, 1, out _),
                                            l => _air.Deck.DeckRangeNm(hull, type.Type, l), out bool longer) != null)
                            {
                                int free = type.Launchable - FrontSupports.Reserved(_state, hull, type.Type);
                                force.Units.Add((free, spec.DisplayName));
                                force.Aircraft += free;
                                force.LongRange |= longer;
                            }
                        if (force.Aircraft > 0)
                            reach.Forces.Add(force);
                    }
                Dictionary<string, int> inReach = LoadInReach(t, at);
                if (inReach.Count == 0)
                    continue;
                // (The rows, one a group: "Omaha SSN-692: 8 Tomahawks", or "4 ships: 16 Tomahawks".)
                List<Hull> armed = t.Ships.Where(s => s.Ammo.Any(e => e.Value > 0 && inReach.ContainsKey(e.Key))).ToList();
                var missiles = new StrikeForce { From = t.Name, Source = armed.Count == 1 ? armed[0].Name : $"{armed.Count} ships", Nm = nm, At = FiringPoint(t) };
                foreach (var same in inReach.OrderBy(e => e.Key, StringComparer.Ordinal).GroupBy(e => MissileWord(e.Key, 2)))
                {
                    int count = same.Sum(e => e.Value);
                    missiles.Units.Add((count, MissileWord(same.First().Key, count)));
                    missiles.Missiles += count;
                }
                reach.Forces.Add(missiles);
            }
            reach.Forces.Sort((a, b) => a.Nm.CompareTo(b.Nm));
            return reach;
        }

        // ((Rework G10) Whether a strike on `at` is within the side's reach at all, by range and type, whatever its aircraft are doing now: in the air, in their cooldown, arming, on a front, at a
        // field shut for the day or out of bombs for the moment. ReachOf says what could go this minute, the question of an offer or an estimate; a Front support phase beginning has days to get them ready
        // (Admiralty.RailsFeeding). Stops at the first found; asked on clicks and as phases begin, never each step.
        public bool CouldReach(GeoPoint at, string sideId, Func<TaskForce, bool> group, Func<Squadron, bool> squadron)
        {
            foreach (Squadron q in _state.Squadrons.Where(q => q.SideId == sideId && q.AirliftOf == null && squadron(q)))
                if (_state.Base(q.BaseId) is BaseDefinition home)
                {
                    double nm = GeoPoint.DistanceNm(_state.Position(home), at);
                    foreach (string type in q.Airframes.Select(a => a.UnitIni).Distinct())
                        if (_catalog.Aircraft(type) is AircraftSpec spec && Reaching(spec.LoadoutsIn(_state.Now.Year), nm, _ => true, spec.RangeNm, out _) != null)
                            return true;
                }
            foreach (TaskForce t in _state.TaskForces.Where(t => t.SideId == sideId && t.Convoy == null && t.Ships.Count > 0 && group(t)))
            {
                double nm = GeoPoint.DistanceNm(FiringPoint(t), at);
                if (_air?.Deck != null)
                    foreach (Hull hull in _air.Deck.Carriers(t))
                    {
                        ShipSpec deck = _catalog.Ship(hull.UnitIni);
                        foreach (CarrierAir.DeckType type in _air.Deck.Wing(hull).Where(w => w.Flies && w.Aboard + w.Aloft > 0))
                            if (Reaching(CarrierAir.Loadouts(_catalog, type.Type, deck, _state.Now.Year), nm, _ => true, l => _air.Deck.DeckRangeNm(hull, type.Type, l), out _) != null)
                                return true;
                    }
                if (LoadInReach(t, at).Count > 0)
                    return true;
            }
            return false;
        }

        // ((Rework G7) `count` of a land-attack missile as the briefing says it: "8 Tomahawks", the order's own word for the TLAM, whichever launcher's; else the game's name.)
        public string MissileWord(string ammo, int count)
        {
            string name = _catalog.AmmoName(ammo);
            return name != null && name.IndexOf("TLAM", StringComparison.OrdinalIgnoreCase) >= 0 ? count == 1 ? "Tomahawk" : "Tomahawks" : name;
        }

        // ((Rework G7, the MISSION panel's verdict) A weapon's weight on the target, as a strike counts it (StrikeAt's rounds, Arrive's power).)
        private double WeightOf(WeaponSpec spec) => Math.Max(1, spec == null ? WeaponSpec.UsualPower(AmmoCategory.Missile) : spec.Power > 0 ? spec.Power : WeaponSpec.UsualPower(spec.Category));

        // What a flight's load would bring down, all getting through: its weapons for targets ashore.
        public double LoadWeight(Flight flight)
        {
            double weight = 0;
            foreach (var weapon in flight.Weapons)
                if (weapon.Value > 0 && _catalog.Weapon(weapon.Key) is WeaponSpec spec && spec.Land)
                    weight += weapon.Value * WeightOf(spec);
            return weight;
        }

        // What `count` of a group's land-attack missiles in reach of `at` would bring down, all getting through, the heaviest first as Launch fires them.
        public double SalvoWeight(TaskForce group, GeoPoint at, int count)
        {
            double weight = 0;
            foreach (var weapon in Firable(group, at, null).OrderByDescending(e => _catalog.Weapon(e.Key).Power).ThenBy(e => e.Key, StringComparer.Ordinal))
            {
                int fired = Math.Min(count, weapon.Value);
                weight += fired * WeightOf(_catalog.Weapon(weapon.Key));
                count -= fired;
                if (count <= 0)
                    break;
            }
            return weight;
        }

        // The fewest of a group's missiles in reach of `at` that would bring down `wanted`; 0 when all of them wouldn't (the verdict's "fire 4").
        public int SalvoFor(TaskForce group, GeoPoint at, double wanted)
        {
            int count = 0;
            double weight = 0;
            foreach (var weapon in Firable(group, at, null).OrderByDescending(e => _catalog.Weapon(e.Key).Power).ThenBy(e => e.Key, StringComparer.Ordinal))
                for (int i = 0; i < weapon.Value; i++)
                {
                    count++;
                    weight += WeightOf(_catalog.Weapon(weapon.Key));
                    if (weight >= wanted)
                        return count;
                }
            return 0;
        }

        // Of a type's loadouts the first strike loadout it can arm that carries it `nm` there and home (AirOperations' reserve kept; a stand-off
        // load only to where it lets go, as Refused); null: none. `longer`: the type's first strike loadout wouldn't have reached.
        private LoadoutSpec Reaching(IEnumerable<LoadoutSpec> loadouts, double nm, Func<LoadoutSpec, bool> arms, Func<LoadoutSpec, double> range, out bool longer)
        {
            longer = false;
            LoadoutSpec first = null;
            foreach (LoadoutSpec loadout in loadouts.Where(l => StrikeLoadout(l.Name) && l.Weapons.Any(w => w.Value > 0 && Land(w.Key))))
            {
                first ??= loadout;
                double release = ReleaseOf(loadout.Weapons, _catalog).Release;
                double way = release > OverNm ? Math.Max(0, nm - release) : nm;
                // ((Performance) The distance first, the cheap test: what stands too far off never asks its stocks.)
                if (2 * way <= range(loadout) * (1 - AirOperations.ReserveFraction) && arms(loadout))
                {
                    longer = loadout != first;
                    return loadout;
                }
            }
            return null;
        }
    }
}
