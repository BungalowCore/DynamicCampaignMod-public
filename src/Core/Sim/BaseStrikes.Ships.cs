using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework N5b: ship- and submarine-launched land-attack missiles, through the same
    // base-strike rules; both sides use them) A task force or submarine group fires land-attack missiles at an enemy base:
    // - its land-attack missiles are those aboard its ships (Hull.Ammo, the magazines the mod already keeps ship by ship, filled from its
    //   loadout and topped up in port by the existing rules) that LandAttack: a missile for targets ashore that may strike an installation
    //   (WeaponSpec.LandInstallation, as the game reads LandAttackCapability) or fires at nothing but the land, and reaches LandAttackMinNm
    //   or more: the TLAM-C (RGM-109C 675 nm, UGM-109C 450) and the SS-N-3/3B (243-248); not the short anti-ship missiles that may fire at
    //   the shore (HY-2, SS-N-2C: 50 nm) nor the SAMs with a surface mode (Talos); and (the SS-N-19 stays anti-ship
    //   only) never the weapons of AntiShipOnly, by id: the SS-N-19, whose file reads as the SS-N-3's (installations, near the shore);
    // - (fired from sea only, both sides) a group fires at sea only, from where it is; a base is in its reach
    //   when it lies within a land-attack missile's range of it, never inside the missile's minimum (MinRangeNm: the TLAM's 20 nm, 40 before game 0.9.3);
    // - Fire takes `count` of them out of its ships' magazines (those in reach, the heaviest warhead first, a round from each ship in turn;
    //   the AI's no deeper than AiAllowance), each weapon a salvo (CampaignState.Salvos, GroupId and Hulls set) flying straight at the base at
    //   its speed from where the group is, resolved over it by Arrive as an air-launched stand-off missile's: its SAM sites fire at each
    //   missile, the warheads through are the weight (runway, parked aircraft, ships in port, stock with its 24 h window, the depot's output,
    //   the AI's defence of a depot); each round counted in the honours of the ship that fired it;
    // - the group stays where it is with its mission; the launch is told to its side ("Iowa group: 8 TLAM-C launched at Vladivostok from
    //   420 nm, over it about 06:10Z"), the defender as any salvo's (WarnRaids: "Missiles inbound" once it knows of them, under the fog
    //   when its sensors see the missiles); under the fog its report and log don't show the group (Arrive's sight); the launch gives no
    //   other clue to where the group is.
    // The player's MISSION panel offers it (UI/Map/OrdersMenu: Strike base, the salvo size half the load by default), the AI as a base strike
    // its aircraft can't fly (Commander.StrikeBases, SeaStrike).
    internal sealed partial class BaseStrikes
    {
        public const double LandAttackMinNm = 150;
        // (N5b) Anti-ship missiles never fired at a base, by weapon id (and its variants: "wp_ss-n-19b"...).
        public static readonly string[] AntiShipOnly = { "wp_ss-n-19" };
        // (N5b) The AI fires an anti-ship-capable missile at a base only above ShipReserveShare of the group's full load
        // of it, AiLeastAbove at least above that line (AiAllowance).
        public const double ShipReserveShare = 0.5;
        public const int AiLeastAbove = 2;

        // A land-attack missile (see above).
        public static bool LandAttack(WeaponSpec weapon) =>
            weapon != null && weapon.Missile && weapon.Land && (weapon.LandInstallation || !weapon.Asuw) && weapon.Primary != "AAW" && weapon.RangeNm >= LandAttackMinNm
            && !AntiShipOnly.Any(id => weapon.Key != null && weapon.Key.StartsWith(id, StringComparison.OrdinalIgnoreCase));

        // Where a group fires from: where it is (at sea; the position it has in port too, for the panels).
        public GeoPoint FiringPoint(TaskForce group) =>
            group.AtSea || _state.Base(group.PortId) == null ? group.Position : _state.Position(_state.Base(group.PortId));

        // The group's land-attack missiles aboard, by weapon (rounds, all its ships').
        public Dictionary<string, int> LandAttackLoad(TaskForce group)
        {
            var load = new Dictionary<string, int>();
            foreach (Hull ship in group.Ships)
                foreach (var entry in ship.Ammo.Where(e => e.Value > 0 && LandAttack(_catalog.Weapon(e.Key))))
                    load[entry.Key] = (load.TryGetValue(entry.Key, out int n) ? n : 0) + entry.Value;
            return load;
        }

        // Its land-attack missiles that reach `b` from where it fires (within range, not inside the minimum), by weapon.
        public Dictionary<string, int> LoadInReach(TaskForce group, BaseDefinition b) => LoadInReach(group, _state.Position(b));

        // ((Rework I3, round I-21) The same at a place: a rail node.)
        public Dictionary<string, int> LoadInReach(TaskForce group, GeoPoint at)
        {
            double nm = GeoPoint.DistanceNm(FiringPoint(group), at);
            return LandAttackLoad(group).Where(e => _catalog.Weapon(e.Key) is WeaponSpec w && nm <= w.RangeNm && nm >= w.MinRangeNm)
                .ToDictionary(e => e.Key, e => e.Value);
        }

        // (N5b) What the AI may fire at `b`, by weapon: a land-attack-only missile (the TLAM-C) all those in reach; an
        // anti-ship-capable one (the SS-N-3) only the rounds above ShipReserveShare of the group's full load of it (its ships' loadouts), and
        // none unless AiLeastAbove or more are above that line: the rest kept for ships.
        public Dictionary<string, int> AiAllowance(TaskForce group, BaseDefinition b) => AiAllowance(group, _state.Position(b));

        public Dictionary<string, int> AiAllowance(TaskForce group, GeoPoint at)
        {
            var allowed = new Dictionary<string, int>();
            foreach (var entry in LoadInReach(group, at))
            {
                if (_catalog.Weapon(entry.Key)?.Asuw != true)
                {
                    allowed[entry.Key] = entry.Value;
                    continue;
                }
                int full = group.Ships.Sum(s => _catalog.Ship(s.UnitIni) is ShipSpec spec && Logistics.FullLoad(spec, s).TryGetValue(entry.Key, out int n) ? n : 0);
                int above = entry.Value - (int)Math.Ceiling(ShipReserveShare * full);
                if (above >= AiLeastAbove)
                    allowed[entry.Key] = above;
            }
            return allowed;
        }

        // The longest reach of its land-attack missiles aboard (0: none).
        public double LandAttackReachNm(TaskForce group) =>
            LandAttackLoad(group).Keys.Select(k => _catalog.Weapon(k).RangeNm).DefaultIfEmpty(0).Max();

        // The AI's salvo: half its missiles to spare, rounded up.
        public static int UsualSalvo(int inReach) => inReach <= 0 ? 0 : (inReach + 1) / 2;

        // (N5b: the salvo size a number only) The player's: DefaultSalvo before any choice (the load if smaller).
        public const int DefaultSalvo = 2;

        // The sizes the MISSION panel offers for a group's load: 1, 2, then by 2 to 8, by 4 to 16, by 8 beyond, none past the load; the load
        // itself always last.
        public static List<int> SalvoSizes(int load)
        {
            var sizes = new List<int>();
            for (int n = 1; n < load; n += n < 2 ? 1 : n < 8 ? 2 : n < 16 ? 4 : 8)
                sizes.Add(n);
            if (load > 0)
                sizes.Add(load);
            return sizes;
        }

        // The salvo the player has chosen (null: none yet), held to the load now: never more than it has left.
        public static int ChosenSalvo(int? chosen, int load) => load <= 0 ? 0 : Math.Min(load, chosen ?? DefaultSalvo);

        // Its missiles in reach of `b` it may fire: all, or as far as `limit` allows each weapon (the AI's, AiAllowance).
        private Dictionary<string, int> Firable(TaskForce group, GeoPoint at, IReadOnlyDictionary<string, int> limit) =>
            LoadInReach(group, at).Select(e => (e.Key, N: limit == null ? e.Value : limit.TryGetValue(e.Key, out int most) ? Math.Min(most, e.Value) : 0))
                .Where(e => e.N > 0).ToDictionary(e => e.Key, e => e.N);

        // Why `group` can't fire `count` land-attack missiles at `b` now (null: it can); `limit`: no more than so many of each weapon.
        public string FireRefused(TaskForce group, BaseDefinition b, int count, IReadOnlyDictionary<string, int> limit = null)
        {
            if (group == null || !_state.TaskForces.Contains(group) || group.Ships.Count == 0)
                return "That group is gone.";
            if (group.Convoy != null)
                return $"{group.Name} is a convoy.";
            string owner = b == null ? null : _state.OwnerOf(b.id);
            if (owner == null || owner == group.SideId)
                return $"{b?.name ?? "That"} is not the enemy's.";
            if (LandAttackLoad(group).Count == 0)
                return $"{group.Name} carries no land-attack missiles.";
            if (!group.AtSea)
                return $"{group.Name} is in port: land-attack missiles are fired at sea.";
            Dictionary<string, int> reach = LoadInReach(group, b);
            if (reach.Count == 0)
            {
                double nm = GeoPoint.DistanceNm(FiringPoint(group), _state.Position(b));
                return $"{b.name} is out of {group.Name}'s land-attack missiles' reach ({nm:N0} nm; they reach {LandAttackReachNm(group):N0} nm).";
            }
            if (count <= 0)
                return "Fire at least one missile.";
            int firable = Firable(group, _state.Position(b), limit).Values.Sum();
            if (count > firable)
                return $"{group.Name} has only {firable} land-attack missiles in reach of {b.name}{(limit == null ? "" : " to spare")}.";
            return null;
        }

        // `count` land-attack missiles fired by `group` at `b` (see the class; `limit`: no more than so many of each weapon); the summary told,
        // or why not.
        public string Fire(TaskForce group, BaseDefinition b, int count, out string summary, IReadOnlyDictionary<string, int> limit = null)
        {
            summary = null;
            if (FireRefused(group, b, count, limit) is string refused)
                return refused;
            summary = Launch(group, _state.Position(b), b.name, b.id, null, count, limit);
            return null;
        }

        // ((Rework I3, round I-21) Fire's launch, at a base or (`railNodeId`) a rail node: the salvos made and flying, told; the summary.)
        // ((Rework G7) `siteOrderId`: at a land site, its order.)
        private string Launch(TaskForce group, GeoPoint at, string name, string baseId, string railNodeId, int count, IReadOnlyDictionary<string, int> limit, int siteOrderId = 0)
        {
            GeoPoint from = FiringPoint(group);
            double nm = GeoPoint.DistanceNm(from, at);
            // The heaviest warhead first, then by key; each weapon a round from each ship in turn (by hull id) until the salvo is made.
            var taken = new Dictionary<string, List<int>>();
            int left = count;
            foreach (var weapon in Firable(group, at, limit).OrderByDescending(e => _catalog.Weapon(e.Key).Power).ThenBy(e => e.Key, StringComparer.Ordinal))
            {
                int may = weapon.Value;
                List<Hull> ships = group.Ships.Where(s => s.Ammo.TryGetValue(weapon.Key, out int n) && n > 0).OrderBy(s => s.Id).ToList();
                while (left > 0 && may > 0 && ships.Count > 0)
                {
                    foreach (Hull ship in ships.ToList())
                    {
                        if (left == 0 || may == 0)
                            break;
                        ship.Ammo[weapon.Key]--;
                        left--;
                        may--;
                        if (!taken.TryGetValue(weapon.Key, out List<int> hulls))
                            taken[weapon.Key] = hulls = new List<int>();
                        hulls.Add(ship.Id);
                        if (ship.Ammo[weapon.Key] <= 0)
                            ships.Remove(ship);
                    }
                }
                if (left == 0)
                    break;
            }
            var salvos = new List<Salvo>();
            foreach (var entry in taken)
            {
                WeaponSpec spec = _catalog.Weapon(entry.Key);
                Hull first = group.Ships.FirstOrDefault(s => s.Id == entry.Value[0]);
                var salvo = new Salvo
                {
                    Id = _state.NextId(), Name = group.Name, SideId = group.SideId, Nation = group.Nation, Position = from, SpeedKnots = SpeedOf(spec),
                    Weapon = entry.Key, Count = entry.Value.Count, BaseId = baseId, RailNodeId = railNodeId, SiteOrderId = siteOrderId, LaunchedAt = _state.Now, LaunchedFrom = from, GroupId = group.Id,
                    UnitIni = first?.UnitIni, ByHisCommand = Career.Commands(_state, group),
                };
                salvo.Hulls.AddRange(entry.Value.Distinct());
                salvo.Route.Add(new RoutePoint { Point = at });
                _state.Salvos.Add(salvo);
                salvos.Add(salvo);
                // (Each round in the honours of the ship that fired it.)
                foreach (var fired in entry.Value.GroupBy(id => id))
                    if (group.Ships.FirstOrDefault(s => s.Id == fired.Key) is Hull ship)
                        Recaps.CountWeapons(_state, _catalog, group.SideId, entry.Key, fired.Count(), CampaignLogs.ShipHonours(_state, _catalog, ship));
            }
            string what = Story.Join(salvos.Select(s => $"{s.Count} {_catalog.AmmoName(s.Weapon)}"));
            DateTime over = _state.Now.AddHours(nm / salvos.Min(s => s.SpeedKnots));
            string summary = $"{what} launched at {name} from {nm:N0} nm, over it about {TimeText.At(over, _state.Now)}";
            _state.Tell(group.SideId, $"{group.Name}: {summary}.", MessageKind.Air, MessageLevel.Notice, from, group.Id);
            return summary;
        }
    }
}
